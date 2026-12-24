using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Lyn;
using Lyn.Admin;
using Lyn.Auth;
using Lyn.Db;
using Lyn.Env;
using Lyn.Http;
using Lyn.Json;
using Lyn.Studio;
using Lyn.Testing;
using Lyn.Ui;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>The Admin Console's pages and API against lyn-php's docs/studio-api.md, and the samples it shows, which are compiled.</summary>
public static class AdminContractTests
{
    private const string LynJsonFile = """{"name":"Shop"}""";
    private const string Home = "public LynNode Home() { return (<h1>Shop</h1>); }";
    private static readonly Dictionary<string, string> Local = new() { ["Host"] = "localhost:8080", ["Content-Type"] = "application/json" };
    private static readonly Dictionary<string, string> Console = With(Local, "X-Lyn-Admin", "1");
    private static readonly HashSet<string> Compared = new(StringComparer.Ordinal);

    private static LynResponse Api(LynApp app, string method, string action, object? body = null, params string[] headers) =>
        Call(app, method, "/_lyn/admin/api/" + action, With(Console, headers), body);

    private static Dictionary<string, object?> Answer(LynApp app, string method, string action, object? body = null, params string[] headers) => Fine(action, Api(app, method, action, body, headers));

    private static Dictionary<string, object?> Fine(string action, LynResponse res)
    {
        AssertEqual(200, res.Status, $"{action}: {res.Status} {res.Body()}");
        var answer = LynJson.ParseObject(res.Body());
        Same(true, answer["ok"], action + " is ok");
        ContractShapes.Check(action, answer);
        Compared.Add(action.Split('?')[0]);
        return answer;
    }

    private static Dictionary<string, object?> Refused(int status, LynResponse res, string what)
    {
        AssertEqual(status, res.Status, $"{what}: {res.Status} {res.Body()}");
        var answer = LynJson.ParseObject(res.Body());
        Same(false, answer["ok"], what + " isn't ok");
        AssertTrue(answer["error"] is string { Length: > 0 }, what + " says why: " + res.Body());
        return answer;
    }

    private static void InApp(string dir, Action<LynApp> test) => StudioContractTests.InApp(dir, app =>
    {
        AdminPanel.ClearRateLimits();
        test(app);
    });

    private static Dictionary<string, object?> Account(object id, string name, string email, string role, string password = "right") =>
        Map(("id", id), ("name", name), ("email", email), ("role", role), ("password", LynAuth.HashPassword(password, 1000)));

    public static void Run() => Suite("Admin Console contract", () =>
    {
        Test("the three pages are lyn-php's files, placeholders apart", Pages);
        Test("guards: every action refuses other hosts, sites and computers, and says which method it takes", Guards);
        Test("schema: groups, items and parameters", Schema);
        Test("invoke: results, validation, the target's own rules, errors", Invoke);
        Test("docs: the nine sections, their tokens and icons", Docs);
        Test("the samples of the Docs tab compile and work", DocsSamples);
        Test("the samples of the pages' texts compile", TextSamples);
        Test("sign-in: accounts, quick sign-in, attempts per address and per account", SignIn);
        Test("sessions: changed, expired and foreign ones, and accounts that go or change", Sessions);
        Test("access control: permissions, roles, groups, who may change them", AccessControl);
        Test("odd bodies and values are refused with their reason", OddBodies);
        Test("production: without a guard there is no console", Production);
        Test("every answer the contract describes was compared", () =>
            Same(Array.Empty<string>(), ContractShapes.Actions.Where(a => a == "schema" || a.StartsWith("rbac", StringComparison.Ordinal)).Except(Compared), "not compared"));
    });

    private static void Pages() => InApp(Project("lyn.json", """{"name":"Ada & Co"}""", "ui/pages/index.lyncs", Home), app =>
    {
        static string Filled(string file, string title, string prefix, params string[] more)
        {
            string page = SharedUi.File(file).Replace("__BASE_JSON__", LynJson.Quote(prefix)).Replace("__ADMIN_TITLE__", title).Replace("__ADMIN_PREFIX__", prefix);
            for (int i = 0; i < more.Length; i += 2) page = page.Replace(more[i], more[i + 1]);
            return page;
        }
        const string title = "Ada &amp; Co Admin", prefix = "/_lyn/admin";
        var page = Call(app, "GET", prefix, Local);
        AssertEqual(200, page.Status);
        AssertTrue(Filled("admin.html", title, prefix) == page.Body(), "the console");
        AssertEqual("text/html; charset=utf-8", page.Header("Content-Type"));
        foreach (var (name, value) in new[]
        {
            ("Cache-Control", "no-store"), ("X-Content-Type-Options", "nosniff"), ("X-Frame-Options", "DENY"), ("Content-Security-Policy", "frame-ancestors 'none'"),
            ("Cross-Origin-Resource-Policy", "same-origin"), ("Referrer-Policy", "no-referrer")
        }) AssertEqual(value, page.Header(name), name);

        // On a developer's localhost the sign-in page lists the administrators
        LynAuth.RegisterUsers(new[] { Account(1, "Ada </script>", "ada@example.com", "admin"), Account(2, "Bob", "bob@example.com", "member") });
        AssertTrue(Filled("admin-login.html", title, prefix, "__LOGIN_JSON__",
            "{\"studioUrl\":\"/_lyn/studio\",\"devAccounts\":[{\"id\":\"1\",\"name\":\"Ada \\u003C/script\\u003E\",\"email\":\"ada@example.com\",\"role\":\"admin\"}]}")
            == Call(app, "GET", prefix + "/login", Local).Body(), "the sign-in page: " + Regex.Match(Call(app, "GET", prefix + "/login", Local).Body(), "const LOGIN = .*").Value);
        var remote = Call(app, "GET", prefix + "/login", With(Local, "X-Forwarded-For", "203.0.113.9"));
        AssertTrue(remote.Status == 403 && !remote.Body().Contains("ada@example.com") && !remote.Body().Contains("<form"), "through a proxy there is no page, and it names no account");
        LynEnv.Set("LYN_ADMIN_HOSTS", "myapp.test");
        AssertTrue(Filled("admin-login.html", title, prefix, "__LOGIN_JSON__", "{\"studioUrl\":\"/_lyn/studio\",\"devAccounts\":[],\"openAtLocalhost\":true}")
            == Call(app, "GET", prefix + "/login", With(Local, "Host", "myapp.test")).Body(), "the developer at another name reads where the list is");
        LynEnv.Reset();

        app.Admin(new AdminPanel.Config { Guard = _ => false, Title = "Ops <b>", Prefix = "ops/" });
        var forbidden = Call(app, "GET", "/ops", Local);
        AssertEqual(403, forbidden.Status);
        AssertTrue(Filled("admin-forbidden.html", "Ops &lt;b&gt;", "/ops", "__REASON__", "Your request was rejected by the configured admin guard.") == forbidden.Body(), "the refusal page");
        AssertEqual(404, Call(app, "GET", prefix, Local).Status, "the old address");
        foreach (string file in new[] { "admin.html", "login.html", "forbidden.html" })
            AssertFalse(File.Exists(Path.Combine(RepoRoot, "src/Lyn.Cs/Admin/Resources", file)), "no second copy of " + file);
    });

    private static void Guards() => InApp(Project("lyn.json", LynJsonFile, "ui/pages/index.lyncs", Home), app =>
    {
        foreach (var (method, action) in new[]
        {
            ("GET", "schema"), ("POST", "invoke"), ("GET", "docs"), ("GET", "rbac"), ("GET", "rbac/inspect?userId=1"), ("POST", "rbac/permissions"), ("POST", "rbac/roles"),
            ("POST", "rbac/groups"), ("DELETE", "rbac/roles"), ("POST", "login"), ("POST", "logout"), ("POST", "dev-login")
        })
        {
            object? body = method == "GET" ? null : Map();
            string what = method + " " + action, path = "/_lyn/admin/api/" + action;
            Refused(403, Call(app, method, path, Local, body), what + " without X-Lyn-Admin");
            Refused(403, Call(app, method, path, With(Local, "X-Lyn-Admin", "0"), body), what + " with another value");
            foreach (var (name, value) in new[] { ("Sec-Fetch-Site", "cross-site"), ("Sec-Fetch-Site", "same-site"), ("Origin", "https://evil.example"), ("Host", "evil.example"), ("Host", "\0"), ("Host", "\u00ff") })
                Refused(403, Api(app, method, action, body, name, value), $"{what} with {name}: {value}");
            AssertEqual("no-store", Api(app, method, action, body).Header("Cache-Control"), what + " is never stored");
            if (!action.Contains("log")) Refused(403, Call(app, method, path, Console, body, "203.0.113.7"), what + " from another machine");
        }
        Refused(403, Call(app, "POST", "/_lyn/admin/api/dev-login", Console, Map(("id", "1")), "203.0.113.7"), "quick sign-in from another machine");
        foreach (var (method, action, allow) in new[]
        {
            ("POST", "schema", "GET"), ("GET", "invoke", "POST"), ("POST", "docs", "GET"), ("POST", "rbac", "GET"), ("POST", "rbac/inspect", "GET"), ("GET", "rbac/roles", "POST, DELETE"),
            ("GET", "rbac/groups", "POST, DELETE"), ("GET", "rbac/permissions", "POST, DELETE"), ("GET", "login", "POST"), ("GET", "logout", "POST"), ("GET", "dev-login", "POST")
        })
        {
            var res = Api(app, method, action, method == "POST" ? Map() : null);
            Refused(405, res, method + " " + action);
            AssertEqual(allow, res.Header("Allow"), action + " says which method it takes");
        }
        foreach (string page in new[] { "/_lyn/admin", "/_lyn/admin/login" })
            AssertEqual("405 GET, HEAD", Call(app, "POST", page, Local, Map()) is var r ? r.Status + " " + r.Header("Allow") : "", "POST " + page);
        Refused(404, Api(app, "GET", "nothing"), "an unknown action");
        AssertEqual(404, Call(app, "GET", "/_lyn/admin/nothing", Local).Status, "an unknown page");

        // The console of an app that asks for a permission answers with 401, then 403
        LynAuth.RegisterUsers(new[] { Account(2, "Bob", "bob@example.com", "member") });
        app.Admin(new AdminPanel.Config { Ability = "console" });
        app.Use((req, next) =>
        {
            if (req.Header("x-user") is not null) req.User = Map(("id", 2), ("name", "Bob"), ("role", "member"));
            return next(req);
        });
        foreach (string action in new[] { "schema", "docs", "rbac" })
        {
            Refused(401, Api(app, "GET", action), action + " when nobody is signed in");
            Refused(403, Api(app, "GET", action, null, "X-User", "bob"), action + " without the ability");
        }
    });

    private static string Shop() => Project("lyn.json", LynJsonFile,
        "app/LynStartup.cs", """
            using System;
            using System.Collections.Generic;
            using Lyn;
            using Lyn.Http;
            public sealed class Office : ILynMiddleware
            {
                public LynResponse Handle(LynRequest req, Func<LynRequest, LynResponse> next) => req.Header("x-office") is null
                    ? LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Office hours only" }, 403) : next(req);
            }
            public static class LynStartup
            {
                public static void Configure(LynApp app)
                {
                    AdminGroups.Group("Users", "users", 2, "Accounts");
                    AdminRegistry.Register("flush", group: "Operations", type: AdminType.Action, order: 5, title: "Flush",
                        handler: (args, req) => new Dictionary<string, object?> { ["tag"] = args["tag"] },
                        parameters: new() { new("tag", "string", Required: false, DefaultValue: "all"), new("rows", "list", Required: false), new("any", "object", Required: false) });
                }
            }
            """,
        "ui/pages/index.lyncs", """
            [Admin(Group = "Users", Type = AdminType.Form, Title = "Greet")]
            public Dict greet(string name) { return dict("hello", name); }
            public Dict ping() { return dict("pong", true); }
            public LynNode Home() { return (<button onClick={() => { ping(); }}>Ping</button>); }
            """,
        "ui/api/users.lyncs", """
            /// <summary>Everyone with an account.</summary>
            [Admin(Group = "Users", Type = AdminType.Table, Title = "All Users", Order = 1, Columns = new[] { "id", "name" })]
            [AdminField("role", Options = new[] { "admin=Administrator", "member" }, Help = "Filter")]
            [Auth("admin")] [RateLimit(Max = 60, Per = 60)]
            [Route("/api/admin/users")]
            public Dict listUsers(string role = "", int page = 1, bool active = false, double rating = 0.0) { return dict("items", list(dict("id", 1, "name", "Ada"))); }
            [Admin(Group = "Users", Type = AdminType.Import, Title = "Import")]
            [Route("/api/admin/teams/{teamId}/import", "POST")]
            public Dict importTeam(int teamId, UploadedFile? file, bool dryRun = false, DateOnly? dueDate = null) { return dict("ok", true); }
            [Route("/api/admin/reports/summary")]
            public Dict reportSummary() { return dict("open", 3); }
            [Admin(Group = "Operations", Title = "Rename")] [Middleware(typeof(Office))]
            public Dict renameUser(string name) {
                validate(dict("name", name), stringMap("name", "required|min:3"));
                if (name == "taken") throw new LynErrors.HttpError("That name is taken", 409);
                if (name == "boom") throw new InvalidOperationException("store is gone");
                return dict("name", name);
            }
            """);

    private static Dictionary<string, Dictionary<string, object?>> By(object? list, string key) =>
        ((List<object?>)list!).Cast<Dictionary<string, object?>>().ToDictionary(o => (string)o[key]!, StringComparer.Ordinal);

    private static void Schema() => InApp(Shop(), app =>
    {
        var s = Answer(app, "GET", "schema");
        Same(Map(("title", "Shop Admin"), ("prefix", "/_lyn/admin"), ("rpcPath", "/_lyn/rpc"), ("studioUrl", "/_lyn/studio"), ("mode", "dev-loopback"), ("loggedIn", false), ("user", null)),
            Pick(s, "title", "prefix", "rpcPath", "studioUrl", "mode", "loggedIn", "user"), "the console");
        AssertEqual("lyn-cs", Value(s, "framework", "id"));
        Same(List("groups", "login", "devLogin", "rbac", "rbac.inspect", "docs", "csv.import", "csv.export"), s["features"], "every feature");
        foreach (string token in new[] { "{name}", "{nameJson}", "{iconJson}", "{descriptionJson}", "{order}", "{nextOrder}", "{slug}", "{slugIdent}" })
            AssertContains((string)Value(s, "text", "groupSnippet")!, token);
        Same(Map(("total", 6), ("endpoints", 3), ("rpcs", 0), ("adminRpcs", 3)), Pick(At(s, "counts"), "total", "endpoints", "rpcs", "adminRpcs"), "counts");
        var groups = By(s["groups"], "name");
        Same(Map(("name", "Users"), ("slug", "users"), ("icon", "users"), ("order", 2), ("description", "Accounts"), ("count", 3), ("types", Map(("table", 1), ("form", 1), ("import", 1)))),
            groups["Users"], "a configured group");
        AssertTrue(groups.ContainsKey("Reports") && groups.ContainsKey("Operations"), "groups of routes and registered items: " + string.Join(", ", groups.Keys));

        var items = By(s["items"], "id");
        foreach (var (id, it) in items)
            foreach (var p in By(it["params"], "name").Values)
            {
                AssertTrue(p["valueType"] is "int" or "float" or "bool" or "string" or "array" or "mixed", $"{id}: valueType {p["valueType"]}");
                AssertTrue(it["kind"] is "endpoint" ? p["source"] is "query" or "path" or "body" or "file" : p["source"] is "arg", $"{id}: source {p["source"]}");
                AssertTrue(p["placeholder"] is string && p["help"] is string, "text, empty when it isn't set");
            }
        var list = items["endpoint:GET:/api/admin/users"];
        Same(Map(("kind", "endpoint"), ("group", "Users"), ("groupSlug", "users"), ("type", "table"), ("title", "All Users"), ("description", "Everyone with an account."), ("order", 1),
            ("ability", "admin"), ("method", "GET"), ("path", "/api/admin/users"), ("fn", "listUsers"), ("hasUpload", false), ("columns", List("id", "name")), ("danger", false), ("autoLoad", true),
            ("submitLabel", "Load"), ("discovery", "attribute"), ("icon", ""), ("confirm", null), ("source", "ui/api/users.lyncs:6"),
            ("attributes", List("[Auth(\"admin\")]", "[RateLimit(60/60s)]", "[Admin(Users:table)]"))),
            Pick(list, "kind", "group", "groupSlug", "type", "title", "description", "order", "ability", "method", "path", "fn", "hasUpload", "columns", "danger", "autoLoad", "submitLabel",
                "discovery", "icon", "confirm", "source", "attributes"), "an endpoint");
        var ps = By(list["params"], "name");
        Same(Map(("input", "select"), ("valueType", "string"), ("source", "query"), ("required", false), ("default", ""), ("help", "Filter"), ("placeholder", ""), ("rows", 3),
            ("options", List(Map(("value", "admin"), ("label", "Administrator")), Map(("value", "member"), ("label", "member"))))),
            Pick(ps["role"], "input", "valueType", "source", "required", "default", "help", "placeholder", "rows", "options"), "a parameter with options");
        AssertEqual("int number", $"{ps["page"]["valueType"]} {ps["page"]["input"]}");
        AssertEqual("bool checkbox", $"{ps["active"]["valueType"]} {ps["active"]["input"]}");
        AssertEqual("float number any", $"{ps["rating"]["valueType"]} {ps["rating"]["input"]} {ps["rating"]["step"]}");
        var import = items["endpoint:POST:/api/admin/teams/{teamId}/import"];
        Same(Map(("placeholders", List("teamId")), ("hasUpload", true)), Pick(import, "placeholders", "hasUpload"), "an upload");
        ps = By(import["params"], "name");
        AssertEqual("path file body", $"{ps["teamId"]["source"]} {ps["file"]["source"]} {ps["dryRun"]["source"]}");
        AssertEqual("date", ps["dueDate"]["input"]);
        var summary = items["endpoint:GET:/api/admin/reports/summary"];
        AssertEqual("convention stats", $"{summary["discovery"]} {summary["type"]}", "found by its path");
        AssertEqual("admin_rpc arg", $"{items["admin_rpc:greet"]["kind"]} {By(items["admin_rpc:greet"]["params"], "name")["name"]["source"]}", "a server function with [Admin]");
        AssertEqual("admin_rpc", items["admin_rpc:renameUser"]["kind"], "an admin-only function");
        Same(List("[Middleware(Office)]", "[Admin(Operations:action)]"), items["admin_rpc:renameUser"]["attributes"], "its attributes");
        AssertFalse(items.ContainsKey("rpc:ping"), "a page's own function isn't the console's");
        app.Admin(new AdminPanel.Config { IncludeAll = true });
        AssertEqual("rpc", By(Answer(app, "GET", "schema")["items"], "id")["rpc:ping"]["kind"], "unless the app asks for all");
        Same(Map(("pong", true)), Fine("invoke", Run(app, "rpc:ping"))["result"], "and it can be called");
        var reg = items["registered:flush"];
        ps = By(reg["params"], "name");
        AssertEqual("admin_rpc registered string array mixed", $"{reg["kind"]} {reg["discovery"]} {ps["tag"]["valueType"]} {ps["rows"]["valueType"]} {ps["any"]["valueType"]}");
    });

    private static LynResponse Run(LynApp app, string id, Dictionary<string, object?>? args = null, params string[] headers) => Api(app, "POST", "invoke", Map(("id", id), ("args", args ?? Map())), headers);

    private static void Invoke() => InApp(Shop(), app =>
    {
        var r = Fine("invoke", Run(app, "admin_rpc:greet", Map(("name", "Ada 🙂 </script>"))));
        Keys("invoke", r, "ok", "status", "result", "durationMs");
        Same(Map(("status", 200), ("result", Map(("hello", "Ada 🙂 </script>")))), Pick(r, "status", "result"), "its result");
        Same(Map(("tag", "routes")), Fine("invoke", Run(app, "registered:flush", Map(("tag", "routes"))))["result"], "a registered handler");

        // The target's own rules: [Auth] of the endpoint, though the item is listed for a local developer
        Refused(401, Run(app, "endpoint:GET:/api/admin/users"), "an endpoint for administrators, signed out");
        string rename = "admin_rpc:renameUser";
        Same(Map(("ok", false), ("status", 403), ("error", "Office hours only")), Pick(Refused(403, Run(app, rename, Map(("name", "Grace"))), "a middleware that says no"), "ok", "status", "error"), "in its words");
        Same(Map(("name", "Grace")), Fine("invoke", Run(app, rename, Map(("name", "Grace")), "X-Office", "1"))["result"], "and when it lets us in");
        r = Refused(422, Run(app, rename, Map(("name", "Al")), "X-Office", "1"), "a validation error");
        Keys("a validation error", r, "ok", "status", "error", "errors", "durationMs");
        AssertTrue(Items(r, "errors", "name").Count == 1, "problems per field, as lists: " + Canonical(r));
        r = Refused(409, Run(app, rename, Map(("name", "taken")), "X-Office", "1"), "an error of the function");
        Keys("an error of the function", r, "ok", "status", "error", "durationMs");
        AssertEqual("That name is taken", r["error"]);
        AssertEqual("store is gone", Refused(500, Run(app, rename, Map(("name", "boom")), "X-Office", "1"), "anything else")["error"], "said in development");
        Refused(404, Run(app, "rpc:nothing"), "an unknown item");
        Refused(400, Api(app, "POST", "invoke", Map()), "no item");
        // Only the console reaches an admin-only function
        var t = new LynAppTester(app);
        t.Rpc("renameUser", "Grace").AssertStatus(404);
        t.Rpc("flush", "all").AssertStatus(404);
    });

    private static void Docs() => InApp(Project("lyn.json", LynJsonFile, "ui/pages/index.lyncs", Home), app =>
    {
        var docs = Answer(app, "GET", "docs");
        Keys("docs", docs, "ok", "sections");
        var sections = Items(docs, "sections").Cast<Dictionary<string, object?>>().ToList();
        Same(List("quickstart", "discovery", "attributes", "groups", "types", "fields", "csv", "rbac", "security"), sections.Select(s => s["id"]), "the nine sections, in order");
        string page = SharedUi.File("admin.html");
        string icons = page[page.Position("const ICONS = {")..];
        icons = icons[..icons.Position("\n};")];
        bool Icon(string name) => Regex.IsMatch(icons, @"(?m)^\s*'?" + Regex.Escape(name) + @"'?\s*:");
        var tokens = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var s in sections)
        {
            Keys("a section", s, "id", "label", "icon", "keywords", "html");
            AssertTrue(Icon((string)s["icon"]!), "a known icon: " + s["icon"]);
            string html = (string)s["html"]!, id = (string)s["id"]!;
            foreach (Match m in Regex.Matches(html, @"\{\{([^}]*)}}"))
            {
                string[] parts = m.Groups[1].Value.Split(':');
                tokens.Add(parts[0] == "icon" ? "icon" : m.Groups[1].Value);
                if (parts[0] == "icon") AssertTrue(Icon(parts[1]), "a known icon: " + m.Value);
            }
            AssertEqual(Regex.Count(html, "<div"), Regex.Count(html, "</div>"), id + " closes its boxes");
            AssertEqual(Regex.Count(html, "<pre>"), Regex.Count(html, "<div class=\"code-wrap\">\\{\\{copy}}<pre>"), id + ": every sample can be copied");
            foreach (string other in new[] { "#[", "bootstrap.", "$app", "ui/Api", "@Admin", "@Route", ".lynj", "mapOf(", "src/LynStartup", "ntrusted Host" }) AssertNotContains(html, other, $"{id} is about this version, in C#: {other}");
        }
        Same(new[] { "copy", "count:endpoints", "count:groups", "count:rpcsAll", "count:total", "icon", "mode", "prefix", "rpcPath", "widget:discoveryRows" }, tokens, "the page's tokens, all of them");
        string all = Canonical(sections);
        AssertTrue(page.Contains("slice(0, 5)") && all.Contains("previews the first 5 rows"), "the CSV preview's size is the page's");
        // The error the troubleshooting table explains is the one that is sent, and the hash it advises works
        AssertContains(all, "Lyn Admin does not answer to Host");
        AssertContains(Api(app, "GET", "schema", null, "Host", "staging.example.com").Body(), "Lyn Admin does not answer to Host");
        string hash = LynAuth.HashPassword("secret", 1000);
        AssertTrue(hash.StartsWith("pbkdf2$", StringComparison.Ordinal) && LynAuth.VerifyPassword("secret", hash), "the advised hash");
    });

    private static List<string> Samples(string section)
    {
        var s = ((List<object?>)PortInfo.AdminDocs()!).Cast<Dictionary<string, object?>>().First(s => (string)s["id"]! == section);
        return Regex.Matches((string)s["html"]!, "<pre>(.*?)</pre>", RegexOptions.Singleline).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).ToList();
    }

    /// <summary>A class whose methods hold the samples.</summary>
    private static string CodeFile(string name, params string[] bodies) => """
        using System;
        using System.Collections.Generic;
        using Lyn;
        using Lyn.Admin;
        using Lyn.Auth;
        using Lyn.Cache;
        using Lyn.Db;
        using Lyn.Env;
        using Lyn.Http;
        using Lyn.Mail;
        using Lyn.Queue;
        using Lyn.Runtime;
        using Lyn.Schedule;
        using Lyn.Service;

        """ + $"public static class {name}\n{{\n" + string.Concat(bodies.Select((b, i) => $"    public static void S{i}(LynApp app)\n    {{\n{b}\n    }}\n")) + "}\n";

    private static void DocsSamples()
    {
        var types = Samples("types");
        var rbac = Samples("rbac");
        var flow = rbac[0].Split("\n\n").Select(p => string.Join('\n', p.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal))));
        string dir = Project("lyn.json", """{"name":"Acme","database":"samples.sqlite"}""", "ui/pages/index.lyncs", Home,
            "app/LynStartup.cs", Samples("quickstart")[0],
            "app/Samples.cs", CodeFile("Samples", Samples("attributes")[0], Samples("groups")[0], Samples("security")[0], Samples("discovery")[1]),
            "ui/api/quickstart.lyncs", Samples("quickstart")[1],
            "ui/api/discovery.lyncs", Samples("discovery")[0],
            "ui/api/types.lyncs", $"private object stats() {{\n{types[0]}\n}}\nprivate object table() {{\n{types[1]}\n}}\nprivate object chart() {{\n{types[2]}\n}}\n{types[3]}",
            "ui/api/fields.lyncs", Samples("fields")[0],
            "ui/api/csv.lyncs", Samples("csv")[0],
            "ui/components/rbac.lyncs", rbac[1].Replace("...", "") + "\n" + rbac[2] + "\npublic void deleteTask(int id) {}\npublic LynNode Flow(int id, int projectId) { return (<main>\n" + string.Join('\n', flow) + "\n</main>); }");
        InApp(dir, app =>
        {
            LynDb.Connection().Execute("CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT, email TEXT UNIQUE, role TEXT, title TEXT, password TEXT)");
            LynDb.Connection().Execute("CREATE TABLE orders (id INTEGER PRIMARY KEY, status TEXT)");
            AssertEqual("Acme Admin", app.AdminPanel!.Title, "the quickstart's startup class ran");
            AssertTrue(app.Project.Components.ContainsKey("SprintAnalyticsCard") && app.Project.FindCompiledType("Samples") is not null, "the samples are part of the app");

            // And they work: add someone, change them, import a file
            app.Admin(new AdminPanel.Config { Guard = _ => true });
            app.Use((req, next) => { req.User = Map(("id", 1), ("name", "Ada"), ("role", "admin")); return next(req); });
            LynAuth.DefineGate("admin", _ => true);
            var made = At(Fine("invoke", Run(app, "admin_rpc:createAdminUser", Map(("name", " Ada "), ("email", "ADA@example.com")))), "result");
            AssertEqual("Ada ada@example.com member", $"{made["name"]} {made["email"]} {made["role"]}");
            var t = new LynAppTester(app);
            // Accounts of a users table sign in by email or username
            LynDb.Connection().Execute("ALTER TABLE users ADD COLUMN username TEXT");
            LynDb.Table("users").Where("id", made["id"]!).Update(Map(("username", "ada"), ("password", LynAuth.HashPassword("right", 1000))));
            app.Admin(new AdminPanel.Config { Ability = "admin" });
            foreach (string field in new[] { "email", "username" }) foreach (string name in new[] { "ada@example.com", "ADA@Example.com", "ada" })
            {
                AdminPanel.ClearRateLimits();
                Fine("login", Api(app, "POST", "login", Map((field, name), ("password", "right"))));
                Refused(401, Api(app, "POST", "login", Map((field, name), ("password", "wrong"))), "a wrong password");
            }
            Refused(401, Api(app, "POST", "login", Map(("email", "nobody"), ("password", "right"))), "no such account");
            app.Admin(new AdminPanel.Config { Guard = _ => true });
            Same(1, t.Get("/api/admin/kpis").AssertOk().Json()["users"], "adminKpis");
            Fine("invoke", Run(app, "endpoint:PATCH:/api/admin/users/{userId}/role", Map(("userId", made["id"]), ("role", "lead"))));
            AssertEqual("lead", LynDb.Table("users").Find(made["id"]!)!["role"], "updateUserRole");
            byte[] csv = Encoding.UTF8.GetBytes("\uFEFFName,Email,Role,Title\r\n\"Lin, Maya\",maya@example.com,,\r\nBad,nope,member,\r\nAda,ada@example.com,admin,\r\n");
            foreach (bool dryRun in new[] { true, false })
            {
                var done = t.PostMultipart("/api/admin/users/import", new() { ["dryRun"] = dryRun ? "true" : "false" }, new() { ["file"] = ("people.csv", "text/csv", csv) }).AssertOk().Json();
                AssertEqual("1 imported, 2 skipped of 3", $"{done["imported"]} imported, {done["skipped"]} skipped of {done["totalRows"]}");
                AssertEqual(dryRun ? 1L : 2L, LynDb.Table("users").Count(), dryRun ? "a dry run writes nothing" : "a real one does");
            }
            AssertEqual("Lin, Maya", LynDb.Table("users").Where("email", "maya@example.com").First()!["name"], "a quoted cell");
        });
    }

    /// <summary>What Studio and the console show as code to copy: the empty tabs' hints, the group snippet, the built-in middlewares.</summary>
    private static void TextSamples()
    {
        var admin = PortInfo.AdminText();
        var studio = PortInfo.StudioText();
        string snippet = (string)admin["groupSnippet"]!;
        foreach (var (token, value) in new[]
        {
            ("{nameJson}", "\"Night \\\"Ops\\\"\""), ("{iconJson}", "\"users\""), ("{descriptionJson}", "\"Who's on\""), ("{order}", "20"), ("{nextOrder}", "30"), ("{slugIdent}", "night_ops"),
            ("{slug}", "night-ops"), ("{name}", "Night \"Ops\"")
        }) snippet = snippet.Replace(token, value);
        int second = snippet.Position("// Add another endpoint");
        // Every <code>Class.Method(...)</code> of the texts, with what they leave to the reader
        var calls = new List<string>();
        foreach (string text in studio.Values.Concat(admin.Values).OfType<string>())
            foreach (Match m in Regex.Matches(text, @"<code>((?:Lyn[A-Za-z]+|LiveHub|job|dispatch)[.(].*?\))</code>"))
                calls.Add("static void C" + calls.Count + "(string secret, LynQueue.JobContext job, int percent, string message, Dictionary<string, object?> payload) { "
                    + WebUtility.HtmlDecode(m.Groups[1].Value).Replace("() => ...", m.Groups[1].Value.StartsWith("LynSchedule.", StringComparison.Ordinal) ? "() => { }" : "() => null!").Replace("LynDb.Connect(...)", "LynDb.Connect(\"x\")").Replace("dispatch(\"job_name\", dict(...))", "LynQueue.Dispatch(\"job_name\", payload)")
                        .Replace("new NpgsqlConnection(\"...\")", "(System.Data.Common.DbConnection)null!") + "; }");
        AssertTrue(calls.Count >= 10, "calls found in the texts: " + string.Join('\n', calls));
        var app_ = new List<string>();
        string attributes = "";
        foreach (var b in PortInfo.BuiltinMiddlewares())
        {
            string usage = (string)b["usage"]!;
            if (usage.StartsWith("app.", StringComparison.Ordinal)) app_.Add(usage + ";");
            else foreach (string one in usage.Split(" or ")) attributes += $"{one}\npublic string built{attributes.Length}() {{ return \"\"; }}\n";
        }
        string dir = Project("lyn.json", LynJsonFile, "ui/pages/index.lyncs", Home,
            "app/Texts.cs", CodeFile("Texts", snippet[..second], string.Join('\n', app_)).TrimEnd()[..^1] + string.Join('\n', calls) + "\n}\n",
            "app/Audit.cs", "using System;\nusing Lyn.Http;\npublic sealed class Audit : ILynMiddleware { public LynResponse Handle(LynRequest req, Func<LynRequest, LynResponse> next) => next(req); }",
            "ui/api/snippet.lyncs", snippet[second..],
            "ui/api/empty.lyncs", ((string)admin["emptyCode"]!).Replace("{ ... }", "{ return dict(\"items\", list()); }"),
            "ui/api/attributes.lyncs", attributes);
        InApp(dir, app =>
        {
            var ids = Items(Answer(app, "GET", "schema"), "items").Select(i => (string)Value(i, "id")!).ToHashSet();
            foreach (string id in new[] { "endpoint:GET:/api/admin/night-ops/example", "endpoint:GET:/api/admin/users", "endpoint:POST:/api/admin/users/import" })
                AssertTrue(ids.Contains(id), $"the console finds {id}: {string.Join(", ", ids)}");
            // The bundle a new one is modelled on
            var bundle = LynJson.ParseObject((string)studio["bundlePlaceholder"]!);
            bundle["source"] = ((string)bundle["source"]!).Replace("{ ... }", "{ return (<b>card</b>); }");
            AssertEqual(Path.Combine(dir, "ui", "components", "MyCard.lyncs"), UiKit.InstallText(LynJson.Stringify(bundle), Path.Combine(dir, "ui", "components"), false), "the bundle installs");
        });
    }

    private static void SignIn() => InApp(Project("lyn.json", LynJsonFile, "ui/pages/index.lyncs", Home), app =>
    {
        Refused(400, Api(app, "POST", "login", Map(("email", "ada@example.com"), ("password", "right"))), "no accounts to sign in to");
        var stored = Account(1, "Ada", "ada@example.com", "admin");
        stored["username"] = "ada";
        LynAuth.RegisterUsers(new[] { stored, Account(2, "Bob", "bob@example.com", "member") });
        var ada = Map(("id", 1), ("name", "Ada"), ("email", "ada@example.com"), ("role", "admin"));
        Refused(401, Api(app, "GET", "schema"), "with accounts the console asks who it is");
        foreach (var (field, name) in new[] { ("email", "ADA@example.com"), ("username", "ada") })
        {
            var signedIn = Api(app, "POST", "login", Map((field, name), ("password", "right")));
            var answer = Fine("login", signedIn);
            Keys("login", answer, "ok", "user");
            Same(ada, answer["user"], "who it is");
            AssertTrue(signedIn.SetCookies[0].Contains("HttpOnly") && signedIn.SetCookies[0].Contains("SameSite="), signedIn.SetCookies[0]);
            string cookie = CookieOf(signedIn, AdminPanel.SessionCookie);
            Same(Map(("loggedIn", true), ("loginAvailable", true), ("user", ada)), Pick(Answer(app, "GET", "schema", null, "Cookie", cookie), "loggedIn", "loginAvailable", "user"), "who is signed in");
            Same(Map(("ok", true)), Answer(app, "POST", "logout", Map(), "Cookie", cookie), "sign out");
            Refused(401, Api(app, "GET", "schema", null, "Cookie", cookie), "the session after it");
        }
        Refused(422, Api(app, "POST", "login", Map(("email", "ada@example.com"))), "no password");
        Refused(422, Api(app, "POST", "login", Map(("password", "right"))), "no name");
        Refused(422, Api(app, "POST", "login", Map(("email", List("ada@example.com")), ("password", "right"))), "a list for a name");
        Refused(422, Api(app, "POST", "login", Map(("email", "ada@example.com"), ("password", true))), "true for a password");
        Refused(401, Api(app, "POST", "login", Map(("email", "ada@example.com"), ("password", "wrong"))), "a wrong password");
        Refused(401, Api(app, "POST", "login", Map(("email", "nobody@example.com"), ("password", "right"))), "no such account");
        Refused(403, Api(app, "POST", "login", Map(("email", "bob@example.com"), ("password", "right"))), "not an administrator");

        Same(ada, Answer(app, "POST", "dev-login", Map(("id", "1")))["user"], "quick sign-in");
        Refused(422, Api(app, "POST", "dev-login", Map()), "quick sign-in without an id");
        Refused(403, Api(app, "POST", "dev-login", Map(("id", "2"))), "as a member");
        Refused(403, Api(app, "POST", "dev-login", Map(("id", "99"))), "as nobody");
        Refused(403, Api(app, "POST", "dev-login", Map(("id", "1")), "X-Forwarded-For", "203.0.113.9"), "through a proxy");

        // 10 attempts a minute from one address
        AdminPanel.ClearRateLimits();
        for (int i = 0; i < 10; i++) Refused(401, Api(app, "POST", "login", Map(("email", $"x{i}@example.com"), ("password", "no"))), "attempt " + i);
        var limited = Api(app, "POST", "login", Map(("email", "ada@example.com"), ("password", "right")));
        Refused(429, limited, "the eleventh");
        AssertTrue(int.Parse(limited.Header("Retry-After")!) is > 0 and <= 60, "Retry-After: " + limited.Header("Retry-After"));

        // 20 in five minutes at one account, except from where its owner has signed in. A console that other computers
        // reach says who may come in: here an ability
        AdminPanel.ClearRateLimits();
        LynAuth.DefineGate("console", _ => true);
        app.Admin(new AdminPanel.Config { Ability = "console" });
        LynResponse From(string ip, string password) => Call(app, "POST", "/_lyn/admin/api/login", Console, Map(("email", "ada@example.com"), ("password", password)), ip);
        AssertEqual(200, From("198.51.100.1", "right").Status, "the owner signs in at home");
        for (int i = 0; i < 20; i++) AssertEqual(401, From($"203.0.113.{i + 1}", "wrong").Status, "guess " + i);
        limited = From("203.0.113.99", "right");
        Refused(429, limited, "one guess too many, from anywhere new");
        AssertTrue(int.Parse(limited.Header("Retry-After")!) is > 60 and <= 300, "Retry-After: " + limited.Header("Retry-After"));
        AssertEqual(200, From("198.51.100.1", "right").Status, "the owner still gets in from home");
        for (int i = 0; i < 20; i++) AssertEqual(401, From($"203.0.114.{i + 1}", "wrong").Status, "more guesses");
        AdminPanel.AgeKnownSignIns(TimeSpan.FromDays(31));
        Refused(429, From("198.51.100.1", "right"), "an address of long ago is new again");

        // Without a sign-in page of its own the console sends people to the app's
        foreach (var (login, to) in new[] { ("/login", "/login?next=%2F_lyn%2Fadmin"), ("/in?by=mail", "/in?by=mail&next=%2F_lyn%2Fadmin"), ("", null) })
        {
            app.Config.LoginPath = login;
            app.Admin(new AdminPanel.Config { Ability = "console", BuiltInLogin = false });
            var page = Call(app, "GET", "/_lyn/admin", new() { ["Host"] = "app.example.com" }, null, "203.0.113.7");
            AssertEqual($"{(to is null ? 401 : 302)} {to}", $"{page.Status} {page.Header("Location")}", "the page of an app whose login is at \"" + login + "\"");
            Refused(401, Call(app, "GET", "/_lyn/admin/api/schema", Console, null, "203.0.113.7"), "its API");
        }
    });

    private static void Sessions() => InApp(Project("lyn.json", LynJsonFile, "ui/pages/index.lyncs", Home), app =>
    {
        void Users(params Dictionary<string, object?>[] users) => LynAuth.RegisterUsers(users);
        var ada = Account(1, "Ada", "ada@example.com", "admin");
        ada["password"] = LynAuth.HashPassword("right"); // at today's cost: signing in stores no new one
        Users(ada);
        LynAuth.DefineGate("console", u => (u as Dictionary<string, object?>)?["role"] as string is "admin");
        app.Admin(new AdminPanel.Config { Ability = "console" });
        string cookie = CookieOf(Api(app, "POST", "login", Map(("email", "ada@example.com"), ("password", "right"))), AdminPanel.SessionCookie);
        int Status(string c) => Api(app, "GET", "schema", null, "Cookie", c).Status;
        AssertEqual(200, Status(cookie));
        AssertEqual(401, Status(cookie[..^1] + (cookie[^1] == '0' ? '1' : '0')), "a changed one");
        AssertEqual(401, Status(AdminPanel.SessionCookie + "=" + LynAuth.EncodeSession(ada)), "the app's own session is none of the console's");
        AssertEqual(401, Status(AdminPanel.SessionCookie + "=\0\ud83d"), "no token at all");
        Users(new Dictionary<string, object?>(ada) { ["role"] = "member" });
        AssertEqual(403, Status(cookie));
        Users(Account(3, "Eve", "eve@example.com", "admin"));
        AssertEqual(401, Status(cookie), "an account that is gone");
        Users(Account(1, "Ada", "ada@example.com", "admin", "changed"));
        AssertEqual(401, Status(cookie), "a password that was changed");
        Users(ada);
        AssertEqual(200, Status(cookie), "and it is the account's own again");
        LynAuth.SetSecret("another-secret-of-more-than-32-bytes!!");
        AssertEqual(401, Status(cookie), "signed with another secret");
        LynAuth.SetSecret(null);
    });

    private static void AccessControl()
    {
        string dir = Project("lyn.json", LynJsonFile,
            "ui/pages/index.lyncs", "public LynNode Home() { return (<main><div permission=\"notes.read\">x</div>{isAllowed(\"notes.write\") ? <b>w</b> : null}</main>); }",
            "ui/api/notes.lyncs", "[Permission(\"notes.delete\")] [Route(\"/api/notes/clear\")]\npublic Dict clearNotes() { return dict(); }");
        InApp(dir, app =>
        {
            var eve = Map(("id", 7), ("name", "Eve"), ("email", "eve@example.com"), ("role", "editor"), ("totp_secret", "S3CRET"), ("password", "x"));
            LynAuth.RegisterUsers(new[] { eve });
            app.Admin(new AdminPanel.Config { Guard = _ => true });
            AssertEqual("notes.export", Value(Answer(app, "POST", "rbac/permissions", Map(("key", "notes.export"), ("label", "Export"), ("category", "Notes"), ("description", "As CSV"))), "permission", "key"));
            var role = At(Answer(app, "POST", "rbac/roles", Map(("name", "Editor"), ("description", "Writes"), ("permissions", List("notes.*")))), "role");
            AssertEqual("editor", role["slug"]);
            var group = At(Answer(app, "POST", "rbac/groups", Map(("name", "Desk"), ("description", ""), ("roleIds", List(role["id"])), ("memberIds", List("7")))), "group");
            role = At(Answer(app, "POST", "rbac/roles", Map(("id", role["id"]), ("name", "Editors"), ("description", "Write"), ("permissions", List("notes.*")))), "role");
            AssertEqual("Editors editor", $"{role["name"]} {role["slug"]}", "the slug stays");

            var s = Answer(app, "GET", "rbac");
            var perms = By(s["permissions"], "key");
            foreach (string key in new[] { "notes.read", "notes.write", "notes.delete", "notes.export" }) AssertTrue(perms.ContainsKey(key), "found in tags, code and attributes: " + key);
            Same("true false", $"{perms["notes.export"]["isCustom"]} {perms["notes.read"]["isCustom"]}".ToLowerInvariant(), "made here or in the code");
            Same(Map(("permissionCount", 1), ("groupCount", 1)), Pick(At(s, "roles", 0), "permissionCount", "groupCount"), "the role's counts");
            var g = At(s, "groups", 0);
            Same(Map(("memberIds", List("7")), ("memberCount", 1)), Pick(g, "memberIds", "memberCount"), "the group's members");
            Same(Map(("id", role["id"]), ("name", "Editors"), ("permissionCount", 1)), Pick(At(g, "roles", 0), "id", "name", "permissionCount"), "its roles");
            Same(List(Map(("id", "7"), ("name", "Eve"), ("email", "eve@example.com"), ("role", "editor"))), s["users"], "the accounts, and nothing else of them");

            var who = Answer(app, "GET", "rbac/inspect?userId=7&check=notes.write");
            Same(Map(("key", "notes.write"), ("allowed", true)), who["check"], "the question asked");
            Same(List("notes.*"), who["permissions"], "what they hold");
            Same(Map(("name", "Editors"), ("sources", List("group: Desk", "user.role (editor)"))), Pick(At(who, "roles", 0), "name", "sources"), "a role, and where it comes from");
            AssertFalse(Canonical(who).Contains("S3CRET") || Canonical(s).Contains("S3CRET"), "no account secrets");
            AssertFalse(Answer(app, "GET", "rbac/inspect?userId=7").ContainsKey("check"), "no question, no answer");
            Refused(400, Api(app, "GET", "rbac/inspect"), "inspect nobody");
            foreach (string nobody in new[] { "8", "7.0", "-7", "9007199254740993", "99999999999999999999", "eve", "%F0%9F%99%82", "07" })
                AssertTrue(((string)Refused(404, Api(app, "GET", "rbac/inspect?check=notes.write&userId=" + nobody), "inspect " + nobody)["error"]!).StartsWith("No account has the id ", StringComparison.Ordinal), nobody);

            // A role of the same name, and ids that aren't there
            Refused(422, Api(app, "POST", "rbac/roles", Map(("name", "Editor"), ("slug", "editor"), ("permissions", List()))), "a second role with this slug");
            foreach (object id in new object[] { 99, -1, 9007199254740993 })
            {
                Refused(422, Api(app, "POST", "rbac/groups", Map(("name", "Ghosts"), ("roleIds", List(id)))), "a group with a role that isn't there: " + id);
                Refused(422, Api(app, "POST", "rbac/groups", Map(("id", group["id"]), ("name", "Desk"), ("roleIds", List(role["id"], id)))), "nor when it is changed");
            }
            AssertEqual(1, Items(Answer(app, "GET", "rbac"), "groups").Count, "no group was made");
            Same(List(role["id"]), At(Answer(app, "GET", "rbac"), "groups", 0)["roleIds"], "and Desk kept its role");

            // Only a permission made here can be removed here
            Same(Map(("ok", true), ("deleted", false)), Answer(app, "DELETE", "rbac/permissions", Map(("key", "notes.nothing"))), "one that isn't there");
            foreach (var (what, body) in new[] { ("rbac/groups", Map(("id", group["id"]))), ("rbac/roles", Map(("id", role["id"]))), ("rbac/permissions", Map(("key", "notes.export"))) })
            {
                Same(Map(("ok", true), ("deleted", true)), Answer(app, "DELETE", what, body), "delete from " + what);
                Same(Map(("ok", true), ("deleted", false)), Answer(app, "DELETE", what, body), "once");
            }

            // A signed-in member may open the console here, but not decide who may do what
            app.Use((req, next) => { req.User = Map(("id", 7), ("name", "Eve"), ("role", "editor")); return next(req); });
            foreach (var (method, action) in new[] { ("GET", "rbac"), ("GET", "rbac/inspect?userId=7"), ("POST", "rbac/roles"), ("DELETE", "rbac/groups"), ("POST", "rbac/permissions") })
                Refused(403, Api(app, method, action, method == "GET" ? null : Map()), $"{method} {action} by a member");
            Permissions.CreateRole("Editor", "editor", "", new[] { "admin.rbac", "notes.read" });
            Answer(app, "GET", "rbac");
            AssertContains((string)Refused(403, Api(app, "POST", "rbac/roles", Map(("name", "More"), ("permissions", List("billing.refund")))), "granting what they don't hold")["error"]!, "billing.refund");
            Answer(app, "POST", "rbac/roles", Map(("name", "Readers"), ("permissions", List("notes.read"))));
        });
    }

    private static void OddBodies() => InApp(Shop(), app =>
    {
        foreach (string action in new[] { "invoke", "login", "dev-login", "rbac/permissions", "rbac/roles", "rbac/groups" })
            foreach (string body in new[] { "[]", "[1]", "\"text\"", "7", "null", "{", "{\"a\":}", "\0", "\ufeff{}x", "id=1" })
            {
                var res = Api(app, "POST", action, body);
                AssertTrue(res.Status is 400 or 422, $"{action} with {body}: {res.Status} {res.Body()}");
                Refused(res.Status, res, $"{action} with {body}");
            }
        foreach (object id in new object[] { 7, true, List("admin_rpc:greet"), Map(("a", 1)) }) AssertTrue(Api(app, "POST", "invoke", Map(("id", id))).Status is 400 or 404 or 422, "invoke " + Canonical(id));
        foreach (object args in new object[] { "Ada", 7, List("Ada"), true }) Refused(422, Api(app, "POST", "invoke", Map(("id", "admin_rpc:greet"), ("args", args))), "args " + Canonical(args));
        foreach (var bad in new[]
        {
            Map(("name", "")), Map(("name", null)), Map(("name", List("x"))), Map(("name", "R"), ("permissions", "notes.read")), Map(("name", "R"), ("permissions", List(1, true))),
            Map(("name", "R"), ("id", "x"), ("permissions", List())), Map(("name", "R"), ("id", 1.5), ("permissions", List()))
        }) Refused(422, Api(app, "POST", "rbac/roles", bad), "a role: " + Canonical(bad));
        foreach (var bad in new[] { Map(("name", "")), Map(("name", "G"), ("roleIds", 1)), Map(("name", "G"), ("roleIds", List("x"))), Map(("name", "G"), ("memberIds", "7")), Map(("name", "G"), ("memberIds", List(true))) })
            Refused(422, Api(app, "POST", "rbac/groups", bad), "a group: " + Canonical(bad));
        foreach (var bad in new[] { Map(), Map(("key", "")), Map(("key", List("a"))), Map(("key", "a b\nc")) }) Refused(422, Api(app, "POST", "rbac/permissions", bad), "a permission: " + Canonical(bad));
        foreach (string action in new[] { "rbac/roles", "rbac/groups" }) foreach (object? id in new object?[] { null, "x", 1.5, List(1) }) Refused(id is null ? 400 : 422, Api(app, "DELETE", action, Map(("id", id))), $"{action} {Canonical(id)}");

        // Names in any writing keep a slug of their own
        var slugs = new HashSet<string>();
        foreach (string name in new[] { "管理者", "編集者", "🙂", "\"quotes\" & </script>", "Line\nbreak" })
        {
            var role = At(Answer(app, "POST", "rbac/roles", Map(("name", name), ("permissions", List()))), "role");
            AssertTrue(Regex.IsMatch((string)role["slug"]!, @"\A[a-z0-9_-]+\z") && slugs.Add((string)role["slug"]!), $"{name}: {role["slug"]}");
            AssertEqual(name.Trim(), role["name"], "the name as it was sent");
        }
        AssertEqual(5, Items(Answer(app, "GET", "rbac"), "roles").Count);
    });

    private static void Production()
    {
        LynReset.All();
        string? before = Environment.GetEnvironmentVariable("LYN_ENV");
        try
        {
            Environment.SetEnvironmentVariable("LYN_ENV", "production");
            var app = LynApp.FromDir(Project("lyn.json", LynJsonFile, "ui/pages/index.lyncs", Home));
            foreach (string path in new[] { "/_lyn/admin", "/_lyn/admin/login", "/_lyn/admin/api/schema", "/_lyn/studio", "/_lyn/studio/api/overview", "/_lyn/hmr" })
                AssertEqual(404, Call(app, "GET", path, Console).Status, path + " in production");
            AssertThrows<InvalidOperationException>(() => app.Admin());
            LynAuth.SetSecret("production-test-secret-of-32-bytes!!");
            LynAuth.RegisterUsers(new[] { Account(1, "Ada", "ada@example.com", "admin") });
            LynAuth.DefineGate("admin", _ => true);
            app.Admin("admin");
            Refused(403, Api(app, "POST", "dev-login", Map(("id", "1"))), "no quick sign-in");
            AssertNotContains(Call(app, "GET", "/_lyn/admin/login", Local).Body(), "ada@example.com", "nor its list");
            string cookie = CookieOf(Api(app, "POST", "login", Map(("email", "ada@example.com"), ("password", "right"))), AdminPanel.SessionCookie);
            Same(null, Answer(app, "GET", "schema", null, "Cookie", cookie)["studioUrl"], "no link to Studio");
            app.Project.Dispose();
        }
        finally
        {
            Environment.SetEnvironmentVariable("LYN_ENV", before);
            LynReset.All();
        }
    }
}
