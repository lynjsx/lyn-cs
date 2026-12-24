using Lyn;
using Lyn.Admin;
using Lyn.Http;
using Lyn.Testing;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

public static class DemoAppsTests
{
    private static string ExamplePath(string name)
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        return Path.Combine(repoRoot, "examples", name);
    }

    private static LynApp LoadDemo(string name)
    {
        AdminGroups.Reset();
        AdminRegistry.Reset();
        var app = LynApp.FromDir(ExamplePath(name));
        app.Admin();
        return app;
    }

    public static void Run()
    {
        Suite("Standard Demo Apps (site, coop, roster, kanban)", () =>
        {
            Test("examples/site (Koto Tea & Craft) — SSR, redirects, 404, API, Admin schema & BrowserSession hydration", () =>
            {
                var app = LoadDemo("site");
                var client = new LynAppTester(app);

                var home = client.Get("/");
                AssertEqual(200, home.Status);
                AssertContains(home.Body, "<!doctype html>");
                AssertContains(home.Body, "Koto");

                var catalog = client.Get("/products");
                AssertEqual(200, catalog.Status);
                AssertContains(catalog.Body, "uji-matcha");

                var detail = client.Get("/products/uji-matcha");
                AssertEqual(200, detail.Status);
                AssertContains(detail.Body, "Uji Ceremonial Matcha");

                var about = client.Get("/about");
                AssertEqual(200, about.Status);
                AssertContains(about.Body, "Koto");

                var redir = client.Get("/products/tea");
                AssertEqual(302, redir.Status);
                AssertContains(redir.Headers["Location"], "/products/green-tea");

                var nf = client.Get("/this-page-does-not-exist");
                AssertEqual(404, nf.Status);

                var api = client.Get("/api/products");
                AssertEqual(200, api.Status);
                AssertContains(api.Body, "uji-matcha");

                var schema = client.AdminGet("/api/schema");
                AssertEqual(200, schema.Status);
                AssertContains(schema.Body, "Storefront");

                var snap = new BrowserSession(app, "/products")
                    .AssertSee("Uji Ceremonial Matcha")
                    .Run();
                AssertEqual(0, snap.Errors.Count);
            });

            Test("examples/coop (BayaniCoop) — SSR pages, JSON endpoints, Admin schema & BrowserSession hydration", () =>
            {
                var app = LoadDemo("coop");
                var client = new LynAppTester(app);

                foreach (var path in new[] { "/", "/savings", "/loans", "/approvals", "/login" })
                {
                    var res = client.Get(path);
                    AssertEqual(200, res.Status);
                    AssertContains(res.Body, "BayaniCoop");
                }

                var dash = client.Get("/api/dashboard");
                AssertEqual(200, dash.Status);
                AssertContains(dash.Body, "shareCapital");

                var schema = client.AdminGet("/api/schema");
                AssertEqual(200, schema.Status);
                AssertContains(schema.Body, "Treasury");

                var snap = new BrowserSession(app, "/loans")
                    .AssertSee("Apply for a Cooperative Loan")
                    .Run();
                AssertEqual(0, snap.Errors.Count);
            });

            Test("examples/roster (ShiftGrid) — SSR pages, JSON endpoints, Admin schema & BrowserSession hydration", () =>
            {
                var app = LoadDemo("roster");
                var client = new LynAppTester(app);

                foreach (var path in new[] { "/", "/requests", "/staff" })
                {
                    var res = client.Get(path);
                    AssertEqual(200, res.Status);
                    AssertContains(res.Body, "ShiftGrid");
                }

                AssertEqual(200, client.Get("/api/roster").Status);
                AssertEqual(200, client.Get("/api/shifts").Status);
                AssertEqual(200, client.Get("/api/staff").Status);

                var schema = client.AdminGet("/api/schema");
                AssertEqual(200, schema.Status);
                AssertContains(schema.Body, "Clinical Roster");

                var snap = new BrowserSession(app, "/")
                    .AssertSee("Weekly Schedule")
                    .AssertSee("Open Pool Shifts")
                    .Run();
                AssertEqual(0, snap.Errors.Count);
            });

            Test("examples/roster: a manager and a charge lead add, unassign and delete shifts; other staff are refused", () =>
            {
                var client = new LynAppTester(LoadDemo("roster"));
                int Call(string fn, params object?[] args) => client.Rpc(fn, args).Status;
                List<string> Ids() => ((List<object?>)client.Rpc("rosterListShifts", Array.Empty<object?>()).Json()["result"]!)
                    .Select(s => ((Dictionary<string, object?>)s!)["id"]!.ToString()!).ToList();

                foreach (var manages in new[] { "e1", "e3" })
                {
                    AssertEqual(200, Call("rosterSwitchPersona", manages));
                    var before = Ids();
                    AssertEqual(200, Call("rosterAddShift", "e4", "ER", "wed", "day", "Triage"));
                    string added = Ids().Except(before).Single();
                    AssertEqual(200, Call("rosterUnassignShift", added));
                    AssertEqual(200, Call("rosterDeleteShift", added));
                    AssertEqual(before.Count, Ids().Count);
                }

                AssertEqual(200, Call("rosterSwitchPersona", "e4"));
                try
                {
                    var before = Ids();
                    AssertEqual(403, Call("rosterAddShift", "e4", "ER", "wed", "day", ""));
                    AssertEqual(403, Call("rosterUnassignShift", before[0]));
                    AssertEqual(403, Call("rosterDeleteShift", before[0]));
                    AssertEqual(before.Count, Ids().Count);
                }
                finally
                {
                    AssertEqual(200, Call("rosterSwitchPersona", "e1"));
                }
            });

            Test("examples/kanban (SprintFlow) — SSR pages, DnD board, API, Admin 4 groups & BrowserSession hydration", () =>
            {
                var app = LoadDemo("kanban");
                var client = new LynAppTester(app);

                var home = client.Get("/");
                AssertEqual(200, home.Status);
                AssertContains(home.Body, "SprintFlow Core");
                AssertContains(home.Body, "SFL-107");
                AssertContains(home.Body, "draggable=\"true\"");
                AssertContains(home.Body, "kanban_board");
                AssertContains(home.Body, "kanbanLoadBoard");

                // Verify live() multi-tab sync cursor & `since` query parameter after RPC move
                long beforeCur = app.Project.LiveHub.Cursor;
                var moveRpc = client.Rpc("kanbanMoveTask", new object?[] { 7, 4, 0 });
                AssertEqual(200, moveRpc.Status);
                var moveJson = moveRpc.Json();
                AssertEqual(true, moveJson["ok"]);
                long afterCur = Convert.ToInt64(moveJson["liveCursor"]);
                AssertTrue(afterCur > beforeCur, "kanbanMoveTask RPC must return incremented liveCursor");

                var liveNew = client.Get($"/_lyn/live?channels=kanban_board&since={beforeCur}").Json();
                var liveEvs = (List<object?>)liveNew["events"]!;
                AssertTrue(liveEvs.Count >= 1, "Other tab polling /_lyn/live?since=beforeCur must see kanban_board event");

                var liveCaughtUp = client.Get($"/_lyn/live?channels=kanban_board&since={afterCur}").Json();
                AssertEqual(0, ((List<object?>)liveCaughtUp["events"]!).Count);

                // Move SFL-107 back to In Progress (col 3) so seeded state stays clean for assertions below
                client.Rpc("kanbanMoveTask", new object?[] { 7, 3, 0 });

                var apiProj = client.Get("/?project=API");
                AssertEqual(200, apiProj.Status);
                AssertContains(apiProj.Body, "Platform API v2");
                AssertContains(apiProj.Body, "API-202");

                AssertEqual(200, client.Get("/sprints").Status);
                AssertEqual(200, client.Get("/team").Status);
                AssertEqual(200, client.Get("/insights").Status);
                AssertEqual(404, client.Get("/missing-board-page").Status);

                AssertEqual(200, client.Get("/api/kanban").Status);
                AssertEqual(200, client.Get("/api/projects/metrics").Status);
                AssertEqual(200, client.Get("/api/tasks").Status);

                var att = client.Get("/api/attachments/100");
                AssertEqual(200, att.Status);
                AssertContains(att.Body, "SprintFlow HTML5 Drag-and-Drop Spec");

                var schema = client.AdminGet("/api/schema");
                AssertEqual(200, schema.Status);
                AssertContains(schema.Body, "Dashboard");
                AssertContains(schema.Body, "Users & Team");
                AssertContains(schema.Body, "Tasks & Audit");
                AssertContains(schema.Body, "Operations");

                var boardSnap = new BrowserSession(app, "/")
                    .AssertSee("SprintFlow Core")
                    .AssertSee("SFL-107")
                    .ClickText("URGENT")
                    .AssertSee("SFL-107")
                    .Run();
                AssertEqual(0, boardSnap.Errors.Count);

                var sprintsSnap = new BrowserSession(app, "/sprints")
                    .AssertSee("Product Backlog")
                    .Run();
                AssertEqual(0, sprintsSnap.Errors.Count);

                var teamSnap = new BrowserSession(app, "/team")
                    .AssertSee("Team Capacity")
                    .Run();
                AssertEqual(0, teamSnap.Errors.Count);

                var insightsSnap = new BrowserSession(app, "/insights")
                    .AssertSee("Priority Breakdown")
                    .Run();
                AssertEqual(0, insightsSnap.Errors.Count);
            });
        });
    }
}
