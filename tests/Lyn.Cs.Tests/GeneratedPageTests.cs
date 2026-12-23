using Lyn.Db;
using Lyn.Env;
using Lyn.Http;
using Lyn.Json;
using Lyn.Testing;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// What a page of make:crud gives the browser, and how .env is read. The tests of a fault fail on v0.8.1.
/// </summary>
public static class GeneratedPageTests
{
    private const long Low = 9007199254740992, High = Low + 1; // JavaScript has one number for both

    private const string Startup = """
        using System.IO;
        using Lyn.Db;
        using Lyn.Http;

        public static class LynStartup
        {
            public static void Configure(LynApp app) => LynDb.Connect(Path.Combine(app.Config.Root, "app.sqlite"));
        }
        """;

    public static void Run() => Suite("Generated pages and .env (v0.8.3)", () =>
    {
        Test("make:crud: the page and its functions send the page's own columns only", OwnColumns);
        LynReset.All();
        Test("make:crud: ids and whole numbers past 2^53 stay exact, and only that row is changed", LargeNumbers);
        LynReset.All();
        Test("LynJson.Exact: whole numbers that JavaScript would round are texts, all others stay", Exact);
        Test(".env: a comment behind a quoted value isn't part of it, so APP_ENV=\"production\" # live is production", EnvComments);
        LynReset.All();
        Test(".env: what was read right before is read as before", EnvAsBefore);
        LynReset.All();
    });

    private static Dictionary<string, object?> Map(params (string Key, object? Value)[] kv) => kv.ToDictionary(p => p.Key, p => p.Value);

    /// <summary>An app with this table, and the page that make:crud writes for it.</summary>
    private static void WithPage(string name, string fields, string[] sql, Action<LynAppTester, LynApp> body)
    {
        string dir = AlignTests.Project("src/LynStartup.cs", Startup, "lyn.json", "{}");
        try
        {
            LynDb.Connect(Path.Combine(dir, "app.sqlite"));
            foreach (string s in sql) LynDb.Connection().Execute(s);
            LynReset.All();
            var err = new StringWriter();
            AssertEqual(0, Lyn.Cli.LynCli.Run(new[] { "make:crud", name, dir, "--fields=" + fields }, new StringWriter(), err), err.ToString());
            LynReset.All();
            // The page's update function has no button: a visitor can call it once the app's developer adds one
            string page = Path.Combine(dir, "ui", "pages", name + ".lyncs"), one = char.ToUpperInvariant(name[0]) + name[1..^1];
            File.WriteAllText(page, File.ReadAllText(page).Replace(">Delete</button>", $">Delete</button><button onClick={{() => {{ rows = update{one}(str(get(r, \"id\")), r); }}}}>Save</button>"));
            var app = LynApp.FromDir(dir);
            AssertTrue(app.RunStartup());
            using (app.Project) body(new LynAppTester(app), app);
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void OwnColumns() => WithPage("users", "name:string", new[]
    {
        "CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT NOT NULL, password_hash TEXT NOT NULL DEFAULT 'hash-of-new', role TEXT NOT NULL DEFAULT 'role-of-new');",
        "INSERT INTO users VALUES (1, 'Ana', 'hash-of-ana', 'role-of-ana'), (2, 'Ben', 'hash-of-ben', 'role-of-ben');"
    }, (t, _) =>
    {
        void Shows(string name, LynAppTester.TestResponse answer)
        {
            answer.AssertOk().AssertSee(name);
            foreach (string hidden in new[] { "hash-of", "role-of", "password_hash" }) answer.AssertDontSee(hidden);
        }
        Shows("Ana", t.Get("/users"));
        Shows("Ana", t.Rpc("listUsers"));
        Shows("Cy", t.Rpc("createUser", Map(("name", "Cy"), ("role", "admin"))));
        Shows("Anna", t.Rpc("updateUser", 1, Map(("name", "Anna"), ("role", "admin"))));
        Shows("Cy", t.Rpc("deleteUser", 2));
        AssertEqual("""[{"id":3,"name":"Cy"},{"id":1,"name":"Anna"}]""", LynJson.Stringify(t.Rpc("listUsers").Json()["result"]));
        AssertEqual("role-of-ana", LynDb.Table("users").Find(1)!["role"]);
    });

    private static void LargeNumbers() => WithPage("orders", "name:string,stamp:bigint", new[]
    {
        "CREATE TABLE orders (id INTEGER PRIMARY KEY, name TEXT NOT NULL, stamp BIGINT);",
        $"INSERT INTO orders VALUES (3, 'small', 7), (2147483647, 'last int', 7), ({Low}, 'low', {-High}), ({High}, 'high', {High});",
        "CREATE TRIGGER kept BEFORE DELETE ON orders WHEN OLD.name = 'kept' BEGIN SELECT RAISE(IGNORE); END;"
    }, (t, app) =>
    {
        string Names() => string.Join(",", LynDb.Table("orders").OrderBy("id", "DESC").Get().Select(r => r["name"]));
        // The page's own Delete button, on the first row
        ClickDelete(app, "low");
        AssertEqual("low,last int,small", Names(), "the button deletes the row it stands in; left: " + Names());
        LynDb.Connection().Execute($"INSERT INTO orders VALUES ({High}, 'kept', 7);");
        ClickDelete(app, "The database keeps this row");
        LynDb.Connection().Execute($"UPDATE orders SET name = 'high', stamp = {High} WHERE id = {High};");

        string list = LynJson.Stringify(t.Rpc("listOrders").AssertOk().Json()["result"]);
        AssertContains(list, $$"""{"id":"{{High}}","name":"high","stamp":"{{High}}"}""", "texts where a browser would round");
        AssertContains(list, $$"""{"id":"{{Low}}","name":"low","stamp":"{{-High}}"}""");
        AssertContains(list, """{"id":3,"name":"small","stamp":7}""", "numbers that a browser keeps stay numbers");

        t.Rpc("updateOrder", High.ToString(), Map(("name", "changed"), ("stamp", High.ToString()))).AssertOk();
        AssertEqual("changed,low,last int,small", Names());
        AssertEqual((long?)High, LynDb.Table("orders").Find(High)!["stamp"] as long?);
        t.Rpc("deleteOrder", High.ToString()).AssertOk();
        AssertEqual("low,last int,small", Names(), "the row next to it stays");
        t.Rpc("updateOrder", 3, Map(("name", "kept"), ("stamp", 8))).AssertOk(); // an id as a number, too

        // An id that no row has, and a row that the database keeps, are no success
        t.Rpc("deleteOrder", High.ToString()).AssertStatus(404).AssertSee("This row is gone");
        t.Rpc("updateOrder", High.ToString(), Map(("name", "x"), ("stamp", 1))).AssertStatus(404).AssertSee("This row is gone");
        t.Rpc("deleteOrder", "3 OR 1=1").AssertStatus(404);
        t.Rpc("deleteOrder", 3).AssertStatus(409).AssertSee("The database keeps this row");
        AssertEqual("low,last int,kept", Names());
    });


    /// <summary>Opens /orders with the browser runtime in Node, clicks the first Delete and waits for a text.</summary>
    private static void ClickDelete(LynApp app, string see)
    {
        string script = Path.Combine(app.Config.Root, "click.mjs");
        string shim = new Uri(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "test", "dom_shim.mjs"))).AbsoluteUri;
        File.WriteAllText(script, $$"""
            import { loadPage, settle } from '{{shim}}';
            const { root } = await loadPage(process.argv[2], '/orders');
            await root.querySelectorAll('button').find(b => b.textContent.trim() === 'Delete').dispatchEvent({ type: 'click' });
            await settle(300);
            if (!root.textContent.includes(process.argv[3])) { console.error('Not on the page: ' + process.argv[3] + ' in ' + root.textContent); process.exit(1); }
            process.exit(0);
            """);
        using var server = new DevServer(app, "127.0.0.1", 0);
        server.Start();
        var psi = new System.Diagnostics.ProcessStartInfo("node");
        foreach (string arg in new[] { script, server.BaseUrl, see }) psi.ArgumentList.Add(arg);
        var run = Lyn.Util.ChildProcess.Run(psi, null, TimeSpan.FromSeconds(60));
        AssertEqual(0, run.ExitCode, run.Stderr);
    }

    private static void Exact()
    {
        var row = Map(("a", ulong.MaxValue), ("b", -Low), ("c", Low - 1), ("d", (decimal)High), ("e", 0.5m), ("f", null), ("g", "x"), ("h", 7));
        AssertEqual("""[{"a":"18446744073709551615","b":"-9007199254740992","c":9007199254740991,"d":"9007199254740993","e":0.5,"f":null,"g":"x","h":7}]""",
            LynJson.Stringify(LynJson.Exact(new[] { row })));
        AssertTrue(LynJson.Exact((Dictionary<string, object?>?)null) is null);
    }

    private static string? Read(string text, string key, System.Text.Encoding? encoding = null)
    {
        string file = Path.Combine(MakeTempDir("lyncs_env_"), ".env");
        try
        {
            File.WriteAllText(file, text, encoding ?? new System.Text.UTF8Encoding(false));
            LynEnv.Reset();
            LynEnv.Load(file);
            return LynEnv.LoadedValue(key);
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    private static void EnvComments()
    {
        foreach (string line in new[]
        {
            "APP_ENV=\"production\" # live", "APP_ENV='production' # live", "APP_ENV = \"production\"\t# live", "APP_ENV=\"production\" #",
            "APP_ENV=\"production\" # the \"live\" one", "APP_ENV='production' # it's 'live'", "APP_ENV=production\t# live", "export APP_ENV=\"production\" # live\r"
        })
        {
            AssertEqual("production", Read("\uFEFF" + line + "\nNEXT=1\n", "APP_ENV"), line);
            AssertTrue(LynConfig.IsProductionEnv(), line);
        }
        // Each by itself: a plain comment, export, Windows line endings, and a letter that isn't UTF-8 (é in Latin-1)
        foreach (string text in new[]
        {
            "APP_ENV=production # x", "export APP_ENV=production", "\uFEFFAPP_ENV=production", "A=1\r\nAPP_ENV=production\r\nB=1\r\n", "A=1\r\nAPP_ENV=\"production\" # x\r\nB=1\r\n",
            "NAME=Caf\u00E9\nAPP_ENV=production\n", "NAME=\"Caf\u00E9\"\nAPP_ENV=\"production\" # Caf\u00E9\n"
        })
        {
            AssertEqual("production", Read(text, "APP_ENV", text.Contains('\u00E9') ? System.Text.Encoding.Latin1 : null), text);
            AssertTrue(LynConfig.IsProductionEnv(), text);
        }
    }

    private static void EnvAsBefore()
    {
        foreach (var (written, read) in new[]
        {
            ("\"a # b\"", "a # b"), ("'a # b'", "a # b"), ("a#b", "a#b"), ("a # b", "a"), ("\"say \\\"hi\\\" # now\"", "say \"hi\" # now"),
            ("\"\"", ""), ("''", ""), ("\"", "\""), ("\"a", "\"a"), ("\"a\"b\"", "a\"b"), ("\"C:\\\\dir\"", "C:\\dir"), ("", ""), ("\"a\\tb\"", "a\tb"), ("'a\\tb'", "a\\tb")
        })
            AssertEqual(read, Read("K=" + written, "K"), written + " gave " + Read("K=" + written, "K"));
    }
}
