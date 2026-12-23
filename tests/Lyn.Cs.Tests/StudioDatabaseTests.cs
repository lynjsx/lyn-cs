using System.Data;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Lyn;
using Lyn.Auth;
using Lyn.Cache;
using Lyn.Db;
using Lyn.Http;
using Lyn.Json;
using Lyn.Runtime;
using Lyn.Testing;
using Lyn.Ui;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>The database under Studio: what the sqlite3 program writes, PostgreSQL (a real server where its programs are), the
/// other dialects' statements, odd tables, and the cache's Redis store.</summary>
public static class StudioDatabaseTests
{
    private static readonly Dictionary<string, string> Local = new() { ["Host"] = "localhost", ["X-Lyn-Studio"] = "1" };

    public static void Run() => Suite("Studio's database: SQLite's output, PostgreSQL, other dialects, odd tables", () =>
    {
        ATest("sqlite3's quote mode, whichever version is installed", QuoteMode);
        ATest("the installed sqlite3: control characters, BLOBs, infinity, large numbers", TheProgramHere);
        ATest("tables with odd names, without a key, with more than 200 rows", OddTables);
        ATest("PostgreSQL: keys (also for a user who may only read), affected rows, read-only queries, migrations", Postgres);
        ATest("MySQL and SQL Server: their catalogues and read-only transactions", OtherDialects);
        ATest("what each database would read as more than one statement or a write", ReadOnly);
        ATest("uuid and text ids: the generated page, accounts", TextIds);
        ATest("the Redis store lists and empties only its own keys", Redis);
        // A server that is there for it alone: CI has one
        if (int.TryParse(Environment.GetEnvironmentVariable("LYN_TEST_REDIS_PORT"), out int redis)) ATest("the store and the live events with a real Redis", () => RealRedis(redis));
    });

    private static void ATest(string name, Action body) => Test(name, () =>
    {
        LynReset.All();
        try { body(); } finally { LynReset.All(); }
    });

    private static void ReadOnly()
    {
        var (lite, pg, my, ms) = (LynDb.SqlDialect.Sqlite, LynDb.SqlDialect.Postgres, LynDb.SqlDialect.MySql, LynDb.SqlDialect.SqlServer);
        foreach (var (dialect, sql, why) in new (LynDb.SqlDialect, string, string?)[]
        {
            (my, "SELECT 1 # x\n; DROP TABLE t", "it has a # comment; use -- instead"), (pg, "SELECT a # b FROM t", null), (lite, "SELECT '#'", null),
            (pg, "SELECT $$;$$; DROP TABLE t", "it has a dollar-quoted string"), (pg, "SELECT $tag$ ' $tag$", "it has a dollar-quoted string"), (pg, "SELECT 1$$ ' $$", "it has a dollar-quoted string"),
            (ms, "SELECT $$ ' $$", "it has a dollar-quoted string"), (pg, "SELECT * FROM t WHERE id = $1", null),
            (my, "SELECT 5--1", "a -- comment needs a space after the dashes (MySQL reads --1 as arithmetic)"), (pg, "SELECT 5--1", null), (my, "SELECT 5 -- 1", null),
            (my, "SELECT 1 /*!50000 INTO OUTFILE '/x' */", "a comment is nested, not closed, or one that the server runs (/*! */)"), (my, "SELECT '\\'; DROP TABLE t; -- '", "a backslash inside quotes can be read two ways"),
            (lite, "SELECT '\\'", null), (pg, "SELECT 1; SELECT 2", "only one statement at a time"), (pg, "SELECT 1;;", null), (my, "SHOW CREATE TABLE t", null),
            (pg, "WITH x AS (DELETE FROM t RETURNING *) SELECT * FROM x", "DELETE is not for reading"), (my, "SELECT 1.0INTO @a", "INTO is not for reading"), (ms, "SELECT [a;b] FROM t", null),
            (pg, "SELECT pg_sleep(9)", "PG_SLEEP() does more than read the database"), (pg, "SELECT \"pg_sleep\" (9)", "PG_SLEEP() does more than read the database"), (lite, "SELECT 'a", "a quote is not closed"),
            (lite, "SELECT 1\u00a0", "it has a space outside quotes that is not an ordinary one"), (lite, "SELECT 1\0", "it contains a NUL byte"), (lite, "", "a read starts with SELECT, WITH, VALUES, EXPLAIN, SHOW, DESCRIBE or PRAGMA")
        }) AssertEqual(why, Lyn.Studio.SqlGuard.Problem(sql, dialect), $"{dialect}: {sql}");
    }

    private static void QuoteMode()
    {
        var rows = LynDb.Conn.QuotedRows("'it''s, \"x\"','n','b','t','f'\n1,-9223372036854775808,X'0001ff','é\t\u001b\n\r\nit''s, ''',0.1000000000000000055\r\n"
            + "NULL,9223372036854775808.0,x'','',Inf\n'NULL',1.0,X'41','X''00''',-Inf\n");
        AssertEqual(3, rows.Count, "a row for each line, not for a line break in a text");
        Same(List("it's, \"x\"", "n", "b", "t", "f"), rows[0].Keys, "the names, in their order");
        Same(List(1L, long.MinValue, "é\t\u001b\n\r\nit's, '", 0.1), List(rows[0]["it's, \"x\""], rows[0]["n"], rows[0]["t"], rows[0]["f"]), "values");
        AssertEqual("0001FF", Convert.ToHexString((byte[])rows[0]["b"]!));
        AssertTrue(rows[1]["it's, \"x\""] is null && rows[1]["b"] is byte[] { Length: 0 } && rows[1]["t"] is "" && rows[1]["f"] is double.PositiveInfinity, "NULL, empty and infinite");
        AssertTrue(rows[2]["it's, \"x\""] is "NULL" && rows[2]["t"] is "X'00'" && rows[2]["f"] is double.NegativeInfinity, "texts that look like others");
        AssertEqual(0, LynDb.Conn.QuotedRows("").Count);
        AssertEqual(0, LynDb.Conn.QuotedRows("'a','b'").Count, "only names: no rows");
    }

    private static void TheProgramHere()
    {
        var db = LynDb.Connect(Path.Combine(MakeTempDir("lyncs_sqlite_"), "a.db"));
        var (rows, count) = db.ReadOnlySelect("SELECT 1 AS \"it's, \"\"x\"\"\", 'a' || char(27, 1) || '\\u0041''s' AS t, x'0001ff' AS b, 'u001b' AS letters, NULL AS n, 0.1 AS f,\n"
            + " 'two' || char(10) || 'lines, ' || char(9) AS lines, '' AS e UNION ALL SELECT 2, 't', NULL, 3, 'n', 1.0, 'x', 'é🙂'", 10);
        AssertEqual(2L, count);
        Same(List(1, "a\u001b\u0001\\u0041's", "u001b", null, 0.1, "two\nlines, \t", ""), List(rows[0]["it's, \"x\""], rows[0]["t"], rows[0]["letters"], rows[0]["n"], rows[0]["f"], rows[0]["lines"], rows[0]["e"]), "the first row");
        byte[] blob = rows[0]["b"] as byte[] ?? Encoding.Latin1.GetBytes((string)rows[0]["b"]!);
        AssertEqual("0001FF", Convert.ToHexString(blob), "every byte of a BLOB");
        AssertEqual("é🙂", rows[1]["e"]);
        AssertEqual(1, db.ReadOnlySelect("WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 5) SELECT i FROM n", 1).Rows.Count, "the first rows only");
        AssertTrue(db.ReadOnlySelect("EXPLAIN QUERY PLAN SELECT 1", 10).Rows[0].ContainsKey("detail"), "a query plan is rows too");
        AssertEqual("SQLite error: no such column: nope", AssertThrows<InvalidOperationException>(() => db.ReadOnlySelect("SELECT nope", 1)).Message.Split('\n')[0]);
        Throws("dot", () => db.ReadOnlySelect("SELECT 1\n.shell echo x", 1));
        Throws("readonly", () => db.ReadOnlySelect("CREATE TABLE x (a)", 1));

        // affected=1 came back for whatever a write did: the number of rows it really changed
        AssertEqual(0L, db.Statement("CREATE TABLE t (a INTEGER)"));
        AssertEqual(3L, db.Statement("INSERT INTO t VALUES (1), (2), (3)"));
        AssertEqual(2L, db.Statement("UPDATE t SET a = a + 1 WHERE a > 1 -- a note"));
        AssertEqual(0L, db.Statement("DELETE FROM t WHERE a = 99"));
        AssertEqual(0L, db.Statement("CREATE INDEX t_a ON t (a)"), "not what the statement before it changed");
        AssertEqual(3L, db.Statement("DELETE FROM t RETURNING a"));
    }

    private static Dictionary<string, object?> Studio(LynApp app, string action, object? body = null)
    {
        var res = Call(app, body is null ? "GET" : "POST", "/_lyn/studio/api/" + action, Local, body);
        AssertEqual(200, res.Status, action + ": " + res.Body());
        return LynJson.ParseObject(res.Body());
    }

    private static void OddTables()
    {
        string dir = Project("lyn.json", "{\"database\":\"app.sqlite\"}", "ui/pages/index.lyncs", "public LynNode Home() { return (<p>x</p>); }");
        using var project = LynProject.FromDir(dir);
        var app = new LynApp(project.Config);
        app.RunStartup();
        var names = new[] { "order-items", "it's \"odd\"", "ünï ☕", "a.b", "select", "</script>", "back\\slash" };
        foreach (string n in names) LynDb.Connection().Execute($"CREATE TABLE \"{n.Replace("\"", "\"\"")}\" (\"the \"\"id\"\"\" TEXT, \"</b>\" INTEGER, raw BLOB);");
        LynDb.Connection().Execute("INSERT INTO \"ünï ☕\" VALUES ('</script>', 9007199254740993, x'00ff'), (NULL, -9007199254740993, NULL);");
        LynDb.Connection().Execute("CREATE TABLE many (n INTEGER, label TEXT); CREATE TABLE pair (a INTEGER, b TEXT, v TEXT, PRIMARY KEY (b, a)); CREATE TABLE keyless (k TEXT PRIMARY KEY, v) WITHOUT ROWID;");
        LynDb.Connection().Execute("WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 1234) INSERT INTO many SELECT i, 'row ' || i FROM n;");
        LynDb.Connection().Execute("INSERT INTO keyless VALUES ('b', 2), ('a', 1);");
        LynDb.Connection().Execute("CREATE TABLE gone (a); CREATE VIEW v AS SELECT * FROM gone;");

        var tables = Studio(app, "db/tables");
        foreach (string n in names) Same(List("the \"id\"", "</b>", "raw"), Items(By(tables, "tables", "name", n), "columns").Select(c => Value(c, "name")), n);
        Same(1234, By(tables, "tables", "name", "many")["rows"], "rows");
        Same(List(true, true, false), Items(By(tables, "tables", "name", "pair"), "columns").Select(c => Value(c, "pk")), "a key of two columns");
        var odd = Studio(app, "db/rows?table=" + Uri.EscapeDataString("ünï ☕"));
        Same(List("</script>", "9007199254740993", "binary, 2 bytes: 0x00ff"), ((Dictionary<string, object?>)Items(odd, "items")[0]!).Values, "a number a browser would round is text; a BLOB says what it is");
        Same(List(null, "-9007199254740993", null), ((Dictionary<string, object?>)Items(odd, "items")[1]!).Values, "NULLs");
        foreach (string n in names) Studio(app, "db/rows?table=" + Uri.EscapeDataString(n));
        var last = Studio(app, "db/rows?table=many&page=99&perPage=100");
        Same(List(13, 13, 1234, 34, false), List(last["page"], last["lastPage"], last["total"], Items(last, "items").Count, last["hasMore"]), "the last page of many");
        Same(List("a", "b"), Items(Studio(app, "db/rows?table=keyless"), "items").Select(r => Value(r, "k")), "without a rowid, by its key");
        foreach (string none in new[] { "nope", "", "many;DROP TABLE many", "sqlite_master" }) AssertEqual(404, Call(app, "GET", "/_lyn/studio/api/db/rows?table=" + Uri.EscapeDataString(none), Local).Status, none);

        var all = Studio(app, "db/query", Map(("sql", "SELECT * FROM many ORDER BY n")));
        Same(List(1234, 200), List(all["count"], Items(all, "rows").Count), "more than 200 rows: the first 200 and the count of all");
        app.Project.Dispose();
    }

    private static PsqlConnection.Server? _server;

    private static void Postgres()
    {
        using var server = _server = PsqlConnection.Server.Start();
        if (server is null) { Console.WriteLine("  [SKIP] no PostgreSQL programs here"); return; }
        using var admin = new PsqlConnection(server.Dir, "lyn");
        var db = LynDb.ConnectAdo(admin, "default", LynDb.SqlDialect.Postgres);
        foreach (string sql in new[] { "CREATE TABLE notes (id SERIAL PRIMARY KEY, title VARCHAR(80) NOT NULL DEFAULT 'x', price NUMERIC(8,2), done BOOLEAN)", "CREATE TABLE \"Order-Items ☕\" (a INT, b TEXT, v TEXT, PRIMARY KEY (b, a))",
            "CREATE TABLE plain (v TEXT)", "CREATE UNIQUE INDEX plain_v ON plain (v)", "CREATE TABLE gone (a INT, b INT PRIMARY KEY); ALTER TABLE gone DROP COLUMN a", "CREATE ROLE reader LOGIN; GRANT SELECT ON ALL TABLES IN SCHEMA public TO reader" })
            db.Execute(sql + ";");
        AssertEqual(2, db.Execute("INSERT INTO notes (title) VALUES ('a'), ('b');"));

        using var readerConnection = new PsqlConnection(server.Dir, "reader");
        foreach (var (conn, who) in new[] { (db, "the owner"), (LynDb.ConnectAdo(readerConnection, "reader", LynDb.SqlDialect.Postgres), "a user who may only read") })
        {
            Same(List("Order-Items ☕", "gone", "notes", "plain"), conn.TableNames(), who + " sees the tables");
            var notes = conn.ColumnDetails("notes");
            Same(List("id", "title", "price", "done"), notes.Select(c => c.Name), who);
            Same(List(true, false, false, false), notes.Select(c => c.PrimaryKey), who + ": the key of notes");
            Same(List("integer", "character varying(80)", "numeric(8,2)", "boolean"), notes.Select(c => c.Type), who + ": types");
            Same(List(false, false, true, true), notes.Select(c => c.Nullable), who + ": nullable");
            AssertContains(notes[1].Default!, "'x'");
            Same(List(true, true, false), conn.ColumnDetails("Order-Items ☕").Select(c => c.PrimaryKey), who + ": a key of two columns");
            Same(List(false), conn.ColumnDetails("plain").Select(c => c.PrimaryKey), who + ": a unique index is no key");
            Same(List("b"), conn.ColumnDetails("gone").Where(c => c.PrimaryKey).Select(c => c.Name), who + ": a dropped column isn't shown");
            AssertEqual(2L, conn.RowCount("notes"));
            Same(List("b"), conn.PageOf("notes", notes, 2, 1).Select(r => r["title"]), who + ": the second page, by the key");
        }

        AssertEqual(2L, db.Statement("UPDATE notes SET done = true"), "rows a statement changed");
        AssertEqual(0L, db.Statement("CREATE TABLE more (id INT)"));
        Throws("read-only", () => db.ReadOnlySelect("WITH gone AS (DELETE FROM notes RETURNING id) SELECT * FROM gone", 10), "a SELECT that writes");
        Throws("does not exist", () => db.ReadOnlySelect("SELECT * FROM nowhere", 10));
        AssertEqual(1L, db.Statement("INSERT INTO notes (title) VALUES ('after')"), "and the connection can write again");
        AssertEqual(3L, db.ReadOnlySelect("SELECT * FROM notes", 1).Count);
        db.Statement("BEGIN; UPDATE notes SET title = 'lost'");
        db.Execute("UPDATE notes SET price = 1;");
        db.Statement("ROLLBACK");
        AssertEqual(3L, db.ReadOnlySelect("SELECT * FROM notes WHERE title <> 'lost' AND price = 1", 1).Count, "BEGIN typed in Studio doesn't swallow what the app writes after it");

        // The generated page and its migration, twice, and undone again
        string dir = Project("lyn.json", "{}", "app/LynStartup.cs", "public static class LynStartup { public static void Configure(Lyn.Http.LynApp app) { } }");
        using (var project = LynProject.FromDir(dir)) CrudScaffold.Generate(project, "Book", CrudScaffold.ParseFields("title:string,pages:int:nullable,out:bool"));
        var app = LynApp.FromDir(dir);
        var migrator = new LynDb.Migrator().AddFrom(app.Project);
        AssertEqual(1, migrator.Up().Count);
        AssertEqual(0, migrator.Up().Count, "twice");
        var t = new LynAppTester(app);
        Same("Ünï 'x'", Value(t.Rpc("createBook", Map(("title", "Ünï 'x'"), ("pages", ""), ("out", "true"))).AssertOk().Json(), "result", "title"), "a row");
        t.Get("/books").AssertOk().AssertSee("Ünï");
        Same(1, Value(t.Rpc("listBooks", "Ün").AssertOk().Json(), "result", "total"), "search");
        AssertEqual(1, migrator.DownBatch().Count);
        AssertFalse(db.HasTable("books"));

        // A table with uuid ids
        db.Execute("CREATE TABLE tags (id UUID PRIMARY KEY, name TEXT NOT NULL);");
        CrudScaffold.Generate(app.Project, "tags");
        app.Project.Rebuild();
        string id = (string)Value(t.Rpc("createTag", Map(("name", "red"))).AssertOk().Json(), "result", "id")!;
        AssertTrue(Guid.TryParse(id, out _), id);
        Same("blue", Value(t.Rpc("updateTag", id, Map(("name", "blue"))).AssertOk().Json(), "result", "name"), "changed");
        Same(true, t.Rpc("deleteTag", id).AssertOk().Json()["result"], "deleted");
        Same(false, t.Rpc("deleteTag", "not a uuid").AssertOk().Json()["result"], "an id that can't be one");

        // Accounts whose ids are uuids: signed in again from their session
        db.Execute("CREATE TABLE users (id UUID PRIMARY KEY, email TEXT, username TEXT, name TEXT, password TEXT);");
        db.Execute("INSERT INTO users VALUES (?, ?, ?, ?, ?);", new object?[] { id, "ada@example.com", "ada", "Ada", LynAuth.HashPassword("correct horse") });
        AssertEqual("ada@example.com", LynAuth.AttemptByEmailOrUsername("ADA", "correct horse")?["email"], "by name");
        AssertTrue(LynAuth.AttemptByEmailOrUsername("nobody", "correct horse") is null);

        LynAuth.Logout();
        // Studio and the console with them: an id that no uuid can be is nobody, not an error of the database
        Dictionary<string, string> tools = With(Local, "X-Lyn-Admin", "1", "Content-Type", "application/json");
        Dictionary<string, object?> Tool(int status, string method, string path, object? body = null)
        {
            var res = Call(app, method, "/_lyn/" + path, tools, body);
            AssertEqual(status, res.Status, $"{method} {path}: {res.Status} {res.Body()}");
            return Lyn.Json.LynJson.ParseObject(res.Body());
        }
        Same(id, Value(Tool(200, "GET", "studio/api/impersonation"), "accounts", 0, "id"), "the account");
        Same("Ada", Value(Tool(200, "POST", "studio/api/impersonation/start", Map(("id", id))), "currentUser", "name"), "signed in as");
        foreach (object nobody in new object[] { "7", 7, "not a uuid" }) Tool(404, "POST", "studio/api/impersonation/start", Map(("id", nobody)));
        app.Admin(new Lyn.Admin.AdminPanel.Config { Guard = _ => true });
        AssertEqual(0, Items(Tool(200, "GET", "admin/api/rbac"), "roles").Count, "none yet");
        AssertFalse(db.HasTable("lyn_roles"), "and looking makes no tables");
        object? role = Value(Tool(200, "POST", "admin/api/rbac/roles", Map(("name", "Editor"), ("permissions", List("notes.*")))), "role", "id");
        Tool(200, "POST", "admin/api/rbac/groups", Map(("name", "Desk"), ("roleIds", List(role)), ("memberIds", List(id))));
        Same(List("notes.*"), Tool(200, "GET", "admin/api/rbac/inspect?userId=" + id)["permissions"], "through the group");
        foreach (string nobody in new[] { "7", "not%20a%20uuid", "00000000-0000-0000-0000-000000000000" }) Tool(404, "GET", "admin/api/rbac/inspect?userId=" + nobody);
        AssertContains((string)Tool(422, "POST", "admin/api/rbac/roles", Map(("name", "Editor")))["error"]!, "already exists");
        Tool(422, "POST", "admin/api/rbac/groups", Map(("name", "Ghosts"), ("roleIds", List(99999))));
        AssertEqual(1, Items(Tool(200, "GET", "admin/api/rbac"), "groups").Count, "nothing was made, and the connection can go on");
        Same(true, Tool(200, "DELETE", "admin/api/rbac/roles", Map(("id", role)))["deleted"], "deleted");
        Same(List(), Tool(200, "GET", "admin/api/rbac/inspect?userId=" + id)["permissions"], "and gone from the group");

        // Tables of the search path, not only of "public"; one this user may not read is listed, and says so
        db.Execute("CREATE SCHEMA shop; CREATE TABLE shop.stock (sku TEXT PRIMARY KEY, n INT); INSERT INTO shop.stock VALUES ('a', 1); CREATE SCHEMA other; CREATE TABLE other.hidden (id INT); GRANT USAGE ON SCHEMA shop TO reader; SET search_path TO shop, public;");
        var listed = Items(Tool(200, "GET", "studio/api/db/tables"), "tables").Select(x => (string)Value(x, "name")!).ToList();
        AssertTrue(listed.Contains("stock") && listed.Contains("notes") && !listed.Contains("hidden"), string.Join(", ", listed));
        Same(List(Map(("sku", "a"), ("n", 1))), Tool(200, "GET", "studio/api/db/rows?table=stock")["items"], "and its rows");
        LynDb.Connection("reader").Execute("SET search_path TO shop, public;");
        Tool(200, "GET", "studio/api/db/rows?table=notes&connection=reader");
        AssertContains((string)Tool(500, "GET", "studio/api/db/rows?table=stock&connection=reader")["error"]!, "permission denied");
        AssertContains((string)Tool(500, "POST", "studio/api/db/query", Map(("sql", "SELECT nope FROM notes")))["error"]!, "nope");
        Same(List(Map(("one", 1))), Tool(200, "POST", "studio/api/db/query", Map(("sql", "SELECT 1 AS one")))["rows"], "after a mistake the next one works");
        app.Project.Dispose();
    }

    private static DataTable Rows(string[] columns, params object?[][] rows)
    {
        var t = new DataTable();
        foreach (string c in columns) t.Columns.Add(c, typeof(object));
        foreach (var r in rows) t.Rows.Add(r.Select(v => v ?? DBNull.Value).ToArray());
        return t;
    }

    private static void OtherDialects()
    {
        foreach (var (dialect, begin, end, page) in new[]
        {
            (LynDb.SqlDialect.MySql, "START TRANSACTION READ ONLY;", "ROLLBACK;", "SELECT * FROM `a``b` ORDER BY `id` LIMIT 10 OFFSET 20"),
            (LynDb.SqlDialect.SqlServer, "BEGIN TRANSACTION;", "IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;", "SELECT * FROM \"a`b\" ORDER BY \"id\" OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY")
        })
        {
            using var fake = new FakeAdoConnection
            {
                Answer = sql => sql.Contains("AS pk") ? Rows(new[] { "name", "type", "nullable", "dflt", "pk" }, new object?[] { "id", "int", 0, null, 1 }, new object?[] { "label", "varchar(80)", 1, "'x'", 0 })
                    : sql.Contains("COUNT(*)") ? FakeAdoConnection.Rows("n", 42L)
                    : sql.Contains("information_schema.tables") ? FakeAdoConnection.Rows("name", "b", "a`b")
                    : sql.Contains("boom") ? throw new InvalidOperationException("boom") : FakeAdoConnection.Rows("v", 1, null)
            };
            var db = LynDb.ConnectAdo(fake, "default", dialect);
            Same(List("a`b", "b"), db.TableNames(), dialect + ": tables");
            var columns = db.ColumnDetails("a`b");
            Same("a`b", fake.Log[^1].Params.Single(), "the table's name is a value");
            Same(List("id", "int", false, null, true, "label", "varchar(80)", true, "'x'", false), columns.SelectMany(c => new object?[] { c.Name, c.Type, c.Nullable, c.Default, c.PrimaryKey }), dialect + ": columns");
            AssertEqual(42L, db.RowCount("a`b"));
            AssertEqual(2, db.PageOf("a`b", columns, 3, 10).Count);
            Same(List(begin, page, end), fake.Log.TakeLast(3).Select(l => l.Sql), dialect + ": a page, in a transaction that can't write");
            if (dialect == LynDb.SqlDialect.SqlServer)
            {
                db.PageOf("a`b", columns.Skip(1).ToList(), 1, 10);
                AssertContains(fake.Log[^2].Sql, "ORDER BY (SELECT NULL) OFFSET 0 ROWS");
            }
            Throws("boom", () => db.ReadOnlySelect("SELECT boom", 5));
            AssertEqual(end, fake.Log[^1].Sql, "ended also after an error");
            AssertEqual(1L, db.Statement("UPDATE x SET a = 1"));
            AssertEqual(end, fake.Log[^1].Sql, "a transaction left open is ended");
        }

        // SQLite through a driver: query_only is put back as the app had it
        foreach (var (was, back) in new[] { ("0", "OFF"), ("1", "ON") })
        {
            using var fake = new FakeAdoConnection { Answer = sql => sql.StartsWith("PRAGMA query_only;") ? FakeAdoConnection.Rows("query_only", was) : FakeAdoConnection.Rows("v", 1) };
            LynDb.ConnectAdo(fake, "default", LynDb.SqlDialect.Sqlite).ReadOnlySelect("SELECT 1", 5);
            Same(List("PRAGMA query_only;", "PRAGMA query_only = ON;", "SELECT 1", $"PRAGMA query_only = {back};"), fake.Log.Select(l => l.Sql), "query_only = " + was);
        }
    }

    private static void TextIds()
    {
        string dir = Project("lyn.json", "{\"database\":\"app.sqlite\"}");
        var app = LynApp.FromDir(dir);
        app.RunStartup();
        LynDb.Connection().Execute("CREATE TABLE news (id TEXT PRIMARY KEY, headline TEXT NOT NULL, views INTEGER, live BOOLEAN);");
        var made = CrudScaffold.Generate(app.Project, "News", scrolling: true);
        Same(List("news", "/news", null, "headline,views,live"), List(made.Table, made.Route, made.Migration, string.Join(',', made.Fields.Select(f => f.Name))), "the table as it is: no second one, no wrong plural");
        app.Project.Rebuild();
        var t = new LynAppTester(app);
        for (int i = 0; i < 60; i++) LynDb.Table("news").Insert(Map(("id", "n" + i), ("headline", i % 2 == 0 ? "even" : "odd"), ("views", i), ("live", 1)));
        t.Get("/news").AssertOk().AssertSee("n59").AssertSee(">60<");
        string id = (string)Value(t.Rpc("createNewsRow", Map(("headline", "x"), ("views", ""), ("live", ""))).AssertOk().Json(), "result", "id")!;
        Same("y", Value(t.Rpc("updateNewsRow", id, Map(("headline", "y"), ("views", "5"), ("live", "1"))).AssertOk().Json(), "result", "headline"), "updated by its text id");
        Same(true, t.Rpc("deleteNewsRow", id).AssertOk().Json()["result"], "deleted");
        Same(30, Value(t.Rpc("listNews", "even").AssertOk().Json(), "result", "total"), "search");

        LynDb.Connection().Execute("CREATE TABLE \"odd name\" (id INTEGER PRIMARY KEY); CREATE TABLE no_ids (name TEXT);");
        Throws("has no column id", () => CrudScaffold.Generate(app.Project, "no_ids"));
        Throws("Invalid model name", () => CrudScaffold.Generate(app.Project, "☕"));
        app.Project.Dispose();
    }

    /// <summary>A Redis server with the commands the store uses.</summary>
    private sealed class FakeRedis : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        public readonly SortedDictionary<string, string> Data = new(StringComparer.Ordinal);
        public readonly Dictionary<string, int> Ttl = new();
        public readonly List<string> Asked = new();
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public FakeRedis()
        {
            _listener.Start();
            new Thread(() =>
            {
                while (true)
                {
                    TcpClient c;
                    try { c = _listener.AcceptTcpClient(); } catch { return; }
                    using (c)
                    using (var s = c.GetStream())
                        try { while (Read(s) is { } args) s.Write(Encoding.UTF8.GetBytes(Reply(args))); } catch (IOException) { }
                }
            }) { IsBackground = true }.Start();
        }

        private static string? Line(Stream s)
        {
            var b = new List<byte>();
            for (int c; (c = s.ReadByte()) >= 0;) { if (c == '\n') return Encoding.UTF8.GetString(b.ToArray()).TrimEnd('\r'); b.Add((byte)c); }
            return null;
        }

        private static string[]? Read(Stream s)
        {
            if (Line(s) is not { } head) return null;
            var args = new string[int.Parse(head[1..])];
            for (int i = 0; i < args.Length; i++)
            {
                var bytes = new byte[int.Parse(Line(s)![1..]) + 2];
                s.ReadExactly(bytes);
                args[i] = Encoding.UTF8.GetString(bytes, 0, bytes.Length - 2);
            }
            return args;
        }

        private static string Bulk(string? v) => v is null ? "$-1\r\n" : $"${Encoding.UTF8.GetByteCount(v)}\r\n{v}\r\n";

        private string Reply(string[] a)
        {
            Asked.Add(a[0]);
            switch (a[0])
            {
                case "AUTH": return a[1] == "pw" ? "+OK\r\n" : "-ERR wrong password\r\n";
                case "GET": return Bulk(Data.GetValueOrDefault(a[1]));
                case "SET": Data[a[1]] = a[2]; return "+OK\r\n";
                case "SETEX": Data[a[1]] = a[3]; Ttl[a[1]] = int.Parse(a[2]); return "+OK\r\n";
                case "INCRBY": Data[a[1]] = (long.Parse(Data.GetValueOrDefault(a[1], "0")) + long.Parse(a[2])).ToString(); return $":{Data[a[1]]}\r\n";
                case "EXPIRE": Ttl[a[1]] = int.Parse(a[2]); return ":1\r\n";
                case "DEL": return $":{(Data.Remove(a[1]) ? 1 : 0)}\r\n";
                case "TTL": return $":{(!Data.ContainsKey(a[1]) ? -2 : Ttl.GetValueOrDefault(a[1], -1))}\r\n";
                case "STRLEN": return $":{Encoding.UTF8.GetByteCount(Data[a[1]])}\r\n";
                case "FLUSHDB": Data.Clear(); return "+OK\r\n";
                case "SCAN": // two at a time, and one key twice, as a real one may
                    int from = int.Parse(a[1]);
                    var keys = Data.Keys.Skip(from).Take(2).Concat(Data.Keys.Take(1)).ToList();
                    return $"*2\r\n{Bulk(from + 2 >= Data.Count ? "0" : (from + 2).ToString())}*{keys.Count}\r\n{string.Concat(keys.Select(Bulk))}";
                default: return "-ERR unknown command\r\n";
            }
        }

        public void Dispose() => _listener.Stop();
    }

    private static void RealRedis(int port)
    {
        string prefix = "lyn-test-" + Guid.NewGuid().ToString("N") + ":";
        var store = new LynCache.RedisStore("127.0.0.1", port, null, prefix);
        var others = new LynCache.RedisStore("127.0.0.1", port, null, "other-" + prefix);
        LynCache.Use(others);
        LynCache.Put("key", "theirs", 60);
        LynCache.Use(store);
        LynCache.Put("ünï ☕", Map(("a", 1)));
        LynCache.Put("soon", "x", 60);
        LynCache.Put("gone", "x", 1);
        AssertEqual(5L, LynCache.Increment("n", 5, 30));
        AssertEqual(6L, LynCache.Increment("n", 1, 30));
        Same(Map(("a", 1)), LynCache.Get("ünï ☕"), "a value");
        Thread.Sleep(1200);
        AssertTrue(LynCache.Get("gone") is null && LynCache.Get("none") is null, "after its time, and never there");
        var entries = store.Entries(100);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Same(List("n", "soon", "ünï ☕"), entries.Select(e => e.Key), "its own keys, without the prefix");
        AssertTrue(entries[0].ExpiresAt - now is > 20 and <= 31 && entries[1].ExpiresAt - now is > 50 and <= 61 && entries[2].ExpiresAt is null, "when they expire");
        store.Flush();
        AssertEqual(0, store.Entries(100).Count);
        LynCache.Use(others);
        AssertEqual("theirs", LynCache.Get("key"), "another app's keys stay");
        others.Flush();

        // Another program that listens gets each event
        using var listener = new System.Net.Sockets.TcpClient("127.0.0.1", port) { ReceiveTimeout = 10000 };
        var stream = listener.GetStream();
        stream.Write(Encoding.UTF8.GetBytes($"SUBSCRIBE {prefix}tasks\r\n"));
        var reader = new StreamReader(stream, Encoding.UTF8);
        for (int i = 0; i < 6; i++) reader.ReadLine(); // the subscription's own answer
        new LiveHub().UseRedis("127.0.0.1", port, null, prefix).Notify("tasks", Map(("title", "ünï ☕")));
        for (int i = 0; i < 6; i++) reader.ReadLine();
        var sent = LynJson.ParseObject(reader.ReadLine()!);
        Same(Map(("channel", "tasks"), ("payload", Map(("title", "ünï ☕")))), Pick(sent, "channel", "payload"), "the event");
    }

    private static void Redis()
    {
        using var server = new FakeRedis();
        server.Data["other:key"] = "\"theirs\"";
        var store = new LynCache.RedisStore("127.0.0.1", server.Port, "pw", "shop:");
        LynCache.Use(store);
        LynCache.Put("ünï ☕", Map(("a", 1)));
        LynCache.Put("soon", "x", 60);
        AssertEqual(5L, LynCache.Increment("n", 5, 30));
        Same(Map(("a", 1)), LynCache.Get("ünï ☕"), "a value");
        AssertTrue(LynCache.Get("none") is null);
        var entries = store.Entries(100);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Same(List("n", "soon", "ünï ☕"), entries.Select(e => e.Key), "its own keys, without the prefix");
        AssertTrue(entries[1].ExpiresAt is { } at && Math.Abs(at - now - 60) <= 2 && entries[2].ExpiresAt is null, "when they expire");
        AssertEqual(1, store.Entries(1).Count, "at most as many as asked for");

        var app = LynApp.FromDir(Project("lyn.json", "{}"));
        Same(List("n", "soon", "ünï ☕"), Items(Studio(app, "cache"), "entries").Select(k => Value(k, "key")), "Studio's list");
        Studio(app, "cache/flush", Map());
        Same(List("other:key"), server.Data.Keys, "another app's keys stay");
        app.Project.Dispose();
        new LynCache.RedisStore("127.0.0.1", server.Port, "pw", "").Flush();
        AssertEqual(0, server.Data.Count, "without a prefix the database is the store's");
        Throws("wrong password", () => new LynCache.RedisStore("127.0.0.1", server.Port, "no").Get("x"));
    }
}
