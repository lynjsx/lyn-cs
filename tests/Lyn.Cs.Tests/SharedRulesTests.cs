using Lyn;
using Lyn.Db;
using Lyn.Env;
using Lyn.Http;
using Lyn.Json;
using Lyn.Queue;
using Lyn.Testing;
using Lyn.Ui;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// Three rules of every Lyn port: an environment name nobody knows is production, pages don't read why a job failed, and a
/// page generated from a table keeps secrets and rights away from the browser.
/// </summary>
public static class SharedRulesTests
{
    public static void Run() => Suite("Shared rules: environment names, failed jobs, generated pages", () =>
    {
        Test("A name of the environment that isn't known counts as production, and is named once", EnvironmentNames);
        Test("A comment behind a quoted value of .env isn't part of it", QuotedValues);
        Test("Pages read only that a job failed, in development too", FailedJobs);
        Test("A job whose end couldn't be written doesn't run again", EndWrittenLater);
        Test("An administrator behind many customers can sign in with one click, and be acted as", AdministratorBehindCustomers);
        Test("A page generated from a table has no secrets and rights, in its HTML neither nor in its functions' answers", GeneratedPage);
        Test("The columns a new row needs are named in the page; a table of secrets alone has no page", NeededColumns);
    });

    private static readonly string[] Keys = { "LYN_ENV", "APP_ENV", "ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT" };

    /// <summary>Runs with none of the environment's names set, and gives back what was written to stderr.</summary>
    private static string WithoutNames(Action body)
    {
        var before = Keys.Select(Environment.GetEnvironmentVariable).ToList();
        var stderr = Console.Error;
        var said = new StringWriter();
        LynReset.All();
        LynConfig.ResetNotices();
        try
        {
            foreach (string key in Keys) Environment.SetEnvironmentVariable(key, null);
            Console.SetError(said);
            body();
        }
        finally
        {
            Console.SetError(stderr);
            for (int i = 0; i < Keys.Length; i++) Environment.SetEnvironmentVariable(Keys[i], before[i]);
            LynReset.All();
        }
        return said.ToString();
    }

    private static void EnvironmentNames()
    {
        string said = WithoutNames(() =>
        {
            AssertFalse(LynConfig.IsProductionEnv(), "nothing set");
            foreach (string key in Keys)
            {
                foreach (string name in new[] { "development", "Development", "dev", "local", "test", "TESTING", " local ", "", "  " })
                {
                    LynEnv.Set(key, name);
                    AssertFalse(LynConfig.IsProductionEnv(), $"{key}='{name}'");
                }
                foreach (string name in new[] { "production", "Production", " prod " })
                {
                    LynEnv.Set(key, name);
                    AssertTrue(LynConfig.IsProductionEnv(), $"{key}='{name}'");
                }
                LynEnv.Set(key, "");
            }
        });
        AssertEqual("", said, "names that are known need no word");

        said = WithoutNames(() =>
        {
            LynEnv.Set("APP_ENV", "local");
            LynEnv.Set("LYN_ENV", "Staging\u001b[31m");
            for (int i = 0; i < 3; i++) AssertTrue(LynConfig.IsProductionEnv(), "a name nobody knows");
            LynEnv.Set("LYN_ENV", "local");
            LynEnv.Set("APP_ENV", "producton");
            for (int i = 0; i < 3; i++) AssertTrue(LynConfig.IsProductionEnv(), "a typo");
        });
        var lines = said.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        AssertEqual(2, lines.Length, said);
        AssertContains(lines[0], "LYN_ENV=Staging");
        AssertNotContains(said, "\u001b", "no control characters in the terminal");
        AssertEqual("[lyn] APP_ENV=producton counts as production. Where you develop, write local, development or test", lines[1].TrimEnd());

        // An app in it has no development tools
        WithoutNames(() =>
        {
            var app = LynApp.FromDir(ProjectLayoutTests.App(".env", "APP_ENV=staging\nAPP_KEY=0123456789abcdef0123456789abcdef\n", "lyn.json", "{\"dev\":true,\"studio\":true}", "ui/pages/index.lyncs", "public LynNode Home() { return (<p>home</p>); }"));
            new LynAppTester(app).Get("/").AssertOk().AssertDontSee("lyn-hmr");
            foreach (string path in new[] { "/_lyn/studio", "/_lyn/admin", "/_lyn/hmr" }) AssertEqual(404, Call(app, "GET", path, new() { ["Host"] = "localhost" }).Status, path);
            app.Project.Dispose();
        });
    }

    private static void QuotedValues() => WithoutNames(() =>
    {
        foreach (var (line, value) in new[]
        {
            ("\"production\" # live", "production"), ("'production' # live", "production"), ("\"production\"\t#live", "production"), ("\"production\"#live", "production"), ("production\t# live", "production"),
            ("\"a # b\" # c", "a # b"), ("'a # b'", "a # b"), ("'it''s' # x", "it''s"), ("\"say \\\"hi\\\" # not yet\" # now", "say \"hi\" # not yet"),
            ("\"ends in \\\\\" # x", "ends in \\"), ("\"C:\\dir\\\"", "C:\\dir\\"), ("\"a\" \"b\"", "a\" \"b"), ("\"never closed", "\"never closed"), ("\"", "\""), ("va#lue", "va#lue")
        })
        {
            LynEnv.Reset();
            LynEnv.Load(Path.Combine(ProjectLayoutTests.App(".env", "SOME_VALUE=" + line + "\n"), ".env"));
            AssertEqual<string?>(value, LynEnv.Get("SOME_VALUE"), line);
        }
        LynEnv.Reset();
        LynEnv.Load(Path.Combine(ProjectLayoutTests.App(".env", "APP_ENV=\"production\" # live\n"), ".env"));
        AssertTrue(LynConfig.IsProductionEnv(), "and the app is in production");
    });

    private static void FailedJobs()
    {
        const string Reason = "no such table: ledger in /srv/app/data.sqlite";
        string said = WithoutNames(() =>
        {
            LynQueue.Define("secretive", 2, (_, _) => throw new InvalidOperationException(Reason));
            LynQueue.Define("polite", 1, (_, _) => throw new LynErrors.HttpError("The file has no rows", 422));
            LynQueue.Define("strict", 1, (_, _) => throw new LynErrors.ValidationError(new() { ["email"] = "The email is missing" }));
            string id = LynQueue.Dispatch("secretive", new Dictionary<string, object?>());
            long later = DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds();
            foreach (string status in new[] { "queued", "failed" }) // to be tried again, then for good
            {
                LynQueue.WorkNext(later);
                later += 60_000;
                var progress = LynQueue.Progress(id)!;
                AssertEqual<object?>(status, progress["status"]);
                AssertEqual<object?>("The job failed", progress["error"]);
                foreach (object? open in new object?[] { progress, LynQueue.Stats() })
                    AssertNotContains(LynJson.Stringify(open), "ledger", "what pages and live updates get: " + status);
            }
            AssertContains(LynJson.Stringify(LynQueue.Failed()), Reason, "the developer reads why");
            foreach (var (name, text) in new[] { ("polite", "The file has no rows"), ("strict", "The email is missing") })
            {
                string job = LynQueue.Dispatch(name, new Dictionary<string, object?>());
                LynQueue.WorkNext(later);
                AssertEqual<object?>(text, LynQueue.Progress(job)!["error"], "written for visitors");
            }
        });
        AssertContains(said, Reason, "and it is in the log");
    }

    private static void EndWrittenLater()
    {
        string dir = MakeTempDir("lyncs-end-"), away = dir + "-away";
        long later = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds(); // long after every lease
        int ran = 0;
        LynQueue.Manager Worker(bool failing = false)
        {
            var q = new LynQueue.Manager(dir);
            q.Define("once", 1, (_, _) =>
            {
                ran++;
                if (!failing) return "done";
                Directory.Move(dir, away); // the disk is away while the job runs
                File.WriteAllText(dir, "");
                return "done";
            });
            return q;
        }
        void Back() { File.Delete(dir); Directory.Move(away, dir); }

        var first = Worker(failing: true);
        string id = first.Dispatch("once");
        AssertEqual<object?>("completed", first.WorkNext()!["status"]);
        Back();
        AssertContains(File.ReadAllText(Path.Combine(dir, id + ".json")), "running", "as the test needs it");
        AssertTrue(first.WorkNext(later) is null, "nothing left to do");
        AssertContains(File.ReadAllText(Path.Combine(dir, id + ".json")), "completed", "written when the folder is back");
        AssertTrue(Worker().WorkNext(later) is null, "nor for another worker");
        AssertEqual(1, ran);

        // Another worker took the job over in the meantime: its news stay
        first = Worker(failing: true);
        id = first.Dispatch("once");
        first.WorkNext();
        Back();
        AssertEqual<object?>("completed", Worker().WorkNext(later)!["status"]);
        string theirs = File.ReadAllText(Path.Combine(dir, id + ".json"));
        AssertTrue(first.WorkNext(later) is null);
        AssertEqual(theirs, File.ReadAllText(Path.Combine(dir, id + ".json")));
        AssertEqual(3, ran);
    }

    private static void AdministratorBehindCustomers()
    {
        var app = LynApp.FromDir(ProjectLayoutTests.App("lyn.json", "{\"database\":\"app.sqlite\"}"));
        app.RunStartup();
        LynDb.Connection().Execute("""
            CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT, email TEXT, password TEXT, role TEXT);
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 1200) INSERT INTO users SELECT i, 'C' || i, 'c' || i || '@x.example', 'x', 'member' FROM n;
            INSERT INTO users VALUES (5000, 'Zoe', 'zoe@x.example', 'x', 'owner'), (5001, 'Yan', 'yan@x.example', 'x', 'Admin');
            """);
        Dictionary<string, string> here = new() { ["Host"] = "localhost", ["X-Lyn-Admin"] = "1", ["X-Lyn-Studio"] = "1", ["Content-Type"] = "application/json" };
        AssertContains(Call(app, "GET", "/_lyn/admin/login", new() { ["Host"] = "localhost" }).Body(), "\"name\":\"Zoe\"");
        foreach (string id in new[] { "5000", "5001" }) AssertEqual(200, Call(app, "POST", "/_lyn/admin/api/dev-login", here, Map(("id", id))).Status, id);
        AssertEqual(403, Call(app, "POST", "/_lyn/admin/api/dev-login", here, Map(("id", "1100"))).Status, "a customer");
        foreach (string email in new[] { "zoe@x.example", "ZOE@x.example" })
            Same("Zoe", Value(LynJson.ParseObject(Call(app, "POST", "/_lyn/studio/api/impersonation/start", here, Map(("email", email))).Body()), "currentUser", "name"), email);
        AssertEqual(404, Call(app, "POST", "/_lyn/studio/api/impersonation/start", here, Map(("email", "nobody@x.example"))).Status);
        app.Project.Dispose();
    }

    private const string Users = "CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT NOT NULL, email TEXT NOT NULL, author TEXT, password_hash TEXT NOT NULL, role TEXT NOT NULL DEFAULT 'member', is_admin INTEGER NOT NULL DEFAULT 0, "
        + "remember_token TEXT, api_key TEXT, salt TEXT, otp TEXT, permissions TEXT, team TEXT NOT NULL DEFAULT 'none', created_at TEXT);";
    private static readonly string[] Hidden = { "password_hash", "role", "is_admin", "remember_token", "api_key", "salt", "otp", "permissions" };

    private static void GeneratedPage()
    {
        foreach (bool scrolling in new[] { false, true })
        {
            LynReset.All();
            var app = LynApp.FromDir(ProjectLayoutTests.App("lyn.json", "{\"database\":\"app.sqlite\"}"));
            app.RunStartup();
            var db = LynDb.Connection();
            db.Execute(Users);
            db.Execute("INSERT INTO users (id, name, email, password_hash, role, remember_token, api_key, salt, otp, permissions) VALUES (1, 'Ada', 'ada@example.com', 'HIDDEN-1', 'HIDDEN-2', 'HIDDEN-3', 'HIDDEN-4', 'HIDDEN-5', 'HIDDEN-6', 'HIDDEN-7');");
            var made = CrudScaffold.Generate(app.Project, "User", scrolling: scrolling);
            AssertEqual("name,email,author,team", string.Join(',', made.Fields.Select(f => f.Name)));
            string page = File.ReadAllText(made.Path);
            AssertContains(page, "// Left out, as they hold secrets or rights: password_hash (can't be empty), role, is_admin, remember_token, api_key, salt, otp, permissions.");
            app.Project.Rebuild();
            var t = new LynAppTester(app);
            string html = t.Get("/users").AssertOk().AssertSee("ada@example.com").Body;
            string list = t.Rpc("listUsers", "Ada").AssertOk().Body;
            // Sent all the same, by somebody who knows the names
            string saved = t.Rpc("updateUser", "1", Map(("name", "Ada L"), ("email", "ada@example.com"), ("team", "army"), ("role", "admin"), ("is_admin", 1), ("password_hash", "mine"))).AssertOk().Body;
            AssertContains(saved, "Ada L");
            t.Rpc("updateUser", "1", Map(("name", "Ada L"), ("email", "ada@example.com"), ("team", ""))).AssertStatus(422).AssertSee("team"); // NOT NULL with a default
            foreach (string answer in new[] { html, list, saved })
            {
                AssertNotContains(answer, "HIDDEN");
                foreach (string column in Hidden.Where(c => c != "role")) AssertNotContains(answer, column); // (role= is an attribute)
            }
            Same(List("HIDDEN-1", "HIDDEN-2", 0), LynDb.Table("users").Select("password_hash", "role", "is_admin").First()!.Values, "and not saved");

            // What the page's comment asks for makes new rows work
            File.WriteAllText(made.Path, page.Replace("    long id = LynDb", "    clean[\"password_hash\"] = \"HIDDEN-8\";\n    long id = LynDb"));
            app.Project.Rebuild();
            string added = t.Rpc("createUser", Map(("name", "Grace"), ("email", "g@example.com"), ("team", "navy"))).AssertOk().Body;
            AssertContains(added, "Grace");
            AssertNotContains(added, "HIDDEN");

            // Named by the developer, a column is theirs to show
            CrudScaffold.Generate(app.Project, "User", CrudScaffold.ParseFields("name:string,role:string"), scrolling, overwrite: true);
            app.Project.Rebuild();
            AssertContains(t.Rpc("listUsers").AssertOk().Body, "HIDDEN-2");
            AssertNotContains(File.ReadAllText(made.Path), "Left out");
            app.Project.Dispose();
        }
    }

    private static void NeededColumns()
    {
        LynReset.All();
        var app = LynApp.FromDir(ProjectLayoutTests.App("lyn.json", "{\"database\":\"app.sqlite\"}"));
        app.RunStartup();
        LynDb.Connection().Execute("CREATE TABLE plain (id INTEGER PRIMARY KEY, author TEXT, keyboard TEXT); CREATE TABLE soft (id INTEGER PRIMARY KEY, title TEXT, api_token TEXT);"
            + " CREATE TABLE vault (id INTEGER PRIMARY KEY, secret TEXT NOT NULL, \"odd token\nx();\" TEXT, created_at TEXT); CREATE TABLE odd (id INTEGER PRIMARY KEY, title TEXT, \"a token\nx();\" TEXT);");
        AssertNotContains(File.ReadAllText(CrudScaffold.Generate(app.Project, "plain").Path), "Left out", "author and keyboard are no secrets");
        string soft = File.ReadAllText(CrudScaffold.Generate(app.Project, "soft").Path);
        AssertContains(soft, "rights: api_token.");
        AssertNotContains(soft, "can't be empty");
        Throws("secret, odd token_x___", () => CrudScaffold.Generate(app.Project, "vault"));
        AssertFalse(Directory.EnumerateFiles(app.Project.Config.PagesDir()!, "vault*").Any(), "no page written");
        AssertContains(File.ReadAllText(CrudScaffold.Generate(app.Project, "odd").Path), "rights: a token_x___.\n", "a column's name can't end the comment");
        app.Project.Rebuild();
        app.Project.Dispose();
    }
}
