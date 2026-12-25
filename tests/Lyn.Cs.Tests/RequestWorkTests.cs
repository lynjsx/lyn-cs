using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Lyn;
using Lyn.Auth;
using Lyn.Db;
using Lyn.Http;
using Lyn.Testing;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>What a request does that its answer doesn't need, counted in production mode: queries, and databases opened.</summary>
public static class RequestWorkTests
{
    public static void Run() => Suite("Work in a request", () =>
    {
        ProjectLayoutTests.ATest("a request that uses no database asks it nothing; the list of permissions is for pages that ask", Counted);
        Test("40 visitors who read the database at once don't hold each other up", Crowded);
    });

    /// <summary>Each asks the sqlite3 program, whose input and output need threads too: with one a second from .NET's pool nobody got on.</summary>
    private static void Crowded()
    {
        LynDb.Reset();
        LynDb.Connect(Path.Combine(MakeTempDir(), "app.sqlite")).Execute("CREATE TABLE many (n INTEGER)");
        LynDb.Connection().Execute("INSERT INTO many (n) VALUES (7)");
        var app = LynApp.FromDir(HardeningRound2Tests.NewApp());
        app.Use((req, next) => req.Path == "/many" ? LynResponse.Text($"n={LynDb.Table("many").First()!["n"]}.") : next(req));
        using var server = new DevServer(app, "127.0.0.1", 0);
        server.Start();
        var clock = Stopwatch.StartNew();
        for (int round = 0; round < 3; round++)
        {
            var visitors = Enumerable.Range(0, 40).Select(_ => { var c = new TcpClient { ReceiveTimeout = 60_000 }; c.Connect(IPAddress.Loopback, server.Port); return c; }).ToList();
            foreach (var v in visitors) v.GetStream().Write("GET /many HTTP/1.1\r\nHost: a\r\nConnection: close\r\n\r\n"u8);
            foreach (var v in visitors)
            {
                using (v)
                using (var answer = new StreamReader(v.GetStream(), Encoding.Latin1)) AssertContains(answer.ReadToEnd(), "n=7.");
            }
        }
        AssertTrue(clock.Elapsed < TimeSpan.FromSeconds(8), $"120 questions took {clock.Elapsed.TotalSeconds:0.0} s");
        LynDb.Reset();
    }

    private static void Counted()
    {
        string dir = ProjectLayoutTests.App("lyn.json", "{}", ".env", "APP_ENV=production\nAPP_KEY=" + new string('k', 40), "public/a.txt", "file", "ui/pages/plain.lyncs", "public LynNode Plain() { return (<p>plain</p>); }",
            "ui/pages/counter.lyncs", """
                public int add(int a) { return a + 1; }
                public LynNode Counter() { int n = state(0); return (<button onClick={() => { n = add(n); }}>{n}</button>); }
                """,
            "ui/pages/asks.lyncs", "public LynNode Asks() { int n = state(0); return (<div><button onClick={() => n++}>{n}</button>{n > 0 && isAllowed(\"tasks.edit\") ? <b>may</b> : null}</div>); }",
            "ui/pages/holds.lyncs", "public LynNode Holds() { bool open = state(false); return (<div><button onClick={() => { open = true; }}>o</button>{open ? <i permission=\"tasks.edit\">edit</i> : null}</div>); }",
            "ui/pages/server.lyncs", "public LynNode Server() { return (<div permission=\"tasks.edit\">edit</div>); }",
            "ui/api.lyncs", "[Route(\"/api/time\")]\npublic Dict time() { return dict(\"ok\", true); }");
        int opened = 0;
        ProjectLayoutTests.InApp(dir, t =>
        {
            AssertTrue(LynConfig.IsProductionEnv());
            LynDb.Register(() => { opened++; return new LynDb.Conn(Path.Combine(dir, "app.sqlite"), false, null); }, "default", LynDb.SqlDialect.Sqlite);
            (int Queries, string Body) Ask(string path)
            {
                // (the first request compiles nothing any more, but may fill what is kept)
                LynAppTester.TestResponse Go() => path == "rpc" ? t.Rpc("add", 1) : t.Get(path);
                Go().AssertOk();
                var queries = new List<LynDb.QueryRecord>();
                LynDb.RecordQueries(queries);
                string body = Go().AssertOk().Body;
                LynDb.RecordQueries(null);
                return (queries.Count, body);
            }
            foreach (string path in new[] { "/plain", "/counter", "/api/time", "rpc", "/a.txt" })
            {
                var (queries, body) = Ask(path);
                AssertEqual(0, queries, path);
                AssertFalse(body.Contains("lyn-permissions"), path + " has no list");
            }
            AssertEqual(0, opened, "nobody has asked anything of the database");

            Permissions.Define("tasks.edit");
            foreach (string path in new[] { "/asks", "/holds" }) AssertContains(Ask(path).Body, "<meta name=\"lyn-permissions\" content='[]' />", path);
            foreach (string path in new[] { "/counter", "/server" }) AssertFalse(Ask(path).Body.Contains("lyn-permissions"), path + ": the server alone decides");
            Permissions.Reset();
            AssertTrue(Ask("/asks").Queries > 0 && opened == 1, "without permissions in the code, the tables of roles are looked for");
        });
    }
}
