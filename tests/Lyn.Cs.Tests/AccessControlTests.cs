using Lyn;
using Lyn.Admin;
using Lyn.Auth;
using Lyn.Db;
using Lyn.Http;
using Lyn.Json;
using Lyn.Testing;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.TestRunner;
using Fields = System.Collections.Generic.Dictionary<string, object?>;

namespace Lyn.Cs.Tests;

/// <summary>Roles and groups when something goes wrong, and what the Admin Console says and does with a page's own items.</summary>
public static class AccessControlTests
{
    private const string Dots = "••••••••", Home = "public LynNode Home() { return (<h1>Home</h1>); }";
    private static readonly Dictionary<string, string> Console = new() { ["Host"] = "localhost:8080", ["Content-Type"] = "application/json", ["X-Lyn-Admin"] = "1" };

    public static void Run() => Suite("Access Control: changes in one piece", () =>
    {
        ATest("rows of a role or group that isn't there give nobody anything, also when one gets that id", Orphans);
        ATest("a change that fails halfway leaves everything as it was", Halfway);
        ATest("two at once: one slug, and a role that is given while it is deleted", AtOnce);
        ATest("a check and the change it is for are one transaction", CheckedAgain);
        ATest("without a database: the same in memory; a permission that is defined anew", InMemory);
        ATest("ids that no role can have", OddIds);
        ATest("a database that can't be read isn't one without roles; looking makes no tables", Unreadable);
        ATest("the console stays closed while the accounts can't be read", ClosedWhileDown);
        ATest("an account without an id has nobody's roles", NoId);
        ATest("a database user who may not make tables can change roles", NoCreateRight);
        ATest("the console's errors have no password in them", Errors);
        ATest("what the page may call by itself, addresses with parts that vary, the prefix", Items_);
    });

    private static void ATest(string name, Action body) => Test(name, () =>
    {
        LynReset.All();
        AdminPanel.ClearRateLimits();
        try { body(); }
        finally { LynReset.All(); }
    });

    private static LynResponse Api(LynApp app, string method, string action, object? body = null) => Call(app, method, "/_lyn/admin/api/" + action, Console, body);

    private static Fields Answer(LynApp app, string method, string action, object? body = null)
    {
        var res = Api(app, method, action, body);
        AssertEqual(200, res.Status, $"{action}: {res.Status} {res.Body()}");
        return LynJson.ParseObject(res.Body());
    }

    private static void Refused(LynApp app, int status, string why, string method, string action, object? body = null)
    {
        var res = Api(app, method, action, body);
        AssertEqual($"{status} {why}", $"{res.Status} {LynJson.ParseObject(res.Body())["error"]}", $"{method} {action} {Canonical(body)}: {res.Body()}");
    }

    private static LynDb.Conn Database() => LynDb.Connect(Path.Combine(MakeTempDir(), "app.sqlite"));

    private static int IdOf(Fields role) => Convert.ToInt32(role["id"]);

    private static void Insert(string table, params (string, object?)[] row) => LynDb.Table(table).Insert(Map(row));

    private static void InMemory()
    {
        int role = IdOf(Permissions.CreateRole("Viewer", permissions: new[] { "notes.read" })), desk = IdOf(Permissions.CreateUserGroup("Desk", roleIds: new[] { role }));
        Permissions.AddUserToGroup(" 7 ", desk);
        Permissions.AddUserToGroup(7, desk);
        Same(List("7"), Permissions.ListUserGroups().Single()["memberIds"], "one member, once");
        AssertTrue(Permissions.Allowed("notes.read", Map(("id", 7))), "has the group's role");
        UnknownIdsAreRefused(role, desk);

        Database();
        Same(List(), Permissions.DiscoverInProject(null), "nothing is defined");
        Permissions.Define("notes.read", "", "Notes", "To read");
        Same(List(Map(("key", "notes.read"), ("label", "Notes Read"), ("category", "Notes"), ("description", "To read"))), Permissions.DiscoverInProject(null).Select(p => Pick(p, "key", "label", "category", "description")), "defined in code");
        foreach (string label in new[] { "Read notes", "Read all notes" })
        {
            Permissions.SaveCustomPermission("notes.read", label);
            Same(List(label), Permissions.DiscoverInProject(null).Select(p => p["label"]), "one of the console's, as it was saved last");
            AssertEqual(1, LynDb.Table(Permissions.TablePermissions).Get().Count, "one row");
        }
    }

    /// <summary>In memory and in a database: by those that the app's own code calls, too.</summary>
    private static void UnknownIdsAreRefused(int role, int desk)
    {
        foreach (var (what, change, id) in new (string, Action, int)[]
        {
            ("a new group", () => Permissions.CreateUserGroup("Ghosts", roleIds: new[] { role, role + 90 }), role + 90), ("a group", () => Permissions.UpdateUserGroup(desk, "Desk", roleIds: new[] { role + 90 }), role + 90),
            ("another group", () => Permissions.UpdateUserGroup(desk + 90, "Desk"), desk + 90), ("another role", () => Permissions.UpdateRole(role + 90, "X"), role + 90),
            ("a role for a user", () => Permissions.AssignRoleToUser(7, role + 90), role + 90), ("a role for a group", () => Permissions.AssignRoleToGroup(desk, role + 90), role + 90), ("a group for a role", () => Permissions.AssignRoleToGroup(desk + 90, role), desk + 90),
            ("a user for a group", () => Permissions.AddUserToGroup(7, desk + 90), desk + 90)
        })
        {
            string? refused = null;
            try { change(); }
            catch (Exception e) { refused = e.Message; }
            AssertContains(refused ?? "", $"#{id} ", what);
        }
        Same(List("Desk"), Permissions.ListUserGroups().Select(g => g["name"]), "no group was made");
        Same(List(role), Permissions.ListUserGroups().Single()["roleIds"], "and Desk kept its role");
    }

    private static void Orphans()
    {
        Database();
        int viewer = IdOf(Permissions.CreateRole("Viewer", permissions: new[] { "notes.read" })), desk = IdOf(Permissions.CreateUserGroup("Desk", roleIds: new[] { viewer }));
        UnknownIdsAreRefused(viewer, desk);
        // As an earlier version stored them, or somebody by hand
        Insert(Permissions.TableUserRoles, ("user_id", "7"), ("role_id", viewer + 1));
        Insert(Permissions.TableGroupRoles, ("group_id", desk), ("role_id", viewer + 1));
        Insert(Permissions.TableGroupRoles, ("group_id", desk + 1), ("role_id", viewer));
        Insert(Permissions.TableGroupMembers, ("group_id", desk + 1), ("user_id", "8"));
        Same(List(viewer), Permissions.ListUserGroups().Single()["roleIds"], "a role that isn't there isn't listed");
        Same(List(List(desk), 1), List(Permissions.GetRole(viewer)!["groupIds"], Permissions.GetRole(viewer)!["groupCount"]), "nor a group");
        Permissions.AddUserToGroup("9", desk);

        AssertEqual(viewer + 1, IdOf(Permissions.CreateRole("Owner", permissions: new[] { "*" })), "the next role has that id");
        AssertFalse(Permissions.Allowed("billing.refund", Map(("id", 7))), "the one who had it stored");
        AssertFalse(Permissions.Allowed("billing.refund", Map(("id", 9))), "a member of the group that had");
        Permissions.ClearCache();
        AssertFalse(Permissions.Allowed("notes.read", Map(("id", 8))), "a member of a group that is gone");
        AssertEqual(desk + 1, IdOf(Permissions.CreateUserGroup("Office")), "and the next group");
        AssertFalse(Permissions.Allowed("notes.read", Map(("id", 8))), "has no members and no roles yet");
        var office = Permissions.ListUserGroups().Single(g => IdOf(g) == desk + 1);
        Same(List(List(), List()), List(office["memberIds"], office["roleIds"]), "nor does the console show any");
        AssertTrue(Permissions.Allowed("notes.read", Map(("id", 9))), "Desk is as it was");
    }

    private static string Stored() => Canonical(new[] { Permissions.TableRoles, Permissions.TableRolePermissions, Permissions.TableGroups, Permissions.TableGroupRoles, Permissions.TableGroupMembers, Permissions.TableUserRoles }
        .Select(t => (object?)LynDb.Table(t).Get()).ToList());

    private static void Halfway()
    {
        var db = Database();
        int a = IdOf(Permissions.CreateRole("A", permissions: new[] { "a.read" })), b = IdOf(Permissions.CreateRole("B", permissions: new[] { "b.read" }));
        int desk = IdOf(Permissions.CreateUserGroup("Desk", roleIds: new[] { a }, memberIds: new[] { "7" }));
        // The database refuses what is written last
        db.Execute($"CREATE TRIGGER no_perm BEFORE INSERT ON {Permissions.TableRolePermissions} WHEN NEW.permission_key = 'full.disk' BEGIN SELECT RAISE(ABORT, 'disk full'); END;");
        db.Execute($"CREATE TRIGGER no_member BEFORE INSERT ON {Permissions.TableGroupMembers} WHEN NEW.user_id = 'full' BEGIN SELECT RAISE(ABORT, 'disk full'); END;");
        db.Execute($"CREATE TRIGGER no_delete BEFORE DELETE ON {Permissions.TableRoles} BEGIN SELECT RAISE(ABORT, 'disk full'); END;");
        string before = Stored();
        foreach (var (what, change) in new (string, Action)[]
        {
            ("a new role", () => Permissions.CreateRole("C", permissions: new[] { "c.read", "full.disk" })),
            ("a role", () => Permissions.UpdateRole(a, "Changed", permissions: new[] { "c.read", "full.disk" })),
            ("its permissions", () => Permissions.SetRolePermissions(a, new[] { "c.read", "full.disk" })),
            ("a new group", () => Permissions.CreateUserGroup("Office", roleIds: new[] { b }, memberIds: new[] { "8", "full" })),
            ("a group", () => Permissions.UpdateUserGroup(desk, "Changed", roleIds: new[] { b }, memberIds: new[] { "8", "full" })),
            ("a role that goes", () => Permissions.DeleteRole(a))
        })
        {
            string? why = null;
            try { change(); } catch (Exception e) { why = e.Message; }
            AssertContains(why ?? "", "disk full", what);
            AssertEqual(before, Stored(), what + ": nothing of it stays");
        }
        AssertTrue(Permissions.Allowed("a.read", Map(("id", 7))) && !Permissions.Allowed("b.read", Map(("id", 7))), "and it counts as before");
    }

    /// <summary>Runs these at the same moment, and gives what went wrong with each ("" for nothing).</summary>
    private static List<string> Together(params Action[] all)
    {
        using var start = new Barrier(all.Length);
        var why = new string[all.Length];
        var threads = all.Select((one, i) => new Thread(() =>
        {
            start.SignalAndWait();
            try { one(); why[i] = ""; } catch (Exception e) { why[i] = e.Message; }
        })).ToList();
        foreach (var t in threads) t.Start();
        foreach (var t in threads) t.Join();
        return why.ToList();
    }

    private static void AtOnce()
    {
        foreach (bool stored in new[] { false, true })
        {
            LynReset.All();
            if (stored) Database();
            for (int i = 0; i < 5; i++)
            {
                string name = "Role " + i;
                var why = Together(() => Permissions.CreateRole(name), () => Permissions.CreateRole(name), () => Permissions.CreateRole(name));
                Same(List("", $"Role slug 'role-{i}' already exists", $"Role slug 'role-{i}' already exists"), why.Order(StringComparer.Ordinal), "one of three");
                int id = IdOf(Permissions.ListRoles().Single(r => name.Equals(r["name"])));
                why = Together(() => Permissions.DeleteRole(id), () => Permissions.AssignRoleToUser(7, id), () => Permissions.CreateUserGroup("Group " + i, roleIds: new[] { id }));
                AssertEqual("", why[0], "it is deleted");
                AssertTrue(why.Skip(1).All(w => w.Length == 0 || w == $"Role #{id} not found."), "given before, or refused: " + string.Join(" | ", why));
                AssertFalse(Permissions.ListUserGroups().Any(g => ((List<int>)g["roleIds"]!).Contains(id)), "no group has it");
                if (stored) AssertEqual(0, LynDb.Table(Permissions.TableUserRoles).Where("role_id", id).Get().Count + LynDb.Table(Permissions.TableGroupRoles).Where("role_id", id).Get().Count, "no row of it stays");
            }
        }
    }

    private static void CheckedAgain()
    {
        foreach (bool stored in new[] { false, true })
        {
            LynReset.All();
            if (stored) Database();
            int id = IdOf(Permissions.CreateRole("Editor", permissions: new[] { "notes.read" }));
            using var looked = new ManualResetEventSlim();
            string? seen = null;
            var change = new Thread(() => { looked.Wait(); Permissions.SetRolePermissions(id, new[] { "*" }); });
            change.Start();
            Permissions.Together(() =>
            {
                string before = Canonical(Permissions.GetRole(id)!["permissions"]);
                looked.Set();
                Thread.Sleep(100);
                seen = before + Canonical(Permissions.GetRole(id)!["permissions"]);
                return true;
            });
            change.Join();
            AssertEqual("[\"notes.read\"][\"notes.read\"]", seen, "what was looked at stays so until the change is made");
            Same(List("*"), Permissions.GetRole(id)!["permissions"], "the other one comes after it");
        }
        // Without tables there is nothing to look at, and none are made
        LynReset.All();
        var db = Database();
        AssertEqual(7, Permissions.Together(() => 7));
        AssertEqual(0, db.TableNames().Count, "no table");
    }

    private static void InApp(Action<LynApp> test, params string[] files)
    {
        var app = StudioContractTests.Open(Project(files.Length == 0 ? new[] { "ui/pages/index.lyncs", Home } : files));
        try { test(app); }
        finally { app.Project.Dispose(); }
    }

    private static void OddIds() => InApp(app =>
    {
        foreach (bool stored in new[] { false, true })
        {
            if (stored) LynDb.Connect(Path.Combine(app.Config.Root, "app.sqlite"));
            app.Admin(new AdminPanel.Config());
            object? role = Value(Answer(app, "POST", "rbac/roles", Map(("name", "Editor"), ("permissions", List("notes.read")))), "role", "id"), group = Value(Answer(app, "POST", "rbac/groups", Map(("name", "Desk"))), "group", "id");
            foreach (object id in new object[] { 4294967296L + Convert.ToInt64(role), 9007199254740991, long.MaxValue, "4294967297" })
            {
                Refused(app, 422, $"Role #{id} not found.", "POST", "rbac/roles", Map(("id", id), ("name", "X"), ("permissions", List("*"))));
                Refused(app, 422, $"User group #{id} not found.", "POST", "rbac/groups", Map(("id", id), ("name", "X")));
                Refused(app, 422, $"Role #{id} not found.", "POST", "rbac/groups", Map(("name", "X"), ("roleIds", List(id))));
            }
            foreach (string what in new[] { "rbac/roles", "rbac/groups" }) Same(false, Answer(app, "DELETE", what, Map(("id", 4294967296L + Convert.ToInt64(role))))["deleted"], "nothing to delete: " + what);
            Same(List("notes.read"), Value(Answer(app, "GET", "rbac"), "roles", 0, "permissions"), "the first role is as it was");
            AssertEqual(1, Items(Answer(app, "GET", "rbac"), "groups").Count, "no group more than " + group);
        }
    });

    private static void Unreadable() => InApp(app =>
    {
        app.Admin(new AdminPanel.Config { RequireLogin = false });
        var db = LynDb.Connect(Path.Combine(app.Config.Root, "app.sqlite"));
        Same(List(), Answer(app, "GET", "rbac")["roles"], "none yet");
        AssertEqual(404, Api(app, "GET", "rbac/inspect?userId=7").Status);
        AssertEqual(0, db.TableNames().Count, "looking makes no tables");
        foreach (string what in new[] { "rbac/roles", "rbac/groups", "rbac/permissions" }) Same(false, Answer(app, "DELETE", what, what.EndsWith("ns", StringComparison.Ordinal) ? Map(("key", "a.b")) : Map(("id", 1)))["deleted"], what);
        AssertEqual(0, db.TableNames().Count, "nor does deleting nothing");
        Answer(app, "POST", "rbac/roles", Map(("name", "Editor")));
        AssertTrue(db.TableNames().Contains("lyn_roles"), "the first change does");

        LynDb.Register(() => throw new InvalidOperationException("no answer from postgres://app:S3cr/et@1@db.internal/x"));
        foreach (var (method, action, body) in new (string, string, object?)[]
        {
            ("GET", "rbac", null), ("GET", "rbac/inspect?userId=7", null), ("POST", "rbac/roles", Map(("name", "X"))), ("DELETE", "rbac/roles", Map(("id", 1))), ("POST", "rbac/groups", Map(("name", "X"))), ("POST", "rbac/permissions", Map(("key", "a.b")))
        }) Refused(app, 500, $"no answer from postgres://{Dots}@db.internal/x", method, action, body);
        LynDb.ConnectAdo(new StudioConnectionsTests.ClosedConnection("password=S3cret refused", byDriver: true), "default", LynDb.SqlDialect.Postgres);
        Refused(app, 500, $"password={Dots} refused", "GET", "rbac/inspect?userId=7");
    });

    /// <summary>Whether the app has accounts decides whether anybody has to sign in. A database that is down doesn't say no.</summary>
    private static void ClosedWhileDown() => InApp(app =>
    {
        const string reason = "The database can't be reached, so Lyn can't check whether this console asks for a sign-in. The server's terminal or log has the details.";
        int wiped = 0;
        AdminRegistry.Register("wipe", "Tools", "action", "Wipe", (_, _) => ++wiped);
        void With(AdminPanel.Config config) => app.Admin(config);
        var accounts = Map(("id", 1), ("email", "maya@x.example"), ("role", "admin"), ("password", LynAuth.HashPassword("s3cret-pass")));
        string file = Path.Combine(app.Config.Root, "app.sqlite"), signIn = "{\"email\":\"maya@x.example\",\"password\":\"s3cret-pass\"}";
        var up = LynDb.Connect(file);
        up.Execute("CREATE TABLE users (id INTEGER PRIMARY KEY, email TEXT, role TEXT, password TEXT)");
        Insert("users", accounts.Select(e => (e.Key, e.Value)).ToArray());
        With(new AdminPanel.Config());
        var session = CookieOf(Api(app, "POST", "login", signIn), "lyn_admin_session");
        AssertEqual(200, Call(app, "GET", "/_lyn/admin/api/schema", Contract.With(Console, "Cookie", session)).Status, "signed in");
        AssertEqual(401, Api(app, "GET", "schema").Status, "not signed in");

        LynReset.All();
        string folder = Path.Combine(app.Config.Root, "gone.sqlite");
        Directory.CreateDirectory(folder); // (where the database was: it can't be opened)
        var wasUnder = new (string Name, Action Connect)[]
        {
            ("sqlite", () => LynDb.Connect(folder)), ("a driver", () => LynDb.ConnectAdo(new StudioConnectionsTests.ClosedConnection("password=S3cret refused", byDriver: true), "default", LynDb.SqlDialect.Postgres)),
            ("a factory", () => LynDb.Register(() => throw new InvalidOperationException("no answer from postgres://app:S3cr/et@1@db.internal/x"))), ("the app's own list", () => LynAuth.SetAccountsResolver(() => throw new InvalidOperationException("no list today")))
        };
        foreach (var (name, connect) in wasUnder)
        {
            LynReset.All(); // (the number of sign-ins too)
            AdminRegistry.Register("wipe", "Tools", "action", "Wipe", (_, _) => ++wiped);
            LynAuth.SetAccountsResolver(null);
            connect();
            With(new AdminPanel.Config());
            string log = StudioActivityTests.Said(() =>
            {
                foreach (var headers in new[] { Console, Contract.With(Console, "Cookie", session) })
                    foreach (var (method, action, body) in new (string, string, object?)[]
                    {
                        ("GET", "schema", null), ("GET", "me", null), ("GET", "rbac", null), ("GET", "docs", null), ("POST", "invoke", Map(("id", "registered:wipe"), ("args", Map()))),
                        ("POST", "rbac/roles", Map(("name", "X"))), ("POST", "login", signIn), ("POST", "dev-login", Map(("id", "1")))
                    })
                    {
                        var res = Call(app, method, "/_lyn/admin/api/" + action, headers, body);
                        AssertEqual($"503 {reason}", $"{res.Status} {LynJson.ParseObject(res.Body())["error"]}", $"{name}: {action}: {res.Body()}");
                    }
                var page = Call(app, "GET", "/_lyn/admin", Console);
                AssertEqual(403, page.Status, name);
                AssertContains(page.Body(), "The database can&#39;t be reached", name);
                AssertNotContains(page.Body(), "S3cr");
                AssertEqual(200, Call(app, "GET", "/_lyn/admin/login", Console).Status, "the sign-in page itself");
            });
            AssertContains(log, "[lyn] admin: can't tell whether the app has accounts: ", name);
            AssertNotContains(log, "S3cr", "no password in the log: " + name);
            AssertEqual(0, wiped, "nothing ran");

            // What doesn't need the accounts goes on: the app's wish to ask for none, its guard or authenticator, a password of the console's own
            With(new AdminPanel.Config { RequireLogin = false });
            var open = Answer(app, "GET", "schema");
            Same(Map(("permissions", 0), ("roles", 0), ("groups", 0)), open["rbacSummary"], name + ": the overview opens, without what can't be read");
            Same(false, open["loginAvailable"], "signing in wouldn't work now");
            With(new AdminPanel.Config { Guard = r => r.Header("x-let-me") == "in" });
            AssertEqual("200 403", $"{Call(app, "GET", "/_lyn/admin/api/schema", Contract.With(Console, "X-Let-Me", "in")).Status} {Api(app, "GET", "schema").Status}", "its guard");
            With(new AdminPanel.Config { Authenticate = (who, _, _) => who == "ann" });
            AssertEqual(200, Api(app, "POST", "login", Map(("email", "ann"), ("password", "x"))).Status, "its authenticator");
            Environment.SetEnvironmentVariable("LYN_ADMIN_PASSWORD", "long-enough-password");
            try
            {
                With(new AdminPanel.Config());
                AssertEqual(401, Api(app, "GET", "schema").Status, "a password from the environment is asked for");
                var signedIn = Api(app, "POST", "login", Map(("email", "admin"), ("password", "long-enough-password")));
                AssertEqual(200, signedIn.Status, signedIn.Body());
                AssertEqual(200, Call(app, "GET", "/_lyn/admin/api/schema", Contract.With(Console, "Cookie", CookieOf(signedIn, "lyn_admin_session"))).Status, "and opens it");
            }
            finally { Environment.SetEnvironmentVariable("LYN_ADMIN_PASSWORD", null); }
        }
    });

    private static void NoId()
    {
        string column = LynAuth.IdColumn;
        foreach (bool stored in new[] { false, true })
            try
            {
                if (stored) Database();
                LynAuth.IdColumn = "uid";
                int viewer = IdOf(Permissions.CreateRole("Viewer", permissions: new[] { "notes.read" }));
                Permissions.AssignRoleToUser(5, viewer);
                AssertTrue(Permissions.Allowed("notes.read", Map(("uid", 5), ("id", 1))), "the account");
                AssertFalse(Permissions.Allowed("notes.read", Map(("uid", null), ("id", 5))), "one with nothing in that column");
                AssertFalse(Permissions.Allowed("notes.read", new { Uid = (int?)null, Id = 5 }), "an object too");
                AssertTrue(Permissions.Allowed("notes.read", Map(("id", 5))), "one that has no such column");
                AssertEqual(null, LynAuth.WithId(Map(("uid", null), ("id", 5)))["id"], "what Lyn's pages see");
                AssertEqual(5, LynAuth.WithId(Map(("uid", 5), ("id", 1)))["id"]);
                Permissions.ClearCache();
            }
            finally { LynAuth.IdColumn = column; }

        AssertTrue(LynAuth.SameId(Map(("id", 5L)), "5"));
        foreach (string id in new[] { "5abc", "05", "5.0", " 5", "" }) AssertFalse(LynAuth.SameId(Map(("id", 5L)), id), "MySQL takes it for 5: " + id);
        AssertFalse(LynAuth.SameId(Map(("name", "x")), ""), "no id is nobody's");

        // Who signs in with OAuth is known by the provider's id
        foreach (var (id, text) in new (object, string)[] { ("abc", "abc"), (7, "7"), (12345678901234567L, "12345678901234567"), (12345678901234567890m, "12345678901234567890") }) AssertEqual(text, LynAuth.OAuthId(id));
        foreach (object? id in new object?[] { null, "", "  ", true, false, 1.5, 1.5m, List(1), Map(("id", 1)) })
            Throws("OAuth user profile has no id", () => LynAuth.OAuthId(id), Canonical(id));
    }

    private static void NoCreateRight()
    {
        foreach (bool all in new[] { true, false })
        {
            LynReset.All();
            // PostgreSQL refuses CREATE TABLE IF NOT EXISTS to who may not make tables, also when the table is there
            using var fake = new FakeAdoConnection
            {
                Answer = sql => sql.StartsWith("CREATE", StringComparison.Ordinal) ? throw new InvalidOperationException("permission denied for schema public")
                    : sql.Contains("table_name = ") && (all || !fakeMissing) ? FakeAdoConnection.Rows("table_name", "x") : null
            };
            fakeMissing = !all;
            LynDb.ConnectAdo(fake, "default", LynDb.SqlDialect.Postgres);
            Permissions.EnsureTables();
            AssertEqual(all, !fake.Log.Any(l => l.Sql.StartsWith("CREATE", StringComparison.Ordinal)), "makes tables only when one is missing: " + string.Join(" / ", fake.Log.Select(l => l.Sql)));
        }
    }

    private static bool fakeMissing;

    private static void Errors() => InApp(app =>
    {
        app.Admin(new AdminPanel.Config());
        const string address = "redis://app:S3cr/et@1@cache.internal", shown = $"redis://{Dots}@cache.internal";
        AdminRegistry.Register("throws", "Tools", "action", "Throws", (_, _) => throw new InvalidOperationException("can't reach " + address));
        AdminRegistry.Register("refuses", "Tools", "action", "Refuses", (_, _) => throw new LynErrors.HttpError("not at " + address, 409));
        AdminRegistry.Register("invalid", "Tools", "action", "Invalid", (_, _) => throw new LynErrors.ValidationError(new Dictionary<string, string> { ["url"] = "not " + address }));
        AdminRegistry.Register("answers", "Tools", "action", "Answers", (_, _) => LynResponse.Json(new Fields { ["error"] = "no " + address }, 502));
        AdminRegistry.Register("quotes", "Tools", "action", "Quotes", (_, _) => Map(("url", address)));
        LynResponse Invoke(string id) => Api(app, "POST", "invoke", Map(("id", "registered:" + id), ("args", Map())));
        foreach (var (id, status, why) in new[] { ("throws", 500, "can't reach " + shown), ("refuses", 409, "not at " + shown), ("answers", 502, "no " + shown) })
        {
            var res = Invoke(id);
            AssertEqual($"{status} {why}", $"{res.Status} {LynJson.ParseObject(res.Body())["error"]}", res.Body());
        }
        var invalid = Invoke("invalid");
        AssertEqual(422, invalid.Status);
        Same(List("not " + shown), Value(LynJson.ParseObject(invalid.Body()), "errors", "url"), "what is wrong with a field");
        AssertContains(Invoke("quotes").Body(), "S3cr", "what a function answers is the app's own, and stays");
        AssertEqual(404, Invoke("app:S3cr/et@1@host").Status);
        AssertNotContains(Invoke("app:S3cr/et@1@host").Body(), "S3cr", "an unknown item's name");
    });

    private static void Items_() => InApp(app =>
    {
        var items = Items(Answer(app, "GET", "schema"), "items").Cast<Fields>().ToDictionary(i => (string)i["fn"]!);
        foreach (var (fn, path, loads) in new (string, string?, bool)[]
        {
            ("listBooks", "/api/admin/books", true), ("showBook", "/api/admin/books/{id}", false), ("bookFiles", "/api/admin/files/{path}", true), ("bookForm", "/api/admin/form", false),
            ("clearBooks", "/api/admin/clear", false), ("importBooks", "/api/admin/import", false), ("ownPage", "/api/admin/own", false), ("quiet", "/api/admin/quiet", false)
        })
            Same(List(path, loads), List(items[fn]["path"], items[fn]["autoLoad"]), fn);
        // Whatever the app says, a Refresh doesn't run what changes something
        AdminRegistry.Register("wipe", "Tools", "action", "Wipe", (_, _) => null, autoLoad: true);
        AdminRegistry.Register("list", "Tools", "table", "List", (_, _) => null);
        items = Items(Answer(app, "GET", "schema"), "items").Cast<Fields>().ToDictionary(i => (string)i["id"]!);
        Same(List(false, true, null), List(items["registered:wipe"]["autoLoad"], items["registered:list"]["autoLoad"], items["registered:list"]["path"]), "registered ones");

        foreach (var (given, prefix) in new[] { ("/admin", "/admin"), ("office/", "/office"), ("", "/_lyn/admin"), ("//evil.example", "/evil.example") })
            AssertEqual(prefix, app.Admin(new AdminPanel.Config { Prefix = given }).AdminPanel!.Prefix, "prefix " + given);
        foreach (string bad in new[] { "/\\evil.example", "/\t/evil.example", "/a\nb", "/a\0" })
            AssertThrows<ArgumentException>(() => app.Admin(new AdminPanel.Config { Prefix = bad }));
    }, "ui/pages/index.lyncs", Home, "app/LynStartup.cs", """
        public static class LynStartup { public static void Configure(Lyn.Http.LynApp app) => app.Admin(new Lyn.Admin.AdminPanel.Config()); }
        """, "ui/api/admin.lyncs", """
        [Route("/api/admin/books")] [Admin(Type = "table")] public Dict listBooks() { return dict(); }
        [Route("/api/admin/books/:id")] [Admin(Type = "detail")] public Dict showBook(int id) { return dict(); }
        [Route("/api/admin/files/*path")] [Admin(Type = "table", AutoLoad = "true")] public Dict bookFiles(string path) { return dict(); }
        [Route("/api/admin/form", Method = "POST")] [Admin(Type = "form", AutoLoad = "true")] public Dict bookForm() { return dict(); }
        [Route("/api/admin/clear", Method = "POST")] [Admin(Type = "action", AutoLoad = "true")] public Dict clearBooks() { return dict(); }
        [Route("/api/admin/import", Method = "POST")] [Admin(Type = "import", AutoLoad = "true")] public Dict importBooks() { return dict(); }
        [Route("/api/admin/own")] [Admin(Type = "custom", AutoLoad = "true")] public Dict ownPage() { return dict(); }
        [Route("/api/admin/quiet")] [Admin(Type = "table", AutoLoad = "false")] public Dict quiet() { return dict(); }
        """);
}
