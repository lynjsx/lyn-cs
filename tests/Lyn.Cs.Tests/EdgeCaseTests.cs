using System.Data;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Lyn;
using Lyn.Auth;
using Lyn.Db;
using Lyn.Http;
using Lyn.Json;
using Lyn.Queue;
using Lyn.Runtime;
using Lyn.Studio;
using Lyn.Testing;
using Lyn.Ui;
using Lyn.Util;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.StudioContractTests;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>Cases at the edges of Studio, the Admin Console and what they share: the same thing twice at once, folders that
/// can't be written, bodies that are too large, values of every database type, addresses that aren't what they look like.</summary>
public static class EdgeCaseTests
{
    private static readonly Dictionary<string, string> Local = new() { ["Host"] = "localhost:8080", ["Content-Type"] = "application/json", ["X-Lyn-Studio"] = "1", ["X-Lyn-Admin"] = "1" };

    private static void ATest(string name, Action body) => Test(name, () =>
    {
        LynReset.All();
        try { body(); } finally { LynReset.All(); }
    });

    public static void Run() => Suite("Edge cases of the tools and what they share", () =>
    {
        ATest("A redirect stays where it looked to go: tab, newline, NUL and backslash", Redirects);
        ATest("The browser gets no source map and no source file", NoSources);
        ATest("The scripts of the tools' pages parse, with hostile data in them", PageScripts);
        ATest("The profiler knows the column of each ? in an INSERT and in a comparison", MaskedColumns);
        ATest("Hot reload answers a stream with \"ask again\", and takes no POST", HotReload);
        ATest("A body that is too large or isn't JSON changes nothing, in Studio and the console", Bodies);
        ATest("Twice at once: migrations, rollback, retry, an installation, a CRUD page", TwiceAtOnce);
        ATest("Two rollbacks at once undo one batch, not the one before it too", OneBatch);
        ATest("A folder that can't be written: Studio says so and leaves no half", ReadOnlyFolders);
        ATest("Rows of a database driver: each type as the page can show it", DriverTypes);
        ATest("Roles, groups and permission objects, in memory and in a database", RolesAndGroups);
        ATest("Accounts in a table: ids that are texts, usernames, a table with neither email nor username", AccountTables);
        ATest("An app secret that is short, or missing, in development and production", Secrets);
        ATest("A .env with Windows line endings", WindowsLines);
        ATest("A mail server that hangs up after it took the message has it", NoGoodbye);
    });

    private static void Redirects()
    {
        foreach (var (to, location) in new[]
        {
            ("/\t/evil.example", "/%09/evil.example"), ("/\n/evil.example", "/%0A/evil.example"), ("/\r\n/evil.example", "/%0D%0A/evil.example"), ("/\0/evil.example", "/%00/evil.example"),
            ("/\\evil.example", "/%5Cevil.example"), ("/\t\\evil.example", "/%09%5Cevil.example"), ("/\u007f/evil.example", "/%7F/evil.example"), ("/a\r\nSet-Cookie: x=1", "/a%0D%0ASet-Cookie: x=1"),
            ("/books?page=2#top", "/books?page=2#top"), ("https://example.com/a", "https://example.com/a")
        })
            AssertEqual(location, LynResponse.Redirect(to).Header("Location"), "LynResponse.Redirect");
        foreach (string away in new[] { "/\t/evil.example", "/\n/evil.example", "/\0/evil.example", "/\\evil.example", "\\\\evil.example", "//evil.example", " //evil.example", "\t//evil.example", "/\t\\evil.example", "https:evil.example", "http:/evil.example", "javascript:alert(1)", "",
            "\u0001//evil.example", " /\\evil.example", " /inside", "\u0001/inside", "\t/inside", "/inside\u007f" })
        {
            AssertEqual("/home", Page.SanitizeLocalPath(away, "/home"), "a local path: " + LynJson.Quote(away));
            if (away.Trim().StartsWith('/') || away.StartsWith('\\')) AssertFalse(Page.IsSafeRedirectUrl(away), "safe: " + LynJson.Quote(away));
        }

        // What a page does with an address its visitor sends
        var app = LynApp.FromDir(Project("ui/pages/index.lyncs", """
            public LynNode Home(string next = "") {
                if (next != "") Page.redirect(next);
                return (<p>home</p>);
            }
            """));
        foreach (string sent in new[] { "/%09/evil.example", "/%0A/evil.example", "/%00/evil.example", "/%5Cevil.example", "//evil.example", "%09//evil.example", "%20//evil.example", "%01//evil.example", "%20/%5Cevil.example", "%20/inside",
            "http:/evil.example", "https:evil.example", "http:%5C%5Cevil.example", "%20https://evil.example", "HTTP://evil.example", "javascript:alert(1)" })
        {
            var res = Call(app, "GET", "/?next=" + sent, Local);
            string? where = res.Header("Location");
            AssertTrue(where is null || (Regex.IsMatch(where, @"\A/(?![/\\])") && !Regex.IsMatch(where, @"[\x00-\x1f\\]")), $"{sent} leads to {LynJson.Quote(where ?? "")}");
        }
        foreach (string odd in new[] { "%20/inside", "%09/inside", "/inside%0A" }) AssertEqual("400 ", $"{Call(app, "GET", "/?next=" + odd, Local).Status} {Call(app, "GET", "/?next=" + odd, Local).Header("Location")}", odd + " is refused, not tidied up");
        AssertEqual("/books", Call(app, "GET", "/?next=/books", Local).Header("Location"), "(and an address of the app works)");
        app.Project.Dispose();
    }

    private static void NoSources() => InApp(Shop(), app =>
    {
        string page = Call(app, "GET", "/", Local).Body();
        var assets = Regex.Matches(page, "(?:src|href)=\"(/[^\"]+)\"").Select(m => m.Groups[1].Value).Where(u => u.Contains(".js") || u.Contains(".css")).Distinct().ToList();
        AssertTrue(assets.Count > 0, "the page loads scripts");
        foreach (string url in assets)
        {
            var res = Call(app, "GET", url, Local);
            AssertEqual(200, res.Status, url);
            AssertNotContains(res.Body(), "sourceMappingURL", url);
            AssertTrue(res.Header("SourceMap") is null && res.Header("X-SourceMap") is null, url);
            AssertEqual(404, Call(app, "GET", url.Split('?')[0] + ".map", Local).Status, url + ".map");
        }
        AssertNotContains(page, "sourceMappingURL");
        AssertNotContains(page, "note store is gone", "the body of a server function");
        foreach (string file in new[] { "/ui/pages/index.lyncs", "/pages/index.lyncs", "/index.lyncs", "/index.js.map", "/_lyn/lyn.js.map", "/app/LynStartup.cs", "/lyn.json", "/.env" })
            AssertEqual(404, Call(app, "GET", file, Local).Status, file);
    });

    private static void PageScripts()
    {
        if (!HardeningRound2Tests.HasNode()) return;
        LynAuth.RegisterUsers(new[] { Map(("id", "x\"</script><b>"), ("name", "Ada </script> \u2028 '"), ("email", "ada@example.com"), ("role", "admin"), ("password", LynAuth.HashPassword("right", 1000))) });
        InApp(Shop("{\"name\":\"Shop </script> \\\"'\\u2028\"}"), app =>
        {
            LynAuth.RegisterUsers(new[] { Map(("id", "x\"</script><b>"), ("name", "Ada </script> \u2028 '"), ("email", "ada@example.com"), ("role", "admin"), ("password", LynAuth.HashPassword("right", 1000))) });
            string dir = MakeTempDir("lyncs_scripts_");
            foreach (string path in new[] { "/_lyn/studio", "/_lyn/admin", "/_lyn/admin/login" })
            {
                var res = Call(app, "GET", path, Local);
                var scripts = Regex.Matches(res.Body(), @"<script\b([^>]*)>(.*?)</script>", RegexOptions.Singleline).Where(m => !m.Groups[1].Value.Contains("application/json") && m.Groups[2].Value.Trim().Length > 0).ToList();
                AssertTrue(scripts.Count > 0, $"{path} ({res.Status}) has a script");
                for (int i = 0; i < scripts.Count; i++)
                {
                    string file = Path.Combine(dir, i + (scripts[i].Groups[1].Value.Contains("module") ? ".mjs" : ".js"));
                    File.WriteAllText(file, scripts[i].Groups[2].Value);
                    var run = ChildProcess.Run(new ProcessStartInfo("node", new[] { "--check", file }), null, TimeSpan.FromSeconds(20));
                    AssertEqual(0, run.ExitCode, $"{path}, script {i}: {run.Stderr}");
                }
            }
        });
    }

    private static void MaskedColumns()
    {
        foreach (var (sql, columns) in new[]
        {
            ("INSERT INTO users (id, email, password) VALUES (1, ?, ?)", "email,password"),
            ("INSERT INTO users (id, password, email) VALUES (1, ?, ?)", "password,email"),
            ("insert into \"users\" (\"id\", `password`, [email]) values (?, lower(?), 'a, ?'), (2, coalesce(?, ?), ?)", "id,password,password,password,email"),
            ("INSERT OR REPLACE INTO main.users (email, password) VALUES (?, ?) ON CONFLICT (email) DO UPDATE SET password = ?, email = ?", "email,password,password,email"),
            ("INSERT INTO users VALUES (1, ?, ?)", "-,-"),
            ("UPDATE users SET password = ?, name = upper(?) WHERE id = ? AND token IN (?, ?) LIMIT ?", "password,name,id,token,token,-")
        })
            AssertEqual(columns, string.Join(',', SqlPlaceholders.Columns(sql, columns.Count(c => c == ',') + 1).Select(c => c.Count == 0 || c.Contains(SqlPlaceholders.Unknown) ? "-" : string.Join('|', c))), sql);

        // And what Studio shows of it
        InApp(Shop("{\"database\":\"app.sqlite\"}"), app =>
        {
            LynDb.Connection().Execute("CREATE TABLE members (id INTEGER PRIMARY KEY, email TEXT, password TEXT, note TEXT);");
            app.Use((req, next) =>
            {
                if (req.Path == "/api/ping") LynDb.Connection().Execute("INSERT INTO members (id, email, password, note) VALUES (1, ?, ?, ?);", new object?[] { "ada@example.com", "correct horse", "hello" });
                return next(req);
            });
            AssertEqual(200, Call(app, "GET", "/api/ping", Local).Status);
            string shown = Canonical(Get(app, "profiler"));
            AssertNotContains(shown, "correct horse", "the password");
            AssertContains(shown, "ada@example.com");
            AssertContains(shown, "hello");
        });
    }

    private static void HotReload() => InApp(Shop(), app =>
    {
        var stream = Call(app, "GET", "/_lyn/hmr", With(Local, "Accept", "text/event-stream"));
        AssertEqual("200 text/event-stream; charset=utf-8 no-store", $"{stream.Status} {stream.Header("Content-Type")} {stream.Header("Cache-Control")}");
        AssertContains(stream.Body(), "event: poll\n");
        var post = Call(app, "POST", "/_lyn/hmr", Local, "{}");
        AssertEqual("405 GET, HEAD", $"{post.Status} {post.Header("Allow")}");
        var asked = LynJson.ParseObject(Call(app, "GET", "/_lyn/hmr", Local).Body());
        AssertTrue(asked["code"] is string { Length: > 0 } && asked.ContainsKey("css"), "what the page compares");
        AssertContains(Call(app, "GET", "/", Local).Body(), "<meta name=\"lyn-hmr\"", "the page starts it");
        AssertNotContains(Call(app, "GET", "/", Local, ip: "203.0.113.9").Body(), "lyn-hmr\"", "not for a visitor elsewhere");
    });

    private static void Bodies() => InApp(Shop("{\"database\":\"app.sqlite\"}"), app =>
    {
        string big = "{\"key\":\"" + new string('x', 1_100_000) + "\"}";
        foreach (string action in new[] { "/_lyn/studio/api/cache/forget", "/_lyn/studio/api/db/query", "/_lyn/studio/api/ui/install", "/_lyn/admin/api/invoke", "/_lyn/admin/api/login" })
        {
            AssertEqual(413, Call(app, "POST", action, Local, big).Status, action + " with a body over 1 MiB");
            foreach (string body in new[] { "[]", "\"text\"", "7", "{", "{\"a\":}", "\0", "sql=SELECT+1" })
            {
                var res = Call(app, "POST", action, Local, body);
                AssertTrue(res.Status is 400 or 422, $"{action} with {LynJson.Quote(body)}: {res.Status} {res.Body()}");
                AssertTrue(LynJson.ParseObject(res.Body())["error"] is string { Length: > 0 }, "says why");
            }
            var notText = Call(app, "POST", action, Local, new byte[] { (byte)'{', (byte)'"', 0xff, 0xfe, (byte)'"', (byte)':', (byte)'1', (byte)'}' });
            AssertTrue(notText.Status is 400 or 403 or 422, $"{action} with invalid UTF-8: {notText.Status}");
        }
    });

    private static void TwiceAtOnce()
    {
        static string Table(string name, string table) => $$"""
            using Lyn.Db;
            public sealed class {{name}} : LynDb.IMigration
            {
                public void Up(LynDb.Conn db) => LynDb.Schema.Create(db, "{{table}}", t => t.Id());
                public void Down(LynDb.Conn db) => db.Execute("DROP TABLE {{table}};");
            }
            """;
        string dir = Shop("{\"database\":\"app.sqlite\"}");
        Write(dir, "database/migrations/M001_a.cs", Table("M001_a", "a"));
        InApp(dir, app =>
        {
            LynResponse[] Both(string action, object body)
            {
                var res = new LynResponse[2];
                using var together = new Barrier(2);
                var threads = Enumerable.Range(0, 2).Select(i => new Thread(() =>
                {
                    together.SignalAndWait();
                    res[i] = Ask(app, "POST", action, Local, body: body);
                })).ToList();
                threads.ForEach(t => t.Start());
                threads.ForEach(t => t.Join());
                return res;
            }
            int Changed(LynResponse[] both, string list)
            {
                foreach (var r in both) AssertEqual(200, r.Status, r.Body());
                return both.Sum(r => Items(LynJson.ParseObject(r.Body()), list).Count);
            }

            AssertEqual(1, Changed(Both("migrations/run", "{}"), "applied"), "each migration runs once");
            string[] second = [Path.Combine(dir, "database/migrations/M002_b.cs"), Path.Combine(dir, "database/migrations/M003_c.cs")];
            for (int i = 0; i < 4; i++)
            {
                Write(dir, "database/migrations/M002_b.cs", Table("M002_b", "b"));
                Write(dir, "database/migrations/M003_c.cs", Table("M003_c", "c"));
                app.Project.Rebuild();
                AssertEqual(2, Changed(Both("migrations/run", "{}"), "applied"), "the second batch");
                AssertEqual(2, Items(Get(app, "migrations"), "migrations").Count(m => Canonical(Value(m, "batch")) == "2"), "in one batch");
                int undone = Changed(Both("migrations/rollback", "{}"), "rolledBack");
                AssertTrue(undone is 2 or 3, "undone: " + undone); // (3: one after the other, and the second was asked after the first ended)
                if (undone == 2) continue;
                foreach (string file in second) File.Delete(file); // the first batch again, of one
                app.Project.Rebuild();
                Post(app, "migrations/run");
            }

            LynQueue.Reset();
            LynQueue.Define("mail", 1, (_, _) => throw new InvalidOperationException("down"));
            LynQueue.Dispatch("mail", Map());
            Post(app, "queue/work");
            object id = Value(Get(app, "queue"), "failed", 0, "id")!;
            Same(List(200, 404), Both("queue/retry", Map(("id", id))).Select(r => r.Status).Order(), "a job is queued again once");
            AssertEqual(1, Items(Get(app, "queue"), "jobs").Count, "one job");

            string bundle = LynJson.Stringify(Map(("schema", UiKit.Schema), ("name", "Hello"), ("language", "lyncs"), ("source", "public LynNode Hello() { return (<b>hi</b>); }")));
            Same(List(200, 500), Both("ui/install", Map(("bundle", bundle))).Select(r => r.Status).Order(), "installed once");
            Same(List(200, 500), Both("ui/crud", Map(("model", "Book"))).Select(r => r.Status).Order(), "one page");
            AssertEqual(1, Directory.GetFiles(Path.Combine(dir, "database/migrations"), "*_create_books.cs").Length, "and one migration");
            Same(List(), Get(app, "diagnostics")["problems"], "everything compiles");
        });
    }

    private static void OneBatch()
    {
        // The server as the second one finds it: three migrations when it asks what ran, and one after that, because the
        // first one has just undone the last batch
        bool asked = false;
        using var fake = new FakeAdoConnection();
        fake.Answer = sql =>
        {
            if (sql.Contains("information_schema.columns")) return FakeAdoConnection.Rows("name", "id", "name", "ran_at", "batch");
            if (sql.Contains("information_schema.tables")) return FakeAdoConnection.Rows("name", "lyn_migrations");
            if (sql.Contains("WHERE")) return Equals(fake.Log[^1].Params.Single(), "M001_a") ? FakeAdoConnection.Rows("name", "M001_a") : null; // still recorded?
            var t = new DataTable();
            foreach (string c in new[] { "name", "batch" }) t.Columns.Add(c, typeof(object));
            t.Rows.Add("M001_a", 1);
            if (sql.Contains("ORDER BY") && !asked)
            {
                asked = true;
                t.Rows.Add("M002_b", 2);
                t.Rows.Add("M003_c", 2);
            }
            return t;
        };
        var undone = new List<string>();
        var second = new LynDb.Migrator(LynDb.ConnectAdo(fake, "default", LynDb.SqlDialect.Postgres));
        foreach (string name in new[] { "M001_a", "M002_b", "M003_c" }) second.Add(name, _ => { }, _ => undone.Add(name));
        Same(List(), second.DownBatch(), "nothing is left of the batch it was asked to undo");
        AssertTrue(asked && undone.Count == 0 && !fake.Log.Any(l => l.Sql.StartsWith("DELETE", StringComparison.Ordinal)), "and the first batch stays");
    }

    private static void ReadOnlyFolders()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return; // (nothing is read-only for root)
        const UnixFileMode all = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        string dir = Shop();
        Directory.CreateDirectory(Path.Combine(dir, "ui/components"));
        Directory.CreateDirectory(Path.Combine(dir, "database/migrations"));
        void Closed(string folder, Action test)
        {
            if (OperatingSystem.IsWindows()) return;
            File.SetUnixFileMode(Path.Combine(dir, folder), UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try { test(); } finally { File.SetUnixFileMode(Path.Combine(dir, folder), all); }
        }
        InApp(dir, app =>
        {
            Closed("ui/components", () =>
            {
                AssertContains(Refused(500, app, "ui/add", ("name", "DataTable")), "DataTable");
                string bundle = LynJson.Stringify(Map(("schema", UiKit.Schema), ("name", "Hello"), ("language", "lyncs"), ("source", "public LynNode Hello() { return (<b>hi</b>); }")));
                Refused(500, app, "ui/install", ("bundle", bundle));
                AssertEqual(0, Directory.GetFileSystemEntries(Path.Combine(dir, "ui/components")).Length, "nothing is left there");
            });
            Closed("ui/pages", () => AssertContains(Refused(500, app, "ui/crud", ("model", "Book")), "Can't write ui/pages/books.lyncs"));
            Closed("database/migrations", () => AssertContains(Refused(500, app, "ui/crud", ("model", "Book")), "Can't write a migration in database/migrations"));
            AssertFalse(File.Exists(Path.Combine(dir, "ui/pages/books.lyncs")), "a page without its migration is taken back");
            AssertEqual("/books", Post(app, "ui/crud", ("model", "Book"))["route"], "and the next try works");
        });
    }

    private static void DriverTypes() => InApp(Shop(), app =>
    {
        var row = new (object? In, object? Shown)[]
        {
            (null, null), (true, true), ("text", "text"), (7, 7), (9007199254740991L, 9007199254740991L), (9007199254740993L, "9007199254740993"), (long.MinValue, "-9223372036854775808"),
            (ulong.MaxValue, "18446744073709551615"), (12.50m, "12.50"), (0.1, 0.1), (double.NaN, "NaN"), (double.NegativeInfinity, "-Infinity"), (float.PositiveInfinity, "Infinity"), (1e300, 1e300),
            (new byte[] { 0, 255 }, "binary, 2 bytes: 0x00ff"), (new byte[40], "binary, 40 bytes: 0x" + new string('0', 64) + "..."),
            (new DateTime(2026, 12, 23), "2026-12-23"), (new DateTime(2026, 12, 23, 9, 5, 7, 120), "2026-12-23 09:05:07.12"), (new TimeSpan(1, 2, 3), "01:02:03"),
            (Guid.Parse("0189b2a4-0000-7000-8000-000000000001"), "0189b2a4-0000-7000-8000-000000000001"), (new[] { 1, 2 }, "[1,2]"), (new Version(1, 2), "1.2")
        };
        using var fake = new FakeAdoConnection
        {
            Answer = sql =>
            {
                var t = new DataTable();
                for (int i = 0; i < row.Length; i++) t.Columns.Add("c" + i, typeof(object));
                t.Rows.Add(row.Select(c => c.In ?? DBNull.Value).ToArray());
                return t;
            }
        };
        LynDb.ConnectAdo(fake, "default", LynDb.SqlDialect.Postgres);
        var shown = At(Post(app, "db/query", ("sql", "SELECT * FROM t")), "rows", 0);
        for (int i = 0; i < row.Length; i++) Same(row[i].Shown, shown["c" + i], $"a {row[i].In?.GetType().Name ?? "NULL"}");
    });

    private static void RolesAndGroups()
    {
        string file = Path.Combine(MakeTempDir(), "roles.sqlite");
        foreach (bool stored in new[] { false, true })
        {
            LynReset.All();
            if (stored) LynDb.Connect(file);
            string where = stored ? " (in a database)" : " (in memory)";
            var member = Map(("id", 7), ("role", "member"));
            Same(Map(("key", "books.lend"), ("label", "Lend"), ("isCustom", true)), Pick(Permissions.SaveCustomPermission(" Books.Lend ", "Lend"), "key", "label", "isCustom"), "a permission" + where);
            int lender = Convert.ToInt32(Permissions.CreateRole("Lender", null, "", new[] { "books.lend" })["id"]), clerk = Convert.ToInt32(Permissions.CreateRole("Clerk")["id"]);
            var group = Permissions.CreateUserGroup("Desk", null, "at the door", new[] { lender }, new[] { "7", "7" });
            int desk = Convert.ToInt32(group["id"]), other = Convert.ToInt32(Permissions.CreateUserGroup("Office")["id"]);
            AssertTrue(Permissions.Allowed("books.lend", member), "through the group" + where);

            Throws("already", () => Permissions.UpdateRole(clerk, "Clerk", slug: "lender"), "a slug that is taken" + where);
            Throws("already", () => Permissions.UpdateUserGroup(other, "Office", slug: "desk"), "a group's too" + where);
            Throws("not found", () => Permissions.UpdateRole(999, "X"), "no such role" + where);
            Throws("not found", () => Permissions.UpdateUserGroup(999, "X"), "no such group" + where);
            foreach (var unknown in new Action[]
            {
                () => Permissions.CreateUserGroup("Bad", roleIds: new[] { lender, 999 }), () => Permissions.UpdateUserGroup(desk, "Desk", roleIds: new[] { 999 }),
                () => Permissions.AssignRoleToGroup(desk, 999), () => Permissions.AssignRoleToUser(8, 999)
            }) Throws("999", unknown, "a role that doesn't exist" + where);
            // The role made next would have had that id
            AssertEqual(2, Permissions.ListUserGroups().Count, "nothing was made" + where);
            AssertTrue(Permissions.Allowed("books.lend", member), "nothing changed" + where);

            Same(Map(("name", "Door"), ("slug", "door"), ("description", "")), Pick(Permissions.UpdateUserGroup(desk, " Door ", roleIds: new[] { clerk }, memberIds: new[] { "7", "8", "8" }, slug: "door"), "name", "slug", "description"), "changed" + where);
            Permissions.ClearCache();
            AssertFalse(Permissions.Allowed("books.lend", member), "its roles are others now" + where);
            Permissions.AssignRoleToGroup(desk, lender);
            AssertTrue(Permissions.Allowed("books.lend", Map(("id", 8))), "a member added" + where);
            Permissions.UpdateUserGroup(desk, "Door", memberIds: Array.Empty<string>());
            AssertFalse(Permissions.Allowed("books.lend", Map(("id", 8))), "nobody is in it" + where);
            AssertEqual("Teller", Permissions.UpdateRole(clerk, "Teller", "counts", new[] { "books.lend", "books.read" }, "teller")["name"]);
            Permissions.AssignRoleToUser(9, clerk);
            AssertTrue(Permissions.Allowed("books.read", Map(("id", 9))), "a role of the person's own" + where);

            AssertFalse(Permissions.DeleteCustomPermission("") || Permissions.DeleteCustomPermission("nope"), "no such permission" + where);
            AssertTrue(By(Map(("all", Permissions.DiscoverInProject(null).Cast<object?>().ToList())), "all", "key", "books.lend")["isCustom"] is true, "listed" + where);
            AssertTrue(Permissions.DeleteCustomPermission("BOOKS.LEND"), "deleted" + where);
            AssertFalse(Permissions.Allowed("books.lend", Map(("id", 9))), "also from the roles that had it" + where);
            AssertTrue(Permissions.DeleteUserGroup(desk) && !Permissions.DeleteUserGroup(desk), "a group is deleted once" + where);
        }
    }

    private static void AccountTables()
    {
        LynAuth.SetSecret(new string('k', 40));
        string password = LynAuth.HashPassword("right", 1000);
        LynDb.Connect(Path.Combine(MakeTempDir(), "accounts.sqlite"));
        LynDb.Connection().Execute("CREATE TABLE users (id TEXT PRIMARY KEY, username TEXT, name TEXT, role TEXT, password TEXT);");
        LynDb.Table("users").Insert(Map(("id", "u-1"), ("username", "ada"), ("name", "Ada"), ("role", "admin"), ("password", password)));
        AssertEqual("Ada", LynAuth.AttemptByEmailOrUsername("ADA", "right")?["name"], "by username, in any case");
        AssertTrue(LynAuth.AttemptByEmailOrUsername("ada", "wrong") is null && LynAuth.AttemptByEmailOrUsername("eve", "right") is null, "others not");

        // A session of the console follows the account in the table
        var app = LynApp.FromDir(Project("ui/pages/index.lyncs", "public LynNode Home() { return (<p>hi</p>); }"));
        var login = Call(app, "POST", "/_lyn/admin/api/login", Local, Map(("email", "ada"), ("password", "right")));
        AssertEqual(200, login.Status, login.Body());
        var signedIn = With(Local, "Cookie", login.SetCookies.Single().Split(';')[0]);
        AssertEqual(200, Call(app, "GET", "/_lyn/admin/api/schema", signedIn).Status);
        string stored = (string)LynDb.Table("users").First()!["password"]!; // (the sign-in hashed it again, at today's cost)
        LynDb.Connection().Execute("UPDATE users SET password = 'changed' WHERE id = 'u-1';");
        AssertEqual(401, Call(app, "GET", "/_lyn/admin/api/schema", signedIn).Status, "its password was changed since");
        LynDb.Connection().Execute("UPDATE users SET password = ? WHERE id = 'u-1';", new object?[] { stored });
        AssertEqual(200, Call(app, "GET", "/_lyn/admin/api/schema", signedIn).Status, "(and is what it was)");
        LynDb.Connection().Execute("DELETE FROM users;");
        AssertEqual(401, Call(app, "GET", "/_lyn/admin/api/schema", signedIn).Status, "the account is gone");

        LynDb.Connection().Execute("DROP TABLE users; CREATE TABLE users (id INTEGER PRIMARY KEY, phone TEXT, password TEXT);");
        AssertTrue(LynAuth.AttemptByEmailOrUsername("ada", "right") is null, "a table without email and username signs nobody in");
        AssertEqual(401, Call(app, "POST", "/_lyn/admin/api/login", Local, Map(("email", "ada"), ("password", "right"))).Status, "and is no error");
        app.Project.Dispose();
    }

    private static void WindowsLines()
    {
        string file = Path.Combine(MakeTempDir(), ".env");
        File.WriteAllText(file, "APP_NAME=Shop\r\nQUOTED=\"a b\"\r\n\r\n# a comment\r\nEMPTY=\r\nLAST='it''s'  \r\n");
        Lyn.Env.LynEnv.Load(file);
        AssertEqual("Shop|a b||", $"{Lyn.Env.LynEnv.Get("APP_NAME")}|{Lyn.Env.LynEnv.Get("QUOTED")}|{Lyn.Env.LynEnv.Get("EMPTY")}|");
        AssertFalse(Lyn.Env.LynEnv.AllLoaded().Any(v => v.Key.Contains('\r') || v.Value.Contains('\r')), "no \\r in a name or a value");
        Lyn.Env.LynEnv.Reset();
    }

    private static void NoGoodbye()
    {
        // Counting it as failed would send it a second time
        foreach (bool takes in new[] { true, false })
        {
            var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            server.Start();
            string? got = null;
            var answering = new Thread(() =>
            {
                using var client = server.AcceptTcpClient();
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream);
                void Say(string line) => stream.Write(System.Text.Encoding.ASCII.GetBytes(line + "\r\n"));
                Say("220 mail.example");
                foreach (string answer in new[] { "250 mail.example", "250 ok", "250 ok", "354 go on" }) { reader.ReadLine(); Say(answer); }
                for (string? line; (line = reader.ReadLine()) is not null and not ".";) got += line + "\n";
                Say(takes ? "250 taken" : "552 too much");
            }) { IsBackground = true };
            answering.Start();
            try
            {
                var smtp = new Lyn.Mail.LynMail.SmtpDriver("127.0.0.1", ((System.Net.IPEndPoint)server.LocalEndpoint).Port);
                void Deliver() => smtp.Deliver(new Lyn.Mail.LynMail.Message("ann@x.example", "shop@x.example", "Hello", null, "Hi"));
                if (takes) Deliver(); else Throws("552", Deliver, "one it refuses isn't sent");
                answering.Join();
                AssertContains(got ?? "", "Hi");
            }
            finally { server.Stop(); }
        }
    }

    private static void Secrets()
    {
        string? env = Environment.GetEnvironmentVariable("LYN_ENV");
        LynAuth.SetSecret(null);
        try
        {
            Lyn.Env.LynEnv.Set("APP_KEY", "short");
            AssertEqual("short", LynAuth.Secret(), "development warns");
            Environment.SetEnvironmentVariable("LYN_ENV", "production");
            Throws("APP_KEY must be at least 32 bytes", () => LynAuth.Secret());
            Lyn.Env.LynEnv.Set("LYN_APP_SECRET", "short too");
            Throws("LYN_APP_SECRET must be at least 32 bytes", () => LynAuth.Secret());
            Lyn.Env.LynEnv.Set("LYN_APP_SECRET", new string('a', 32));
            AssertEqual(new string('a', 32), LynAuth.Secret(), "LYN_APP_SECRET comes before APP_KEY");
            Lyn.Env.LynEnv.Reset();
            LynReset.All();
            Environment.SetEnvironmentVariable("LYN_ENV", "production");
            if (!LynAuth.HasSecret()) Throws("must be set in production", () => LynAuth.Secret());
        }
        finally { Environment.SetEnvironmentVariable("LYN_ENV", env); }
        LynReset.All();
        string random = LynAuth.Secret();
        AssertTrue(random.Length == 64 && random == LynAuth.Secret(), "without one, development signs with a random key of the process");
    }
}
