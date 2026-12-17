using System.Text.RegularExpressions;

namespace Lyn.Compiler;

internal enum StmtKind { Simple, Block, If, Return, Throw, Opaque, LocalFunction, Jump }

/// <summary>A statement of a component's body, with its place in the body's text.</summary>
internal sealed class BodyStmt
{
    public StmtKind Kind;
    public int From, To, Line;
    /// <summary>A simple statement without its ';', a throw's or return's expression.</summary>
    public string Text = "";
    public int TextFrom;

    /// <summary>The statements of a block, or of a branch. For using / lock / fixed: the body, with Header its head.</summary>
    public List<BodyStmt> Body = new();
    public string Header = "";
    /// <summary>The word a statement starts with: foreach, switch, try, ...</summary>
    public string Word = "";

    // If: Cond is C# code (for a switch, what its sections compare). Then and Else are branches.
    public string Cond = "";
    public Branch? Then;
    public Branch? Else;

    /// <summary>For a loop, a switch that can't be followed or a try: the code in its head(s) and its bodies.</summary>
    public List<string> Heads = new();
    public List<Branch> Bodies = new();

    // What the compiler puts into the C# around the statement (see BodyFlow)
    public Slot? Before;
    public Slot? After;
    public BodyFlow.Exit? Exit;
    /// <summary>The sections of a followed switch, in the order they are written.</summary>
    public List<Branch>? Sections;

    /// <summary>The statements an if, else or loop runs: {...} or one statement (Braced false), or a case's.</summary>
    internal sealed class Branch
    {
        public List<BodyStmt> Stmts = new();
        public int From, To;
        public bool Braced;
        /// <summary>A case's statements: code goes before the first one.</summary>
        public bool Section;
        public Slot? Start;
    }

    /// <summary>A place in the generated C#, filled once the browser's code is known.</summary>
    internal sealed class Slot
    {
        public int Id;
        public string Code = "";
    }

    public IEnumerable<Branch> Branches()
    {
        if (Sections is not null) return Sections;
        if (Kind == StmtKind.If) return Else is null ? new[] { Then! } : new[] { Then!, Else };
        return Bodies;
    }

    public bool Any(Func<BodyStmt, bool> test) =>
        test(this) || Body.Any(s => s.Any(test)) || Branches().Any(b => b.Stmts.Any(s => s.Any(test)));

    public bool HasReturn => Any(s => s.Kind == StmtKind.Return);
}

/// <summary>Parses a component's body into statements: if/else chains (a switch on constants is one), blocks and returns.</summary>
internal sealed class BodyParser
{
    private static readonly Regex LocalFnRe = new(
        @"\A(?:static\s+|async\s+|unsafe\s+)*(?!return\b|throw\b|await\b|new\b|else\b)[A-Za-z_][A-Za-z0-9_.]*(?:<[^()=;]*>)?\??(?:\[\])?\??\s+@?[A-Za-z_][A-Za-z0-9_]*\s*(?:<[A-Za-z0-9_,\s]*>)?\s*\z",
        RegexOptions.Compiled);

    private readonly string _src;
    private readonly int _line;
    private readonly List<CSharpScan.Token> _t;

    private BodyParser(string src, int line)
    {
        _src = src;
        _line = line;
        _t = CSharpScan.Tokens(src);
    }

    /// <param name="line">The .lyncs line the body's text starts on</param>
    public static List<BodyStmt> Parse(string body, int line)
    {
        var p = new BodyParser(body, line);
        int i = 0;
        return p.List(ref i, p._t.Count);
    }

    private int LineOf(int pos)
    {
        int n = _line;
        for (int i = 0; i < pos && i < _src.Length; i++) if (_src[i] == '\n') n++;
        return n;
    }

    private List<BodyStmt> List(ref int i, int end)
    {
        var outList = new List<BodyStmt>();
        while (i < end)
        {
            int before = i;
            var s = Statement(ref i, end);
            if (i <= before) i = before + 1;
            if (s is not null) outList.Add(s);
        }
        return outList;
    }

    private string Between(int firstToken, int endToken) =>
        firstToken >= endToken ? "" : _src[_t[firstToken].Start.._t[endToken - 1].End];

    private BodyStmt Make(StmtKind kind, int first, int end) => new()
    {
        Kind = kind, From = _t[first].Start, To = _t[end - 1].End, Line = LineOf(_t[first].Start), Word = _t[first].Kind == CSharpScan.Kind.Ident ? _t[first].Text : ""
    };

    /// <summary>The index after the ';' that ends the statement at i.</summary>
    private int Semicolon(int i, int end)
    {
        int depth = 0;
        for (; i < end; i++)
        {
            if (_t[i].Kind != CSharpScan.Kind.Punct) continue;
            if (_t[i].Text is "(" or "[" or "{") depth++;
            else if (_t[i].Text is ")" or "]" or "}") depth--;
            else if (_t[i].Text == ";" && depth <= 0) return i + 1;
        }
        return end;
    }

    private BodyStmt? Statement(ref int i, int end)
    {
        var t = _t[i];
        if (t.Is(";")) { i++; return null; }
        int first = i;
        if (t.Is("{"))
        {
            int close = Math.Min(CSharpScan.Close(_t, i), end - 1);
            int k = i + 1;
            var body = List(ref k, close);
            i = close + 1;
            var block = Make(StmtKind.Block, first, i);
            block.Body = body;
            return block;
        }
        string word = t.Kind == CSharpScan.Kind.Ident ? t.Text : "";
        bool paren = i + 1 < end && _t[i + 1].Is("(");
        if (word == "await" && i + 1 < end && _t[i + 1].Text is "foreach" or "using") { i++; word = _t[i].Text; paren = i + 1 < end && _t[i + 1].Is("("); }
        switch (word)
        {
            case "if" when paren:
            {
                int close = CSharpScan.Close(_t, i + 1);
                string cond = Between(i + 2, close);
                i = close + 1;
                var then = ReadBranch(ref i, end);
                BodyStmt.Branch? otherwise = null;
                if (i < end && _t[i].IsWord("else"))
                {
                    i++;
                    otherwise = ReadBranch(ref i, end);
                }
                var s = Make(StmtKind.If, first, i);
                s.Cond = cond;
                s.Then = then;
                s.Else = otherwise;
                return s;
            }
            case "return":
            case "throw":
            {
                i = Semicolon(i, end);
                bool semi = _t[i - 1].Is(";");
                var s = Make(word == "return" ? StmtKind.Return : StmtKind.Throw, first, i);
                s.Text = Between(first + 1, semi ? i - 1 : i);
                s.TextFrom = _t[Math.Min(first + 1, _t.Count - 1)].Start;
                return s;
            }
            case "break" or "continue" or "goto" or "yield":
            {
                i = Semicolon(i, end);
                return Make(StmtKind.Jump, first, i);
            }
            case "foreach" or "while" or "for" when paren:
            {
                int close = CSharpScan.Close(_t, i + 1);
                string head = Between(i + 2, close);
                i = close + 1;
                var body = ReadBranch(ref i, end);
                var s = Make(StmtKind.Opaque, first, i);
                s.Word = word;
                s.Heads.Add(head);
                s.Bodies.Add(body);
                return s;
            }
            case "do":
            {
                i++;
                var body = ReadBranch(ref i, end);
                int from = i;
                i = Semicolon(i, end);
                var s = Make(StmtKind.Opaque, first, i);
                s.Heads.Add(from + 1 < i ? Between(from + 1, i) .TrimEnd(';') : "");
                s.Bodies.Add(body);
                return s;
            }
            case "try":
            {
                i++;
                var s0 = new List<BodyStmt.Branch> { ReadBranch(ref i, end) };
                var heads = new List<string>();
                while (i < end && _t[i].Text is "catch" or "finally" && _t[i].Kind == CSharpScan.Kind.Ident)
                {
                    i++;
                    while (i < end && !_t[i].Is("{"))
                    {
                        if (_t[i].Is("("))
                        {
                            int close = CSharpScan.Close(_t, i);
                            heads.Add(Between(i + 1, close));
                            i = close + 1;
                        }
                        else i++;
                    }
                    if (i < end) s0.Add(ReadBranch(ref i, end));
                }
                var s = Make(StmtKind.Opaque, first, i);
                s.Heads = heads;
                s.Bodies = s0;
                return s;
            }
            case "using" or "lock" or "fixed" when paren && CSharpScan.Close(_t, i + 1) is int c && !(c + 1 < end && _t[c + 1].Is(".")):
            {
                string head = Between(i + 2, c);
                i = c + 1;
                var body = ReadBranch(ref i, end);
                var s = Make(StmtKind.Block, first, i);
                s.Word = word;
                s.Header = head;
                s.Bodies.Add(body); // unbraced bodies are possible: using (a) using (b) { }
                return s;
            }
            case "checked" or "unchecked" or "unsafe" when i + 1 < end && _t[i + 1].Is("{"):
            {
                i++;
                var body = ReadBranch(ref i, end);
                var s = Make(StmtKind.Block, first, i);
                s.Bodies.Add(body);
                return s;
            }
            case "switch" when paren && CSharpScan.Close(_t, i + 1) is int sc && sc + 1 < end && _t[sc + 1].Is("{"):
            {
                string subject = Between(i + 2, sc);
                int close = CSharpScan.Close(_t, sc + 1);
                i = close + 1;
                return Switch(first, subject, sc + 2, close);
            }
        }

        // A local function: its returns are its own
        for (int k = i; k < end; k++)
        {
            if (_t[k].Kind == CSharpScan.Kind.Punct && _t[k].Text is not ("<" or ">" or "?" or "[" or "]" or "." or "," or "(")) break;
            if (!_t[k].Is("(") || k == i) continue;
            if (!LocalFnRe.IsMatch(Between(i, k))) break;
            int close = CSharpScan.Close(_t, k);
            if (close + 1 < end && _t[close + 1].Is("{")) i = CSharpScan.Close(_t, close + 1) + 1;
            else if (close + 1 < end && _t[close + 1].Is("=>")) i = Semicolon(close + 1, end);
            else break;
            var fn = Make(StmtKind.LocalFunction, first, i);
            fn.Word = _t[k - 1].Text;
            fn.Text = _src[_t[close].End..fn.To];
            return fn;
        }

        i = Semicolon(i, end);
        {
            bool semi = _t[i - 1].Is(";");
            int from = first;
            if (_t[from].IsWord("using")) from++;
            var s = Make(StmtKind.Simple, first, i);
            s.Text = Between(from, semi ? i - 1 : i);
            s.TextFrom = _t[Math.Min(from, _t.Count - 1)].Start;
            return s;
        }
    }

    private BodyStmt.Branch ReadBranch(ref int i, int end)
    {
        if (i >= end) return new BodyStmt.Branch { From = _src.Length, To = _src.Length };
        int first = i;
        if (_t[i].Is("{"))
        {
            int close = Math.Min(CSharpScan.Close(_t, i), end - 1);
            int k = i + 1;
            var body = List(ref k, close);
            i = close + 1;
            return new BodyStmt.Branch { Stmts = body, From = _t[first].Start, To = _t[close].End, Braced = true };
        }
        var s = Statement(ref i, end);
        return new BodyStmt.Branch { Stmts = s is null ? new() : new() { s }, From = _t[first].Start, To = _t[i - 1].End };
    }

    private static readonly Regex ConstLabelRe = new(@"\A(?:-?\d[\d_]*(?:\.\d+)?[mMdDfFlLuU]*|""(?:[^""\\]|\\.)*""|'(?:[^'\\]|\\.)+'|true|false|null)\z", RegexOptions.Compiled);

    /// <summary>
    /// A switch statement: with constant cases that each end in break, return or throw, the if/else chain it stands
    /// for (Sections keeps its cases as they are written); otherwise one that can't be followed.
    /// </summary>
    private BodyStmt Switch(int first, string subject, int from, int close)
    {
        var sections = new List<(List<string> Labels, bool Default, BodyStmt.Branch Body)>();
        bool follow = true;
        int i = from;
        while (i < close)
        {
            var labels = new List<string>();
            bool isDefault = false;
            while (i < close && (_t[i].IsWord("case") || (_t[i].IsWord("default") && i + 1 < close && _t[i + 1].Is(":"))))
            {
                int colon = i + 1, depth = 0, tern = 0;
                for (; colon < close; colon++)
                {
                    if (_t[colon].Kind != CSharpScan.Kind.Punct) continue;
                    if (_t[colon].Text is "(" or "[" or "{") depth++;
                    else if (_t[colon].Text is ")" or "]" or "}") depth--;
                    else if (depth == 0 && _t[colon].Text == "?") tern++;
                    else if (depth == 0 && _t[colon].Text == ":" && tern-- == 0) break;
                }
                if (_t[i].IsWord("default")) isDefault = true;
                else
                {
                    string label = Between(i + 1, colon).Trim();
                    labels.Add(label);
                    if (!ConstLabelRe.IsMatch(label)) follow = false;
                }
                i = colon + 1;
            }
            if (labels.Count == 0 && !isDefault) { follow = false; break; }
            int bodyFrom = i;
            var stmts = new List<BodyStmt>();
            while (i < close && !_t[i].IsWord("case") && !(_t[i].IsWord("default") && i + 1 < close && _t[i + 1].Is(":")))
            {
                int before = i;
                var s = Statement(ref i, close);
                if (i <= before) i = before + 1;
                if (s is not null) stmts.Add(s);
            }
            var body = new BodyStmt.Branch { Stmts = stmts, Section = true, From = bodyFrom < close ? _t[bodyFrom].Start : _t[close].Start, To = i > bodyFrom ? _t[i - 1].End : _t[Math.Min(bodyFrom, close)].Start };
            var run = stmts;
            while (run.Count == 1 && run[0].Kind == StmtKind.Block && run[0].Bodies.Count == 0) run = run[0].Body; // case 1: { ...; break; }
            if (run.Count == 0 || !EndsSection(run[^1])) follow = false;
            // A break anywhere but at the end (or any goto) leaves the middle of a section
            if (run.Where((s, n) => n < run.Count - 1 || s.Kind != StmtKind.Jump).Any(JumpsOut)) follow = false;
            if (run.Count > 0 && run[^1].Kind == StmtKind.Jump && run[^1].Word != "break") follow = false;
            sections.Add((labels, isDefault, body));
        }

        var sw = Make(follow ? StmtKind.If : StmtKind.Opaque, first, close + 1);
        sw.Word = "switch";
        if (!follow || sections.Count == 0)
        {
            sw.Kind = StmtKind.Opaque;
            sw.Heads.Add(subject);
            foreach (var s in sections) sw.Heads.AddRange(s.Labels);
            sw.Bodies = sections.Select(s => s.Body).ToList();
            return sw;
        }
        sw.Sections = sections.Select(s => s.Body).ToList();
        var fallback = sections.FirstOrDefault(s => s.Default).Body;
        var cases = sections.Where(s => !s.Default).ToList();
        if (cases.Count == 0) { sw.Cond = "true"; sw.Then = fallback; return sw; }
        var cur = sw;
        for (int k = 0; k < cases.Count; k++)
        {
            cur.Cond = string.Join(" || ", cases[k].Labels.Select(l => $"({subject}) == {l}"));
            cur.Then = cases[k].Body;
            if (k == cases.Count - 1) { cur.Else = fallback; break; }
            var next = new BodyStmt { Kind = StmtKind.If, Word = "case", From = sw.From, To = sw.From, Line = LineOf(cases[k + 1].Body.From) };
            cur.Else = new BodyStmt.Branch { Stmts = new() { next }, From = sw.From, To = sw.From, Braced = true };
            cur = next;
        }
        return sw;
    }

    private static bool EndsSection(BodyStmt s) => s.Kind switch
    {
        StmtKind.Jump or StmtKind.Return or StmtKind.Throw => true,
        StmtKind.Block => (s.Bodies.Count > 0 ? s.Bodies[0].Stmts : s.Body) is { Count: > 0 } b && EndsSection(b[^1]),
        StmtKind.If => s.Else is not null && s.Branches().All(b => b.Stmts.Count > 0 && EndsSection(b.Stmts[^1])),
        _ => false
    };

    /// <summary>Whether s leaves the switch it is in from inside (a break that isn't a loop's, goto).</summary>
    private static bool JumpsOut(BodyStmt s) => s.Kind switch
    {
        StmtKind.Jump => true,
        StmtKind.Opaque when s.Word is "for" or "foreach" or "while" or "do" or "switch" => s.Any(x => x.Kind == StmtKind.Jump && x.Word == "goto"),
        StmtKind.If when s.Word == "switch" => false,
        _ => s.Body.Any(JumpsOut) || s.Branches().Any(b => b.Stmts.Any(JumpsOut))
    };
}
