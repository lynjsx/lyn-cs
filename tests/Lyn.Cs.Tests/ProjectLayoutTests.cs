using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Lyn;
using Lyn.Auth;
using Lyn.Cli;
using Lyn.Db;
using Lyn.Env;
using Lyn.Http;
using Lyn.Json;
using Lyn.Testing;
using Lyn.Ui;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// The project format every Lyn port shares (docs/project-structure.md): what lyncs new writes, each key of lyn.json, the
/// names read before it, and a lyn.json or .env that is broken or was written on Windows.
/// </summary>
public static class ProjectLayoutTests
{
    private const string Page = "public LynNode Home() { return (<p>home</p>); }";
    internal sealed record Ran(int Code, string Out, string Err);

    internal static Ran Cli(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        int code = LynCli.Run(args, o, e);
        return new Ran(code, o.ToString(), e.ToString());
    }

    internal static Ran Done(params string[] args)
    {
        var r = Cli(args);
        AssertEqual(0, r.Code, string.Join(' ', args) + " succeeds: " + r);
        return r;
    }

    internal static Ran Failed(string part, params string[] args)
    {
        var r = Cli(args);
        AssertEqual(1, r.Code, string.Join(' ', args) + " fails: " + r);
        AssertContains(r.Err, part, string.Join(' ', args) + " says why: " + r);
        return r;
    }

    internal static string Temp(string? name = null)
    {
        string dir = MakeTempDir("lyncs layout ü-");
        return name is null ? dir : Path.Combine(dir, name);
    }

    internal static string App(params string[] files)
    {
        string dir = Temp();
        for (int i = 0; i < files.Length; i += 2) Write(dir, files[i], files[i + 1]);
        return dir;
    }

    /// <summary>What <paramref name="work"/> writes to stderr.</summary>
    internal static string Stderr(Action work)
    {
        var before = Console.Error;
        var said = new StringWriter();
        Console.SetError(said);
        try { work(); } finally { Console.SetError(before); }
        return said.ToString();
    }

    internal static List<string> FilesOf(string dir) =>
        Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();

    private static LynApp _app = null!;

    /// <summary>The started app in <paramref name="dir"/>, for the time of <paramref name="use"/>.</summary>
    internal static void InApp(string dir, Action<LynAppTester> use)
    {
        var app = _app = LynApp.FromDir(dir);
        try
        {
            app.RunStartup();
            use(new LynAppTester(app));
        }
        finally
        {
            app.Project.Dispose();
            LynReset.All();
        }
    }

    internal static void ATest(string name, Action body) => Test(name, () =>
    {
        LynReset.All();
        try { body(); } finally { LynReset.All(); }
    });

    public static void Run() => Suite("The project format: lyncs new, lyn.json, .env and the generators", () =>
    {
        ATest("lyncs new writes exactly the standard layout and keys, and the app works", NewApp);
        ATest("The app's name comes from its folder, whatever is in it", NewNames);
        ATest("lyncs new --minimal, --api and --saas", Presets);
        ATest("lyncs new never writes into a folder that has files", NewWhereFilesAre);
        ATest("Each key of lyn.json, and its default", StandardKeys);
        ATest("\"sources\" as an object or a list; no ui/ folder; \"pages\": false", SourceFolders);
        ATest("Linked folders are read once, and one that points up isn't", LinkedFolders);
        ATest("\"bootstrap\": a file, a class name, or the class LynStartup", Bootstrap);
        ATest("\"database\" is made on the first query, and only when the app connects none", DatabaseKey);
        ATest("The names before the standard ones keep working, with one line that says so", OldNames);
        ATest("lyn.json that can't be read stops the app; a value of the wrong type is named and ignored", BrokenLynJson);
        ATest(".env: quotes, escapes, a BOM, \\r\\n; production in it turns development off", EnvFile);
        ATest("The generators follow lyn.json's folders and overwrite nothing", Generators);
        ATest("make:crud and make:model: the table's own columns, names, and what is refused", MakeCrud);
        ATest("make:crud: every whole number is kept, and only what the database did is said", CrudKeepsNumbers);
        ATest("migrate, migrate:rollback (a batch, or --step) and migrate:status", Migrate);
        ATest("ui:add from a repository, ui:export and ui:install", UiCommands);
        ATest("lyncs serve: lyn.json's port, a port that is taken, one that can't be", Serve);
        ATest("lyncs serve keeps the guard of the console that the app configured", ServeKeepsGuard);
        ATest("lyncs help names every command, and docs/project-structure.md the layout and keys that lyncs new writes", HelpAndDocs);
        ATest("lyncs clear never deletes the app; lyncs compile knows the functions of the whole project", ClearAndCompile);
    });

    private static void NewApp()
    {
        string dir = Temp("my-shop");
        var made = Done("new", dir);
        AssertContains(made.Out, "Created Lyn C# (default) app in " + dir);
        AssertContains(made.Out, "http://127.0.0.1:8080/");
        Same(List(".env", ".gitignore", "app/Accounts.cs", "app/LynStartup.cs", "database/migrations/.gitkeep", "database/migrations/M2026_01_01_000001_create_users.cs", "lyn.json", "public/style.css",
            "ui/api/account.lyncs", "ui/components/Counter.lyncs", "ui/pages/dashboard.lyncs", "ui/pages/index.lyncs", "ui/pages/layout.lyncs", "ui/pages/login.lyncs", "ui/pages/not_found.lyncs",
            "ui/pages/register.lyncs"), FilesOf(dir), "exactly the standard layout");
        AssertEqual("""{"name":"My Shop","sources":{"ui":""},"pages":"ui/pages","components":"ui/components","extension":"lyncs","public":"public","cache":".lyn-cache" """.Trim()
            + ""","navigation":"spa","bootstrap":"app/LynStartup.cs","database":"database/app.sqlite","migrations":"database/migrations","port":8080}""",
            Regex.Replace(File.ReadAllText(Path.Combine(dir, "lyn.json")), @"\s*\n\s*|(?<=:) ", ""), "exactly the standard keys, in their order");
        foreach (string f in FilesOf(dir)) AssertFalse(File.ReadAllBytes(Path.Combine(dir, f)).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }), f + " has no BOM");

        AssertEqual<string?>(null, LynConfig.Load(dir).OldNamesNotice(), "no old names in it");
        AssertEqual<string?>("My Shop", LynEnv.Get("APP_NAME"));
        AssertEqual<string?>("local", LynEnv.Get("APP_ENV"));
        string key = LynEnv.Get("APP_KEY")!;
        AssertTrue(Regex.IsMatch(key, @"\A[0-9a-f]{64}\z"), "APP_KEY is 32 random bytes");
        LynReset.All();
        string[] ignored = File.ReadAllLines(Path.Combine(dir, ".gitignore"));
        foreach (string line in new[] { ".env", ".lyn-cache/", "database/*.sqlite" }) AssertTrue(ignored.Contains(line), ".gitignore has " + line);
        string other = Temp("other");
        Done("new", other);
        AssertFalse(File.ReadAllText(Path.Combine(other, ".env")).Contains(key), "another app has another key");
        AssertContains(Done("check", dir).Out, "8 source files compiled cleanly (7 components, 4 pages, 3 endpoints)");
        LynReset.All();

        InApp(dir, t =>
        {
            AssertTrue(LynDb.HasConnection() && !File.Exists(Path.Combine(dir, "database", "app.sqlite")), "the database is made on the first query, not at start");
            t.Get("/").AssertOk().AssertSee("Welcome to My Shop").AssertSee("<title>Home — My Shop</title>").AssertSee("Clicks");
            t.Get("/nothing/here").AssertStatus(404).AssertSee("/nothing/here");
            AssertEqual("Hello from C#, Ada!", t.Rpc("greet", " Ada ").AssertOk().Json()["result"]);
            t.Get("/style.css").AssertOk().AssertSee("font");
            foreach (string secret in new[] { "/.env", "/../.env", "/%2e%2e/.env", "/lyn.json", "/database/app.sqlite", "/app/LynStartup.cs" }) t.Get(secret).AssertStatus(404).AssertDontSee(key);
            LynDb.Connection().Execute("CREATE TABLE notes (id INTEGER PRIMARY KEY);");
            AssertTrue(File.Exists(Path.Combine(dir, "database", "app.sqlite")), "lyn.json's database");
            var local = new Dictionary<string, string> { ["Host"] = "localhost:8080", ["X-Lyn-Admin"] = "1" };
            AssertEqual("My Shop Admin", LynJson.ParseObject(Call(_app, "GET", "/_lyn/admin/api/schema", local).Body())["title"]);
            AssertEqual(200, Call(_app, "GET", "/_lyn/studio", local).Status);
            // The startup's session middleware reads the cookie that APP_KEY signs
            Write(dir, "ui/pages/me.lyncs", "public LynNode Me() { return (<p>{LynAuth.User() == null ? \"nobody\" : str(get(LynAuth.User(), \"name\"))}</p>); }");
            string cookie = "lyn_session=" + LynAuth.EncodeSession(Map(("id", 7), ("name", "Ada")), 60);
            AssertContains(Call(_app, "GET", "/me", new() { ["Cookie"] = cookie }).Body(), "Ada");
        });
    }

    private static void NewNames()
    {
        foreach (var (folder, name) in new[] { ("my-shop_2", "My Shop 2"), ("it's \"x\" <y> &", "It's \"x\" <y> &"), ("a{b}c", "A{b}c"), ("日本 ☕", "日本 ☕"), ("back\\slash$HOME", "Back\\slash$HOME"),
            ("élan", "Élan"), ("...x", "X"), ("new\nline", "New\nline") })
        {
            string dir = Temp(folder);
            Done("new", dir);
            AssertEqual<string?>(name, LynConfig.Load(dir).Name, "the name of " + folder);
            AssertEqual<string?>(name, LynEnv.Get("APP_NAME"), "APP_NAME of " + folder);
            LynReset.All();
            InApp(dir, t => t.Get("/").AssertOk().AssertSee("Welcome to " + Regex.Replace(LynProject.EscHtml(name).Replace("{", "&#123;"), @"\s+", " ").Replace("&#123;", "{").Split('{')[0]));
        }
        AssertEqual("Lyn App", LynConfig.TitleOf("--"), "a folder without a letter");
    }

    private static void Presets()
    {
        string minimal = Temp("tiny"), api = Temp("api"), saas = Temp("saas");
        Done("new", minimal, "--minimal");
        Same(List(".env", ".gitignore", "app/LynStartup.cs", "database/migrations/.gitkeep", "lyn.json", "public/style.css", "ui/components/.gitkeep", "ui/pages/index.lyncs", "ui/pages/layout.lyncs"), FilesOf(minimal), "--minimal");
        InApp(minimal, t => t.Get("/").AssertOk().AssertSee("Welcome to Tiny"));

        AssertContains(Done("new", api, "--api").Out, " migrate\n");
        Done("migrate", api);
        LynReset.All();
        InApp(api, t =>
        {
            t.Get("/api/ping").AssertOk().AssertSee("lyn-cs");
            t.PostJson("/api/items", Map(("name", "Milk"))).AssertOk();
            t.PostJson("/api/items", Map(("name", ""))).AssertStatus(422);
            t.Get("/api/items").AssertOk().AssertSee("Milk");
        });

        AssertContains(Done("new", saas, "--saas").Out, " migrate\n");
        Done("migrate", saas);
        LynReset.All();
        InApp(saas, t =>
        {
            t.Get("/").AssertOk().AssertSee("href=\"/login\"");
            t.Get("/projects").AssertStatus(302); // (signed in: FirstInstallTests)
        });
        Failed("Unknown option --big", "new", Temp("x"), "--big");
    }

    private static void NewWhereFilesAre()
    {
        string dir = App("lyn.json", "{\"name\":\"Mine\"}", ".env", "APP_KEY=mine\n");
        var before = FilesOf(dir);
        Failed($"There are files in {dir} already (lyn.json): lyncs new needs an empty folder. Nothing was written.", "new", dir);
        Same(before, FilesOf(dir), "nothing added");
        AssertEqual("APP_KEY=mine\n", File.ReadAllText(Path.Combine(dir, ".env")));
        Failed("already (.hidden)", "new", App(".hidden", ""));
        Failed("is a file, not a directory", "new", Path.Combine(App("a-file", "x"), "a-file"));
        foreach (string[] none in new[] { new[] { "new" }, new[] { "new", "" } }) Failed("Usage: lyncs new", none);
        AssertContains(Done("new", "--help").Out, "Usage: lyncs new <dir>");

        Done("new", Temp()); // an empty folder
        string repo = App(".git/HEAD", "ref: refs/heads/main\n");
        Done("new", repo + "/");
        AssertTrue(File.Exists(Path.Combine(repo, "lyn.json")), "a new repository is empty");
        if (!OperatingSystem.IsWindows() && Environment.UserName != "root")
        {
            string readOnly = Temp();
            File.SetUnixFileMode(readOnly, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Failed("denied", "new", Path.Combine(readOnly, "app"));
            File.SetUnixFileMode(readOnly, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void StandardKeys()
    {
        var none = LynConfig.Load(Temp("bare"));
        string Under(LynConfig c, string p) => Path.Combine(c.Root, p.Replace('/', Path.DirectorySeparatorChar));
        Same(List(null, "Bare", Under(none, "ui"), Under(none, "ui/pages"), Under(none, "ui/components"), Under(none, "public"), Under(none, ".lyn-cache"), "spa", null, null, Under(none, "database/migrations"), 8080),
            List(none.Name, none.Title, none.UiDir, none.PagesDir(), none.ComponentsDir(), none.PublicDir, none.CacheDir, none.Navigation, none.Bootstrap, none.Database, none.MigrationsDir, none.Port), "the defaults");

        string elsewhere = Temp("static");
        string dir = App("lyn.json", LynJson.Stringify(Map(("name", "Café </script> \"☕\""), ("sources", Map(("web", ""))), ("pages", "web/screens"), ("components", "web/parts"), ("public", elsewhere),
                ("cache", "tmp/lyn"), ("navigation", "mpa"), ("database", "data/my shop.sqlite"), ("migrations", "db/changes"), ("port", 9123))),
            "web/screens/index.lyncs", "public LynNode Home() { return (<Badge label=\"new\" />); }",
            "web/parts/Badge.lyncs", "public LynNode Badge(string label) { return (<b class=\"badge\">{label}</b>); }");
        Write(elsewhere, "app.css", "b { color: red; }");
        var c = LynConfig.Load(dir);
        Same(List("Café </script> \"☕\"", Under(c, "web"), Under(c, "web/screens"), Under(c, "web/parts"), elsewhere, Under(c, "tmp/lyn"), "mpa", Under(c, "data/my shop.sqlite"), Under(c, "db/changes"), 9123, null),
            List(c.Name, c.UiDir, c.PagesDir(), c.ComponentsDir(), c.PublicDir, c.CacheDir, c.Navigation, c.Database, c.MigrationsDir, c.Port, c.OldNamesNotice()), "each key");
        Done("cache", dir);
        AssertTrue(Directory.Exists(Path.Combine(dir, "tmp", "lyn")), "lyncs cache writes to \"cache\"");
        InApp(dir, t =>
        {
            t.Get("/").AssertOk().AssertSee("<b class=\"badge\">new</b>").AssertDontSee("Café </script>");
            t.Get("/app.css").AssertOk().AssertSee("red");
            string admin = Call(_app, "GET", "/_lyn/admin/login", new() { ["Host"] = "localhost:8080" }).Body();
            AssertFalse(admin.Contains("Café </script>"), "the name can't end the Admin Console's script");
        });
    }

    private static void SourceFolders()
    {
        foreach (string sources in new[] { "{\"ui\":\"\",\"billing\":\"\"}", "[\"ui\",\"billing\"]", "[\"ui\",\"billing\",\"ui/pages\"]" })
        {
            string dir = App("ui/pages/index.lyncs", "public LynNode Home() { return (<Bill />); }", "billing/Bill.lyncs", "public LynNode Bill() { return (<p>a bill</p>); }", "lyn.json", $"{{\"sources\":{sources}}}");
            InApp(dir, t =>
            {
                t.Get("/").AssertOk().AssertSee("a bill");
                AssertEqual(2, _app.Project.CompiledFiles.Count, sources + ": each file once");
            });
        }
        foreach (string odd in new[] { "{}", "[]", "null", "\"ui\"" })
        {
            string dir = App("lyn.json", $"{{\"sources\":{odd}}}");
            AssertEqual(Path.Combine(LynConfig.Load(dir).Root, "ui"), LynConfig.Load(dir).UiDir, $"\"sources\": {odd} is ui/");
        }
        var local = new Dictionary<string, string> { ["Host"] = "localhost" };
        foreach (string dir in new[] { Temp(), App("ui/pages/.gitkeep", "") })
            InApp(dir, t =>
            {
                t.Get("/").AssertStatus(404);
                foreach (string tab in new[] { "routes", "graph", "overview", "diagnostics" }) AssertEqual(200, Call(_app, "GET", "/_lyn/studio/api/" + tab, local).Status, tab + " of an app without pages");
            });
        string noPages = App("lyn.json", "{\"pages\":false}", "ui/pages/index.lyncs", Page, "ui/api/x.lyncs", "[Route(\"/api/x\")]\npublic Dict x() { return dict(\"ok\", true); }");
        InApp(noPages, t =>
        {
            t.Get("/").AssertStatus(404);
            t.Get("/api/x").AssertOk();
        });
        Failed("\"pages\": false", "make:page", "about", noPages);
    }

    private static string Setup(string cls, string by, string more = "") =>
        $"using Lyn.Http;\n{more}public static class {cls} {{ public static void Configure(LynApp app) => app.Use((r, n) => {{ var a = n(r); a.Headers[\"X-By\"] = \"{by}\"; return a; }}); }}";

    private static void Bootstrap()
    {
        foreach (var (value, file, text, by) in new[]
        {
            ("\"app/LynStartup.cs\"", "app/LynStartup.cs", Setup("LynStartup", "file"), "file"),
            ("\"app/setup/Start.cs\"", "app/setup/Start.cs", Setup("Start", "namespace", "namespace Shop.Setup;\n"), "namespace"),
            ("\"Shop.Setup\"", "app/Setup.cs", Setup("Setup", "class name", "namespace Shop;\n"), "class name"),
            ("null", "app/LynStartup.cs", Setup("LynStartup", "by its name"), "by its name"),
            ("\"  \"", "app/LynStartup.cs", Setup("LynStartup", "blank"), "blank"),
            ("\"start/Boot.cs\"", "start/Boot.cs", Setup("Boot", "outside app"), "outside app")
        })
            InApp(App("lyn.json", $"{{\"bootstrap\":{value}}}", file, text, "ui/pages/index.lyncs", Page),
                t => AssertEqual(by, t.Get("/").AssertOk().Headers.GetValueOrDefault("X-By"), "\"bootstrap\": " + value));

        foreach (string missing in new[] { "app/Nope.cs", "Shop.Nope" })
        {
            string dir = App("lyn.json", $"{{\"bootstrap\":\"{missing}\"}}", "ui/pages/index.lyncs", Page);
            Throws("Nope", () => InApp(dir, _ => { }), missing + " that isn't there stops the start");
            Failed("Nope", "serve", dir, "--port=0");
        }
    }

    private static void DatabaseKey()
    {
        string own = App("lyn.json", "{\"database\":\"database/app.sqlite\"}", "ui/pages/index.lyncs", Page, "app/LynStartup.cs",
            "using System.IO;\nusing Lyn.Db;\nusing Lyn.Http;\npublic static class LynStartup { public static void Configure(LynApp app) => LynDb.Connect(Path.Combine(app.Config.Root, \"other.sqlite\")); }");
        InApp(own, _ =>
        {
            LynDb.Connection().Execute("CREATE TABLE t (id INTEGER);");
            AssertTrue(File.Exists(Path.Combine(own, "other.sqlite")) && !Directory.Exists(Path.Combine(own, "database")), "the startup's database comes first");
        });
        InApp(App("ui/pages/index.lyncs", Page), t =>
        {
            t.Get("/").AssertOk();
            AssertFalse(LynDb.HasConnection(), "no \"database\" and none connected");
        });
        string lazy = App("lyn.json", "{\"database\":\"deep/er/app.sqlite\"}", "ui/pages/index.lyncs", Page);
        InApp(lazy, t => Same(Array.Empty<object>(), LynJson.ParseObject(Call(_app, "GET", "/_lyn/studio/api/db/tables", new() { ["Host"] = "localhost" }).Body())["tables"], "an empty database"));
    }

    private static string Migration(string cls, string table) =>
        $"using Lyn.Db;\npublic sealed class {cls} : LynDb.IMigration {{ public void Up(LynDb.Conn db) => db.Execute(\"CREATE TABLE {table} (id INTEGER PRIMARY KEY)\"); public void Down(LynDb.Conn db) => db.Execute(\"DROP TABLE {table}\"); }}";

    private static void OldNames()
    {
        string dir = App("lyn.json", "{\"title\":\"Old Shop\",\"ui\":\"web\",\"navigation\":\"ssr\"}",
            "web/pages/index.lyncs", "public LynNode Home() { return (<p>{Shop.Hello()}</p>); }",
            "src/Shop.cs", "public static class Shop { public static string Hello() => \"from src\"; }",
            "src/LynStartup.cs", "using System.IO;\nusing Lyn.Db;\nusing Lyn.Http;\npublic static class LynStartup { public static void Configure(LynApp app) => LynDb.Connect(Path.Combine(app.Config.Root, \"old.sqlite\")); }",
            "src/Migrations/M1_notes.cs", Migration("M1_notes", "notes"));
        LynConfig? c = null;
        string said = Stderr(() => { c = LynConfig.Load(dir); LynConfig.Load(dir); });
        AssertEqual("[lyn] lyn.json: \"title\" is now \"name\", \"ui\" is now \"sources\", \"navigation\": \"ssr\" is now \"mpa\"; src/ is now app/ (migrations: database/migrations/) (the old names still work)", said.Trim(), "one line, once");
        Same(List("Old Shop", Path.Combine(c!.Root, "web"), "mpa"), List(c.Name, c.UiDir, c.Navigation), "title, ui, ssr");
        AssertContains(Done("migrate", dir).Out, "M1_notes");
        AssertTrue(LynDb.HasTable("notes"), "in the database src/LynStartup.cs connected");
        LynReset.All();
        InApp(dir, t =>
        {
            t.Get("/").AssertOk().AssertSee("from src");
            var m = LynJson.ParseObject(Call(_app, "GET", "/_lyn/studio/api/migrations", new() { ["Host"] = "localhost" }).Body());
            AssertEqual("ran", Value(m, "migrations", 0, "status"), "Studio lists it");
        });
        AssertContains(Done("make:job", "SendMail", dir).Out, Path.Combine("src", "LynStartup.cs"));
        AssertTrue(File.Exists(Path.Combine(dir, "src", "Jobs", "SendMailJob.cs")) && !Directory.Exists(Path.Combine(dir, "app")), "a project with src/ and no app/ keeps its folder");

        // Recorded by a lyncs before 0.9: without the M
        string recorded = App("lyn.json", "{\"database\":\"app.sqlite\"}", "database/migrations/M1_notes.cs", Migration("M1_notes", "notes"), "database/migrations/M2_tags.cs", Migration("M2_tags", "tags"));
        LynDb.Connect(Path.Combine(recorded, "app.sqlite"));
        LynDb.Connection().Execute("CREATE TABLE notes (id INTEGER PRIMARY KEY); CREATE TABLE lyn_migrations (id INTEGER PRIMARY KEY AUTOINCREMENT, name VARCHAR(190) UNIQUE, ran_at VARCHAR(40)); INSERT INTO lyn_migrations (name, ran_at) VALUES ('1_notes', 'then');");
        LynReset.All();
        AssertContains(Done("migrate:status", recorded).Out, "[applied] M1_notes");
        LynReset.All();
        AssertEqual("Migrated: M2_tags", Done("migrate", recorded).Out.Trim());
        LynReset.All();
        AssertEqual("Rolled back: M2_tags, M1_notes", Done("migrate:rollback", recorded, "--step=2").Out.Trim());
        LynReset.All();

        // Both the old key and the new one: the new one counts, and nothing is said about the old one
        string both = App("lyn.json", "{\"title\":\"Old\",\"name\":\"New\",\"ui\":\"old\",\"sources\":{\"ui\":\"\"}}",
            "app/A.cs", "public static class A { public static string Say() => \"app\"; }", "src/B.cs", "public static class B { public static string Say() => \"src\"; }",
            "ui/pages/index.lyncs", "public LynNode Home() { return (<p>{A.Say()} {B.Say()}</p>); }");
        c = LynConfig.Load(both);
        Same(List("New", Path.Combine(c.Root, "ui"), "src/ is now app/ (migrations: database/migrations/) (the old names still work)"), List(c.Name, c.UiDir, c.OldNamesNotice()), "only src/ is old");
        InApp(both, t => t.Get("/").AssertOk().AssertSee("app src"));
        Done("make:job", "Both", both);
        AssertTrue(File.Exists(Path.Combine(both, "app", "Jobs", "BothJob.cs")), "goes to app/");

        // src/ with .NET projects isn't Lyn's old src/, and an app/ that is one isn't Lyn's either
        AssertEqual<string?>(null, LynConfig.Load(App("src/Shop/Shop.csproj", "<Project />", "src/Shop/Main.cs", "class Main {}")).OldNamesNotice());
        string module = App("app/App.csproj", "<Project />", "app/Broken.cs", "not C#", "ui/pages/index.lyncs", Page);
        InApp(module, t => t.Get("/").AssertOk());
        AssertEqual<string?>(null, LynConfig.Load(App("src/notes.txt", "x")).OldNamesNotice(), "a src/ without C#");
    }

    private static void Stops(string dir, string why)
    {
        string said = Stderr(() =>
        {
            Throws(why, () => LynConfig.Load(dir));
            Throws(why, () => LynApp.FromDir(dir));
        });
        AssertEqual("", said, "nothing about defaults");
        foreach (string cmd in new[] { "check", "serve" })
        {
            var r = Failed(why, cmd, dir);
            AssertTrue(r.Err.StartsWith("Error: ", StringComparison.Ordinal) && r.Err.Trim().Split('\n').Length == 1 && r.Out == "", cmd + " says why in one line: " + r);
        }
    }

    private static void BrokenLynJson()
    {
        foreach (string bad in new[] { "{", "nonsense", "[1,2]", "\"x\"", "{\"port\":8080} {}", "{\"name\":\"a" })
            Stops(App("lyn.json", bad, "ui/pages/index.lyncs", Page), "lyn.json can't be read: ");
        string nothing = App("lyn.json", "null", "ui/pages/index.lyncs", Page);
        AssertEqual("", Stderr(() => AssertEqual(8080, LynConfig.Load(nothing).Port)), "null has no settings, which is fine");
        InApp(nothing, t => t.Get("/").AssertOk().AssertSee("home"));

        string dir = App("lyn.json", "{\"name\":5,\"pages\":[],\"components\":{},\"public\":false,\"cache\":1,\"navigation\":true,\"database\":[],\"migrations\":0,\"port\":\"9000\",\"studio_hosts\":\"x\","
            + "\"trusted_proxies\":[1,\"10.0.0.1\"],\"dev\":\"yes\",\"future\":{\"key\":[1]},\"hsts\":\"on\",\"csrf\":null}", "ui/pages/index.lyncs", Page);
        LynConfig? c = null;
        string named = Stderr(() => { LynConfig.Load(dir); c = LynConfig.Load(dir); });
        AssertEqual(1, named.Trim().Split('\n').Length, "one line, once: " + named);
        foreach (string part in new[] { "\"name\" must be text", "\"pages\" must be text or false", "\"components\" must be text", "\"public\" must be text", "\"cache\" must be text", "\"navigation\" must be text", "\"database\" must be text",
            "\"migrations\" must be text", "\"port\" must be a number", "\"dev\" must be true or false", "\"hsts\" must be true, false or a number", "\"studio_hosts\" must be a list of texts", "\"trusted_proxies\" must be a list of texts", "(ignored: the default is used)" })
            AssertContains(named, part);
        foreach (string left in new[] { "future", "csrf" }) AssertFalse(named.Contains(left), left + " isn't named");
        Same(List(null, Path.Combine(c!.Root, "ui"), Path.Combine(c.Root, "ui", "pages"), Path.Combine(c.Root, "public"), Path.Combine(c.Root, ".lyn-cache"), "spa", null, 8080, true, List("10.0.0.1")),
            List(c.Name, c.UiDir, c.PagesDir(), c.PublicDir, c.CacheDir, c.Navigation, c.Database, c.Port, c.Dev, c.TrustedProxies), "defaults for wrong types");

        string one = App("lyn.json", "{\"port\":70000,\"name\":\"Shop\",\"navigation\":\"mpa\",\"pages\":\"ui/screens\"}");
        c = LynConfig.Load(one);
        Same(List("Shop", "mpa", Path.Combine(c.Root, "ui", "screens"), 8080), List(c.Name, c.Navigation, c.PagesDir(), c.Port), "one wrong key doesn't cost the others");
        Failed("\"port\" must be a number", "check", one);
        AssertContains(Cli("check", one).Err, "lyn.json:1:1");
        AssertEqual(1, Cli("cache", one).Code, "lyncs cache fails too");
        foreach (var (key, said) in new[]
        {
            ("studo", "\"studo\" isn't a setting: did you mean \"studio\"?"), ("studioHosts", "\"studioHosts\" isn't a setting: did you mean \"studio_hosts\"?"), ("bootstap", "\"bootstap\" isn't a setting: did you mean \"bootstrap\"?"),
            ("pubic", "\"pubic\" isn't a setting: did you mean \"public\"?"), ("theme", null), ("x", null), ("description", null), ("version", null), ("$schema", null), ("studio", null), (new string('s', 4000), null)
        }) AssertEqual(said is null ? null : "lyn.json: " + said, LynConfig.Load(App("lyn.json", $"{{\"{key}\":false}}")).MisspelledNotice(), key);
        string typo = App("lyn.json", "{\"studo\":false}"), said_ = StudioActivityTests.Said(() => { LynConfig.Load(typo); LynConfig.Load(typo); });
        AssertEqual("[lyn] lyn.json: \"studo\" isn't a setting: did you mean \"studio\"?", said_.Trim(), "said once, when the app is loaded");
        AssertContains(LynConfig.Load(App("lyn.json", "{\"navigation\":\"fast\"}")).WrongTypesNotice()!, "\"navigation\" must be \"spa\" or \"mpa\"");

        const string setup = "using Lyn.Http;\npublic static class LynStartup { public static void Configure(LynApp app) { } }";
        foreach (string wrong in new[] { "\"sources\":7", "\"sources\":\" \"", "\"sources\":[\"ui\",5]", "\"sources\":[7,null,\"\"]", "\"sources\":{\"\":\"\"}" })
            Stops(App("lyn.json", "{" + wrong + "}", "ui/pages/index.lyncs", Page), "\"sources\" must be an object or a list of folder names");
        foreach (string wrong in new[] { "9", "[\"app/LynStartup.cs\"]", "true", "{}" })
            Stops(App("lyn.json", $"{{\"bootstrap\":{wrong}}}", "ui/pages/index.lyncs", Page, "app/LynStartup.cs", setup), "\"bootstrap\" must be text");

        // As Windows editors write it: a BOM and \r\n
        string windows = App("lyn.json", "\uFEFF{\r\n  \"name\": \"Shop\",\r\n  \"port\": 9001\r\n}\r\n",
            "ui/pages/index.lyncs", "\uFEFFpublic LynNode Home() {\r\n    int n = state(0);\r\n    return (\r\n        <p>\r\n            lines\r\n            <button onClick={() => { n++; }}>{n}</button>\r\n        </p>\r\n    );\r\n}\r\n",
            "app/LynStartup.cs", setup.Replace("\n", "\r\n"));
        Same(List("Shop", 9001), List(LynConfig.Load(windows).Name, LynConfig.Load(windows).Port), "a BOM and \\r\\n");
        InApp(windows, t => t.Get("/").AssertOk().AssertSee("lines"));
    }

    private static void EnvFile()
    {
        string[] text = { "\uFEFFAPP_KEY=\"k#1\"", "# a comment", "", "export REGION = eu ", "QUOTED='a \"b\" $c'", "ESCAPED=\"a\\tb\\nc\\\"d\"", "PLAIN=va=lue # note", "EMPTY=", "=nothing", "no equals sign", "UNICODE=ü ☕", "PATH=/not/this/one" };
        foreach (string end in new[] { "\n", "\r\n" })
        {
            LynConfig.Load(App(".env", string.Join(end, text) + end));
            foreach (var (key, value) in new[] { ("APP_KEY", "k#1"), ("REGION", "eu"), ("QUOTED", "a \"b\" $c"), ("ESCAPED", "a\tb\nc\"d"), ("PLAIN", "va=lue"), ("UNICODE", "ü ☕"), ("PATH", Environment.GetEnvironmentVariable("PATH")!) })
                AssertEqual<string?>(value, LynEnv.Get(key), key);
            LynReset.All();
        }
        string live = App(".env", "APP_ENV=production\nAPP_KEY=0123456789abcdef0123456789abcdef\n", "lyn.json", "{\"dev\":true,\"studio\":true}", "ui/pages/index.lyncs", Page);
        InApp(live, t =>
        {
            t.Get("/").AssertOk().AssertDontSee("lyn-hmr");
            foreach (string path in new[] { "/_lyn/studio", "/_lyn/studio/api/overview", "/_lyn/admin", "/_lyn/hmr" }) AssertEqual(404, Call(_app, "GET", path, new() { ["Host"] = "localhost" }).Status, path + " in production");
            AssertEqual(404, Call(_app, "POST", "/_lyn/studio/api/db/query", new() { ["Host"] = "localhost", ["X-Lyn-Studio"] = "1" }, Map(("sql", "SELECT 1"))).Status);
        });
    }

    private static void Generators()
    {
        string dir = App("lyn.json", "{\"pages\":\"ui/screens\",\"components\":\"ui/parts\",\"migrations\":\"db/changes\"}");
        foreach (var (cmd, name, file) in new[] { ("make:page", "users/[id]", "ui/screens/users/[id].lyncs"), ("make:page", "/Blog/[...slug]/", "ui/screens/blog/[...slug].lyncs"), ("make:page", "404", "ui/screens/404.lyncs"),
            ("make:component", "UserCard", "ui/parts/UserCard.lyncs"), ("make:component", "badge", "ui/parts/Badge.lyncs"), ("make:job", "SendReport", "app/Jobs/SendReportJob.cs"), ("make:model", "Person", "app/Models/Person.cs") })
        {
            string path = Path.Combine(dir, file.Replace('/', Path.DirectorySeparatorChar));
            AssertContains(Done(cmd, name, dir).Out, path);
            string text = File.ReadAllText(path);
            Failed("exists (pass --force", cmd, name, dir);
            AssertEqual(text, File.ReadAllText(path), file + " isn't overwritten");
            Done(cmd, name, dir, "--force");
        }
        foreach (string name in new[] { "create_notes", "AddDoneToNotes", "tidy up" }) Done("make:migration", name, dir);
        var stamps = Directory.GetFiles(Path.Combine(dir, "db", "changes")).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Same(List("create_notes", "add_done_to_notes", "tidy_up"), stamps.Select(f => Regex.Match(f!, @"\AM\d{4}_\d\d_\d\d_\d{6}_(.+)\.cs\z").Groups[1].Value), "in the migrations folder, in the order they were made");
        foreach (string[] bad in new[] { new[] { "make:page", "../x" }, new[] { "make:page", "/" }, new[] { "make:page", "a b" }, new[] { "make:component", "../X" }, new[] { "make:component", "1x" }, new[] { "make:job", "..." },
            new[] { "make:migration", "☕" }, new[] { "make:model", "9" }, new[] { "make:model", "Ok", "--fields=a:blob" } })
            AssertEqual(1, Cli(bad.Take(2).Append(dir).Concat(bad.Skip(2)).ToArray()).Code, string.Join(' ', bad) + " is refused");
        foreach (string cmd in new[] { "make:page", "make:component", "make:job", "make:model", "make:migration", "make:crud", "ui:add", "ui:install" }) Failed("Usage: lyncs " + cmd, cmd);
        AssertContains(Done("check", dir).Out, "OK: 5 source files", "everything generated compiles");
        LynReset.All();
        InApp(dir, t =>
        {
            t.Get("/users/7").AssertOk().AssertSee("id: 7");
            LynDb.Connect(Path.Combine(dir, "test.sqlite"));
            new LynDb.Migrator().AddFrom(_app.Project).Up();
            Same(List("id", "created_at", "updated_at", "done"), LynDb.Connection().Columns("notes"), "the migrations run");
        });
    }

    private static void MakeCrud()
    {
        string dir = App("lyn.json", "{\"database\":\"app.sqlite\"}");
        var r = Done("make:crud", "Book", dir, "--fields=title:string,price:float,mail:email,copies:int:nullable");
        AssertContains(r.Out, Path.Combine(dir, "ui", "pages", "books.lyncs") + "  (/books: title, price, mail, copies)");
        AssertContains(r.Out, "_create_books.cs");
        LynReset.All();
        AssertContains(Done("migrate", dir).Out, "_create_books");
        Same(List("id", "title", "price", "mail", "copies", "created_at", "updated_at"), LynDb.Connection().Columns("books"), "the table");
        LynDb.Connection().Execute("CREATE TABLE stories (id INTEGER PRIMARY KEY, title VARCHAR(80) NOT NULL, words INTEGER, live BOOLEAN NOT NULL, \"odd name\" TEXT, created_at TEXT, updated_at TEXT);");
        LynReset.All();
        Failed("already exists", "make:crud", "Book", dir);
        Done("make:crud", "Book", dir, "--virtual", "--auth", "--force");
        string page = File.ReadAllText(Path.Combine(dir, "ui", "pages", "books.lyncs"));
        AssertContains(page, "[Auth]");
        AssertContains(page, "onScroll");
        foreach (string name in new[] { "123", "☕", "../" }) Failed("Invalid model name", "make:crud", name, dir);
        foreach (string fields in new[] { "id:int", "a b:string", "ok:blob", "created_at" }) AssertEqual(1, Cli("make:crud", "Cat", dir, "--fields=" + fields).Code, fields + " is refused");
        AssertFalse(File.Exists(Path.Combine(dir, "ui", "pages", "cats.lyncs")), "and nothing written");
        r = Done("make:crud", "Story", dir, "--public");
        AssertFalse(r.Out.Contains("create_stories"), "the table is there: no migration");
        LynReset.All();
        InApp(dir, t =>
        {
            var made = t.Rpc("createStory", Map(("title", "Ünï ☕ </script>"), ("words", 9), ("live", true))).AssertOk().Json();
            AssertEqual("Ünï ☕ </script>", Value(made, "result", "title"));
            t.Rpc("createStory", Map(("title", "x"), ("words", "many"), ("live", true))).AssertStatus(422);
            string body = t.Get("/stories").AssertOk().Body;
            AssertTrue(body.Contains("Ünï ☕") && !body.Contains("☕ </script>"), "a value can't end the page's script");
            AssertTrue(t.Get("/books").Status is 302 or 303 or 401 or 403, "--auth: only for people who signed in");
        });
        Failed("There is no lyn.json in", "make:crud", "X", Temp());
    }

    private static void CrudKeepsNumbers()
    {
        const long low = 9007199254740992, high = low + 1; // (a browser takes both for the first)
        string dir = App("lyn.json", "{\"database\":\"app.sqlite\"}");
        LynDb.Connect(Path.Combine(dir, "app.sqlite"));
        var db = LynDb.Connection();
        db.Execute("CREATE TABLE \"order\" (id INTEGER PRIMARY KEY, name TEXT NOT NULL, stamp BIGINT, n INTEGER);");
        db.Execute($"INSERT INTO \"order\" VALUES ({low}, 'low', {high}, 7), ({high}, 'high', {high}, 7), (3, 'small', {long.MinValue}, 7);");
        db.Execute("CREATE TABLE tag (id TEXT PRIMARY KEY, name TEXT NOT NULL);");
        foreach (string t in new[] { "order", "tag" })
        {
            db.Execute($"CREATE TRIGGER {t}_ghosts BEFORE INSERT ON \"{t}\" WHEN NEW.name = 'ghost' BEGIN SELECT RAISE(IGNORE); END;");
            db.Execute($"CREATE TRIGGER {t}_stays BEFORE UPDATE ON \"{t}\" WHEN NEW.name = 'ghost' BEGIN SELECT RAISE(IGNORE); END;");
            db.Execute($"CREATE TRIGGER {t}_kept BEFORE DELETE ON \"{t}\" WHEN OLD.name = 'kept' BEGIN SELECT RAISE(IGNORE); END;");
        }
        LynReset.All();
        Done("make:crud", "order", dir, "--public");
        LynReset.All();
        Done("make:crud", "tag", dir, "--virtual", "--public");
        LynReset.All();
        InApp(dir, t =>
        {
            List<Dictionary<string, object?>> Rows() => ((List<object?>)Value(t.Rpc("listOrder").AssertOk().Json(), "result", "items")!).Cast<Dictionary<string, object?>>().ToList();
            string Names() => string.Join(",", Rows().Select(r => r["name"]));
            Dictionary<string, object?> Shown(string name) => Map(("id", high.ToString()), ("name", name), ("stamp", high.ToString()), ("n", 7));
            AssertEqual(LynJson.Stringify(Shown("high")), LynJson.Stringify(Rows()[0]), "texts where a browser would round");
            AssertTrue(Rows()[2] is var small && small["id"] is long or int && (string?)small["stamp"] == long.MinValue.ToString(), "a small id stays a number");
            string page = t.Get("/order").AssertOk().Body;
            AssertContains(page, $"\"id\":\"{high}\"");
            AssertFalse(Regex.IsMatch(page, $@"[:\[]{high}\b"), "no number in the page that a browser rounds");

            // Saved as it was shown it is as it was; and it is that row
            AssertEqual(LynJson.Stringify(Shown("high")), LynJson.Stringify(Value(t.Rpc("updateOrderRow", high.ToString(), Shown("high")).AssertOk().Json(), "result")));
            AssertEqual((long?)high, LynDb.Table("order").Find(high)!["stamp"] as long?);
            t.Rpc("updateOrderRow", high.ToString(), Shown("changed")).AssertOk();
            AssertEqual("changed,low,small", Names());
            t.Rpc("deleteOrderRow", high.ToString()).AssertOk();
            AssertEqual("low,small", Names(), "the row next to it stays");
            t.Rpc("updateOrderRow", 3, Shown("three")).AssertOk(); // by number, too

            // Said only when it happened
            void Refused(int status, string why, string fn, params object?[] args) => AssertEqual(why, Value(t.Rpc(fn, args).AssertStatus(status).Json(), "error"));
            Refused(404, "This row is gone, or the database keeps it", "deleteOrderRow", high.ToString());
            Refused(404, "This row is gone", "updateOrderRow", high.ToString(), Shown("x"));
            Refused(422, "The database didn't take this row", "createOrderRow", Shown("ghost"));
            Refused(422, "The database didn't take this change", "updateOrderRow", "3", Shown("ghost"));
            t.Rpc("updateOrderRow", "3", Shown("kept")).AssertOk();
            Refused(404, "This row is gone, or the database keeps it", "deleteOrderRow", "3");
            AssertEqual("low,kept", Names());
            AssertEqual((low + 1).ToString(), Value(t.Rpc("createOrderRow", Shown("new")).AssertOk().Json(), "result", "id"));
            // An id that is a text
            string id = (string)Value(t.Rpc("createTagRow", Map(("name", "a"))).AssertOk().Json(), "result", "id")!;
            Refused(422, "The database didn't take this row", "createTagRow", Map(("name", "ghost")));
            t.Rpc("deleteTagRow", id).AssertOk();
        });
        // Written again while the app has the page
        LynReset.All();
        Done("make:crud", "order", dir, "--fields=name:string", "--force", "--public");
        LynReset.All();
        InApp(dir, t => AssertContains(t.Rpc("listOrder").AssertOk().Body, $"{{\"id\":\"{high}\",\"name\":\"new\"}}"));

        AssertEqual("""{"a":"18446744073709551615","b":"-9007199254740992","c":9007199254740991,"d":"9007199254740993","e":0.5,"f":null}""", LynJson.Stringify(LynJson.Exact(new[]
        {
            Map(("a", ulong.MaxValue), ("b", -low), ("c", low - 1), ("d", (decimal)high), ("e", 0.5m), ("f", null))
        })[0]));
    }

    private static void Migrate()
    {
        Failed("No database: set \"database\" in lyn.json", "migrate", App("lyn.json", "{}", "ui/pages/index.lyncs", Page));
        string dir = App("lyn.json", "{\"database\":\"app.sqlite\"}", "database/migrations/M1_a.cs", Migration("M1_a", "a"), "database/migrations/M2_b.cs", Migration("M2_b", "b"));
        Ran Run(params string[] args) { LynReset.All(); return Done(args.Append(dir).ToArray()); }
        AssertEqual("Migrated: M1_a, M2_b", Run("migrate").Out.Trim());
        AssertEqual("Nothing to migrate.", Run("migrate").Out.Trim(), "a second time");
        Write(dir, "database/migrations/M3_c.cs", Migration("M3_c", "c"));
        AssertContains(Run("migrate:status").Out, "[pending] M3_c");
        Run("migrate");
        AssertEqual("Rolled back: M3_c", Run("migrate:rollback").Out.Trim(), "the last batch");
        AssertEqual("Rolled back: M2_b, M1_a", Run("migrate:rollback").Out.Trim(), "the batch before it");
        AssertEqual("Nothing to roll back.", Run("migrate:rollback").Out.Trim());
        Run("migrate");
        AssertEqual("Rolled back: M3_c", Run("migrate:rollback", "--step=1").Out.Trim());
        foreach (string bad in new[] { "--step=0", "--step=-1", "--step=x" }) Failed("--step takes a number", "migrate:rollback", dir, bad);
        Failed("--step needs a value", "migrate:rollback", dir, "--step");
        LynReset.All();

        // One that fails leaves nothing behind, says why, and runs again when it is right
        Write(dir, "database/migrations/M4_d.cs", "using Lyn.Db;\npublic sealed class M4_d : LynDb.IMigration { public void Up(LynDb.Conn db) { db.Execute(\"CREATE TABLE half (id INTEGER)\"); db.Execute(\"CREATE TABLE a (id INTEGER)\"); } public void Down(LynDb.Conn db) { } }");
        Failed("a already exists", "migrate", dir);
        AssertTrue(LynDb.HasTable("c") && !LynDb.HasTable("half"), "the ones before it stay, and nothing of it");
        Write(dir, "database/migrations/M4_d.cs", Migration("M4_d", "d"));
        AssertEqual("Migrated: M4_d", Run("migrate").Out.Trim());
        // The class of one that ran is gone: nothing knows how to undo it
        File.Delete(Path.Combine(dir, "database", "migrations", "M4_d.cs"));
        LynReset.All();
        Failed("Can't roll back M4_d", "migrate:rollback", dir);
    }

    private static void UiCommands()
    {
        const string card = "public LynNode Card(string title) { return (<b>{title}</b>); }", commit = "0123456789abcdef0123456789abcdef01234567";
        string dir = App("lyn.json", "{\"components\":\"ui/parts\"}");
        var asked = new List<string>();
        RemoteRegistry.SetFetcher(url =>
        {
            asked.Add(url);
            if (url.Contains("/commits/")) return new RemoteRegistry.Answer(200, $"{{\"sha\":\"{commit}\"}}");
            return url.EndsWith("/components/Card.lyncs", StringComparison.Ordinal) ? new RemoteRegistry.Answer(200, card) : new RemoteRegistry.Answer(404, "");
        });
        try
        {
            var r = Done("ui:add", "acme/ui:components/Card.lyncs", dir, "--branch=next");
            AssertContains(r.Out, "from acme/ui at commit " + commit);
            AssertTrue(asked[0].EndsWith("/commits/next", StringComparison.Ordinal) && asked[1].Contains(commit), "the branch's commit, then the file at it");
            AssertEqual(card, File.ReadAllText(Path.Combine(dir, "ui", "parts", "Card.lyncs")));
            AssertTrue(File.Exists(Path.Combine(dir, RemoteRegistry.LockFile)));
            Failed("already", "ui:add", "acme/ui:components/Card.lyncs", dir);
            Failed("404", "ui:add", "acme/ui:components/Nope.lyncs", dir);
            Failed("Only .lyncs, .lcs or .lyn-ui.json", "ui:add", "acme/ui:../../etc/passwd", dir);
            AssertEqual(1, Cli("ui:add", "not a repo:x.lyncs", dir).Code);
        }
        finally { RemoteRegistry.SetFetcher(null); }

        AssertContains(Done("ui:list").Out, "DataTable");
        Done("ui:add", "datatable", dir);
        Failed("exists", "ui:add", "DataTable", dir);
        Failed("Unknown UI component", "ui:add", "Nope", dir);
        // What was broken before doesn't keep a component out; what would break the app does
        string ill = App("lyn.json", "{}", "ui/pages/index.lyncs", "public LynNode Home() { return <p>{nope}</p>; }");
        Done("ui:add", "datatable", ill);
        AssertTrue(File.Exists(Path.Combine(ill, "ui", "components", "DataTable.lyncs")));
        Failed(Path.Combine("ui", "pages", "index.lyncs") + ":1:", "cache", ill); // (every command says where the mistake is)
        string bundle = Path.Combine(Temp(), "out", "card.lyn-ui.json");
        Done("ui:export", "Card", dir, "--out=" + bundle, "--name=Tile", "--version=2.1.0", "--author=Ada", "--description=A card", "--tags=a, b");
        var b = LynJson.ParseObject(File.ReadAllText(bundle));
        Same(Map(("name", "Tile"), ("version", "2.1.0"), ("author", "Ada"), ("description", "A card"), ("tags", List("a", "b")), ("source", card)), Pick(b, "name", "version", "author", "description", "tags", "source"), "the bundle");
        Failed("Component file not found", "ui:export", "Nope", dir);
        string other = App("lyn.json", "{}");
        AssertContains(Done("ui:install", bundle, other).Out, "Installed 1 component");
        AssertEqual(card, File.ReadAllText(Path.Combine(other, "ui", "components", "Tile.lyncs")));
        string all = Path.Combine(Temp(), "all.json");
        Done("ui:export", all, dir);
        string third = App("lyn.json", "{}");
        AssertContains(Done("ui:install", all, third).Out, "Installed 2 component");
        Failed("Invalid .lyn-ui.json", "ui:install", Path.Combine(App("x.json", "{"), "x.json"), third);
    }

    private static void LinkedFolders()
    {
        string dir = App("lyn.json", "{}", "ui/pages/index.lyncs", "public LynNode Home() { return <p>hi</p>; }"), shared = App("Card.lyncs", "public LynNode Card() { return <b>c</b>; }");
        string ui = Path.Combine(dir, "ui");
        foreach (var (name, target) in new[] { ("up", ".."), ("self", "."), ("pages/back", "../../ui"), ("shared", shared), ("again", shared) }) Directory.CreateSymbolicLink(Path.Combine(ui, name), target);
        var files = LynConfig.Load(dir).SourceFiles();
        AssertEqual(2, files.Count, string.Join(", ", files));
        AssertTrue(files.Any(f => f.EndsWith("Card.lyncs", StringComparison.Ordinal)), "a folder that apps share");
        AssertContains(Done("check", dir).Out, "OK: 2 source files");
    }

    internal static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    /// <summary>lyncs serve in a thread of this process until <paramref name="use"/> is done.</summary>
    internal static void Serving(string[] args, Action<int, string> use)
    {
        int port = FreePort();
        var text = new StringWriter();
        var said = TextWriter.Synchronized(text);
        var server = new Thread(() => LynCli.Run(args.Append("--port=" + port).ToArray(), said, said)) { IsBackground = true };
        server.Start();
        for (int i = 0; i < 1200 && server.IsAlive && !text.ToString().Contains("Health:"); i++) Thread.Sleep(25);
        AssertContains(text.ToString(), "Health:");
        try { use(port, text.ToString()); }
        finally
        {
            server.Interrupt();
            AssertTrue(server.Join(10000), "the server stops");
            LynReset.All();
        }
    }

    private static void Serve()
    {
        int port = FreePort();
        string dir = App("lyn.json", $"{{\"port\":{port}}}", "ui/pages/index.lyncs", Page);
        var text = new StringWriter();
        var said = TextWriter.Synchronized(text);
        var server = new Thread(() => LynCli.Run(new[] { "serve", dir }, said, said)) { IsBackground = true };
        server.Start();
        for (int i = 0; i < 1200 && server.IsAlive && !text.ToString().Contains("Health:"); i++) Thread.Sleep(25);
        try
        {
            AssertContains(text.ToString(), $"http://127.0.0.1:{port}/_lyn/studio");
            using var http = new HttpClient();
            string body = http.GetStringAsync($"http://127.0.0.1:{port}/").GetAwaiter().GetResult();
            AssertContains(body, "home");
            AssertContains(body, "lyn-hmr");
            Failed($"Can't listen on 127.0.0.1:{port}", "serve", dir);
            AssertContains(Failed("another program", "serve", dir, "--port", port.ToString()).Err, "--port=" + (port + 1));
        }
        finally
        {
            server.Interrupt();
            AssertTrue(server.Join(10000), "the server stops");
        }
        foreach (string bad in new[] { "--port=abc", "--port=70000", "--port=-5", "--split-port=x" }) Failed("is not a port", "serve", dir, bad);
    }

    private static void ServeKeepsGuard()
    {
        // An [Admin] function made serve replace the console of the startup class, guard and all
        string dir = App("lyn.json", "{\"name\":\"Shop\"}", "ui/pages/index.lyncs", Page + "\n\n[Admin]\npublic string tidyUp() { return \"done\"; }\n",
            "app/LynStartup.cs", "using Lyn.Admin;\nusing Lyn.Http;\npublic static class LynStartup { public static void Configure(LynApp app) => app.Admin(new AdminPanel.Config { Title = \"Ours\", Guard = r => r.Header(\"X-Key\") == \"let me in\" }); }");
        foreach (string[] args in new[] { new[] { "serve", dir }, new[] { "serve", dir, "--admin" } })
            Serving(args, (port, _) =>
            {
                using var http = new HttpClient();
                HttpResponseMessage Ask(string? key)
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/_lyn/admin/api/schema");
                    req.Headers.Add("X-Lyn-Admin", "1");
                    if (key is not null) req.Headers.Add("X-Key", key);
                    return http.SendAsync(req).GetAwaiter().GetResult();
                }
                AssertTrue((int)Ask(null).StatusCode is 401 or 403, "refused by the app's guard");
                var ok = Ask("let me in");
                AssertEqual(200, (int)ok.StatusCode);
                AssertContains(ok.Content.ReadAsStringAsync().GetAwaiter().GetResult(), "\"title\":\"Ours\"");
            });
    }

    private static void HelpAndDocs()
    {
        var commands = Commands.All.Select(c => c.Name).ToList();
        string help = Done("help").Out, docs = File.ReadAllText(Path.Combine(RepoRoot, "docs/cli.md"));
        foreach (string command in commands)
        {
            string group = command.Split(':')[0];
            AssertTrue(help.Contains("  " + command) || (command.Contains(':') && Regex.IsMatch(help, $@"\b{group}:?[\w:|\[\]= -]*\b{command.Split(':')[1]}\b")) || Regex.IsMatch(help, $@"/ {command}\b"), "help says " + command);
            AssertContains(docs, "`lyncs " + command, "docs/cli.md says " + command);
        }
        var unknown = Cli("migrat");
        AssertTrue(unknown.Code == 1 && unknown.Err.Contains("Unknown command: migrat") && unknown.Err.Contains("migrate:rollback"), "a mistyped command: " + unknown.Err);

        string dir = Temp("my-app");
        Done("new", dir);
        string layout = File.ReadAllText(Path.Combine(RepoRoot, "docs/project-structure.md"));
        string json = Regex.Match(layout, "```json\n(.*?)```", RegexOptions.Singleline).Groups[1].Value;
        Same(LynJson.Parse(json), LynJson.Parse(File.ReadAllText(Path.Combine(dir, "lyn.json"))), "the lyn.json of the docs");
        foreach (string f in FilesOf(dir)) AssertContains(layout, Path.GetFileName(f) is ".gitkeep" or "layout.lyncs" or "not_found.lyncs" or "index.lyncs" ? Path.GetFileName(f).Split('.')[0] : Path.GetFileName(f), "the docs name " + f);
        string code = Regex.Match(layout, "```csharp\n(.*?)```", RegexOptions.Singleline).Groups[1].Value;
        var app = LynApp.FromDir(App("app/LynStartup.cs", code, "ui/pages/index.lyncs", Page));
        AssertTrue(app.RunStartup(), "the startup class of the docs runs");
        app.Project.Dispose();

        // The examples have the same keys, and nothing by its old name
        foreach (string example in Directory.GetDirectories(Path.Combine(RepoRoot, "examples")))
        {
            var cfg = LynConfig.Load(example);
            AssertTrue(cfg.OldNamesNotice() is null && cfg.WrongTypesNotice() is null && cfg.MisspelledNotice() is null && cfg.Name is { Length: > 0 }, example);
            Same(LynJson.ParseObject(json).Keys.Except(new[] { "bootstrap", "database" }), LynJson.ParseObject(File.ReadAllText(Path.Combine(example, "lyn.json"))).Keys, example);
        }
    }

    private static void ClearAndCompile()
    {
        foreach (string cache in new[] { ".", "", ".." })
        {
            string dir = App("lyn.json", $"{{\"cache\":\"{cache}\"}}", "ui/pages/index.lyncs", Page);
            if (cache == "") Done("clear", dir); // blank: the default
            else Failed("nothing was deleted", "clear", dir);
            AssertTrue(File.Exists(Path.Combine(dir, "lyn.json")), $"\"cache\": \"{cache}\"");
        }
        string shop = App("lyn.json", "{\"sources\":[\"web\",\"api\"]}", "api/greet.lyncs", "public string greet() { return \"hi\"; }",
            "web/pages/index.lyncs", "public LynNode Home() { string a = state(\"\"); return (<button onClick={() => { a = greet(); }}>{a}</button>); }");
        AssertContains(Done("compile", Path.Combine(shop, "web", "pages", "index.lyncs"), "--js").Out, "\"greet\"");
    }
}
