using Lyn;
using Lyn.Auth;
using Lyn.Cache;
using Lyn.Db;
using Lyn.Http;
using Lyn.Json;
using Lyn.Queue;
using Lyn.Runtime;
using Lyn.Studio;
using Lyn.Testing;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.TestRunner;
using Fields = System.Collections.Generic.Dictionary<string, object?>;

namespace Lyn.Cs.Tests;

/// <summary>Studio and the app's databases: more than one, one that is down, and what of them is never shown (docs/studio-api.md).</summary>
public static class StudioConnectionsTests
{
    private const string Dots = "••••••••", Home = "public LynNode Home() { return (<h1>Home</h1>); }", Address = "redis://app:S3cr/et@1@cache.internal:6379";

    public static void Run() => Suite("Studio: connections, and messages without secrets", () =>
    {
        ATest("a second connection: its own rows, never instead of the default, which it leaves as it was", TheSecond);
        ATest("one that many ask for at once is opened once", OpenedOnce);
        ATest("one that can't be opened, takes for ever or was never made", CannotBeOpened);
        ATest("the default one is down: Studio opens and says what is wrong, and uses it when it is back", Down);
        ATest("every read of an app without anything in it", Empty);
        ATest("no message shows a password: jobs, cache, refusals", Messages);
        ATest("the profiler hides the values of secret columns, and keeps a long statement in part", Values);
        ATest("accounts whose id column has another name, also beside an \"id\"", TwoIds);
    });

    private static void ATest(string name, Action body) => Test(name, () =>
    {
        LynReset.All();
        try { body(); }
        finally { LynReset.All(); }
    });

    private static void InApp(string dir, Action<LynApp> test)
    {
        var app = StudioContractTests.Open(dir);
        try { test(app); }
        finally { app.Project.Dispose(); }
    }

    private static readonly Dictionary<string, string> Local = new() { ["Host"] = "localhost:8080" }, FromStudio = With(Local, "X-Lyn-Studio", "1", "Content-Type", "application/json");

    private static Fields Get(LynApp app, string action) => StudioContractTests.Get(app, action);
    private static Fields Post(LynApp app, string action, params (string, object?)[] body) => StudioContractTests.Post(app, action, body);
    private static void Refused(LynApp app, int status, string why, string action, params (string, object?)[]? body) => StudioActivityTests.Refused(app, status, why, action, body);

    /// <summary>All that is in a SQLite database.</summary>
    private static string All(string connection)
    {
        var db = LynDb.Connection(connection);
        return Canonical(db.TableNames().Select(t => (object?)Map((t, db.QueryRows($"SELECT * FROM \"{t}\";")))).ToList());
    }

    private static void TheSecond()
    {
        string dir = Project("ui/pages/index.lyncs", Home, "database/migrations/M001Books.cs", """
            using Lyn.Db;
            public sealed class M001Books : LynDb.IMigration
            {
                public void Up(LynDb.Conn db) { LynDb.Schema.Create("books", t => t.Id()); LynDb.Table("orders").Insert(new System.Collections.Generic.Dictionary<string, object?> { ["title"] = "by a migration" }); }
                public void Down(LynDb.Conn db) => LynDb.Schema.DropIfExists("books");
            }
            """);
        InApp(dir, app =>
        {
            Same(Map(("default", null), ("connections", List())), Get(app, "db/connections"), "none");
            LynDb.Connect(Path.Combine(dir, "reports.sqlite"), "reports");
            Same(Map(("default", null), ("connections", List(Map(("name", "reports"), ("driver", "sqlite"))))), Get(app, "db/connections"), "a second one is no default");
            Same(false, Get(app, "db/tables")["connected"], "and doesn't stand in for it");
            Refused(app, 400, "Database is not connected", "db/rows?table=sales", null);
            foreach (string action in new[] { "db/query", "migrations/run", "migrations/rollback" }) Refused(app, 400, "Database is not connected", action, ("sql", 5));

            LynDb.Connect(Path.Combine(dir, "app.sqlite"));
            int opened = 0;
            LynDb.Register(() => { opened++; return new LynDb.Conn(Path.Combine(dir, "archive.sqlite"), false, null); }, "archive");
            LynDb.Register(() => throw new InvalidOperationException("not asked"), "warehouse", LynDb.SqlDialect.Postgres);
            Same(Map(("default", "default"), ("connections", List(Map(("name", "default"), ("driver", "sqlite")), Map(("name", "archive"), ("driver", null)), Map(("name", "reports"), ("driver", "sqlite")), Map(("name", "warehouse"), ("driver", "postgres"))))),
                Get(app, "db/connections"), "the default first, then by name");
            AssertEqual("0 False", $"{opened} {File.Exists(Path.Combine(dir, "archive.sqlite"))}", "listing opens none");

            var reports = LynDb.Connection("reports");
            LynDb.Connection().Execute("CREATE TABLE orders (id INTEGER PRIMARY KEY, title TEXT);");
            LynDb.Table("orders").Insert(Map(("title", "of the shop")));
            reports.Execute("CREATE TABLE sales (id INTEGER PRIMARY KEY, title TEXT);");
            reports.Execute("CREATE TABLE orders (id INTEGER PRIMARY KEY, title TEXT);");
            LynDb.Table("orders", "reports").Insert(Map(("title", "of the reports")));
            string shop = All("default"), other = All("reports");

            var asked = new List<LynDb.QueryRecord>();
            LynDb.RecordQueries(asked);
            var tables = Get(app, "db/tables?connection=reports");
            LynDb.RecordQueries(null);
            Same(List(List("orders", null), List("sales", null)), Items(tables, "tables").Select(t => List(Value(t, "name"), Value(t, "rows"))), "its tables, not counted");
            AssertTrue(asked.Count > 0, "it was asked");
            foreach (var q in asked) AssertTrue(!q.Sql.Contains("COUNT", StringComparison.OrdinalIgnoreCase) && q.Connection == "reports", "no COUNT is sent, and nothing to the default: " + q.Connection + " " + q.Sql);
            Same(1, Value(Get(app, "db/tables?connection=default"), "tables", 0, "rows"), "the default's are counted");
            foreach (string same in new[] { "", "&connection=", "&connection=default" }) AssertEqual("of the shop", Value(Get(app, "db/rows?table=orders" + same), "items", 0, "title"), "the default" + same);
            AssertEqual("of the reports", Value(Get(app, "db/rows?table=orders&connection=reports"), "items", 0, "title"), "its rows");
            Refused(app, 404, "Unknown table", "db/rows?table=nope&connection=reports", null);
            foreach (string? same in new[] { null, "", "default" }) AssertEqual("of the shop", Value(Post(app, "db/query", ("sql", "SELECT title FROM orders"), ("connection", same)), "rows", 0, "title"), "the default: " + same);
            AssertEqual("of the reports", Value(Post(app, "db/query", ("sql", "SELECT title FROM orders"), ("connection", "reports")), "rows", 0, "title"), "a query there");
            StudioContractTests.Refused(403, app, "db/query", ("sql", "DELETE FROM orders"), ("connection", "reports"));
            AssertEqual("of the shop", Value(Post(app, "db/query?connection=reports", ("sql", "SELECT title FROM orders")), "rows", 0, "title"), "a mutation doesn't look at the address");

            var m = Get(app, "migrations?connection=reports");
            Same(List(false, "pending"), List(m["runnable"], Value(m, "migrations", 0, "status")), "its migrations can be seen, not run");
            Same(true, Get(app, "migrations")["runnable"], "the default's can");
            foreach (string action in new[] { "migrations/run", "migrations/rollback" }) Refused(app, 422, "This app's migrations run on the default connection only", action, ("connection", "reports"));
            AssertEqual(shop, All("default"), "all of it left the default as it was");
            AssertEqual(other, All("reports"), "and the other one");
            Same(List("M001Books"), Post(app, "migrations/run")["applied"], "on the default they run");
            AssertEqual(other, All("reports"), "which the other one never sees");
            Same(List("M001Books"), Post(app, "migrations/rollback", ("connection", "default"))["rolledBack"], "and back");
            AssertEqual(0, opened, "nobody asked for the third");

            foreach (string action in new[] { "db/tables?connection=nope", "db/rows?table=orders&connection=nope", "migrations?connection=nope" }) Refused(app, 404, "No connection is called \"nope\"", action, null);
            foreach (string action in new[] { "db/query", "migrations/run", "migrations/rollback" })
            {
                foreach (string name in new[] { "nope", "Reports", " reports" }) Refused(app, 404, $"No connection is called \"{name}\"", action, ("connection", name));
                Refused(app, 422, "\"connection\" must be text", action, ("connection", List("reports")));
            }
            Refused(app, 404, "No connection is called \"" + new string('n', 100) + "…\"", "db/tables?connection=" + new string('n', 300), null);
        });
    }

    private static void OpenedOnce()
    {
        string dir = Project("ui/pages/index.lyncs", Home);
        InApp(dir, app =>
        {
            int times = 0;
            LynDb.Register(() => { Interlocked.Increment(ref times); Thread.Sleep(50); return new LynDb.Conn(Path.Combine(dir, "busy.sqlite"), false, null); }, "busy");
            var got = new LynDb.Conn[8];
            var threads = Enumerable.Range(0, got.Length).Select(i => new Thread(() => got[i] = LynDb.Connection("busy"))).ToList();
            foreach (var t in threads) t.Start();
            foreach (var t in threads) t.Join();
            AssertEqual("1 1", $"{times} {got.Distinct().Count()}", "eight threads, one connection");
            Get(app, "db/tables?connection=busy");
            AssertEqual(1, times, "and Studio uses it");
        });
    }

    private static void CannotBeOpened() => InApp(Project("ui/pages/index.lyncs", Home), app =>
    {
        LynDb.Register(() => throw new InvalidOperationException("no answer from postgres://app:S3cr/et@1@db.internal/x"), "down");
        using var never = new ManualResetEventSlim();
        LynDb.Register(() => { never.Wait(); throw new InvalidOperationException("too late"); }, "stuck");
        LynDb.Register(() => null!, "nothing");
        string[] reads = { "db/tables?", "db/rows?table=x&", "migrations?" };
        foreach (string action in reads) Refused(app, 500, $"no answer from postgres://{Dots}@db.internal/x", action + "connection=down", null);
        Refused(app, 500, $"no answer from postgres://{Dots}@db.internal/x", "db/query", ("sql", "SELECT 1"), ("connection", "down"));
        Refused(app, 500, "The LynDb connection 'nothing' wasn't opened: its factory returned null", "db/tables?connection=nothing", null);
        var wait = LynStudio.OpenWait;
        LynStudio.OpenWait = TimeSpan.FromMilliseconds(200);
        try { foreach (string action in reads) Refused(app, 500, "The database didn't open within 0.2 seconds", action + "connection=stuck", null); }
        finally
        {
            LynStudio.OpenWait = wait;
            never.Set();
        }
        AssertEqual(5, (int)wait.TotalSeconds, "Studio waits five seconds");
    });

    private static void Down()
    {
        // The folder of the database is a file
        string dir = Project("ui/pages/index.lyncs", Home, "data", "a file");
        InApp(dir, app =>
        {
            string file = Path.Combine(dir, "data", "app.sqlite");
            LynDb.Register(() => new LynDb.Conn(file, false, null), "default", LynDb.SqlDialect.Sqlite);
            var overview = Get(app, "overview");
            Same(Map(("dbConnected", false), ("dbDriver", "sqlite"), ("tablesCount", 0), ("pagesCount", 1)), Pick(overview, "dbConnected", "dbDriver", "tablesCount", "pagesCount"), "the overview still answers");
            foreach (string action in new[] { "db/tables", "db/rows?table=users", "migrations", "impersonation" }) StudioError(app, action, null);
            foreach (var (action, body) in new[] { ("db/query", Map(("sql", "SELECT 1"))), ("migrations/run", Map()), ("migrations/rollback", Map()), ("impersonation/start", Map(("id", 7))), ("impersonation/start", Map(("email", "a@b.example"))) }) StudioError(app, action, body);
            foreach (string action in new[] { "routes", "graph", "services", "middlewares", "cache", "profiler", "diagnostics", "db/connections", "queue", "schedules", "live", "mail", "ui/catalog" }) Get(app, action);

            // It is asked again: a database that is back is used
            File.Delete(Path.Combine(dir, "data"));
            Directory.CreateDirectory(Path.Combine(dir, "data"));
            Same(Map(("dbConnected", true), ("dbDriver", "sqlite"), ("tablesCount", 0)), Pick(Get(app, "overview"), "dbConnected", "dbDriver", "tablesCount"), "it is back");
            Same(List(Map(("one", 1))), Post(app, "db/query", ("sql", "SELECT 1 AS one"))["rows"], "and answers");
            Same(List(Map(("id", 2))), Post(app, "db/query", ("sql", "SELECT 1 AS id, 2 AS id"))["rows"], "of two columns of one name the last is there");

            // A table that is there and can't be read, and a mistake
            var db = LynDb.Connection();
            const string broken = "CREATE VIRTUAL TABLE broken USING nosuchmodule(a)";
            string whole = "CREATE TABLE broken (".PadRight(broken.Length - 1, 'a') + ")";
            db.Execute("CREATE TABLE good (id INTEGER PRIMARY KEY); " + whole + ";");
            // (in the file, because not every sqlite3 lets its catalogue be changed)
            byte[] bytes = File.ReadAllBytes(file);
            System.Text.Encoding.ASCII.GetBytes(broken).CopyTo(bytes, bytes.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(whole)));
            File.WriteAllBytes(file, bytes);
            var tables = Get(app, "db/tables");
            Same(0, By(tables, "tables", "name", "good")["rows"], "the others are listed");
            Same(Map(("rows", null), ("columns", List())), Pick(By(tables, "tables", "name", "broken"), "rows", "columns"), "one that can't be read");
            AssertContains((string)By(tables, "tables", "name", "broken")["error"]!, "nosuchmodule");
            AssertContains(StudioError(app, "db/rows?table=broken", null), "nosuchmodule", "it is there, so it isn't a 404");
            AssertContains(StudioError(app, "db/query", Map(("sql", "SELECT nope FROM good"))), "nope", "the database's own words");

            // Somebody who is signed in as an account of a database that then goes away
            db.Execute("CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT, password TEXT); INSERT INTO users (name, password) VALUES ('Maya', 'x');");
            var started = StudioContractTests.Ask(app, "POST", "impersonation/start", FromStudio, body: Map(("id", 1)));
            AssertEqual(200, started.Status, started.Body());
            string cookie = started.SetCookies[0].Split(';')[0];
            Same("Maya", Value(StudioContractTests.Get(app, "impersonation", cookie), "currentUser", "name"), "signed in as");

            // A driver's connection that doesn't open
            LynDb.ConnectAdo(new ClosedConnection("password=S3cret refused"), "default", LynDb.SqlDialect.Postgres);
            foreach (string action in new[] { "db/tables", "db/rows?table=orders", "migrations" }) Refused(app, 500, $"password={Dots} refused", action, null);
            // Its own kind of error, which for a single account means that the id is of another type
            LynDb.ConnectAdo(new ClosedConnection("password=S3cret refused", byDriver: true), "default", LynDb.SqlDialect.Postgres);
            Refused(app, 500, $"password={Dots} refused", "impersonation", null);
            Refused(app, 500, $"password={Dots} refused", "impersonation/start", ("id", 1));
            Same(Map(("dbConnected", false), ("dbDriver", "postgres")), Pick(Get(app, "overview"), "dbConnected", "dbDriver"), "as before");
            Same(false, StudioContractTests.Get(app, "overview", cookie)["dbConnected"], "also for them");
            foreach (string action in new[] { "routes", "diagnostics", "queue", "live" }) StudioContractTests.Get(app, action, cookie);
        });
    }

    internal sealed class ClosedConnection(string why, bool byDriver = false) : System.Data.Common.DbConnection
    {
        [System.Diagnostics.CodeAnalysis.AllowNull] public override string ConnectionString { get; set; } = "";
        public override string Database => "";
        public override string DataSource => "";
        public override string ServerVersion => "";
        public override System.Data.ConnectionState State => System.Data.ConnectionState.Closed;
        public override void Open() => throw Why();
        public override void Close() { }
        public override void ChangeDatabase(string name) { }
        protected override System.Data.Common.DbTransaction BeginDbTransaction(System.Data.IsolationLevel level) => throw Why();
        protected override System.Data.Common.DbCommand CreateDbCommand() => throw Why();

        private Exception Why() => byDriver ? new Refusal(why) : new InvalidOperationException(why);

        private sealed class Refusal(string why) : System.Data.Common.DbException(why);
    }

    private static string StudioError(LynApp app, string action, Fields? body)
    {
        var res = StudioContractTests.Ask(app, body is null ? "GET" : "POST", action, FromStudio, body: body);
        AssertEqual(500, res.Status, $"{action}: {res.Status} {res.Body()}");
        string why = (string)LynJson.ParseObject(res.Body())["error"]!;
        AssertTrue(why.Trim().Length > 0, action + " says why");
        return why;
    }

    private static void Empty()
    {
        string[] reads = { "overview", "routes", "graph", "services", "middlewares", "impersonation", "db/connections", "db/tables", "migrations", "queue", "schedules", "live", "mail", "cache", "profiler", "ui/catalog", "diagnostics" };
        foreach (bool stored in new[] { false, true })
            InApp(Project("ui/pages/index.lyncs", Home), app =>
            {
                if (stored) LynDb.Connect(Path.Combine(app.Config.Root, "empty.sqlite"));
                foreach (string action in reads) Get(app, action);
                Same(stored, Get(app, "db/tables")["connected"], "a database");
                if (stored) AssertEqual(0, LynDb.Connection().TableNames().Count, "no read made a table");
            });
    }

    private static void Messages() => InApp(Project("ui/pages/index.lyncs", Home), app =>
    {
        string shown = $"can't reach redis://{Dots}@cache.internal:6379";
        LynQueue.Define("sync", 1, (_, job) =>
        {
            job.Progress(10, "started");
            throw new InvalidOperationException("can't reach " + Address + string.Concat(Enumerable.Repeat(" again", 300)), new IOException(Address));
        });
        string? reported = null;
        LynQueue.Define("copy", 1, (_, job) => { job.Progress(10, "from " + Address); reported = (string?)Value(Get(app, "queue"), "progress", 0, "message"); return null; });
        LynQueue.Dispatch("copy");
        LynQueue.Dispatch("sync", Map(("n", 1)));
        LynQueue.Dispatch("sync", Map(("n", 2)), 3600);
        Post(app, "queue/work");
        var queue = Get(app, "queue");
        string all = Canonical(queue);
        AssertContains(all, shown, "the error of a job");
        AssertTrue(((string)Value(queue, "failed", 0, "error_message")!).EndsWith(" again", StringComparison.Ordinal), "whole");
        AssertEqual($"from redis://{Dots}@cache.internal:6379", reported, "what a job says of its progress");
        AssertFalse(all.Contains("S3cr") || all.Contains("et@1"), "without the password: " + all);

        LynCache.Use(new BrokenCache("no " + Address));
        Same(List(true, List(), $"no redis://{Dots}@cache.internal:6379"), List(Get(app, "cache")["listed"], Get(app, "cache")["entries"], Get(app, "cache")["error"]), "the cache");
        Refused(app, 500, $"no redis://{Dots}@cache.internal:6379", "cache/flush", Array.Empty<(string, object?)>());
        LynCache.Reset();

        // Refusals repeat what was sent
        foreach (string action in new[] { "queue/retry", "queue/forget" })
        {
            Refused(app, 404, $"No failed job has the id {Dots}@host", action, ("id", "app:S3cr/et@1@host"));
            Refused(app, 404, "No failed job has the id 0", action, ("id", 0));
            foreach (var body in new[] { Array.Empty<(string, object?)>(), new (string, object?)[] { ("id", "") }, new (string, object?)[] { ("id", null) } }) Refused(app, 400, "Specify a failed job id or all=true", action, body);
        }
        Refused(app, 404, $"No connection is called \"{Dots}@db\"", "db/tables?connection=app:S3cr%2Fet@1@db", null);
    });

    private sealed class BrokenCache(string why) : LynCache.IStore, LynCache.IListing
    {
        public object? Get(string key) => null;
        public object? Put(string key, object? value, int? ttlSeconds = null) => value;
        public long Increment(string key, long by = 1, int? ttlSeconds = null) => by;
        public void Forget(string key) { }
        public void Flush() => throw new InvalidOperationException(why);
        public List<LynCache.Listed> Entries(int limit) => throw new InvalidOperationException(why);
    }

    private static void Values()
    {
        string dir = Project("ui/pages/index.lyncs", Home);
        InApp(dir, app =>
        {
            LynDb.Connect(Path.Combine(dir, "app.sqlite"));
            Action? asks = null;
            app.Use((req, next) => { if (req.Path == "/") asks?.Invoke(); return next(req); });
            List<object?> Queries(Action does, string? body = null)
            {
                asks = does;
                Post(app, "profiler/clear");
                Call(app, body is null ? "GET" : "POST", "/", body is null ? Local : With(Local, "Content-Type", "application/json"), body);
                return Items(Get(app, "profiler"), "entries", 0, "queries");
            }
            static void Execute(string sql, params object?[] values) => LynDb.Connection().Execute(sql, values);
            var ran = Queries(() =>
            {
                Execute("CREATE TABLE u (id INTEGER, token TEXT, note TEXT);");
                Execute("INSERT INTO u (id, token, note) VALUES (1, ?, ?);", "t0k-one", "shown-one");
                Execute("INSERT INTO u VALUES (?, ?, ?);", 7, "t0k-two", "n0te-two");
                LynDb.Connection().QueryRows("SELECT id FROM u WHERE \"token\" IN (?, ?) AND note = ?;", new object?[] { "t0k-one", 41, "shown-two" });
                LynDb.Connection().QueryRows("SELECT id FROM u WHERE COALESCE(token, '') = ? AND note = ? AND (note, token) = (?, ?);", new object?[] { "t0k-one", "shown-three", "a", "b" });
            });
            Same(List(List(), List(Dots, "shown-one"), List(7, Dots, Dots), List(Dots, Dots, "shown-two"), List(Dots, "shown-three", Dots, Dots)), ran.Take(5).Select(q => Value(q, "bindings")), "the values shown");

            // A long statement is kept in part, and says so; a secret in it is taken out before that
            const string secret = "correct horse", note = "… (cut at 100,000 characters)", head = "SELECT '";
            string x(int n) => new('x', n);
            int room = 100_000 - head.Length;
            foreach (var (what, sql, kept) in new[]
            {
                ("as long as it may be", head + x(room - 3) + "\u00e9';", head + x(room - 3) + "\u00e9';"),
                ("one more", head + x(room - 2) + "\u00e9';", head + x(room - 2) + "\u00e9'" + note),
                ("two chars each", head + string.Concat(Enumerable.Repeat("\U0001F642", 150_000)) + "';", head + string.Concat(Enumerable.Repeat("\U0001F642", room)) + note),
                ("a secret at the end", head + x(room - 10) + secret + "yz';", head + x(room - 10) + Dots + "yz" + note),
                ("3 MB", head + x(3_000_000) + "';", head + x(room) + note)
            })
            {
                var one = Queries(() => LynDb.Connection().QueryRows(sql), "{\"password\":\"" + secret + "\"}");
                AssertTrue(kept.Equals(Value(one, 0, "sql")), $"{what}: {((string)Value(one, 0, "sql")!)[^60..]}"); // (not Same: it would print them)
            }
            Same(List(Dots), Value(Queries(() => LynDb.Connection().QueryRows(head + x(3_000_000) + "' AS a, ? AS b;", new object?[] { "s3cr3t" })), 0, "bindings"), "whose value a long one has isn't known");
        });
    }

    private static void TwoIds() => InApp(Project("ui/pages/index.lyncs", Home), app =>
    {
        foreach (var (column, ann, id) in new (string, Fields, object?)[]
        {
            ("uid", Map(("uid", "u-7"), ("name", "Ann")), "u-7"), ("uid", Map(("id", 3), ("uid", "u-7")), "u-7"), ("uid", Map(("id", 3), ("uid", null)), null), ("id", Map(("id", 7)), 7), ("uid", Map(("name", "Ann")), null)
        })
        {
            LynAuth.Reset();
            LynAuth.Configure(idCol: column, userResolver: () => ann, accounts: () => new() { new(ann), Map((column, "u-8"), ("password", "x")) });
            var who = Get(app, "impersonation");
            Same(id, Value(who, "currentUser", "id"), "signed in as " + Canonical(ann));
            Same(id is null ? List("u-8") : List(id, "u-8"), Items(who, "accounts").Select(a => Value(a, "id")), "the accounts that can be picked, " + Canonical(ann));
            AssertNotContains(Canonical(who), "password");
            Call(app, "GET", "/", Local);
            Same(id, Value(Get(app, "profiler"), "entries", 0, "context", "user", "id"), "and in the profiler, " + Canonical(ann));
            Same("u-8", Value(Post(app, "impersonation/start", ("id", "u-8")), "currentUser", "id"), "it is the id that signs in");
        }

        // In a table that has both
        LynAuth.Reset();
        LynDb.Connect(Path.Combine(app.Config.Root, "app.sqlite")).Execute("CREATE TABLE users (id INTEGER PRIMARY KEY, uid TEXT, name TEXT, password TEXT); INSERT INTO users (uid, name, password) VALUES ('u-1', 'Maya', 'x'), ('u-2', 'Zoë', 'x');");
        LynAuth.Configure(idCol: "uid");
        Same(List(List("u-1", "Maya"), List("u-2", "Zoë")), Items(Get(app, "impersonation"), "accounts").Select(a => List(Value(a, "id"), Value(a, "name"))), "the one that says who somebody is");
        Same(List("u-2", "Zoë"), new[] { "id", "name" }.Select(k => Value(Post(app, "impersonation/start", ("id", "u-2")), "currentUser", k)), "and is found by it");
        StudioContractTests.Refused(404, app, "impersonation/start", ("id", 2));
        // What is given to one counts for no other whose other id it is
        LynDb.Connection().Execute("INSERT INTO users (id, uid, name, password) VALUES (9, '1', 'Ann', 'x')");
        int role = Convert.ToInt32(Permissions.CreateRole("Reader", permissions: new[] { "notes.read" })["id"]);
        Permissions.AssignRoleToUser("1", role);
        Same(List(true, false), new[] { "1", "u-1" }.Select(id => Permissions.Allowed("notes.read", LynAuth.FindAccount(id))), "Ann's uid is Maya's id");
    });
}
