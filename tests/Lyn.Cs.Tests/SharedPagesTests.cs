using System.Diagnostics;
using System.Text.RegularExpressions;
using Lyn;
using Lyn.Admin;
using Lyn.Auth;
using Lyn.Cache;
using Lyn.Db;
using Lyn.Http;
using Lyn.Json;
using Lyn.Mail;
using Lyn.Queue;
using Lyn.Runtime;
using Lyn.Schedule;
using Lyn.Service;
using Lyn.Testing;
using Lyn.Ui;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.TestRunner;
using Activity = Lyn.Studio.Activity;
using Fields = System.Collections.Generic.Dictionary<string, object?>;

namespace Lyn.Cs.Tests;

/// <summary>
/// The pages of Studio and the Admin Console with what Lyn C# really answers, for an app with something in every section and
/// for one with nothing. The scripts in test/pages are lyn-php's, unchanged (its tests/js): smoke.js opens every view,
/// pages.js, access.js and activity.js use them as a person does. They run in the small DOM of dom.js; the cases of
/// activity.js once more in jsdom, which reads and writes HTML as a browser does (npm ci --ignore-scripts; CI has it).
/// </summary>
public static class SharedPagesTests
{
    private static readonly string Scripts = Path.Combine(RepoRoot, "test", "pages"), Pages = Path.Combine(RepoRoot, "src", "Lyn.Cs", "Studio", "Resources", "ui");
    private const string Commit = "a1b2c3d4a1b2c3d4a1b2c3d4a1b2c3d4a1b2c3d4", Badge = "components/Feedback/StatusBadge";

    public static void Run()
    {
        Fields? full = null;
        string answers = MakeTempDir("lyncs_pages_");
        Suite("Studio and the Admin Console in a DOM", () =>
        {
            ATest("every view of an app with nothing: no database, an empty one; reading writes nothing", () =>
            {
                Smoke(Path.Combine(answers, "nothing.json"), OfNothing(null), 18);
                string empty = Path.Combine(answers, "empty.sqlite");
                File.WriteAllText(empty, "");
                Smoke(Path.Combine(answers, "empty.json"), OfNothing(empty), 18);
                AssertEqual(0L, new FileInfo(empty).Length, "reading everything wrote nothing to the database");
                AssertEqual(3, Directory.GetFileSystemEntries(answers).Length, "nor beside it");
            });
            ATest("every view of an app with something in each section", () =>
            {
                full = Answers();
                Smoke(Path.Combine(answers, "answers.json"), full, 60);
                AssertNotContains(LynJson.Stringify(full), "S3cr", "no answer has the password");
            });
            ATest("the pages as a person uses them (lyn-php's cases)", () =>
            {
                string like = Path.Combine(answers, "like.json");
                File.WriteAllText(like, LynJson.Stringify(AsPhpHasIt(full!)));
                var activity = Cases("activity.js");
                Use(like, null, activity.Concat(Cases("pages.js")).Concat(Cases("access.js")));
                if (Directory.Exists(Path.Combine(RepoRoot, "node_modules", "jsdom"))) Use(like, "activity", activity);
                else
                {
                    AssertTrue(Environment.GetEnvironmentVariable("CI") is null or "", "CI has jsdom (npm ci --ignore-scripts)");
                    Console.Error.WriteLine("[SharedPagesTests] without jsdom: npm ci --ignore-scripts");
                }
            });
            ATest("smoke.js does find what is wrong", () =>
            {
                var broken = (Fields)Copy(full)!;
                ((Fields)broken["studio"]!).Remove("mail");
                string file = Path.Combine(answers, "broken.json");
                File.WriteAllText(file, LynJson.Stringify(broken));
                var (code, said) = Node(null, "smoke.js", file, Pages);
                AssertTrue(code == 1 && said.Contains("studio activity/mail: there is no answer for mail"), said);
            });
        });
    }

    private static void ATest(string name, Action body) => Test(name, () =>
    {
        LynReset.All();
        try { body(); }
        finally { RemoteRegistry.SetFetcher(null); LynReset.All(); }
    });

    // ------------------------------------------------------------------------------------------------ The scripts

    private static (int Code, string Said) Node(string? dom, string script, params string[] args)
    {
        var psi = new ProcessStartInfo("node");
        foreach (string a in args.Prepend(Path.Combine(Scripts, script))) psi.ArgumentList.Add(a);
        if (dom is not null) psi.Environment["LYN_TEST_DOM"] = dom;
        var r = Lyn.Util.ChildProcess.Run(psi, null, TimeSpan.FromMinutes(3));
        return (r.ExitCode, r.Stdout + r.Stderr);
    }

    private static void Smoke(string file, Fields answers, int atLeast)
    {
        File.WriteAllText(file, LynJson.Stringify(answers));
        var (code, said) = Node(null, "smoke.js", file, Pages);
        AssertTrue(code == 0 && said.Contains(" views, nothing wrong"), Path.GetFileName(file) + ": " + said);
        AssertTrue(int.Parse(said.Trim().Split(' ')[0]) >= atLeast, "it opened them: " + said);
    }

    private static List<string> Cases(string script)
    {
        var names = Regex.Matches(File.ReadAllText(Path.Combine(Scripts, script)), @"(?m)^ {2,4}async (\w+)\(\) \{$").Select(m => m.Groups[1].Value).ToList();
        AssertTrue(names.Count > 10, script + " has cases");
        return names;
    }

    private static void Use(string answers, string? only, IEnumerable<string> names)
    {
        var (_, said) = only is null ? Node(null, "pages.js", Pages, answers) : Node("./jsdom.js", "pages.js", Pages, answers, only);
        var seen = new List<string>();
        var wrong = new List<string>();
        foreach (string line in said.Trim().Split('\n'))
        {
            Fields one;
            try { one = LynJson.ParseObject(line); }
            catch (Exception) { throw new InvalidOperationException("pages.js: " + said); }
            Assertions++;
            seen.Add((string)one["name"]!);
            if (one["ok"] is not true) wrong.Add($"{one["name"]}: {one.GetValueOrDefault("message")}");
        }
        AssertTrue(wrong.Count == 0, (only is null ? "in the small DOM" : "in jsdom") + ":\n" + string.Join('\n', wrong));
        Same(names.Order(StringComparer.Ordinal), seen.Order(StringComparer.Ordinal), "every case ran");
    }

    // ------------------------------------------------------------------------------------------------ The answers

    private static string _signedIn = "";

    private static Fields Ask(LynApp app, string side, string action, object? body = null, params string[] headers)
    {
        var h = With(new() { ["Host"] = "localhost:8080", [side == "studio" ? "X-Lyn-Studio" : "X-Lyn-Admin"] = "1", ["Sec-Fetch-Site"] = "same-origin", ["Content-Type"] = "application/json" }, headers);
        var res = Call(app, body is null ? "GET" : "POST", $"/_lyn/{side}/api/{action}", h, body);
        AssertEqual(200, res.Status, $"{action}: {res.Status} {res.Body()}");
        if (action == "dev-login") _signedIn = res.SetCookies[0].Split(';')[0];
        return LynJson.ParseObject(res.Body());
    }

    private static Fields OfNothing(string? database)
    {
        LynReset.All();
        var app = LynApp.FromDir(Project("lyn.json", """{"name":"Empty","sources":{"ui":""}}"""));
        try
        {
            if (database is not null) LynDb.Connect(database);
            RemoteRegistry.SetFetcher(url => url.EndsWith("/registry.json") ? new RemoteRegistry.Answer(200, "{\"components\":[]}") : GitHub(url));
            Fields studio = new(), admin = new();
            foreach (string a in new[] { "overview", "routes", "graph", "services", "middlewares", "impersonation", "db/connections", "db/tables", "migrations", "queue", "live", "schedules", "mail", "cache",
                "profiler", "ui/catalog", "ui/remote?repo=lynjsx/cs-components&branch=main", "diagnostics" }) studio[a] = Ask(app, "studio", a);
            foreach (string a in new[] { "schema", "docs", "rbac" }) admin[a] = Ask(app, "admin", a);
            return Map(("studio", studio), ("admin", admin));
        }
        finally { app.Project.Dispose(); LynReset.All(); }
    }

    /// <summary>What GitHub has: a library with one component, its demo, docs and picture.</summary>
    private static RemoteRegistry.Answer GitHub(string url)
    {
        if (url.StartsWith("https://api.github.com/repos/")) return new(200, $"{{\"sha\":\"{Commit}\"}}");
        foreach (var (end, body) in new[]
        {
            ("/registry.json", LynJson.Stringify(Map(("components", List(Map(("name", "StatusBadge"), ("version", "1.1.0"), ("category", "Feedback"), ("author", "Jane Dev"),
                ("website", "https://janedev.example"), ("contributedAt", "2026-12-10"), ("description", "A small pill"), ("tags", List("badge", "status")), ("file", Badge + "/component/StatusBadge.lyncs"),
                ("demo", Badge + "/demo/Demo.lyncs"), ("docs", Badge + "/docs/README.md"), ("faq", Badge + "/faq/FAQ.md"), ("image", Badge + "/preview.png"))))))),
            ("/component/StatusBadge.lyncs", "public LynNode StatusBadge(string label) { return (<span>{label}</span>); }\n"),
            ("/demo/Demo.lyncs", "// (the cases look for this: function Demo)\npublic LynNode Demo() { return (<StatusBadge label=\"Online\" />); }\n"),
            ("/docs/README.md", "# StatusBadge\n\nA **pill**.\n"),
            ("/faq/FAQ.md", "## Why?\n\nBecause.\n")
        }) if (url.EndsWith(end)) return new(200, body);
        return new(404, "404: Not Found");
    }

    private sealed class NoServer : LynMail.IDriver
    {
        public void Deliver(LynMail.Message msg) => throw new InvalidOperationException("smtp://app:S3cr/et@1@mail.example.com doesn't answer");
    }

    private static LynApp Shop()
    {
        // A job that waits, one that failed, one that says how far it is
        LynQueue.Define("fails", 1, (_, _) => throw new InvalidOperationException("No paper"));
        LynQueue.Define("counts", 1, (_, job) => { job.Progress(50, "Half"); return null; });
        LynQueue.Define("waits", 1, (_, _) => null);
        LynQueue.Dispatch("fails", Map(("n", 1)));
        LynQueue.Dispatch("counts", Map(("n", 2)));
        LynQueue.WorkAll();
        LynQueue.Dispatch("waits", Map(("n", 3)), 3600);

        var app = LynApp.FromDir(Project("lyn.json", """{"name":"Shop","sources":{"ui":""},"navigation":"mpa"}""",
            ".env", "APP_NAME=Shop\nAPP_KEY=0123456789abcdef0123456789abcdef\n",
            "app/LynStartup.cs", """
                using System.Collections.Generic;
                using Lyn;
                using Lyn.Http;
                public static class LynStartup
                {
                    public static void Configure(LynApp app)
                    {
                        AdminGroups.Group("Cards", "tasks", 1, "Every card");
                        AdminRegistry.Register("rebuild", "Maintenance", AdminType.Action, "Rebuild the index", (_, _) => new Dictionary<string, object?> { ["ok"] = true });
                        app.Use((req, next) => next(req));
                    }
                }
                """,
            "ui/pages/layout.lyncs", "public LynNode Layout(LynNode children) { List<string> cart = context(\"cart\", new List<string>()); return (<main><span>{len(cart)}</span>{children}</main>); }",
            "ui/pages/index.lyncs", "public LynNode Index() { List<string> cart = context(\"cart\", new List<string>()); return (<section><b>{len(cart)}</b><Card title=\"Cart\" count={2}><Add /></Card></section>); }",
            "ui/components/Card.lyncs", """
                public LynNode Card(string title, int count = 0, LynNode? children = null) {
                  return (<div permission="cards.view"><h2>{title}</h2>{children}</div>);
                }
                public LynNode Add() { return (<button onClick={() => { save_card("x"); }}>Add</button>); }
                [Auth("admin")]
                public string save_card(string title) { return title; }
                // (what the console calls, browser code can't)
                [Admin(Group = "Cards", Type = AdminType.Action, Title = "Save a card", Confirm = "Sure?", Danger = true)]
                public string keep_card(string title, int copies = 1) { return title + copies; }
                """,
            "ui/api/cards.lyncs", """
                [Admin(Group = "Cards", Type = AdminType.Table, Title = "All cards", Columns = new[] { "title", "n" })]
                [AdminField("status", Label = "Status", Type = "select", Options = new[] { "open=Open", "done=Done" }, Help = "Which ones", Placeholder = "any")]
                [Route("/api/cards")]
                [Auth]
                public Dict cards(string status = "open", int page = 1) { return dict("items", list(dict("id", 1, "title", "One", "n", 5), dict("id", 2, "title", "Two", "n", 7))); }
                [Admin(Group = "Cards", Type = AdminType.Import, Title = "Import cards", Columns = new[] { "title", "n" })]
                [Route("/api/cards/import", "POST")]
                public Dict import_cards(UploadedFile? file, bool dryRun = false) { return dict("imported", 0); }
                [Admin(Group = "Reports", Type = AdminType.Stats, Title = "Numbers", Icon = "chart", GroupOrder = 3)]
                public Dict card_numbers() { return dict("cards", 2, "open", true); }
                """,
            "database/migrations/M20261218093000_create_notes.cs", """
                using Lyn.Db;
                public sealed class M20261218093000_create_notes : LynDb.IMigration
                {
                    public void Up(LynDb.Conn db) => LynDb.Schema.Create(db, "notes", t => t.Id());
                    public void Down(LynDb.Conn db) => LynDb.Schema.DropIfExists(db, "notes");
                }
                """));
        app.RunStartup();
        LynDb.Connect(Path.Combine(app.Config.Root, "shop.sqlite"));
        LynDb.Connection().Execute("CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT, email TEXT, role TEXT, password TEXT)");
        int id = 0;
        foreach (var (name, role) in new[] { ("Ada", "admin"), ("Bob", "editor"), ("Cy", "viewer") })
            LynDb.Connection().Execute("INSERT INTO users (id, name, email, role, password) VALUES (?, ?, ?, ?, ?)", new object?[] { ++id, name, name.ToLowerInvariant() + "@example.com", role, "x" });
        LynAuth.DefineGate("admin", u => (u as Fields)?.GetValueOrDefault("role") as string == "admin");
        LynService.RegisterService("billing", "http://127.0.0.1:9", "a secret of more than thirty-two characters");
        LynCache.Put("cards.all", List(1, 2), 60);
        LynCache.Put("cards.kept", List(1));

        // Roles, a group and a permission of its own
        Permissions.SaveCustomPermission("cards.print", "Print cards", "Cards", "On paper");
        int editors = Convert.ToInt32(Permissions.CreateRole("Editors", null, "Who edit", new[] { "cards.view", "cards.print" })["id"]);
        Permissions.CreateUserGroup("Desk", null, "The desk", new[] { editors }, new[] { "2" });

        // Events, tasks that ran, failed and can't run, and mail
        var hub = app.Project.LiveHub;
        hub.Allow("orders", "orders:*");
        hub.Notify("orders", Map(("id", 1), ("note", "</script>")));
        hub.Notify("job:17");
        new Activity(app.Config.CacheDir).Renew();
        Activity.KeepIn(app.Config.CacheDir);
        LynSchedule.Cron("clean-up", "0 3 * * *", () => { });
        LynSchedule.Cron("report", "0 0 31 2 *", () => throw new InvalidOperationException("No space left"));
        LynSchedule.Cron("odd", "not a cron", () => { });
        foreach (var t in LynSchedule.Tasks().Take(2))
            try { LynSchedule.RunNow(t, null); } catch (InvalidOperationException) { /* that is its last run */ }
        LynMail.Use(new LynMail.ArrayDriver());
        LynMail.Send("ann@example.com", "Your order", "<h1>Hello</h1><p><a href=\"https://shop.example/reset?token=abc\">Choose a new password</a></p>", "It is on its way", "Shop <shop@example.com>");
        LynMail.Use(new NoServer());
        try { LynMail.Send("eve@example.com", "", null, "Hi", "shop@example.com"); } catch (InvalidOperationException) { /* kept as failed */ }
        RemoteRegistry.SetFetcher(GitHub);

        // Requests for the profiler: a page, a server function and one that is refused
        var h = new Dictionary<string, string> { ["Host"] = "localhost:8080", ["Content-Type"] = "application/json", ["X-Lyn-Rpc"] = "1" };
        Call(app, "GET", "/?q=1", h);
        Call(app, "POST", "/_lyn/rpc", h, "{\"fn\":\"save_card\",\"args\":[\"x\"]}");
        Call(app, "GET", "/api/cards", h);
        return app;
    }

    private static Fields Answers()
    {
        LynReset.All();
        var app = Shop();
        try
        {
            string components = Path.Combine(app.Config.Root, "ui", "components");
            Fields studio = new(), admin = new();
            foreach (string a in new[] { "overview", "routes", "services", "middlewares", "impersonation", "db/connections", "db/tables", "db/rows?table=users&page=1", "migrations", "queue", "live", "schedules",
                "mail", "cache", "ui/catalog", "ui/remote?repo=lynjsx/php-components&branch=main" }) studio[a] = Ask(app, "studio", a);
            foreach (object? m in Items(studio["mail"], "messages")) studio["mail/message?id=" + Value(m, "id")] = Ask(app, "studio", "mail/message?id=" + Value(m, "id"));
            // With a file that doesn't compile and one that uses a component there isn't
            Write(components, "Broken.lyncs", "public LynNode Broken() { return (<div>); }\n");
            Write(components, "Lost.lyncs", "public LynNode Lost() { return (<Missing title=\"x\" />); }\n");
            foreach (string a in new[] { "graph", "diagnostics" }) studio[a] = Ask(app, "studio", a);
            File.Delete(Path.Combine(components, "Broken.lyncs"));
            File.Delete(Path.Combine(components, "Lost.lyncs"));
            foreach (string file in new[] { "component/StatusBadge.lyncs", "demo/Demo.lyncs", "docs/README.md", "faq/FAQ.md" })
            {
                string a = $"ui/remote/preview?file={Badge}/{file}&repo=lynjsx/php-components&branch={Commit}";
                studio[a] = Ask(app, "studio", a);
            }
            studio["profiler"] = Ask(app, "studio", "profiler"); // before the console's: they are requests too
            admin["dev-login"] = Ask(app, "admin", "dev-login", Map(("id", "1")));
            foreach (string a in new[] { "schema", "docs", "rbac", "rbac/inspect?userId=2&check=cards.view" }) admin[a] = Ask(app, "admin", a, null, "Cookie", _signedIn);
            return Map(("studio", studio), ("admin", admin));
        }
        finally { app.Project.Dispose(); LynReset.All(); }
    }

    /// <summary>One that can be changed.</summary>
    private static object? Copy(object? of) => LynJson.Parse(LynJson.Stringify(of));

    /// <summary>
    /// What the page can show and Lyn C# has no way to say: a channel's {id}, an event's name, a task's description, a mail's
    /// copies and attachments. lyn-php's cases look for them, so they are put in, as the API's document has them.
    /// </summary>
    private static Fields AsPhpHasIt(Fields full)
    {
        var all = (Fields)Copy(full)!;
        var studio = (Fields)all["studio"]!;
        // (changed tables and jobs are events here too)
        foreach (var (list, name) in new[] { ("channels", "name"), ("events", "channel") })
            At(studio["live"])[list] = Items(studio["live"], list).Where(e => Value(e, name) is "orders" or "orders:*" or "job:17").ToList();
        foreach (object? p in Items(studio["diagnostics"], "problems")) ((Fields)p!)["message"] = ((string)((Fields)p)["message"]!).Replace("Unclosed JSX tag <div>", "<div> is never closed");
        By(studio["mail"], "messages", "status", "failed")["transport"] = "custom";
        foreach (object? c in Items(studio["live"], "channels")) ((Fields)c!)["subscribers"] = null; // (php-fpm knows none of them)
        By(studio["live"], "channels", "name", "orders:*")["name"] = "orders:{id}";
        By(studio["live"], "events", "channel", "job:17")["event"] = "finished";
        var tasks = Items(studio["schedules"], "tasks");
        At(tasks, 2)["problem"] = "Invalid cron expression: " + At(tasks, 2)["problem"]; // (each port has its own words)
        At(tasks, 0)["description"] = "Old <files> go";
        At(tasks, 0)["timezone"] = "Asia/Tokyo";
        foreach (string action in studio.Keys.Where(k => k.StartsWith("mail/message", StringComparison.Ordinal)).ToList())
        {
            var mail = (Fields)studio[action]!;
            if (mail["html"] is null) continue;
            mail["to"] = List("Ann <ann@example.com>", "bob@example.com");
            mail["cc"] = List("cy@example.com");
            mail["bcc"] = List("di@example.com");
            mail["replyTo"] = "Desk <desk@example.com>";
            mail["headers"] = List(Map(("name", "X-Order"), ("value", "7")));
            mail["recipients"] = 4;
            mail["attachments"] = List(Map(("name", "invoice.pdf"), ("type", "application/pdf"), ("bytes", 23)));
            var listed = By(studio["mail"], "messages", "id", mail["id"]!);
            listed["recipients"] = 4;
            listed["to"] = mail["to"];
        }
        return all;
    }
}
