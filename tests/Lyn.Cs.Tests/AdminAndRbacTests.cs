using Lyn;
using Lyn.Admin;
using Lyn.Auth;
using Lyn.Db;
using Lyn.Http;
using Lyn.Testing;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

public static class AdminAndRbacTests
{
    public static void Run()
    {
        Suite("Application Admin Console (/_lyn/admin) & Granular RBAC", () =>
        {
            string dir = MakeTempDir("lyncs_admin_");
            try
            {
                LynDb.Reset();
                LynAuth.Reset();
                Permissions.Reset();
                AdminGroups.Reset();
                AdminRegistry.Reset();
                AdminPanel.ClearRateLimits();
                LynConfig.ResetProduction();

                LynDb.Connect(Path.Combine(dir, "rbac.sqlite"));
                Permissions.EnsureTables();

                Directory.CreateDirectory(Path.Combine(dir, "ui", "pages"));
                File.WriteAllText(Path.Combine(dir, "ui", "pages", "index.lyncs"), """
/// <summary>Return summary KPIs for the workspace.</summary>
[Admin(Group = "Ops", Type = AdminType.Stats, Title = "Workspace KPIs", Order = 10)]
public Dict adminStats() => dict("Users", 12, "Active", 9);

[Route("/api/admin/users", "GET")]
public List<Dict> listUsers() => new List<Dict> { dict("id", 1, "name", "Alice"), dict("id", 2, "name", "Bob") };

[Permission("billing.view", Label = "View Billing", Group = "Billing", Fallback = "UpgradeNotice")]
public LynNode BillingPanel() => <div class="billing">Revenue: $99k</div>;

public LynNode UpgradeNotice() => <div class="upgrade">Upgrade Required</div>;

public LynNode Dashboard() {
    return (
        <main>
            <h1>Dashboard</h1>
            <button permission="tasks.delete">Delete All</button>
            <BillingPanel />
            {isAllowed("reports.export") ? <span>Export Ready</span> : null}
        </main>
    );
}
""");

                LynAuth.RegisterUsers(new[]
                {
                    new Dictionary<string, object?> { ["id"] = "1", ["name"] = "Alice Admin", ["email"] = "alice@acme.test", ["role"] = "admin", ["password"] = LynAuth.HashPassword("adminpass", 5_000) },
                    new Dictionary<string, object?> { ["id"] = "2", ["name"] = "Bob Viewer", ["email"] = "bob@acme.test", ["role"] = "viewer", ["password"] = LynAuth.HashPassword("viewerpass", 5_000) }
                });

                using var project = LynProject.FromDir(dir);
                var app = new LynApp(project.Config, project);
                var tester = new LynAppTester(app);

                Test("Fail-closed production guard rejects unguarded app.Admin()", () =>
                {
                    LynConfig.MarkProduction();
                    try
                    {
                        AssertThrows<InvalidOperationException>(() => app.Admin());
                    }
                    finally { LynConfig.ResetProduction(); }
                });

                Test("Granular RBAC auto-discovery, Roles, User Groups, Wildcards, SSR stripping & <meta name='lyn-permissions'>", () =>
                {
                    var catalog = Permissions.DiscoverInProject(project);
                    var keys = catalog.Select(c => c["key"]?.ToString()).ToList();
                    AssertTrue(keys.Contains("tasks.delete"), "Must discover JSX <button permission='tasks.delete'>");
                    AssertTrue(keys.Contains("billing.view"), "Must discover [Permission('billing.view')]");
                    AssertTrue(keys.Contains("reports.export"), "Must discover isAllowed('reports.export')");

                    var role = Permissions.CreateRole("Ops Manager", "ops-mgr", "Can manage tasks & billing", new[] { "tasks.*", "billing.view" });
                    int roleId = Convert.ToInt32(role["id"]);
                    var group = Permissions.CreateUserGroup("Operations", "ops", "Ops team", new[] { roleId }, new[] { "2" });
                    AssertTrue(Convert.ToInt32(group["id"]) > 0);

                    var bob = new Dictionary<string, object?> { ["id"] = "2", ["name"] = "Bob Viewer", ["role"] = "viewer" };
                    AssertTrue(Permissions.Allowed("tasks.delete", bob), "Wildcard tasks.* must match tasks.delete");
                    AssertTrue(Permissions.Allowed("billing.view", bob));
                    AssertFalse(Permissions.Allowed("reports.export", bob));
                    AssertTrue(Permissions.Allowed("reports.export|billing.view", bob), "OR syntax a|b must match");
                    AssertTrue(LynAuth.Can("tasks.delete", bob), "LynAuth.Can must delegate to Permissions");

                    // SSR as Bob: sees Delete All & Revenue, NOT Export Ready, and NO permission= attribute leaks!
                    var resBob = tester.ActingAs(bob).Get("/").AssertOk()
                        .AssertSee("Delete All")
                        .AssertSee("Revenue: $99k")
                        .AssertDontSee("Export Ready")
                        .AssertDontSee("permission=\"tasks.delete\"")
                        .AssertSee("name=\"lyn-permissions\"");
                    AssertContains(resBob.Body, "tasks.*");

                    // SSR as guest: BillingPanel renders Fallback UpgradeNotice and Delete All is omitted
                    tester.ActingAs(null).Get("/").AssertOk()
                        .AssertSee("Upgrade Required")
                        .AssertDontSee("Delete All")
                        .AssertDontSee("Revenue: $99k");
                });

                Test("Admin Console API: schema discovery, invoke, RBAC CRUD, Login & Dev Quick Sign-In", () =>
                {
                    // The app has accounts, so its console asks who is there; at localhost the developer picks one
                    AssertEqual(401, tester.AdminGet("/api/schema").Status);
                    var here = new Dictionary<string, string> { ["Host"] = "localhost:8085", ["X-Lyn-Admin"] = "1" };
                    tester.Get("/_lyn/admin/login", here).AssertOk().AssertSee("alice@acme.test").AssertDontSee("bob@acme.test");
                    var devLogin = tester.PostJson("/_lyn/admin/api/dev-login", new Dictionary<string, object?> { ["id"] = "1" }, here).AssertOk();
                    AssertEqual("Alice Admin", ((Dictionary<string, object?>)devLogin.Json()["user"]!)["name"]);
                    var signedIn = tester.AdminPost("/api/login", new Dictionary<string, object?> { ["email"] = "alice@acme.test", ["password"] = "adminpass" }).AssertOk();
                    tester.WithCookie(AdminPanel.SessionCookie, HardeningRound2Tests.AdminCookie(signedIn));

                    // Missing X-Lyn-Admin header -> 403
                    tester.Get("/_lyn/admin/api/schema").AssertStatus(403);

                    // Schema lists both [Admin] and convention /api/admin/users
                    var schema = tester.AdminGet("/api/schema").AssertOk().Json();
                    AssertEqual("lyn-cs", ((Dictionary<string, object?>)schema["framework"]!)["id"]);
                    var items = schema["items"] as List<object?>;
                    AssertTrue(items!.Count >= 2, $"Expected >=2 admin items, got {items.Count}");

                    // Invoke admin-only [Admin] function
                    var inv = tester.AdminPost("/api/invoke", new Dictionary<string, object?> { ["id"] = "admin_rpc:adminStats", ["args"] = new Dictionary<string, object?>() })
                        .AssertOk().Json();
                    AssertEqual(true, inv["ok"]);
                    var resMap = inv["result"] as Dictionary<string, object?>;
                    AssertEqual(12, Convert.ToInt32(resMap!["Users"]));

                    // RBAC API state & inspect
                    var rbac = tester.AdminGet("/api/rbac").AssertOk().Json();
                    AssertEqual(true, rbac["dbAvailable"]);
                    var inspect = tester.AdminGet("/api/rbac/inspect?userId=2&check=tasks.delete").AssertOk().Json();
                    var chk = inspect["check"] as Dictionary<string, object?>;
                    AssertEqual(true, chk!["allowed"]);

                    tester.AdminPost("/api/logout", new Dictionary<string, object?>()).AssertOk();
                    AssertEqual(401, tester.AdminGet("/api/schema").Status, "signed out, also with a copy of the cookie");
                });
            }
            finally
            {
                LynDb.Reset();
                LynAuth.Reset();
                Permissions.Reset();
                AdminGroups.Reset();
                AdminRegistry.Reset();
                Directory.Delete(dir, true);
            }
        });
    }
}
