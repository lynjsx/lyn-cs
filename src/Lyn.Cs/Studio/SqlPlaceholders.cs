namespace Lyn.Studio;

/// <summary>
/// Which columns the placeholders of a statement belong to: those a value is stored in or compared with. The profiler hides
/// the values of sensitive ones. This reads the statement's words, not its grammar: where it can't tell, it says so
/// (<see cref="Unknown"/>), and the value is treated as one that could be a secret. (The other Lyn ports read them the same way,
/// with the same tests.)
/// </summary>
internal sealed class SqlPlaceholders
{
    /// <summary>Stands for a column whose name the statement doesn't tell, as in INSERT INTO users VALUES (?, ?).</summary>
    public const string Unknown = "?";

    /// <summary>Longer statements aren't read (a request must not wait for its profile), nor are those with more brackets in one another.</summary>
    private const int Longest = 200_000, Deepest = 500;
    /// <summary>The longest [name] that is taken for one, and how many columns one expression may be about.</summary>
    private const int LongestName = 512, MostNames = 32;

    /// <summary>
    /// The columns of each of <paramref name="count"/> values. A statement that has another number of placeholders than values was
    /// misread, or is wrong: nothing is said about any then.
    /// </summary>
    public static List<List<string>> Columns(string sql, int count)
    {
        if (sql.Length <= Longest)
        {
            // Whether \' ends a text depends on the server (it doesn't in MySQL)
            foreach (bool backslash in new[] { false, true })
                if (Read(sql, backslash) is { } found && found.Count == count) return found;
        }
        return Enumerable.Range(0, count).Select(_ => new List<string> { Unknown }).ToList();
    }

    /// <summary>The columns of each placeholder; null when the brackets are too deep.</summary>
    internal static List<List<string>>? Read(string sql, bool backslash) => new SqlPlaceholders(sql, backslash).Read();

    private enum Kind { Text, Quoted, Word, Placeholder, Compare, Rest }

    /// <summary>A word or a sign; Text of a name in quotes is without them.</summary>
    private readonly record struct Token(Kind Kind, string Text);

    private static bool StartsWord(char c) => c == '_' || char.IsAsciiLetter(c) || c >= 0x80;

    private static bool InWord(char c) => StartsWord(c) || char.IsAsciiDigit(c) || c is '$' or '#';

    private static readonly string[] Comparisons = { "<=>", "<>", "!=", "<=", ">=", ":=", "=", "<", ">" };

    private static bool Has(string sql, int at, string what) => string.CompareOrdinal(sql, at, what, 0, what.Length) == 0;

    /// <summary>Splits a statement. <paramref name="backslash"/> says that \ takes the next character of a text along.</summary>
    private static List<Token> Tokens(string sql, bool backslash)
    {
        var all = new List<Token>();
        int n = sql.Length;
        for (int at = 0, end; at < n; at = end)
        {
            char c = sql[at];
            end = at + 1;
            if (c is ' ' or >= '\t' and <= '\r') continue;
            if (Has(sql, at, "--"))
            {
                end = sql.IndexOf('\n', at) is >= 0 and var line ? line : n;
            }
            else if (Has(sql, at, "/*"))
            {
                end = sql.IndexOf("*/", at + 2, StringComparison.Ordinal) is >= 0 and var close ? close + 2 : n;
            }
            else if (c is '\'' or '"' or '`')
            {
                int close = Closing(sql, at, c, backslash && c == '\'');
                if (close < 0) all.Add(new(Kind.Rest, c.ToString()));
                else
                {
                    end = close + 1;
                    all.Add(c == '\'' ? new(Kind.Text, "") : new(Kind.Quoted, sql[(at + 1)..close].Replace($"{c}{c}", c.ToString(), StringComparison.Ordinal)));
                }
            }
            else if (c == '[' && NameEnd(sql, at) is > 0 and var name)
            {
                end = name + 1;
                all.Add(new(Kind.Quoted, sql[(at + 1)..name]));
            }
            else if (c == '$' && DollarEnd(sql, at) is > 0 and var dollar)
            {
                end = dollar;
                all.Add(new(Kind.Text, ""));
            }
            else if (StartsWord(c))
            {
                while (end < n && InWord(sql[end])) end++;
                all.Add(new(Kind.Word, sql[at..end]));
            }
            else if (c == '?') all.Add(new(Kind.Placeholder, "?"));
            else if (char.IsAsciiDigit(c))
            {
                while (end < n && (InWord(sql[end]) || sql[end] == '.')) end++;
                all.Add(new(Kind.Rest, sql[at..end]));
            }
            else if (Comparisons.FirstOrDefault(s => Has(sql, at, s)) is { } sign)
            {
                end = at + sign.Length;
                all.Add(new(Kind.Compare, sign));
            }
            else all.Add(new(Kind.Rest, c.ToString()));
        }
        return all;
    }

    /// <summary>Where the quote at <paramref name="at"/> is closed, or -1.</summary>
    private static int Closing(string sql, int at, char quote, bool backslash)
    {
        for (int i = at + 1; i < sql.Length; i++)
        {
            if (backslash && sql[i] == '\\') i++;
            else if (sql[i] != quote) continue;
            else if (i + 1 < sql.Length && sql[i + 1] == quote) i++;
            else return i;
        }
        return -1;
    }

    /// <summary>Where a name of SQL Server's, [name], ends; -1 for an index or a list.</summary>
    private static int NameEnd(string sql, int at)
    {
        for (int i = at + 1; i < sql.Length && i <= at + LongestName + 1; i++)
        {
            if (sql[i] == ']') return i > at + 1 ? i : -1;
            if (sql[i] is '?' or ':' or '\'' or ',') return -1;
        }
        return -1;
    }

    /// <summary>Where PostgreSQL's $$ text $$ or $tag$ text $tag$ ends, or -1.</summary>
    private static int DollarEnd(string sql, int at)
    {
        int tag = at + 1;
        while (tag < sql.Length && sql[tag] != '$' && InWord(sql[tag])) tag++;
        if (tag >= sql.Length || sql[tag] != '$') return -1;
        int close = sql.IndexOf(sql[at..(tag + 1)], tag + 1, StringComparison.Ordinal);
        return close < 0 ? -1 : close + tag + 1 - at;
    }

    private static HashSet<string> Words(string s) => s.Split(' ').ToHashSet(StringComparer.Ordinal);

    /// <summary>Ends end an expression, Compares do as = does, Fillers are no columns either.</summary>
    private static readonly HashSet<string>
        Ends = Words("AND OR WHERE SET ON HAVING SELECT FROM LIMIT OFFSET FETCH BY RETURNING UNION UPDATE USING VALUES WHEN THEN ELSE JOIN"),
        Compares = Words("LIKE ILIKE IN BETWEEN IS REGEXP RLIKE GLOB MATCH SIMILAR"),
        Fillers = Words("NOT NULL ALL ANY SOME DISTINCT AS TO BINARY TRUE FALSE DEFAULT ESCAPE COLLATE"),
        BeforeTable = Words("OR REPLACE IGNORE ROLLBACK ABORT FAIL LOW_PRIORITY HIGH_PRIORITY DELAYED INTO"),
        Starts = Words("VALUES SELECT SET WITH ("),
        AfterSelected = Words("FROM WHERE UNION ON )");

    /// <summary>An open bracket.</summary>
    private sealed class Bracket(string opened, string[]? outer)
    {
        /// <summary>What opened it: "(", "[" or "CASE".</summary>
        public readonly string Is = opened;
        /// <summary>The columns the whole bracket belongs to, those its current expression does, and the last name in it.</summary>
        public string[]? Outer = outer, Column, Last;
        /// <summary>The last name of each expression before this one: (secret, a) = (?, ?) and COALESCE(secret, '') = ? are about all of them.</summary>
        public readonly List<string> Before = new();
        /// <summary>Placeholders of this expression that nothing is known of yet (? = token).</summary>
        public List<int> Waiting = new();
        public bool Between, Query;
        /// <summary>In a row of values: the columns they go to (null: this is no row), and which of them it is at.</summary>
        public List<string?>? Row;
        public int Item;

        public void Note(string[] names)
        {
            foreach (string name in names) if (!Before.Contains(name)) Before.Add(name);
        }
    }

    private readonly List<Token> _tokens;
    private readonly List<List<string>> _found = new();
    private readonly List<Bracket> _open = new();
    /// <summary>The columns of the INSERT whose SELECT comes, and how many brackets are open there.</summary>
    private List<string?>? _into;
    private int _intoDepth;

    private SqlPlaceholders(string sql, bool backslash) => _tokens = Tokens(sql, backslash);

    private List<List<string>>? Read()
    {
        _open.Add(new("(", null));
        for (int i = 0; i < _tokens.Count && !TooDeep; i++) i = Next(i);
        return TooDeep ? null : _found;
    }

    private bool TooDeep => _open.Count > Deepest + 1;

    private Bracket Top => _open[^1];

    /// <summary>Token <paramref name="i"/> as a word or a sign that isn't in quotes, in capitals; "" for any other.</summary>
    private string At(int i) => i >= _tokens.Count || _tokens[i].Kind is Kind.Text or Kind.Quoted or Kind.Placeholder ? "" : _tokens[i].Text.ToUpperInvariant();

    private static string[] Column(List<string?> list, int i) => new[] { (i < list.Count ? list[i] : null) ?? Unknown };

    /// <summary>Reads token <paramref name="i"/> and returns the last one that was read with it.</summary>
    private int Next(int i)
    {
        var top = Top;
        var t = _tokens[i];
        switch (t.Kind)
        {
            case Kind.Placeholder: Placeholder(); return i;
            case Kind.Compare: top.Column = top.Last ?? top.Column; return i;
            case Kind.Quoted: Name(i); return i;
            case Kind.Word: return Word(i);
            case Kind.Text: return i;
        }
        switch (t.Text)
        {
            case "(" or "[": _open.Add(new(t.Text, top.Column ?? top.Outer)); break;
            case "]": if (top.Is == "[") Pop(); break;
            case ")": Pop(); break;
            case ",":
                if (top.Last is not null && top.Before.Count < MostNames) top.Note(top.Last);
                EndOfExpression();
                if (top.Row is not null) top.Outer = Column(top.Row, ++top.Item);
                break;
            case ";":
                EndOfExpression();
                _into = null;
                break;
        }
        return i;
    }

    private int Word(int i)
    {
        var top = Top;
        string w = At(i);
        if (w is "INSERT" or "REPLACE") return Insert(i);
        if (w == "VALUES" && At(i + 1) is "(" or "ROW") return Values(i);
        if (w == "SELECT" && _into is not null && _intoDepth == _open.Count) return Selected(i);
        if (w == "CASE") _open.Add(new("CASE", top.Column ?? top.Outer));
        else if (w == "END" && top.Is == "CASE") Pop();
        else if (Compares.Contains(w))
        {
            top.Column = top.Last ?? top.Column;
            top.Between = w == "BETWEEN";
        }
        else if (w == "AND" && top.Between) top.Between = false; // BETWEEN ? AND ?
        else if (Ends.Contains(w))
        {
            EndOfExpression();
            top.Query |= w == "SELECT";
        }
        else if (!Fillers.Contains(w)) Name(i);
        return i;
    }

    private void Name(int i)
    {
        if (At(i + 1) == "(") return; // a function's
        Top.Last = new[] { _tokens[i].Text };
        foreach (int at in Top.Waiting) _found[at].Add(_tokens[i].Text);
    }

    private void Placeholder()
    {
        var columns = _open.SelectMany(b => (b.Outer ?? Array.Empty<string>()).Concat(b.Column ?? Array.Empty<string>())).Distinct(StringComparer.Ordinal).ToList();
        if (columns.Count == 0) Top.Waiting.Add(_found.Count);
        _found.Add(columns);
    }

    private void Pop()
    {
        if (_open.Count == 1) return;
        var closed = Top;
        _open.RemoveAt(_open.Count - 1);
        if (closed.Before.Count == 0 || closed.Query) Top.Last = closed.Last ?? Top.Last; // LOWER(token) = ?
        else
        {
            closed.Note(closed.Last ?? Array.Empty<string>());
            Top.Last = closed.Before.Count > MostNames ? new[] { Unknown } : closed.Before.ToArray();
        }
        if (!closed.Query) Top.Waiting.AddRange(closed.Waiting);
    }

    private void EndOfExpression()
    {
        Top.Column = Top.Last = null;
        Top.Waiting = new();
        Top.Between = false;
    }

    private void CloseTo(int depth) => _open.RemoveRange(depth, _open.Count - depth);

    private void OpenRow(List<string?> columns) => _open.Add(new("(", Column(columns, 0)) { Row = columns });

    /// <summary>INSERT [OR ...|IGNORE] INTO table [AS alias] [(columns)], then VALUES (...), (...), or SELECT ..., or SET column = ...</summary>
    private int Insert(int at)
    {
        int i = at + 1;
        var columns = new List<string?>();
        if (At(i) == "(")
        {
            // Either MERGE's INSERT (columns) VALUES (...), or the function INSERT(...) or REPLACE(...)
            i = Names(i, columns);
            return At(i) == "VALUES" ? Rows(i + 1, columns, null) : at;
        }
        while (BeforeTable.Contains(At(i))) i++;
        for (i++; At(i) == ".";) i += 2; // schema.table
        if (At(i) == "AS") i += 2;
        if (At(i) == "(" && At(i + 1) is not ("SELECT" or "WITH")) i = Names(i, columns);
        EndOfExpression();
        // What may come first: OUTPUT (SQL Server), OVERRIDING ... VALUE (PostgreSQL)
        while (i < _tokens.Count && !Starts.Contains(At(i)) && At(i + 1) != "(") i++;
        if (At(i) is "VALUES" or "VALUE") return Rows(i + 1, columns, null); // (MySQL has both)
        _into = columns;
        _intoDepth = _open.Count + (At(i) == "(" ? 1 : 0);
        return i - 1;
    }

    /// <summary>The values of INSERT INTO table (columns) SELECT ..., ...</summary>
    private int Selected(int i)
    {
        int depth = _open.Count;
        OpenRow(_into!);
        for (i++; i < _tokens.Count && !TooDeep; i++)
        {
            if (_open.Count == depth + 1 && AfterSelected.Contains(At(i))) break;
            i = Next(i);
        }
        if (TooDeep) return i;
        CloseTo(depth);
        EndOfExpression();
        return i - 1;
    }

    /// <summary>
    /// Rows of values from token <paramref name="i"/> on. Returns the last token; <paramref name="items"/> gets which value of its row
    /// each placeholder is in.
    /// </summary>
    private int Rows(int i, List<string?> columns, List<(int Placeholder, int Item)>? items)
    {
        int depth = _open.Count;
        while (true)
        {
            if (At(i) == "ROW") i++;
            if (At(i) != "(") return i - 1;
            OpenRow(columns);
            for (i++; i < _tokens.Count && !TooDeep && !(At(i) == ")" && _open.Count == depth + 1); i++)
            {
                int before = _found.Count;
                i = Next(i);
                for (; items is not null && before < _found.Count; before++) items.Add((before, _open[depth].Item));
            }
            if (TooDeep) return i;
            CloseTo(depth);
            EndOfExpression();
            if (At(i + 1) != ",") return i;
            i += 2;
        }
    }

    /// <summary>VALUES that aren't an INSERT's: (VALUES (?, ?)) AS source (id, token), and MySQL's VALUES(column).</summary>
    private int Values(int i)
    {
        if (At(i + 3) == ")" && _tokens[i + 2].Kind != Kind.Placeholder) return i;
        var items = new List<(int Placeholder, int Item)>();
        int end = Rows(i + 1, new(), items), at = end + 1;
        if (TooDeep || At(at) != ")") return end;
        at += At(at + 1) == "AS" ? 3 : 2;
        if (At(at) != "(") return end;
        var columns = new List<string?>();
        Names(at, columns);
        foreach (var (placeholder, item) in items)
        {
            _found[placeholder].Remove(Unknown);
            _found[placeholder].AddRange(Column(columns, item));
        }
        return end;
    }

    /// <summary>Adds the names in the bracket at token <paramref name="i"/>, null for one it can't read, and returns what comes after it.</summary>
    private int Names(int i, List<string?> names)
    {
        names.Add(null);
        for (i++; i < _tokens.Count && At(i) != ")"; i++)
        {
            if (At(i) == ",") names.Add(null);
            else if (_tokens[i].Kind is Kind.Word or Kind.Quoted) names[^1] = _tokens[i].Text;
        }
        return i + 1;
    }
}
