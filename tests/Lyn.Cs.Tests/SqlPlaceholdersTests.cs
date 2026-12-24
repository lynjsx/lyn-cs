using Lyn.Studio;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>Which column each ? of a statement belongs to; the cases and the answers are lyn-php's.</summary>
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
        ("SELECT * FROM (VALUES ROW(?, 1), ROW(2, ?)) AS v (a, secret)", "a+? secret+?"),
        ("SELECT * FROM t WHERE a = 1 AND \"t\".\"secret\" = ? OR b <> ? LIMIT ? OFFSET ?", "secret b  "),
        ("SELECT * FROM t WHERE secret IN (?, ?) AND b NOT IN (?) AND c NOT LIKE ? AND ? < d", "secret secret b c d"),
        ("SELECT * FROM t WHERE secret BETWEEN ? AND ? AND ? = b", "secret secret b"),
        ("UPDATE t SET a = a + ?, secret = COALESCE(?, secret), b = CASE WHEN c = ? THEN ? ELSE b END WHERE LOWER(d) = ?", "a secret b+c b d"),
        ("UPDATE t SET a = REPLACE(a, ?, ?), b = INSERT(b, 1, 2, ?), secret = ?", "a a b secret"),
        ("SELECT * FROM t WHERE LOWER(?) = secret", "secret"),
        ("SELECT * FROM t WHERE CAST(? AS TEXT) = secret", "secret+TEXT"),
        ("SELECT ?, secret FROM t WHERE x->>'a' = ? AND data ->> 'k' AND e = ?", " x e"),
        ("SELECT '?', \"a?\", `b?` FROM t WHERE a = $$ ? $$ AND b = $x$ ? $$ $x$ AND c = ? /* ? */ -- ?", "c"),
        ("SELECT * FROM t WHERE (secret, a) = (?, ?) AND b = ?", "secret+a secret+a b"),
        ("SELECT * FROM t WHERE (a, secret) IN ((?, ?), (?, ?))", "a+secret a+secret a+secret a+secret"),
        ("UPDATE t SET (secret, a) = ROW(?, ?), b = ?", "secret+a secret+a b"),
        ("SELECT * FROM t WHERE COALESCE(secret, '') = ? AND ? = COALESCE(b, secret, 'x')", "secret b+secret"),
        ("SELECT * FROM t WHERE ? = LOWER(t.secret) OR ? = b", "secret b"),
        ("SELECT * FROM t WHERE secret || a = ? AND ? IN (b, secret)", "secret+a b+secret"),
        ("SELECT * FROM t WHERE (a = ? OR secret = ?) AND NOT (secret = 1 AND a = 2) AND b = ?", "a secret b"),
        ("SELECT * FROM t WHERE secret IS NOT DISTINCT FROM ? AND SUBSTRING(secret FROM ? FOR 2) = b", "secret b+secret"),
        ("SELECT * FROM t WHERE ? = (SELECT secret FROM u WHERE id = ? LIMIT 1) AND a = ?::text", "secret id a"),
        ("SELECT ARRAY[?], b FROM t WHERE secret && ARRAY[?] AND ARRAY[?, 1] = a AND secret = ANY(ARRAY[?])", " secret a secret"),
        ("UPDATE t SET a = ARRAY[?], secret = ARRAY[b, ?]", "a secret+b"),
        ("SELECT * FROM t WHERE CASE secret WHEN ? THEN 1 WHEN ? THEN ? ELSE ? END = b", "b+secret b+secret b b"),
        ("SELECT * FROM t WHERE CASE ? WHEN 1 THEN 2 WHEN secret THEN a END = b", "b+secret"),
        ("SELECT CASE WHEN secret = ? AND c = ? THEN b WHEN c = ? THEN ? END, CASE a WHEN 1 THEN 2 WHEN ? END FROM t", "secret c c  a"),
        ("INSERT INTO t (a, secret) SELECT ?, ? UNION SELECT ?, ? INTERSECT SELECT ?, ?", "a secret a secret a secret"),
        ("INSERT INTO t (a, secret) (SELECT ?, ?) UNION ALL ((SELECT ?, ?)) ORDER BY 1 LIMIT ?", "a secret a secret "),
        ("INSERT INTO t (a, secret) SELECT u.*, ? FROM u", "?"),
        ("INSERT INTO t (a, secret) SELECT 1, 2 * ? FROM u ON CONFLICT (a) DO UPDATE SET b = ?", "secret b"),
        ("INSERT INTO t (a, secret) (VALUES (?, ?))", "a secret"),
        ("INSERT INTO t (a, secret) WITH u AS (SELECT ? AS x, ? AS y WHERE n = ?), v AS (SELECT 1) SELECT x, ? FROM u", "?+x ?+y n secret"),
        ("INSERT INTO t (a, secret) WITH u (x, secret) AS (VALUES (?, 1)) VALUES (?, ?)", "x+secret+? a secret"),
        ("UPDATE t SET secret = v.x FROM (SELECT ? AS x FROM w WHERE n = ?) v WHERE t.id = ?", "?+x n id"),
        ("SELECT COUNT(*) FROM (SELECT * FROM t WHERE a = ? AND secret = ?) AS s JOIN unnest(?) AS token ON b = ?", "a secret token+? b"),
        ("WITH secrets AS (INSERT INTO t (a, secret) VALUES (?, ?) RETURNING id), d AS (UPDATE t SET a = ?, secret = ? WHERE b = ?) SELECT 1", "a secret a secret b"),
        ("MERGE INTO t USING (SELECT 1 AS b, ?) AS s ON (t.a = s.a) WHEN MATCHED THEN UPDATE SET c = ?", "? c"),
        ("UPDATE t SET secret = COALESCE(end, ?), b = CASE a WHEN 1 THEN 2 ELSE ? END", "secret b"),
        ("INSERT INTO t (a, secret) VALUES (? END], ?)", "a secret"),
        // The key of a secret in JSON, and a function that says what it takes
        ("SELECT * FROM t WHERE data->>'secret' = ? AND data->>'a' = ? AND b = 'secret'", "data+'secret' data"),
        ("UPDATE t SET data = json_set(data, '$.secret', ?), b = ? WHERE kind = 'secret' AND c = ?", "data+'$.secret' b c"),
        ("SELECT * FROM t WHERE data->>$$secret$$ = ?", "data+$$secret$$"),
        ("SELECT set_secret(?, ?), LOWER(?)", "set_secret set_secret "),
        ("SELECT '" + Many("secret", 40) + "' || ?", ""),
        // Another name for a column
        ("WITH u AS (SELECT LOWER(secret) AS s, b AS c FROM t AS b) SELECT * FROM u WHERE s = ? AND C = ?", "s+secret C+b"),
        ("SELECT x AS y, CAST(b AS y) FROM (SELECT secret AS X FROM t) AS u WHERE y = ? AND b = ?", "y+x+secret b"),
        ("SELECT " + Counted(", ", 1, 60, "c# AS k") + " WHERE k = ?", "k+" + Counted("+", 1, 49, "c#") + "+?"),
        // SQLite's numbers
        ("INSERT INTO t (a, secret, b, c) VALUES (?3, ?1, ?, ?1)", "secret+c ? a b"),
        ("SELECT 1 WHERE a = ?3", "? ? a"),
        ("SELECT ?1, ?2 WHERE a = ?2", " a"),
        // What a function makes rows of
        ("UPDATE t SET secret = u.s FROM unnest(?, ?) AS u (id, s) WHERE t.id = u.id AND b = ?", "id+s+? id+s+? b"),
        ("SELECT * FROM login(?, LOWER(?)) WHERE a = ?", "? ? a"),
        ("UPDATE t SET tags[LOWER(a)] = 1, secret = ARRAY[COALESCE(b, ?)]", "secret+b"),
        ("SELECT a ! b, $x", ""),
        ("SELECT 1 /* ? ", ""),
        ("SELECT `a` -- ?", ""),
        ("SELECT 1 FROM t WHERE ((secret), LOWER(a)) IN (VALUES (?, ?))", "secret+a+? secret+a+?"),
        ("UPDATE t SET (secret, a) = (SELECT ?, ?), b = ?", "secret+a secret+a b"),
        ("SELECT 1 FROM t WHERE (SELECT secret, b FROM x) = ? AND c = ?", "secret+b c"),
        ("SELECT 1 FROM t WHERE (?, ?) = (secret, a)", "secret+a secret+a"),
        ("INSERT INTO t (a, secret) SELECT CAST(? AS TEXT), ?::text", "a+TEXT secret"),
        // Not in lyn-php's tests
        ("SELECT 1 FROM t WHERE (SELECT * FROM u WHERE id = ?) = ? AND b IN (SELECT u.* FROM u) AND c = ?", "id ? c"),
        ("SELECT * FROM t WHERE a = b * ? AND EXISTS (SELECT * FROM u WHERE c = ?) AND d = (SELECT COUNT(*) FROM u WHERE e = ?)", "a+b c d+e"),
        ("SELECT CASE secret WHEN ? THEN ? END FROM t WHERE secret || a = ?", "secret  secret+a"),
        ("SELECT 1 FROM t WHERE (SELECT t.* FROM t) = ? AND a = ?", "? a"),
        ("SELECT 1 FROM t WHERE (TABLE u) = ? AND ? = (TABLE u) AND a = (SELECT table FROM u WHERE table = ?) AND \"table\" = ?", "?+u ?+u a+table table")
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
        foreach (int times in new[] { 1, 2, 3 }) AssertEqual("secret", Columns("UPDATE t SET a = '" + Many("it\\'s ?", times) + "', secret = ?", 1), times + " of them");
        // A text that doesn't end began somewhere else than it looks
        foreach (string sql in new[] { "SELECT 1 # it's\n WHERE a = ?", "SELECT 1 WHERE $x$ = $y$ AND a = ?", "UPDATE t SET b = \"x, a = ?", "UPDATE t SET `b = 1, a = ?" }) AssertEqual("?", Columns(sql, 1), sql);
        // Both can be: a value has the columns of either
        AssertEqual("b+secret c", Columns("INSERT INTO t (a, secret, b) VALUES ('x\\',\\'', ?, 1) ON CONFLICT DO UPDATE SET c = ?", 2), "two readings");
        // Words and brackets where they can't be: the statement is wrong, or was misread, and nothing is said
        foreach (string sql in new[]
        {
            "SELECT CASE a ? THEN 1 SELECT ? ; ELSE 3 END", "CASE 0 ? ELSE UPDATE THEN USING (THEN", "SELECT CASE a WHEN 1 THEN ? SELECT ? END", "SELECT CASE a WHEN ? THEN 1 FROM t", "CASE [ ? ] THEN INSERT INSERT t (a) THEN",
            "SELECT 1 WHERE a = ?) OR b = ?", "SELECT 1 WHERE a = (? ; b = ?", "INSERT INTO t (a, b) VALUES (?, ?", "INSERT INTO t (a, b) VALUES (? ; ?)", "SELECT (CASE WHEN a = ?) FROM t", "SELECT CASE a (?) THEN 1 SELECT 2 ; ELSE 3 END", ")) ] END , ? ("
        })
        {
            int marks = sql.Count(c => c == '?');
            AssertEqual(string.Join(' ', Enumerable.Repeat("?", marks)), Columns(sql, marks), sql);
        }
        foreach (string number in new[] { "300000000", "99999999999999999999", "0" }) AssertEqual("?", Columns("SELECT 1 WHERE a = ?" + number, 1), "no list of so many is made: " + number);
        // JDBC's ?? for the operator ? is two values here; a value with a name isn't one of the list
        AssertEqual("data data e", Columns("SELECT 1 WHERE data ?? 'k' AND e = ?", 3), "two");
        AssertEqual("b", Columns("SELECT 1 WHERE a = :token AND b = ?::text", 1), "by its name");
        AssertEqual("secret a", Columns("SELECT 1 WHERE a = ?2 AND secret = ?1", 2), "by their numbers");
        // Another number of values than placeholders: nothing is said
        AssertEqual("? ? ?", Columns("SELECT 1 WHERE a = ?", 3), "too few");
        AssertEqual("?", Columns("SELECT 1", 1), "none");
        AssertEqual("", Columns("SELECT 1", 0), "and no value");
    }

    private static string Many(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

    private static string Counted(string separator, int from, int to, string pattern) => string.Join(separator, Enumerable.Range(from, to - from + 1).Select(i => pattern.Replace("#", i.ToString())));

    private static void Limits()
    {
        AssertEqual("secret", Columns("UPDATE t SET a = '" + Many("it''s ", 30_000) + "', secret = ?", 1), "a long text");
        AssertEqual("?", Columns("UPDATE t SET a = '" + new string('x', 200_000) + "', secret = ?", 1), "too long");
        AssertEqual(Counted("+", 1, 50, "c#") + "+?", Columns("SELECT 1 WHERE " + Counted(" || ", 1, 60, "c#") + " = ?", 1), "more columns than are named");
        // Fifty names that stand for fifty others each, in thousands of brackets
        string sum = string.Join(", ", Enumerable.Range(1, 50).Select(k => Counted("+", 1, 50, $"c{k}x#") + " AS k" + k));
        string aliases = $"SELECT {sum} WHERE {Counted("+", 1, 50, "k#")} = {Counted("+", 1, 3000, "(b# = ?)")}";
        Soon(aliases);
        AssertTrue(SqlPlaceholders.Columns(aliases, 3000)[^1].Contains("?"), "more names than are kept: not all are known");
        const int length = 190_000;
        foreach (var (start, part) in new[] { ("(", "("), ("VALUES (", "("), ("CASE ", "CASE "), ("x", "[x") }) AssertEqual("?", Columns(start + Many(part, length / part.Length) + " ?", 1), "nobody closes " + part);
        foreach (var (start, part) in new[]
        {
            ("", "("), ("", "CASE "), ("", "[x"), ("", "? "), ("", "? a "), ("", ":a"), ("", "INSERT("), ("", "INSERT(a "), ("", "REPLACE(a,"), ("", "INSERT INTO t OUTPUT a "), ("", "$a "), ("", "(?)"), ("", "a=?1 OR "), ("", "\""), ("", "[x "),
            ("", "VALUES (?),"), ("", "(VALUES (?)) AS s (a) "), ("", "CASE a WHEN ? END "), ("INSERT INTO t (a, b) SELECT 1, 2 ", "UNION SELECT ?, ? "), (Many("a = (", 490), "?,"), (Many("? ", 40_000), "b")
        }) Soon(start + Many(part, length / part.Length));
        Soon(Counted("", 1, 490, "a# = (") + Counted(",", 1, 20_000, "b#=?"));
        Soon(Counted(" ", 1, 20_000, "$a#$"));
        AssertEqual("secret", Columns("SELECT " + Many("(", 499) + "secret = ?" + Many(")", 499), 1), "499 brackets");
        AssertEqual(new string('x', 512), Columns("UPDATE t SET [" + new string('x', 512) + "] = ?", 1), "a long name in brackets");
        var many = SqlPlaceholders.Columns("INSERT INTO t (a, secret) VALUES " + Many("(?, ?), ", 4_999) + "(?, ?) -- '" + new string('x', 50_000), 10_000);
        AssertEqual("a secret", Text(many[9_998..]), "many rows");
    }

    /// <summary>A request waits for these.</summary>
    private static void Soon(string sql)
    {
        long memory = GC.GetAllocatedBytesForCurrentThread();
        var before = Environment.CpuUsage.TotalTime; // (of the processor, because others may be using it)
        SqlPlaceholders.Columns(sql, sql.Count(c => c == '?'));
        var took = Environment.CpuUsage.TotalTime - before;
        AssertTrue(took < TimeSpan.FromSeconds(3), $"{sql[..30]} takes {took.TotalMilliseconds} ms");
        memory = GC.GetAllocatedBytesForCurrentThread() - memory;
        AssertTrue(memory < 400_000_000, $"{sql[..30]} takes {memory / 1_000_000} MB");
    }

    private static string Columns(string sql, int count) => Text(SqlPlaceholders.Columns(sql, count));

    private static string Text(IEnumerable<List<string>> columns) => string.Join(' ', columns.Select(c => string.Join('+', c)));
}
