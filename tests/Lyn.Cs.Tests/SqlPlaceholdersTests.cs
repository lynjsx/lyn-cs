using System.Diagnostics;
using Lyn.Studio;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>Which column each ? of a statement belongs to; the cases are those of the other Lyn ports.</summary>
public static class SqlPlaceholdersTests
{
    public static void Run() => Suite("Studio: which column a value goes to", () =>
    {
        Test("statements of every kind", Statements);
        Test("too many, too long, too deep: nothing is known then, and it takes no time", Limits);
    });

    private static readonly (string Sql, string Columns)[] Cases =
    {
        ("INSERT INTO t (a, secret, b) VALUES (1, ?, ?)", "secret b"),
        ("INSERT INTO t (a, secret, b) VALUES ('x, (?', ?, NULL), (?, 'it''s', ?)", "secret a b"),
        ("INSERT INTO t (a, secret, b) VALUES (COALESCE(?, 1, 2), LOWER(?), ?)", "a secret b"),
        ("INSERT INTO t (a, b, secret) VALUES (?, -1.5e3, ?),(?,?,?)", "a secret a b secret"),
        ("INSERT INTO t (a, secret) VALUES (/* , ? */ 1, -- , ?\n ?)", "secret"),
        ("INSERT INTO t (a, tags, secret) VALUES (1, ARRAY[?, ?], ?)", "tags tags secret"),
        ("INSERT INTO t (a, secret) VALUES (CASE WHEN ? THEN 1 ELSE 2 END, ?)", "a secret"),
        ("INSERT INTO t (a, owner) VALUES (?, (SELECT id FROM u WHERE token = ?))", "a owner+token"),
        ("INSERT INTO \"my db\".\"my (t)\" (\"a, b\", \"secret\"\" (x)\") VALUES (1, ?)", "secret\" (x)"),
        ("INSERT INTO `s`.`t` (`a`, `VALUES`, `secret`) VALUES (1, 2, ?)", "secret"),
        ("INSERT INTO [dbo].[my t] ([a], [secret (x)]) OUTPUT inserted.id VALUES (1, ?)", "secret (x)"),
        ("insert\n into\tt(a,secret)values(1,?)", "secret"),
        ("INSERT INTO t (\"ключ\", пароль) VALUES (1, ?)", "пароль"),
        ("INSERT OR REPLACE INTO t (a, secret) VALUES (1, ?)", "secret"),
        ("INSERT IGNORE INTO t (a, secret) VALUE (1, ?)", "secret"),
        ("REPLACE INTO t (a, secret) VALUES (1, ?)", "secret"),
        ("INSERT INTO t AS x (a, secret) OVERRIDING SYSTEM VALUE VALUES (1, ?)", "secret"),
        ("INSERT INTO t (a, secret) VALUES (1, ?) ON CONFLICT (a) DO UPDATE SET b = ?, secret = excluded.secret, c = ? RETURNING id", "secret b c"),
        ("INSERT INTO t (a, secret) VALUES (1, ?) ON DUPLICATE KEY UPDATE a = VALUES(a), secret = ?, b = ?", "secret secret b"),
        ("INSERT INTO t SET a = ?, secret = ?", "a secret"),
        ("INSERT INTO t (a, secret, b) SELECT 1, ?, ? FROM u WHERE id = ? UNION ALL SELECT ?, ?, 3", "secret b id a secret"),
        ("INSERT INTO t (a, secret) (SELECT 1, ? FROM u WHERE id = ?)", "secret id"),
        ("WITH u AS (SELECT id FROM v WHERE n = ?) INSERT INTO t (a, secret) SELECT id, ? FROM u", "n secret"),
        ("INSERT INTO t (a, secret) WITH u AS (SELECT 1 WHERE n = ?) SELECT 1, ? FROM u", "n secret"),
        ("INSERT INTO a (x, y) VALUES (?, ?); UPDATE b SET z = ?", "x y z"),
        ("INSERT INTO t DEFAULT VALUES", ""),
        ("INSERT INTO t VALUES (1, ?, ?)", "? ?"),
        ("INSERT INTO t SELECT ?, ? FROM u WHERE id = ?", "? ? id"),
        ("INSERT INTO t (a) VALUES (?, ?)", "a ?"),
        ("INSERT INTO t", ""),
        ("INSERT", ""),
        ("MERGE INTO t USING (SELECT ? AS [a], ? AS [secret]) AS [s] ON (t.a = s.a) WHEN NOT MATCHED THEN INSERT ([a], [secret]) VALUES ([s].[a], ?);", "a secret secret"),
        ("MERGE INTO t USING (VALUES (1, ?, ?), (?, ?, ?)) AS s (a, secret, b) ON t.a = s.a", "secret b a secret b"),
        ("SELECT * FROM (VALUES (?, ?)) v", "? ?"),
        ("SELECT * FROM (VALUES ROW(?, 1), ROW(2, ?)) AS v (a, secret)", "a secret"),
        ("SELECT * FROM t WHERE a = 1 AND \"t\".\"secret\" = ? OR b <> ? LIMIT ? OFFSET ?", "secret b  "),
        ("SELECT * FROM t WHERE secret IN (?, ?) AND b NOT IN (?) AND c NOT LIKE ? AND ? < d", "secret secret b c d"),
        ("SELECT * FROM t WHERE secret BETWEEN ? AND ? AND ? = b", "secret secret b"),
        ("UPDATE t SET a = a + ?, secret = COALESCE(?, secret), b = CASE WHEN c = ? THEN ? ELSE b END WHERE LOWER(d) = ?", "a secret b+c b d"),
        ("UPDATE t SET a = REPLACE(a, ?, ?), b = INSERT(b, 1, 2, ?), secret = ?", "a a b secret"),
        ("SELECT * FROM t WHERE LOWER(?) = secret", "secret"),
        ("UPDATE t SET secret = COALESCE(end, ?), b = CASE a WHEN 1 THEN 2 ELSE ? END", "secret b"),
        ("INSERT INTO t (a, secret) VALUES (? END], ?)", "a secret"),
        ("UPDATE t SET tags[LOWER(a]) = 1, secret = ARRAY[COALESCE(b, ?)]", "secret"),
        ("SELECT * FROM t WHERE CAST(? AS TEXT) = secret", "TEXT+secret"),
        ("SELECT ?, secret FROM t WHERE x->>'a' = ? AND data ?? 'k' AND e = ?", " x   e"), // (JDBC's ?? for the operator ? is two values here)
        ("SELECT '?', \"a?\", `b?` FROM t WHERE a = $$ ? $$ AND b = $x$ ? $$ $x$ AND c = ? /* ? */ -- ?", "c"),
        (")) ] END , ? (", ""),
        ("SELECT a ! b, $x, \"open", ""),
        ("SELECT 1 /* ? ", ""),
        ("SELECT `a` -- ?", ""),
        // Several columns at once: any of them may be the secret
        ("SELECT 1 FROM t WHERE (secret, a) = (?, ?)", "secret+a secret+a"),
        ("SELECT 1 FROM t WHERE (secret, a) IN ((?, ?), (?, ?)) AND b = ?", "secret+a secret+a secret+a secret+a b"),
        ("SELECT 1 FROM t WHERE ((secret), LOWER(a)) IN (VALUES (?, ?))", "secret+a+? secret+a+?"),
        ("UPDATE t SET (secret, a) = (SELECT ?, ?), b = ?", "secret+a secret+a b"),
        ("SELECT 1 FROM t WHERE COALESCE(secret, '') = ?", "secret"),
        ("SELECT 1 FROM t WHERE (SELECT secret, b FROM x) = ? AND c = ?", "x c"),
        ("SELECT 1 FROM t WHERE (?, ?) = (secret, a)", " "),
        ("INSERT INTO t (a, secret) SELECT CAST(? AS TEXT), ?::text", "a secret")
    };

    private static void Statements()
    {
        foreach (var (sql, expected) in Cases)
        {
            var found = SqlPlaceholders.Read(sql, false)!;
            AssertEqual(expected, Text(found), $"{sql}: {Text(found)}");
            AssertEqual(expected, Columns(sql, found.Count), sql + " with its values");
        }
        // In MySQL \\' doesn't end a text, elsewhere it does: the number of values tells which it is
        AssertEqual("b", Columns("INSERT INTO t (a, b) VALUES ('x\\', ?)", 1), "a backslash that is one");
        AssertEqual("secret", Columns("INSERT INTO t (a, b, secret) VALUES ('x\\'?', 2, ?)", 1), "a backslash that takes the quote along");
        // Another number of values than placeholders, or too much of it: nothing is said
        AssertEqual("? ? ?", Columns("SELECT 1 WHERE a = ?", 3), "too few");
        AssertEqual("?", Columns("SELECT 1", 1), "none");
        AssertEqual("", Columns("SELECT 1", 0), "and no value");
    }

    private static string Many(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

    private static void Limits()
    {
        AssertEqual("secret", Columns("UPDATE t SET a = '" + Many("it''s ", 30_000) + "', secret = ?", 1), "a long text");
        AssertEqual("?", Columns("UPDATE t SET a = '" + new string('x', 200_000) + "', secret = ?", 1), "too long");
        AssertEqual("?", Columns("SELECT 1 FROM t WHERE (" + string.Concat(Enumerable.Range(0, 40).Select(i => $"c{i}, ")) + "secret) = (?)", 1), "more columns than are named");
        foreach (var (start, part) in new[] { ("", "(a, "), ("(", "("), ("VALUES (", "("), ("CASE ", "CASE "), ("x", "[x"), ("INSERT INTO t VALUES (", "INSERT INTO t VALUES ("), ("INSERT INTO t SELECT ", "(SELECT ") })
        {
            var clock = Stopwatch.StartNew();
            AssertEqual("?", Columns(start + Many(part, 190_000 / part.Length) + " ?", 1), "endless " + part);
            AssertTrue(clock.Elapsed < TimeSpan.FromSeconds(5), $"{part} takes {clock.ElapsedMilliseconds} ms");
        }
        AssertEqual("secret", Columns("SELECT " + Many("(", 499) + "secret = ?" + Many(")", 499), 1), "499 brackets");
        AssertEqual(new string('x', 512), Columns("UPDATE t SET [" + new string('x', 512) + "] = ?", 1), "a long name in brackets");
        var many = SqlPlaceholders.Columns("INSERT INTO t (a, secret) VALUES " + Many("(?, ?), ", 4_999) + "(?, ?) -- '" + new string('x', 50_000), 10_000);
        AssertEqual("a secret", Text(many[9_998..]), "many rows");
    }

    private static string Columns(string sql, int count) => Text(SqlPlaceholders.Columns(sql, count));

    private static string Text(IEnumerable<List<string>> columns) => string.Join(' ', columns.Select(c => string.Join('+', c)));
}
