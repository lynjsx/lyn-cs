using System.Security.Cryptography;
using System.Text;
using Lyn;
using Lyn.Admin;
using Lyn.Auth;
using Lyn.Cache;
using Lyn.Db;
using Lyn.Env;
using Lyn.Http;
using Lyn.Json;
using Lyn.Queue;
using Lyn.Runtime;
using Lyn.Service;
using Lyn.Studio;
using Lyn.Testing;
using Lyn.Ui;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// Studio's page and API against lyn-php's docs/studio-api.md: the shared files, each action's guard, and the names and
/// types of every answer.
/// </summary>
public static class StudioContractTests
{
    /// <summary>The files every port serves, as lyn-php has them (branch studio-pages).</summary>
    private static readonly (string File, string Sha256)[] Shared =
    {
        ("studio.html", "1af507295f019ce5d2013dccbcea52c4df0565350ab44c1b7bfd67b395355c7c"),
        ("studio-graph.js", "7fa92d536a4584e9d39c6a51505d993c2cf44e47338fc7f1133c532c4e035125"),
        ("admin.html", "f9b534977f4673dbffa9e72bfd425f4fba7b3fb0e84acf7d586c30bf368269ec"),
        ("admin-login.html", "5220f7b6c6574481085bf999c6433bf12d7172de22af5c00d9eecd8f4c4ddc14"),
        ("admin-forbidden.html", "0bed1b8ecdfe8ff33415ce8d042afc007ca486075eadeed1a5bd02b8ab32e16a")
    };

    private static readonly string[] Reads =
    {
        "overview", "routes", "graph", "services", "middlewares", "impersonation", "db/connections", "db/tables", "migrations", "queue", "schedules", "cache", "profiler", "ui/catalog",
        "diagnostics"
    };
    private static readonly string[] StudioCalls = { "ui/remote", "ui/remote/preview", "live", "mail", "mail/message" };
    private static readonly string[] Mutations =
    {
        "impersonation/start", "impersonation/stop", "env/reveal", "db/query", "migrations/run", "migrations/rollback", "queue/work", "queue/retry", "queue/forget",
        "cache/forget", "cache/flush", "profiler/clear", "ui/remote/install", "ui/add", "ui/crud", "ui/export", "ui/install", "live/send", "schedules/run", "mail/clear"
    };

    /// <summary>What Lyn C# has nothing for: no durable workflows, no traces.</summary>
    internal static readonly string[] NotHere = { "workflows", "workflows/run", "traces", "traces/trace", "traces/clear" };

    private const string LynJsonFile = """{"name":"Shop","navigation":"mpa"}""";
    private const string Secret = "0123456789abcdef0123456789abcdef";

    internal static string Shop(string lynJson = LynJsonFile) => Project(
        "lyn.json", lynJson,
        ".env", $"APP_KEY={Secret}\nREGION=eu\n",
        "app/LynStartup.cs", """
            using System;
            using Lyn.Http;
            public sealed class Audit : ILynMiddleware
            {
                public LynResponse Handle(LynRequest req, Func<LynRequest, LynResponse> next) => next(req);
            }
            public static class LynStartup
            {
                public static void Configure(LynApp app)
                {
                    app.Use(LynApp.SessionMiddleware());
                    app.Use((req, next) => next(req));
                }
            }
            """,
        "ui/pages/layout.lyncs", "public LynNode Frame(LynNode children) { return (<main>{children}</main>); }",
        "ui/pages/index.lyncs", """
            public Dict saveNote(string title, string password = "") {
                if (title == "boom") throw new InvalidOperationException("note store is gone");
                return dict("title", title, "by", LynAuth.User() == null ? null : get(LynAuth.User(), "name"));
            }
            public LynNode Home() {
                string title = state("");
                return (<button onClick={() => { saveNote(title); }}>Save</button>);
            }
            """,
        "ui/pages/account.lyncs", "[Auth(\"admin\")] [RateLimit(Max = 60, Per = 60)]\npublic LynNode Account() { return (<h1>Account</h1>); }",
        "ui/pages/me.lyncs", "public LynNode Me() { return (<p>{LynAuth.User() == null ? \"nobody\" : str(get(LynAuth.User(), \"name\"))}</p>); }",
        "ui/api/notes.lyncs", """
            [Route("/api/notes/:id", "POST")]
            [Permission("notes.write")] [Middleware(typeof(Audit))] [Admin(Group = "Notes", Type = AdminType.Action)]
            public Dict writeNote(string id) { return dict("id", id); }
            [Route("/api/ping")]
            public Dict ping() { return dict("ok", true); }
            """);

    private static readonly Dictionary<string, string> Local = new() { ["Host"] = "localhost:8080", ["Content-Type"] = "application/json" };
    private static readonly Dictionary<string, string> FromStudio = With(Local, "X-Lyn-Studio", "1");

    internal static LynApp Open(string dir)
    {
        var app = LynApp.FromDir(dir);
        app.RunStartup();
        return app;
    }

    internal static LynResponse Ask(LynApp app, string method, string action, Dictionary<string, string> headers, string ip = "127.0.0.1", object? body = null) =>
        Call(app, method, "/_lyn/studio" + (action.Length == 0 ? "" : "/api/" + action), headers, body ?? (method == "POST" ? "{}" : null), ip);

    /// <summary>An answer of the developer's own browser, compared with the contract.</summary>
    internal static Dictionary<string, object?> Get(LynApp app, string action, string? cookie = null)
    {
        var res = Ask(app, "GET", action, cookie is null ? FromStudio : With(FromStudio, "Cookie", cookie));
        AssertEqual(200, res.Status, $"GET {action}: {res.Status} {res.Body()}");
        var answer = LynJson.ParseObject(res.Body());
        ContractShapes.Check(action, answer);
        return answer;
    }

    internal static Dictionary<string, object?> Post(LynApp app, string action, params (string, object?)[] body) => Post(200, app, action, null, body).Answer;

    internal static (Dictionary<string, object?> Answer, LynResponse Response) Post(int status, LynApp app, string action, string? cookie, params (string, object?)[] body)
    {
        var res = Ask(app, "POST", action, cookie is null ? FromStudio : With(FromStudio, "Cookie", cookie), body: Map(body));
        AssertEqual(status, res.Status, $"POST {action} {Canonical(Map(body))}: {res.Status} {res.Body()}");
        var answer = LynJson.ParseObject(res.Body());
        if (status == 200) ContractShapes.Check(action, answer);
        else
        {
            Keys(action + " refused", answer, "error");
            AssertTrue(answer["error"] is string { Length: > 0 }, action + " says why");
        }
        return (answer, res);
    }

    internal static string Refused(int status, LynApp app, string action, params (string, object?)[] body) => (string)Post(status, app, action, null, body).Answer["error"]!;

    internal static void InApp(string dir, Action<LynApp> test)
    {
        LynReset.All();
        var app = Open(dir);
        try { test(app); }
        finally
        {
            app.Project.Dispose();
            LynReset.All();
        }
    }

    public static void Run()
    {
        ContractShapes.Compared.Clear();
        Suite("Studio contract", () =>
        {
            Test("the five shared files are lyn-php's, and Studio's page is the file with the graph in it", SharedFiles);
            Test("placeholders are filled in one pass, escaped", OnePass);
            Test("guards: every action refuses other hosts, sites, computers and proxies; mutations are POSTs of Studio's page", Guards);
            Test("UseStudio(guard): in production too, for whom the guard says, asking the real visitor behind \"sign in as\"", GuardOption);
            Test("overview, env, routes, middlewares and services", Overview);
            Test("a project that doesn't compile: Studio opens and says where the mistake is", Broken);
            Test("sign in as: a cookie of this browser, stopping, and accounts that go away", SignInAs);
            Test("database: tables, rows, reads, writes and migrations", Database);
            Test("queue and cache", QueueAndCache);
            Test("profiler: every kind of request, without its secrets", ProfilerEntries);
            Test("components: catalog, add, CRUD pages that work, export and install", Components);
            Test("online components: list, preview, install at the commit that was looked at", OnlineComponents);
            Test("live events, schedules, sent mail and connections", Activity);
            Test("every answer the contract describes was compared", () =>
                Same(Array.Empty<string>(), ContractShapes.Actions.Except(ContractShapes.Compared)
                    .Where(a => a != "schema" && !a.StartsWith("rbac", StringComparison.Ordinal) && !NotHere.Contains(a)), "not compared"));
        });
    }

    private static void SharedFiles()
    {
        foreach (var (file, sha) in Shared)
            AssertEqual(sha, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(RepoRoot, "src", "Lyn.Cs", "Studio", "Resources", "ui", file)))), file + " isn't lyn-php's file");
        InApp(Shop(), app =>
        {
            foreach (string file in Shared.Select(s => s.File))
                AssertTrue(SharedUi.File(file) == File.ReadAllText(Path.Combine(RepoRoot, "src", "Lyn.Cs", "Studio", "Resources", "ui", file)), file + " in Lyn.Cs.dll is the file");
            var page = Ask(app, "GET", "", Local);
            AssertEqual(200, page.Status);
            AssertTrue(SharedUi.File("studio.html").Replace("__STUDIO_GRAPH_JS__", SharedUi.File("studio-graph.js")) == page.Body(), "Studio's page is the file with the graph view in it");
            AssertTrue(page.Body() == Call(app, "GET", "/_lyn/studio/", Local).Body(), "with a slash at the end too");
            AssertEqual("text/html; charset=utf-8", page.Header("Content-Type"));
            var api = Ask(app, "GET", "overview", Local);
            foreach (var (name, value) in new[] { ("Cache-Control", "no-store"), ("X-Content-Type-Options", "nosniff"), ("X-Frame-Options", "DENY"), ("Referrer-Policy", "no-referrer") })
            {
                AssertEqual(value, page.Header(name), name);
                AssertEqual(value, api.Header(name), name + " of the API");
            }
            AssertEqual("404 Not Found", Call(app, "GET", "/_lyn/studio/nothing", Local) is var r ? r.Status + " " + r.Body() : "");
            r = Ask(app, "GET", "nothing", Local);
            AssertEqual("404 {\"error\":\"Unknown studio endpoint\"}", r.Status + " " + r.Body());
        });
    }

    /// <summary>Their shapes with something in them; StudioActivityTests and StudioConnectionsTests have the cases.</summary>
    private static void Activity() => InApp(Shop("{\"database\":\"app.sqlite\"}"), app =>
    {
        Lyn.Studio.Activity.KeepIn(app.Config.CacheDir); // (as the dev server does)
        Get(app, "mail");
        app.Project.LiveHub.Allow("orders");
        Same(Map(("ok", true), ("registered", true)), Post(app, "live/send", ("channel", "orders"), ("payload", "{\"id\":7}")), "sent");
        AssertEqual(1, Items(Get(app, "live"), "events").Count);
        Lyn.Schedule.LynSchedule.Hourly("tidy", 5, () => { });
        AssertEqual("ran", Post(app, "schedules/run", ("id", "0:tidy"))["status"]);
        AssertEqual("ran", Value(Get(app, "schedules"), "tasks", 0, "lastRun", "status"));
        Lyn.Mail.LynMail.Send("ann@example.com", "Hello", "<p>Hi</p>");
        AssertEqual("<p>Hi</p>", Get(app, "mail/message?id=" + Value(Get(app, "mail"), "messages", 0, "id"))["html"]);
        Post(app, "mail/clear");
        AssertEqual("default", Get(app, "db/connections")["default"]);
    });

    private static void OnePass()
    {
        AssertEqual("a __TWO__ b 2 __THREE__", SharedUi.Fill("a __ONE__ b __TWO__ __THREE__", new() { ["__ONE__"] = "__TWO__", ["__TWO__"] = "2" }));
        string hostile = "</script> & ' \" / \u2028 \0 \U0001F642 \ud800";
        string json = SharedUi.ScriptJson(hostile);
        AssertFalse(json.Contains('<') || json.Contains('>') || json.Contains('&') || json.Contains('\'') || json.Contains('\u2028') || json[1..^1].Contains('"'), "nothing that ends a script or an attribute: " + json);
        AssertEqual(hostile.Replace('\ud800', '\ufffd'), LynJson.Parse(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(json))) as string, "and it is still the text (what is no Unicode aside)");
        string page = SharedUi.AdminForbiddenPage("A & B", "/_lyn/admin", "<b>__ADMIN_TITLE__</b>");
        AssertTrue(page.Contains("A &amp; B") && page.Contains("&lt;b&gt;__ADMIN_TITLE__&lt;/b&gt;"), "HTML-escaped, in one pass");
        AssertContains(SharedUi.AdminLoginPage("x", "/a", null, new() { Map(("name", hostile)) }, false), "\"devAccounts\":[{\"name\":\"\\u003C/script\\u003E");
    }

    private static void Guards() => InApp(Shop(), app =>
    {
        foreach (string a in Reads.Concat(StudioCalls).Concat(Mutations).Append("ui/remote/demo").Append("db/rows").Concat(NotHere).Append("nothing").Append(""))
        {
            string m = Mutations.Contains(a) ? "POST" : "GET";
            int Status(string ip, params string[] more) => Ask(app, m, a, With(FromStudio, more), ip).Status;
            AssertEqual(403, Status("127.0.0.1", "Host", "evil.example"), a + ": a foreign Host (DNS rebinding)");
            AssertEqual(403, Status("127.0.0.1", "Sec-Fetch-Site", "cross-site"), a + ": cross-site");
            AssertEqual(403, Status("127.0.0.1", "Origin", "http://localhost:9999"), a + ": the Origin of another port");
            AssertEqual(403, Status("127.0.0.1", "Origin", "https://localhost"), a + ": the Origin of another scheme");
            AssertEqual(403, Status("192.168.1.20"), a + ": another computer");
            AssertEqual(403, Status("127.0.0.1", "X-Forwarded-For", "203.0.113.9"), a + ": behind a proxy");
            var r = Ask(app, m, a, With(FromStudio, "Host", "evil.example"));
            AssertTrue(r.Body().StartsWith("{\"error\":", StringComparison.Ordinal) && r.Header("Content-Type")!.StartsWith("application/json", StringComparison.Ordinal)
                && r.Header("Cache-Control") == "no-store", a + ": refused with JSON");
        }
        foreach (string a in Reads)
        {
            AssertEqual(200, Ask(app, "GET", a, Local).Status, a + " is a read");
            AssertEqual("no-store", Ask(app, "GET", a, Local).Header("Cache-Control"), a + " is never stored");
        }
        foreach (string a in StudioCalls)
        {
            AssertEqual(403, Ask(app, "GET", a, Local).Status, a + " without X-Lyn-Studio");
            AssertEqual(403, Ask(app, "GET", a, With(FromStudio, "Sec-Fetch-Site", "same-site")).Status, a + " from another site of the same domain");
        }
        foreach (string a in Mutations)
        {
            foreach (string method in new[] { "GET", "PUT", "DELETE" })
            {
                var r = Ask(app, method, a, FromStudio);
                AssertEqual("405 POST", r.Status + " " + r.Header("Allow"), a + " is a POST, not a " + method);
            }
            AssertEqual(403, Ask(app, "POST", a, Local).Status, a + " without X-Lyn-Studio");
            AssertEqual(403, Ask(app, "POST", a, With(Local, "X-Lyn-Studio", "0")).Status, a + " with another value");
            AssertEqual(403, Ask(app, "POST", a, With(FromStudio, "Sec-Fetch-Site", "same-site")).Status, a + " same-site");
        }
        var demo = Ask(app, "GET", "ui/remote/demo", FromStudio);
        AssertEqual("403 text/plain; charset=utf-8", demo.Status + " " + demo.Header("Content-Type"), "a demo without Sec-Fetch-Site, in text");
        AssertEqual(403, Ask(app, "GET", "ui/remote/demo", With(Local, "Sec-Fetch-Site", "none")).Status, "a demo opened by itself");
        AssertEqual(400, Ask(app, "GET", "ui/remote/demo", With(Local, "Sec-Fetch-Site", "same-origin")).Status, "a demo asked for by Studio's frame");
        // Studio's page has the referrer policy no-referrer, so a browser may send "null" with its own POST
        AssertEqual(200, Ask(app, "POST", "profiler/clear", With(FromStudio, "Origin", "null", "Sec-Fetch-Site", "same-origin")).Status, "Origin: null with Studio's header");
        AssertEqual(403, Ask(app, "GET", "overview", With(Local, "Origin", "null")).Status, "Origin: null without it");
        foreach (string none in new[] { "", "cross-origin", "same-origin, cross-site", "\u00ff", "same-origin\0" })
            AssertEqual(403, Ask(app, "GET", "overview", With(Local, "Sec-Fetch-Site", none)).Status, "a Sec-Fetch-Site no browser sends: " + none);
        foreach (string none in new[] { "local\0host", "\u00ff\u00fe", "\ufffd", "localhost\0.evil.example", "a b", ":", "[", "http://localhost" })
        {
            AssertEqual(403, Ask(app, "GET", "overview", With(Local, "Host", none)).Status, "a Host that is no name: " + none);
            AssertEqual(403, Ask(app, "GET", "overview", With(Local, "Origin", "http://" + none)).Status, "nor as an Origin: " + none);
        }
        AssertEqual(200, Ask(app, "GET", "overview", With(Local, "Host", "[::1]:8080", "Origin", "http://[::1]:8080"), "::1").Status, "IPv6");
        AssertEqual(200, Ask(app, "GET", "overview", With(Local, "Host", "shop.localhost", "Origin", "http://shop.localhost")).Status, "*.localhost on port 80");
        AssertEqual(200, Ask(app, "GET", "overview", With(Local, "X-Forwarded-For", "127.0.0.1")).Status, "a local proxy with only loopback addresses");
        LynEnv.Set("LYN_STUDIO_HOSTS", "devbox.internal, other.internal:8080");
        AssertEqual(200, Ask(app, "GET", "overview", With(Local, "Host", "devbox.internal:8080")).Status, "a name of LYN_STUDIO_HOSTS");
        AssertEqual(200, Ask(app, "GET", "overview", With(Local, "Host", "other.internal")).Status, "another one");
        AssertEqual(403, Ask(app, "GET", "overview", With(Local, "Host", "devbox.internal", "X-Forwarded-For", "203.0.113.9")).Status, "but not for a tunnel's visitors");
        LynEnv.Reset();
        AssertEqual(403, Ask(app, "GET", "overview", With(Local, "Host", "devbox.internal:8080")).Status, "and not without it");
    });

    private static void GuardOption()
    {
        LynReset.All();
        var cfg = LynConfig.Load(Shop());
        cfg.Dev = false;
        var app = new LynApp(cfg);
        AssertEqual(404, Ask(app, "GET", "", Local).Status, "off in production");
        AssertEqual(404, Ask(app, "POST", "db/query", FromStudio).Status, "its API too");
        app.UseStudio(req => req.Header("x-pass") == "yes");
        var remote = new Dictionary<string, string> { ["Host"] = "shop.example", ["X-Pass"] = "yes" };
        const string away = "203.0.113.9";
        AssertEqual(200, Ask(app, "GET", "overview", remote, away).Status, "a guard opens it to another computer");
        AssertEqual(403, Ask(app, "GET", "overview", With(remote, "X-Pass", "no"), away).Status, "and to nobody else");
        AssertEqual("{\"error\":\"Forbidden\"}", Ask(app, "GET", "overview", With(remote, "X-Pass", "no")).Body(), "this computer included");
        AssertEqual(403, Ask(app, "GET", "overview", With(remote, "Sec-Fetch-Site", "cross-site"), away).Status, "cross-site stays refused");
        AssertEqual(403, Ask(app, "POST", "profiler/clear", remote, away).Status, "and a mutation without the header");
        app.UseStudio(_ => true, "admin.shop.example");
        AssertEqual(403, Ask(app, "GET", "overview", remote, away).Status, "with allowed hosts only those");
        AssertEqual(200, Ask(app, "GET", "overview", With(remote, "Host", "admin.shop.example"), away).Status, "at the allowed host");
        AssertThrows<ArgumentNullException>(() => app.UseStudio(null!));

        // The guard the docs show is about the visitor, and about who is behind "sign in as"
        LynAuth.SetSecret("guard-test-secret-of-32-bytes-or-more!");
        Dictionary<string, object?> ann = Map(("id", 1), ("name", "Ann"), ("role", "admin")), bob = Map(("id", 2), ("name", "Bob"), ("role", "member"));
        LynAuth.RegisterUsers(new[] { ann, bob });
        LynAuth.DefineGate("studio", u => (u as Dictionary<string, object?>)?["role"] as string == "admin");
        app.Use(LynApp.SessionMiddleware());
        app.UseStudio(_ => LynAuth.Can("studio"), "shop.example");
        app.Admin(new AdminPanel.Config { Guard = _ => LynAuth.Can("studio"), AllowedHosts = { "shop.example" } });
        var guest = new Dictionary<string, string> { ["Host"] = "shop.example", ["X-Lyn-Studio"] = "1", ["X-Lyn-Admin"] = "1" };
        var asAnn = With(guest, "Cookie", "lyn_session=" + LynAuth.EncodeSession(ann, 600));
        var asBob = With(guest, "Cookie", "lyn_session=" + LynAuth.EncodeSession(bob, 600));
        var three = new[] { guest, asAnn, asBob };
        Same(new[] { 403, 200, 403 }, three.Select(h => Ask(app, "GET", "impersonation", h, away).Status), "Studio: a guest, an admin, a member");
        Same(new[] { 403, 200, 403 }, three.Select(h => Call(app, "GET", "/_lyn/admin/api/schema", h, ip: away).Status), "the Admin Console's guard too");
        var started = Ask(app, "POST", "impersonation/start", asAnn, away, Map(("id", 2)));
        AssertEqual(200, started.Status, "Ann acts as Bob: " + started.Body());
        string cookie = CookieOf(started, Impersonation.Cookie);
        var acting = With(asAnn, "Cookie", asAnn["Cookie"] + "; " + cookie);
        var now = LynJson.ParseObject(Ask(app, "GET", "impersonation", acting, away).Body());
        AssertEqual("Bob 1", $"{Value(now, "currentUser", "name")} {now["impersonatorId"]}", "Studio still answers Ann, about Bob");
        AssertEqual(403, Ask(app, "GET", "impersonation", With(asBob, "Cookie", asBob["Cookie"] + "; " + cookie), away).Status, "but not somebody else with that cookie");
        var stopped = Ask(app, "POST", "impersonation/stop", acting, away);
        AssertEqual("Ann", Value(LynJson.ParseObject(stopped.Body()), "currentUser", "name"), "and she can stop");
        app.Project.Dispose();
        LynReset.All();
    }

    private static void Overview() => InApp(Shop(), app =>
    {
        var o = Get(app, "overview");
        Same(Map(("navigation", "mpa"), ("filesCount", 5), ("pagesCount", 3), ("endpointsCount", 2), ("serverFunctionsCount", 1), ("componentsCount", 4), ("interactiveComponentsCount", 1),
            ("staticComponentsCount", 3), ("dbConnected", false), ("dbDriver", null), ("tablesCount", 0), ("recentErrors", 0)),
            Pick(o, "navigation", "filesCount", "pagesCount", "endpointsCount", "serverFunctionsCount", "componentsCount", "interactiveComponentsCount", "staticComponentsCount", "dbConnected", "dbDriver", "tablesCount", "recentErrors"), "the counts");
        Same(List(Map(("key", "APP_KEY"), ("value", "0123••••••••cdef"), ("masked", true)), Map(("key", "REGION"), ("value", "eu"), ("masked", false))), o["env"], "env");
        AssertTrue(o["lastCompile"] is not null, "the last build");
        var f = At(o, "framework");
        Same(Map(("name", "Lyn C#"), ("id", "lyn-cs"), ("lang", "csharp"), ("version", LynConfig.Version), ("fileExt", ".lyncs"), ("runtime", ".NET"), ("componentsRepo", "lynjsx/cs-components")),
            Pick(f, "name", "id", "lang", "version", "fileExt", "runtime", "componentsRepo"), "framework");
        AssertTrue(Items(f, "keywords").All(k => System.Text.RegularExpressions.Regex.IsMatch((string)k!, @"\A[A-Za-z_][A-Za-z0-9_]*\z")), "keywords are words");
        AssertEqual(29, Items(o, "features").Distinct().Count(), "every Studio feature that Lyn C# has");
        foreach (string none in new[] { "activity.workflows", "activity.traces" }) AssertFalse(Items(o, "features").Contains(none), none + " isn't one");
        foreach (string a in NotHere)
            AssertEqual("404 {\"error\":\"Unknown studio endpoint\"}", Ask(app, a == "traces/clear" ? "POST" : "GET", a, FromStudio) is var gone ? gone.Status + " " + gone.Body() : "", a);
        Keys("text", o["text"], "envEmpty", "cacheEmpty", "servicesEmpty", "rpcPlaceholder", "middlewareEmpty", "accountsEmpty", "dbNotConnected", "queueEmpty", "queueProgressEmpty",
            "liveEmpty", "liveEventsEmpty", "schedulesEmpty", "schedulesNote", "mailEmpty", "crudAuthLabel", "bundlePlaceholder");

        AssertEqual("eu", Post(app, "env/reveal", ("key", "REGION"))["value"]);
        AssertEqual(Secret, Post(app, "env/reveal", ("key", "APP_KEY"))["value"]);
        foreach (object? key in new object?[] { "PATH", "HOME", "", null, 7, "region" }) Refused(404, app, "env/reveal", ("key", key));
        foreach (object key in new object[] { true, new[] { "REGION" }, Map(("a", 1)) }) AssertContains(Refused(422, app, "env/reveal", ("key", key)), "\"key\"");

        var r = Get(app, "routes");
        Same(Map(("method", "GET"), ("path", "/account"), ("component", "Account"), ("layouts", List("Frame")), ("attributes", List("[Auth(\"admin\")]", "[RateLimit(60/60s)]"))),
            By(r, "pages", "path", "/account"), "a page");
        Same(Map(("method", "POST"), ("path", "/api/notes/:id"), ("function", "writeNote"), ("params", List(Map(("name", "id"), ("type", "string"), ("optional", false)))),
            ("attributes", List("[Middleware(Audit)]", "[Admin(Notes:action)]", "[Permission(\"notes.write\")]"))), By(r, "endpoints", "function", "writeNote"), "an endpoint");
        Same(Map(("function", "saveNote"), ("path", "ui/pages/index.lyncs"), ("line", 1), ("callers", List("ui/pages/index.lyncs")), ("signature", "saveNote(string title, string password = \"\")"),
            ("attributes", List()), ("params", List(Map(("name", "title"), ("type", "string"), ("optional", false)), Map(("name", "password"), ("type", "string"), ("optional", true))))),
            By(r, "serverFunctions", "function", "saveNote"), "a server function");

        var mw = Get(app, "middlewares");
        AssertEqual(2, Items(mw, "global").Count, "the app.Use() middlewares: " + Canonical(mw["global"]));
        AssertEqual("SessionMiddleware", ((string)Items(mw, "global")[0]!).Split('.')[^1].Split('(')[0]);
        Same(Map(("kind", "page"), ("method", "GET"), ("target", "/account"), ("symbol", "Account"), ("middlewares", List("[Auth(\"admin\")]", "[RateLimit(60/60s)]")), ("protected", true)),
            By(mw, "routes", "target", "/account"), "the page's row");
        Same(true, By(mw, "routes", "symbol", "writeNote")["protected"], "[Permission] protects");
        Same(false, By(mw, "routes", "target", "/api/ping")["protected"], "an open endpoint");
        Same(Map(("kind", "rpc"), ("method", "RPC"), ("target", "saveNote()")), Pick(By(mw, "routes", "symbol", "saveNote"), "kind", "method", "target"), "a server function's row");

        Same(Map(("self", "app"), ("services", List())), Get(app, "services"), "no services");
        LynService.RegisterService("billing", "http://user:pw@127.0.0.1:9,http://127.0.0.1:10", "s3cret-of-the-mesh");
        LynEnv.Set("LYN_SERVICE", "web");
        var services = Get(app, "services");
        AssertEqual("web", services["self"]);
        Same(Map(("replicas", 2), ("retries", 1), ("signed", true), ("prefixes", List("billing"))), Pick(By(services, "services", "name", "billing"), "replicas", "retries", "signed", "prefixes"), "billing");
        AssertFalse(Canonical(services).Contains("s3cret") || Canonical(services).Contains("user:pw"), "never its secret or a password in its URL");
        Get(app, "graph");
    });

    private static void Broken()
    {
        string dir = Shop();
        InApp(dir, app =>
        {
            var none = Get(app, "diagnostics");
            Same(Map(("files", 5), ("problems", List())), Pick(none, "files", "problems"), "no problems");
            Same(List("ui/api/notes.lyncs", "ui/pages/account.lyncs", "ui/pages/index.lyncs", "ui/pages/layout.lyncs", "ui/pages/me.lyncs"), Items(none, "checked").Select(c => At(c)["file"]).ToList(), "each file, by name");
            AssertTrue(Items(none, "checked").All(c => At(c)["errors"] is 0 && At(c)["warnings"] is 0), "without a mistake");
            Write(dir, "ui/pages/me.lyncs", "public LynNode Me() {\n  return (<p>{unknownName}</p>);\n}");
            AssertEqual(200, Ask(app, "GET", "", Local).Status, "the page opens");
            Same(3, Get(app, "overview")["pagesCount"], "the overview describes the last good build");
            var broken = Get(app, "diagnostics");
            var problems = Items(broken, "problems");
            Same(Map(("file", "ui/pages/me.lyncs"), ("errors", 1), ("warnings", 0)), Items(broken, "checked")[0], "the file with the mistake comes first");
            AssertEqual(5, Items(broken, "checked").Count, "and the others are there");
            AssertEqual(1, problems.Count, "one problem: " + Canonical(problems));
            Same(Map(("file", "ui/pages/me.lyncs"), ("line", 2)), Pick(At(problems[0]), "file", "line"), "where it is");
            var routes = Ask(app, "GET", "routes", FromStudio);
            AssertTrue(routes.Status == 500 && LynJson.ParseObject(routes.Body())["error"] is string, "an exception in an action is a 500 with its message");
            Get(app, "graph");
            Write(dir, "ui/pages/me.lyncs", "public LynNode Me() { return (<p>ok</p>); }");
            Same(List(), Get(app, "diagnostics")["problems"], "fixed");
            Same(3, Items(Get(app, "routes"), "pages").Count, "and the routes are back");
        });
    }

    private static readonly Dictionary<string, object?> Ada = Map(("id", 1), ("name", "Ada"), ("email", "ada@example.com"), ("role", "admin"), ("password", "x"), ("api_token", "tok-ada")),
        Bob = Map(("id", "b-2"), ("name", "Bob 🙂 \"</script>"), ("email", "bob@example.com"), ("role", "member"), ("password", "y"));

    private static void SignInAs() => InApp(Shop(), app =>
    {
        Same(Map(("currentUser", null), ("isImpersonating", false), ("impersonatorId", null), ("accounts", List())), Get(app, "impersonation"), "nobody, no accounts");
        LynAuth.RegisterUsers(new[] { Ada, Bob });
        var known = Get(app, "impersonation");
        AssertEqual(2, Items(known, "accounts").Count);
        AssertFalse(Canonical(known).Contains("password") || Canonical(known).Contains("tok-ada"), "accounts without their secrets: " + Canonical(known));
        Refused(400, app, "impersonation/start");
        foreach (object id in new object[] { 99, "99", "1.0", "01", "1 OR 1=1", -1, 9007199254740993, "\0", "🙂" })
        {
            var (_, none) = Post(404, app, "impersonation/start", null, ("id", id));
            AssertEqual(0, none.SetCookies.Count, "an unknown id leaves the session alone");
        }
        Refused(404, app, "impersonation/start", ("email", "nobody@example.com"));
        Refused(422, app, "impersonation/start", ("id", List(1)));
        Refused(422, app, "impersonation/start", ("id", true));

        string Me(string? cookie = null) => Call(app, "GET", "/me", cookie is null ? Local : With(Local, "Cookie", cookie)).Body();
        var (start, res) = Post(200, app, "impersonation/start", null, ("id", "b-2"));
        Same(Map(("ok", true), ("isImpersonating", true), ("impersonatorId", null)), Pick(start, "ok", "isImpersonating", "impersonatorId"), "a visitor who wasn't signed in");
        AssertFalse(Canonical(start).Contains("password"), "not the password");
        AssertTrue(res.SetCookies[0].Contains("HttpOnly") && res.SetCookies[0].Contains("SameSite=Strict"), res.SetCookies[0]);
        string asBob = CookieOf(res, Impersonation.Cookie);
        AssertContains(Me(), "nobody", "only that browser");
        AssertContains(Me(asBob), "Bob");
        var saved = Call(app, "POST", "/_lyn/rpc", With(Local, "X-Lyn-Rpc", "1", "Cookie", asBob), Map(("fn", "saveNote"), ("args", List("x"))));
        AssertContains(saved.Body(), "Bob", "server functions too: " + saved.Body());

        // Signed in as Ada, acting as Bob
        string ada = "lyn_session=" + LynAuth.EncodeSession(Map(("id", 1), ("name", "Ada")), 600);
        var (both, res2) = Post(200, app, "impersonation/start", ada, ("email", "BOB@example.com"));
        Same(1, both["impersonatorId"], "who is behind it");
        string adaAsBob = ada + "; " + CookieOf(res2, Impersonation.Cookie);
        AssertContains(Me(adaAsBob), "Bob");
        Same(Map(("isImpersonating", true), ("impersonatorId", 1)), Pick(Get(app, "impersonation", adaAsBob), "isImpersonating", "impersonatorId"), "the state says so");
        var (stopped, _) = Post(200, app, "impersonation/stop", adaAsBob);
        Same("Ada", Value(stopped, "currentUser", "name"), "she is herself again");
        AssertContains(Me(adaAsBob), "Ada", "the old cookie means nothing any more");
        AssertContains(Me(asBob), "Bob", "another browser's stays");
        // Without anything to stop, the button signs the browser out of the app
        var (_, bye) = Post(200, app, "impersonation/stop", ada);
        AssertTrue(bye.SetCookies.Any(c => c.StartsWith("lyn_session=;", StringComparison.Ordinal)), "the session's cookie goes: " + string.Join(" / ", bye.SetCookies));
        AssertContains(Me(ada), "nobody", "and its session is over");

        string expired = Impersonation.Cookie + "=" + LynAuth.SignToken("studio-impersonation", Map(("of", "b-2")), 1);
        AssertContains(Me(expired), "Bob");
        Thread.Sleep(2100);
        AssertContains(Me(asBob[..^2] + (asBob[^1] == 'A' ? "BB" : "AA")), "nobody", "a changed cookie");
        AssertContains(Me(expired), "nobody", "an expired one");
        AssertContains(Me(Impersonation.Cookie + "=" + LynAuth.EncodeSession(Map(("of", "b-2")))), "nobody", "a token made for something else");
        LynAuth.RegisterUsers(new[] { Ada }); // Bob's account is deleted
        AssertContains(Me(asBob), "nobody", "an account that is gone");
        AssertContains(Call(app, "GET", "/me", With(Local, "Cookie", asBob), ip: "203.0.113.9").Body(), "nobody", "nor from another computer");

        // Without Studio the cookie means nothing
        LynAuth.RegisterUsers(new[] { Ada, Bob });
        AssertContains(Me(asBob), "Bob");
        var prod = LynConfig.Load(Shop());
        prod.Dev = false;
        var live = new LynApp(prod);
        AssertContains(Call(live, "GET", "/me", With(Local, "Cookie", asBob)).Body(), "nobody", "in production");
        live.Project.Dispose();
    });

    private static string Migration(string name, string table) => $$"""
        using Lyn.Db;
        public sealed class {{name}} : LynDb.IMigration
        {
            public void Up(LynDb.Conn db) => LynDb.Schema.Create(db, "{{table}}", t => t.Id().String("title").Integer("stock", nullable: true));
            public void Down(LynDb.Conn db) => LynDb.Schema.DropIfExists(db, "{{table}}");
        }
        """;

    private static void Database()
    {
        InApp(Shop(), none =>
        {
            Same(Map(("connected", false), ("tables", List())), Get(none, "db/tables"), "no database");
            Same(Map(("connected", false), ("migrations", List())), Get(none, "migrations"), "no database, no migrations");
            AssertEqual(400, Ask(none, "GET", "db/rows?table=books", FromStudio).Status);
            foreach (string a in new[] { "db/query", "migrations/run", "migrations/rollback" }) AssertEqual("Database is not connected", Refused(400, none, a, ("sql", "SELECT 1")));
        });
        string dir = Shop("""{"name":"Shop","database":"database/app.sqlite"}""");
        Write(dir, "database/migrations/M001Books.cs", Migration("M001Books", "books"));
        Write(dir, "database/migrations/M002Tags.cs", Migration("M002Tags", "tags"));
        InApp(dir, app =>
        {
            var m = Get(app, "migrations");
            Same(List("pending", "pending"), Items(m, "migrations").Select(x => Value(x, "status")), "not run yet");
            var run = Post(app, "migrations/run");
            Same(List("M001Books", "M002Tags"), run["applied"], "applied");
            Same(Map(("status", "ran"), ("batch", 1)), Pick(By(run, "migrations", "migration", "M002Tags"), "status", "batch"), "in the first batch");
            Same(List(), Post(app, "migrations/run")["applied"], "nothing left");

            Same(0, By(Get(app, "db/tables"), "tables", "name", "books")["rows"], "an empty table");
            var empty = Get(app, "db/rows?table=books");
            Same(Map(("total", 0), ("page", 1), ("items", List())), Pick(empty, "total", "page", "items"), "an empty table's rows");
            for (int i = 1; i <= 30; i++) LynDb.Table("books").Insert(Map(("title", "Book " + i), ("stock", i == 30 ? null : i)));
            var tables = Get(app, "db/tables");
            AssertEqual("sqlite", tables["driver"]);
            var books = By(tables, "tables", "name", "books");
            Same(30, books["rows"], "rows");
            Same(Map(("name", "id"), ("pk", true)), Pick(At(books, "columns", 0), "name", "pk"), "its key");
            Same(Map(("name", "stock"), ("nullable", true), ("pk", false)), Pick(At(books, "columns", 2), "name", "nullable", "pk"), "a column");
            var rows = Get(app, "db/rows?table=books&page=2&perPage=20");
            Same(Map(("total", 30), ("page", 2), ("perPage", 20)), Pick(rows, "total", "page", "perPage"), "the second page");
            AssertEqual(10, Items(rows, "items").Count);
            AssertTrue(At(rows, "items", 9).ContainsKey("stock") && Value(rows, "items", 9, "stock") is null, "a NULL");
            foreach (var (q, per, page) in new[] { ("", 25, 1), ("&perPage=5000", 100, 1), ("&perPage=0", 1, 1), ("&perPage=x", 25, 1), ("&page=99", 25, 2), ("&page=-1", 25, 1), ("&page=999999999999999999999", 25, 2) })
                Same(Map(("perPage", per), ("page", page)), Pick(Get(app, "db/rows?table=books" + q), "perPage", "page"), "db/rows" + q);
            foreach (string t in new[] { "nope", "books%22%3BDROP%20TABLE%20books", "", "BOOKS%00", "sqlite_master" }) AssertEqual(404, Ask(app, "GET", "db/rows?table=" + t, FromStudio).Status, "table " + t);

            var read = Post(app, "db/query", ("sql", "SELECT title FROM books ORDER BY id;"));
            Same(Map(("type", "select"), ("count", 30)), Pick(read, "type", "count"), "a read");
            Same(Map(("title", "Book 1")), Items(read, "rows")[0], "a row");
            read = Post(app, "db/query", ("sql", "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 500) SELECT i FROM n"));
            Same("200 of 500", $"{Items(read, "rows").Count} of {read["count"]}", "the first 200 rows and the count of all");
            Same(List(), Post(app, "db/query", ("sql", "SELECT * FROM books WHERE id < 0"))["rows"], "no rows");
            AssertTrue(Items(Post(app, "db/query", ("sql", "EXPLAIN QUERY PLAN SELECT * FROM books")), "rows").Count > 0, "EXPLAIN QUERY PLAN");
            foreach (string sql in new[] { "", "  " }) Refused(400, app, "db/query", ("sql", sql));
            Refused(400, app, "db/query");
            foreach (object bad in new object[] { List("SELECT 1"), true }) Refused(422, app, "db/query", ("sql", bad));
            AssertContains(Refused(500, app, "db/query", ("sql", "SELECT nope FROM books")), "nope");
            foreach (string sql in new[]
            {
                "DELETE FROM books", "SELECT 1; DELETE FROM books", "WITH x AS (SELECT 1) DELETE FROM books", "PRAGMA user_version = 4", "SELECT writefile('/tmp/lyn-x', 'x')",
                "ATTACH 'x.db' AS x", ".shell ls", "/* SELECT */ DROP TABLE books", "SELECT load_extension('x')", "SELECT 'a\n.shell ls\n'; DROP TABLE books", "-- SELECT\nDROP TABLE books"
            })
            {
                foreach (object? off in new object?[] { null, false })
                {
                    string why = Refused(403, app, "db/query", ("sql", sql), ("allowWrite", off));
                    AssertTrue(why.StartsWith("Not run, because ", StringComparison.Ordinal) && why.EndsWith(". To run it anyway, enable \"Allow write queries\"", StringComparison.Ordinal), why);
                }
                foreach (object odd in new object[] { "yes", "true", 1, 2, List(1), Map(("a", 1)) }) AssertContains(Refused(422, app, "db/query", ("sql", sql), ("allowWrite", odd)), "allowWrite");
            }
            AssertEqual(30L, LynDb.Table("books").Count(), "nothing was deleted");
            Same(Map(("type", "statement"), ("affected", 3)), Pick(Post(app, "db/query", ("sql", "UPDATE books SET stock = 0 WHERE id <= 3"), ("allowWrite", true)), "type", "affected"), "a write");
            Same(0, Post(app, "db/query", ("sql", "CREATE TABLE extra (a)"), ("allowWrite", true))["affected"], "a statement that changes no row");
            Same(0, Post(app, "db/query", ("sql", "UPDATE books SET stock = 9 WHERE id < 0"), ("allowWrite", true))["affected"], "nor one that finds none");
            foreach (string sql in new[] { "BEGIN", "BEGIN IMMEDIATE; UPDATE books SET stock = 77", "SAVEPOINT s; UPDATE books SET stock = 77" })
                AssertContains(Refused(422, app, "db/query", ("sql", sql), ("allowWrite", true)), "rolled back", sql);
            foreach (string sql in new[] { "BEGIN; UPDATE books SET stock = 77; ROLLBACK", "BEGIN; UPDATE books SET stock = 88 WHERE id = 9; COMMIT" })
                Same("statement", Post(app, "db/query", ("sql", sql), ("allowWrite", true))["type"], sql);
            AssertEqual(0L, LynDb.Table("books").Where("stock", 77).Count(), "nothing of a transaction that wasn't ended is kept");
            AssertEqual(1L, LynDb.Table("books").Where("stock", 88).Count());
            Same(true, Get(app, "overview")["dbConnected"], "the overview knows");
            AssertTrue(Items(Get(app, "ui/catalog"), "tables").Contains("books"), "the CRUD generator offers the table");

            Same(2, Items(Post(app, "migrations/rollback"), "rolledBack").Count, "the last batch");
            AssertFalse(LynDb.Connection().TableNames().Contains("books"), "undone");
            Same(List(), Post(app, "migrations/rollback")["rolledBack"], "nothing left to undo");
        });
    }

    private static void QueueAndCache() => InApp(Shop(), app =>
    {
        LynQueue.Reset();
        LynQueue.Define("mail", 1, (payload, job) =>
        {
            job.Progress(50, "half");
            if (payload.ContainsKey("fail")) throw new InvalidOperationException("smtp is down");
            return null;
        });
        var q = Get(app, "queue");
        Same(Map(("connected", true), ("jobs", List()), ("failed", List())), Pick(q, "connected", "jobs", "failed"), "an empty queue");
        Same(0, Post(app, "queue/work")["processed"], "nothing to do");
        LynQueue.Dispatch("mail", Map(("to", "ada"), ("api_token", "tok-very-secret")));
        LynQueue.Dispatch("mail", Map(("fail", true), ("password", "hunter2-password")));
        LynQueue.Dispatch("mail", Map(("to", "later")), 3600);
        q = Get(app, "queue");
        AssertEqual(3, Items(q, "jobs").Count);
        AssertTrue(Convert.ToDouble(Value(q, "jobs", 0, "createdAt")) is > 1_000_000_000 and < 100_000_000_000, "times are Unix seconds");
        AssertFalse(Canonical(q).Contains("tok-very-secret"), "secrets in a payload are hidden");
        Same(0, Post(app, "queue/work", ("queue", "other"))["processed"], "another queue has nothing");
        var worked = Post(app, "queue/work");
        Same(2, worked["processed"], "processed");
        Same(Map(("default", 1)), Value(worked, "stats", "queues"), "the delayed one waits");
        q = Get(app, "queue");
        var failed = At(q, "failed", 0);
        AssertEqual("smtp is down", failed["error_message"]);
        AssertEqual("System.InvalidOperationException", failed["exception_class"]);
        AssertFalse(Canonical(q).Contains("hunter2-password"), "nor in a failed one's");
        object id = failed["id"]!;
        foreach (object? none in new object?[] { null, "" }) foreach (string a in new[] { "queue/retry", "queue/forget" }) Refused(400, app, a, ("id", none));
        foreach (object none in new object[] { 0, "0", 12345, "nope", "../x", "\0" }) foreach (string a in new[] { "queue/retry", "queue/forget" }) Refused(404, app, a, ("id", none));
        foreach (string a in new[] { "queue/retry", "queue/forget" }) Refused(422, app, a, ("all", "yes"));
        Refused(422, app, "queue/work", ("maxJobs", "many"));
        Same(Map(("retried", 1)), Pick(Post(app, "queue/retry", ("id", id)), "retried"), "sent back exactly as it came");
        Refused(404, app, "queue/retry", ("id", id));
        Same(1, Post(app, "queue/work", ("maxJobs", 1))["processed"], "tried again");
        Same(1, Post(app, "queue/retry", ("all", true))["retried"], "all of them");
        Post(app, "queue/work");
        id = Value(Get(app, "queue"), "failed", 0, "id")!;
        Same(1, Post(app, "queue/forget", ("id", id))["removed"], "removed");
        Refused(404, app, "queue/forget", ("id", id));
        Same(0, Post(app, "queue/forget", ("all", true))["removed"], "none left");

        LynCache.Reset();
        LynCache.Put("greeting", "hello from the cache", 60);
        LynCache.Put("for \"ever\" 🙂", 1);
        var c = Get(app, "cache");
        Same(Map(("store", "MemoryStore"), ("listed", true), ("error", null)), Pick(c, "store", "listed", "error"), "the store");
        AssertTrue(Convert.ToInt64(By(c, "entries", "key", "greeting")["expiresAt"]) >= Convert.ToInt64(c["now"]), "expires later");
        Same(null, By(c, "entries", "key", "for \"ever\" 🙂")["expiresAt"], "never expires");
        AssertFalse(Canonical(c).Contains("hello from the cache"), "keys only");
        Refused(422, app, "cache/forget");
        Refused(422, app, "cache/forget", ("key", 7));
        Post(app, "cache/forget", ("key", "greeting"));
        AssertTrue(LynCache.Get("greeting") is null, "forgotten");
        Post(app, "cache/flush");
        AssertTrue(LynCache.Get("for \"ever\" 🙂") is null, "flushed");
        LynCache.Use(new LynCache.FileStore(MakeTempDir()));
        LynCache.Put("on disk", "x", 60);
        AssertEqual("on disk", By(Get(app, "cache"), "entries", "key", "on disk")["key"], "FileStore lists its keys");
        LynCache.Use(new Unlisted());
        Same(Map(("store", "Unlisted"), ("listed", false), ("entries", List())), Pick(Get(app, "cache"), "store", "listed", "entries"), "a store that can't list");
        LynCache.Use(new Broken_());
        Same("the cache server is away", Get(app, "cache")["error"], "a store that doesn't answer");
        LynCache.Reset();
    });

    private class Unlisted : LynCache.IStore
    {
        public object? Get(string key) => null;
        public object? Put(string key, object? value, int? ttlSeconds) => value;
        public object? Remember(string key, int? ttlSeconds, Func<object?> loader) => loader();
        public long Increment(string key, long by, int? ttlSeconds) => by;
        public void Forget(string key) { }
        public void Flush() { }
    }

    private sealed class Broken_ : Unlisted, LynCache.IListing
    {
        public List<LynCache.Listed> Entries(int most) => throw new IOException("the cache server is away");
    }

    private static void ProfilerEntries() => InApp(Shop(), app =>
    {
        var rpc = With(Local, "X-Lyn-Rpc", "1");
        Call(app, "GET", "/?token=tok-in-the-url&page=2", Local);
        Call(app, "POST", "/_lyn/rpc", rpc, Map(("fn", "saveNote"), ("args", List("hello", "hunter2-password"))));
        Call(app, "POST", "/_lyn/rpc", rpc, Map(("fn", "saveNote"), ("args", List("boom"))));
        Call(app, "GET", "/api/ping", With(Local, "Authorization", "Bearer secret-bearer", "X-Api-Key", "key-in-header", "Referer", "http://localhost/?reset_token=tok-in-referer"));
        Ask(app, "GET", "", Local);
        var entries = Items(Get(app, "profiler"), "entries");
        AssertEqual(4, entries.Count, "Studio's own requests aren't recorded");
        Same(Map(("kind", "endpoint"), ("pattern", "/api/ping"), ("handler", "ping"), ("params", Map())), Value(entries, 0, "route"), "newest first; an endpoint");
        Same(Map(("error", "note store is gone"), ("status", 500)), Pick(At(entries, 1), "error", "status"), "an error");
        Same("saveNote", Value(entries, 2, "route", "handler"), "a server function");
        Same("page", Value(entries, 3, "route", "kind"), "a page");
        string text = Canonical(entries);
        foreach (string secret in new[] { "tok-in-the-url", "hunter2-password", "secret-bearer", "key-in-header", "tok-in-referer" }) AssertNotContains(text, secret, secret + " is shown");
        AssertContains(text, "hello");
        Same(1, Get(app, "overview")["recentErrors"], "recentErrors");
        // What a request says under a secret name is hidden wherever it comes again, a number too
        Post(app, "profiler/clear");
        Call(app, "POST", "/api/ping?code=482913&n=17&next=%2Freset%3Ftoken%3Dabcdef", With(Local, "Content-Type", "application/json"), Map(("password", 482913L), ("token", 17), ("nested", List(Map(("next", "/reset?token=abcdef"), ("page", "/list?q=x")))), ("same", 482913L)));
        text = Canonical(Get(app, "profiler")["entries"]);
        AssertNotContains(text, "482913");
        AssertNotContains(text, "abcdef");
        AssertContains(text, "n=17", "a number as short as that is in every text");
        AssertContains(text, "/list?q=x");
        Post(app, "profiler/clear");
        Same(List(), Get(app, "profiler")["entries"], "cleared");
    });

    private static void Components()
    {
        string dir = Shop();
        InApp(dir, app =>
        {
            var c = Get(app, "ui/catalog");
            Same(Map(("componentsDir", "ui/components"), ("componentsNamespace", "Lyn.Compiled"), ("tables", List())), Pick(c, "componentsDir", "componentsNamespace", "tables"), "where they go");
            AssertTrue(Items(c, "files").Contains("ui/pages/index.lyncs"), "files");
            Same(false, By(c, "catalog", "name", "DataTable")["installed"], "not installed");
            foreach (object? none in new object?[] { null, "", " " }) Refused(400, app, "ui/add", ("name", none));
            Refused(422, app, "ui/add", ("name", List("DataTable")));
            Refused(500, app, "ui/add", ("name", "Nope"));
            Refused(500, app, "ui/add", ("name", "../DataTable"));
            Same("ui/components/DataTable.lyncs", Post(app, "ui/add", ("name", "DataTable"))["path"], "its file");
            Same(true, By(Get(app, "ui/catalog"), "catalog", "name", "DataTable")["installed"], "installed");
            AssertContains(Refused(500, app, "ui/add", ("name", "DataTable")), "already exists");
            Refused(422, app, "ui/add", ("name", "DataTable"), ("force", "yes"));
            Post(app, "ui/add", ("name", "DataTable"), ("force", true));

            Refused(400, app, "ui/crud");
            foreach (string bad in new[] { "../", "1book", "🙂", "?" }) Refused(500, app, "ui/crud", ("model", bad));
            var crud = Post(app, "ui/crud", ("model", "Book"), ("fields", "title:string,price:float:nullable,sold:bool:nullable"));
            Same(Map(("path", "ui/pages/books.lyncs"), ("component", "BooksPage"), ("table", "books"), ("route", "/books"), ("mode", "Paginated DataTable")),
                Pick(crud, "path", "component", "table", "route", "mode"), "the page");
            AssertTrue(System.Text.RegularExpressions.Regex.IsMatch((string)crud["migration"]!, @"\Adatabase/migrations/M\d{4}_\d\d_\d\d_\d{6}_create_books\.cs\z"), "the migration of the table that isn't there yet: " + crud["migration"]);
            AssertContains(Refused(500, app, "ui/crud", ("model", "Book")), "already exists");
            Refused(422, app, "ui/crud", ("model", "Book"), ("auth", "yes"));
            Same(Map(("mode", "VirtualList"), ("route", "/user_notes")), Pick(Post(app, "ui/crud", ("model", "UserNote"), ("virtual", true), ("auth", true)), "mode", "route"), "one scrolling list");
            Same(List(), Get(app, "diagnostics")["problems"], "the pages compile");

            // And the page works on the table its migration makes
            LynDb.Connect(Path.Combine(dir, "crud.sqlite"));
            Same(2, Items(Post(app, "migrations/run"), "applied").Count, "both tables");
            var t = new LynAppTester(app);
            var made = At(t.Rpc("createBook", Map(("title", "Dune"), ("price", "9.5"), ("sold", "true"))).AssertOk().Json(), "result");
            Same(Map(("id", 1), ("title", "Dune"), ("price", 9.5), ("sold", 1)), Pick(made, "id", "title", "price", "sold"), "a new row");
            t.Rpc("createBook", Map(("title", ""), ("price", "x"))).AssertStatus(422);
            t.Get("/books").AssertOk().AssertSee("Dune");
            Same(1, Value(t.Rpc("listBooks", "dun", "title", "asc", 1, 15).AssertOk().Json(), "result", "total"), "found by part of its title");
            Same(1, Value(t.Rpc("listBooks", "", "id; DROP TABLE books", "x", 0, 99999).AssertOk().Json(), "result", "total"), "odd arguments do nothing");
            Same("Dune Messiah", Value(t.Rpc("updateBook", "1", Map(("title", "Dune Messiah"))).AssertOk().Json(), "result", "title"), "changed");
            Same(true, t.Rpc("deleteBook", "1").AssertOk().Json()["result"], "deleted");
            t.Rpc("deleteBook", "1").AssertStatus(404); // once
            AssertEqual(401, t.Get("/user_notes").Status);
            AssertEqual(401, t.Rpc("listUserNotes").Status);

            Refused(400, app, "ui/export");
            foreach (string file in new[] { "../secret.lyncs", "ui/../../x.lyncs", "ui/pages/../pages/index.lyncs" }) Refused(400, app, "ui/export", ("file", file));
            foreach (string file in new[] { ".env", "lyn.json", "app/LynStartup.cs", "ui/pages/nope.lyncs", "/etc/hosts", "ui/pages" }) Refused(404, app, "ui/export", ("file", file));
            if (!OperatingSystem.IsWindows())
            {
                File.CreateSymbolicLink(Path.Combine(dir, "ui", "components", "Link.lyncs"), Path.Combine(dir, ".env"));
                Refused(404, app, "ui/export", ("file", "ui/components/Link.lyncs"));
                File.Delete(Path.Combine(dir, "ui", "components", "Link.lyncs"));
            }
            var bundle = At(Post(app, "ui/export", ("file", "ui/components/DataTable.lyncs"), ("name", "MyTable"), ("author", "Ada")), "bundle");
            Same(Map(("schema", "lyn-ui/v1"), ("name", "MyTable"), ("author", "Ada")), Pick(bundle, "schema", "name", "author"), "a bundle");
            Refused(400, app, "ui/install");
            foreach (string path in new[] { ".env", Path.Combine(dir, ".env"), "https://example.com/x.json", "[]", "{}" })
                AssertNotContains(Refused(500, app, "ui/install", ("bundle", path)), Secret, "a path isn't read");
            string json = LynJson.Stringify(Map(("schema", UiKit.Schema), ("name", "Hello"), ("language", "lyncs"), ("source", "public LynNode Hello() { return (<b>hi</b>); }")));
            Same("ui/components/Hello.lyncs", Post(app, "ui/install", ("bundle", json))["path"], "installed");
            Refused(500, app, "ui/install", ("bundle", json));
            Same(List(), Get(app, "diagnostics")["problems"], "and everything compiles");
        });
    }

    internal const string DemoCsp = "sandbox allow-scripts; frame-ancestors 'self'; form-action 'none'; base-uri 'none'";
    internal const string AtCommit = "0123456789012345678901234567890123456789";

    private static void OnlineComponents()
    {
        const string card = "public LynNode Card(string title) { int n = state(0); return (<button onClick={() => { n++; }}>{title} {n}</button>); }";
        const string demo = "public LynNode Demo() { return (<Card title=\"From the demo\" />); }";
        string dir = Shop();
        InApp(dir, app =>
        {
            var asked = new List<string>();
            RemoteRegistry.SetFetcher(url =>
            {
                lock (asked) asked.Add(url);
                if (url.Contains("api.github.com/repos/acme/ui/commits/")) return new(200, "{\"sha\":\"" + AtCommit + "\"}");
                if (url.EndsWith("/registry.json", StringComparison.Ordinal))
                    return new(200, "{\"schema\":\"lyn-registry/v1\",\"components\":[{\"name\":\"Card\",\"version\":\"1.2.0\",\"description\":\"A card\",\"category\":\"Layout\",\"tags\":[\"card\"],"
                        + "\"file\":\"components/Layout/Card/component/Card.lyncs\",\"demo\":\"components/Layout/Card/demo/Demo.lyncs\"}]}");
                if (url.EndsWith("/Card.lyncs", StringComparison.Ordinal)) return new(200, card);
                if (url.EndsWith("/Throws.lyncs", StringComparison.Ordinal))
                    return new(200, "public LynNode Demo() { if (DateTime.Now.Year > 1) throw new InvalidOperationException(\"no demo today\"); return (<Card title=\"x\" />); }");
                return url.EndsWith("/Demo.lyncs", StringComparison.Ordinal) ? new(200, demo) : new(404, "");
            });
            var list = Get(app, "ui/remote?repo=acme/ui");
            AssertEqual(AtCommit, list["commit"]);
            var item = By(list, "items", "name", "Card");
            Same(false, item["installed"], "installed");
            string file = (string)item["file"]!;
            AssertEqual(500, Ask(app, "GET", "ui/remote?repo=../x", FromStudio).Status);
            AssertEqual(400, Ask(app, "GET", "ui/remote/preview", FromStudio).Status);
            AssertEqual(card, Get(app, "ui/remote/preview?repo=acme/ui&file=" + file)["source"]);

            var frame = With(Local, "Sec-Fetch-Site", "same-origin");
            var shown = Ask(app, "GET", $"ui/remote/demo?repo=acme/ui&file={file}&demo={item["demo"]}", frame);
            AssertEqual(200, shown.Status, shown.Body());
            AssertContains(shown.Body(), "From the demo");
            AssertContains(shown.Body(), "padding:16px");
            var missing = Ask(app, "GET", $"ui/remote/demo?repo=acme/ui&file={file}&demo=components/Layout/Card/demo/None.lyncs", frame);
            AssertEqual("500 text/plain; charset=utf-8", missing.Status + " " + missing.Header("Content-Type"));
            AssertContains(missing.Body(), "None.lyncs");
            var thrown = Ask(app, "GET", $"ui/remote/demo?repo=acme/ui&file={file}&demo=components/Layout/Card/demo/Throws.lyncs", frame);
            AssertEqual("500 text/plain; charset=utf-8", thrown.Status + " " + thrown.Header("Content-Type"), "a demo that throws");
            AssertContains(thrown.Body(), "no demo today");
            foreach (var r in new[] { shown, missing, thrown })
                AssertEqual($"SAMEORIGIN no-store {DemoCsp}", $"{r.Header("X-Frame-Options")} {r.Header("Cache-Control")} {r.Header("Content-Security-Policy")}", "a demo's headers");
            AssertFalse(app.Project.Components.ContainsKey("Card"), "the demo isn't part of the app");

            Refused(400, app, "ui/remote/install");
            foreach (string odd in new[] { "main", AtCommit[..39], AtCommit + "0", "", "../x" }) Refused(422, app, "ui/remote/install", ("repo", "acme/ui"), ("file", file), ("commit", odd));
            asked.Clear();
            var done = Post(app, "ui/remote/install", ("repo", "acme/ui"), ("file", file), ("commit", AtCommit));
            Same(Map(("path", "ui/components/Card.lyncs"), ("commit", AtCommit)), Pick(done, "path", "commit"), "installed");
            AssertTrue(asked.Count == 1 && asked[0].Contains(AtCommit), "read at that commit: " + string.Join(' ', asked));
            AssertEqual(card, File.ReadAllText(Path.Combine(dir, "ui/components/Card.lyncs")));
            AssertContains(File.ReadAllText(Path.Combine(dir, "lyn-ui.lock.json")), AtCommit);
            Same(true, By(Get(app, "ui/remote?repo=acme/ui"), "items", "name", "Card")["installed"], "installed now");
        });
    }
}
