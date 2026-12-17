using System.Text;

namespace Lyn.Compiler;

/// <summary>
/// A small C# scanner for a component's body: tokens with their places, the names code reads, and where its
/// operators split. Strings and comments are never taken for code; the code in an interpolated string's holes is.
/// </summary>
internal static class CSharpScan
{
    internal enum Kind { Ident, Number, String, Interpolated, Jsx, Punct }

    /// <param name="Holes">For an interpolated string: the code ranges of its holes (without alignment and format)</param>
    internal sealed record Token(Kind Kind, string Text, int Start, int End, List<(int From, int To)>? Holes = null, int JsxIndex = -1)
    {
        public bool Is(string punct) => Kind == Kind.Punct && Text == punct;
        public bool IsWord(string word) => Kind == Kind.Ident && Text == word;
    }

    private static readonly string[] Puncts =
    {
        "??=", "<<=", "=>", "==", "!=", "<=", ">=", "&&", "||", "??", "?.", "++", "--", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "::", "->", ".."
    };

    internal static readonly HashSet<string> AssignOps = new(StringComparer.Ordinal)
    {
        "=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "??=", "<<="
    };

    private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_';
    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    internal static List<Token> Tokens(string s) => Tokens(s, 0, s.Length);

    internal static List<Token> Tokens(string s, int from, int to)
    {
        var outList = new List<Token>();
        int i = from;
        while (i < to)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < to && s[i + 1] == '/') { while (i < to && s[i] != '\n') i++; continue; }
            if (c == '/' && i + 1 < to && s[i + 1] == '*')
            {
                int close = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close < 0 ? to : Math.Min(to, close + 2);
                continue;
            }
            int start = i;
            if (c is '"' or '\'' or '$' || (c == '@' && i + 1 < to && s[i + 1] is '"' or '$'))
            {
                var holes = new List<(int, int)>();
                bool interpolated = ReadString(s, ref i, to, holes);
                if (i > start) { outList.Add(new Token(interpolated ? Kind.Interpolated : Kind.String, s[start..i], start, i, holes)); continue; }
            }
            if (IsWordStart(c) || (c == '@' && i + 1 < to && IsWordStart(s[i + 1])))
            {
                i++;
                while (i < to && IsWordChar(s[i])) i++;
                string word = s[start..i];
                if (word == "__lyn_jsx__" && i < to && s[i] == '(')
                {
                    int close = s.IndexOf(')', i);
                    outList.Add(new Token(Kind.Jsx, s[start..(close + 1)], start, close + 1, null, int.Parse(s.AsSpan(i + 1, close - i - 1))));
                    i = close + 1;
                    continue;
                }
                outList.Add(new Token(Kind.Ident, word.TrimStart('@'), start, i));
                continue;
            }
            if (char.IsDigit(c) || (c == '.' && i + 1 < to && char.IsDigit(s[i + 1]) && !(outList.Count > 0 && outList[^1].End == i && outList[^1].Kind != Kind.Punct)))
            {
                i++;
                while (i < to && (IsWordChar(s[i]) || (s[i] == '.' && i + 1 < to && char.IsDigit(s[i + 1])))) i++;
                outList.Add(new Token(Kind.Number, s[start..i], start, i));
                continue;
            }
            string? p = Puncts.FirstOrDefault(x => i + x.Length <= to && string.CompareOrdinal(s, i, x, 0, x.Length) == 0);
            if (p == "?." && i + 2 < to && char.IsDigit(s[i + 2])) p = null; // a ?.5 : b
            i += p?.Length ?? 1;
            outList.Add(new Token(Kind.Punct, p ?? c.ToString(), start, i));
        }
        return outList;
    }

    /// <summary>Passes a string or char literal at i (every C# form); gives whether it is interpolated, and its holes.</summary>
    private static bool ReadString(string s, ref int i, int to, List<(int, int)> holes)
    {
        int start = i, dollars = 0;
        bool verbatim = false;
        int p = i;
        while (p < to && s[p] is '$' or '@') { if (s[p] == '$') dollars++; else verbatim = true; p++; }
        if (p >= to || (s[p] != '"' && !(s[p] == '\'' && p == start))) { i = start; return false; }
        char quote = s[p];
        int q = 0;
        while (p + q < to && s[p + q] == '"') q++;
        bool raw = quote == '"' && q >= 3;
        if (raw)
        {
            p += q;
            while (p < to)
            {
                if (s[p] == '"')
                {
                    int n = 0;
                    while (p + n < to && s[p + n] == '"') n++;
                    p += n;
                    if (n >= q) break;
                    continue;
                }
                if (dollars > 0 && s[p] == '{')
                {
                    int n = 0;
                    while (p + n < to && s[p + n] == '{') n++;
                    p += n;
                    if (n >= dollars) { p = ReadHole(s, p, to, holes); p = Math.Min(to, p + dollars - 1); }
                    continue;
                }
                p++;
            }
            i = p;
            return dollars > 0;
        }
        p++;
        while (p < to)
        {
            char c = s[p];
            if (!verbatim && c == '\\') { p += 2; continue; }
            if (c == quote)
            {
                if (verbatim && p + 1 < to && s[p + 1] == '"') { p += 2; continue; }
                p++;
                break;
            }
            if (dollars > 0 && c == '{')
            {
                if (p + 1 < to && s[p + 1] == '{') { p += 2; continue; }
                p = ReadHole(s, p + 1, to, holes);
                continue;
            }
            p++;
        }
        i = Math.Min(to, p);
        return dollars > 0;
    }

    /// <summary>Reads an interpolation hole's code from p; gives the place after its closing brace.</summary>
    private static int ReadHole(string s, int p, int to, List<(int, int)> holes)
    {
        int depth = 0, codeEnd = -1, from = p;
        while (p < to)
        {
            char c = s[p];
            if (c is '"' or '\'' or '$' || (c == '@' && p + 1 < to && s[p + 1] is '"' or '$'))
            {
                if (codeEnd < 0)
                {
                    int before = p;
                    ReadString(s, ref p, to, new List<(int, int)>());
                    if (p > before) continue;
                }
            }
            if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']') depth--;
            else if (c == '}')
            {
                if (depth == 0) break;
                depth--;
            }
            else if (depth == 0 && codeEnd < 0 && (c == ',' || (c == ':' && !(p + 1 < to && s[p + 1] == ':') && s[p - 1] != ':'))) codeEnd = p;
            p++;
        }
        holes.Add((from, codeEnd >= 0 ? codeEnd : p));
        return Math.Min(to, p + 1);
    }

    /// <summary>The index of the token that closes the bracket at index open (or the last token).</summary>
    internal static int Close(List<Token> t, int open)
    {
        int depth = 0;
        for (int k = open; k < t.Count; k++)
        {
            if (t[k].Kind != Kind.Punct) continue;
            if (t[k].Text is "(" or "[" or "{") depth++;
            else if (t[k].Text is ")" or "]" or "}" && --depth == 0) return k;
        }
        return t.Count - 1;
    }

    /// <summary>
    /// The names code reads (or assigns) that are not its own: no member names (x.Name), named arguments, or
    /// parameters and locals of its lambdas. JSX in the code is not looked into (see jsx).
    /// </summary>
    internal static IEnumerable<Token> FreeNames(string code, List<int>? jsx = null) => FreeNames(code, 0, code.Length, jsx);

    private static IEnumerable<Token> FreeNames(string code, int from, int to, List<int>? jsx)
    {
        var t = Tokens(code, from, to);
        var scopes = LambdaScopes(t);
        for (int k = 0; k < t.Count; k++)
        {
            var tok = t[k];
            if (tok.Kind == Kind.Jsx) { jsx?.Add(tok.JsxIndex); continue; }
            if (tok.Kind == Kind.Interpolated)
            {
                foreach (var (hf, ht) in tok.Holes!)
                    foreach (var n in FreeNames(code, hf, ht, jsx))
                        if (!scopes.Any(sc => k >= sc.From && k < sc.To && sc.Names.Contains(n.Text))) yield return n;
                continue;
            }
            if (tok.Kind != Kind.Ident) continue;
            if (k > 0 && t[k - 1].Kind == Kind.Punct && t[k - 1].Text is "." or "?." or "::" or "->") continue;
            if (k + 1 < t.Count && t[k + 1].Is(":") && k > 0 && t[k - 1].Kind == Kind.Punct && t[k - 1].Text is "(" or ",") continue;
            if (scopes.Any(sc => k >= sc.From && k < sc.To && sc.Names.Contains(tok.Text))) continue;
            yield return tok;
        }
    }

    /// <summary>The token ranges of the lambdas in t, with their parameters and the locals declared in their blocks.</summary>
    private static List<(int From, int To, HashSet<string> Names)> LambdaScopes(List<Token> t)
    {
        var outList = new List<(int, int, HashSet<string>)>();
        for (int k = 1; k < t.Count; k++)
        {
            if (!t[k].Is("=>")) continue;
            var names = new HashSet<string>(StringComparer.Ordinal);
            int from = k - 1;
            if (t[k - 1].Kind == Kind.Ident) names.Add(t[k - 1].Text);
            else if (t[k - 1].Is(")"))
            {
                int depth = 0;
                for (from = k - 1; from >= 0; from--)
                {
                    if (t[from].Is(")")) depth++;
                    else if (t[from].Is("(") && --depth == 0) break;
                }
                from = Math.Max(0, from);
                for (int j = from + 1; j < k; j++)
                    if (t[j].Kind == Kind.Ident && t[j + 1].Kind == Kind.Punct && t[j + 1].Text is "," or ")" or "=") names.Add(t[j].Text);
            }
            int to = k + 1;
            if (to < t.Count && t[to].Is("{"))
            {
                int close = Close(t, to);
                for (int j = to + 1; j < close; j++)
                    if (t[j].Kind == Kind.Ident && t[j + 1].Kind == Kind.Punct && t[j + 1].Text is "=" or ";" || (t[j].Kind == Kind.Ident && t[j + 1].IsWord("in")))
                        if (t[j - 1].Kind == Kind.Ident && t[j - 1].Text is not ("return" or "throw" or "else" or "await" or "in") || (t[j - 1].Kind == Kind.Punct && t[j - 1].Text is ">" or "?" or "]" && j > to + 2))
                            names.Add(t[j].Text);
                to = close + 1;
            }
            else
            {
                int depth = 0;
                for (; to < t.Count; to++)
                {
                    if (t[to].Kind != Kind.Punct) continue;
                    if (t[to].Text is "(" or "[" or "{") depth++;
                    else if (t[to].Text is ")" or "]" or "}") { if (depth-- == 0) break; }
                    else if (depth == 0 && t[to].Text is "," or ";") break;
                }
            }
            outList.Add((from, to, names));
        }
        return outList;
    }

    /// <summary>The JSX nodes that are in lambdas of code (a list's items), not in a switch expression's arms.</summary>
    internal static IEnumerable<int> JsxInLambdas(string code)
    {
        var t = Tokens(code);
        var arms = new HashSet<int>();
        for (int k = 0; k + 1 < t.Count; k++)
        {
            if (!t[k].IsWord("switch") || !t[k + 1].Is("{")) continue;
            int close = Close(t, k + 1), depth = 0;
            for (int j = k + 1; j <= close; j++)
            {
                if (t[j].Kind != Kind.Punct) continue;
                if (t[j].Text is "(" or "[" or "{") depth++;
                else if (t[j].Text is ")" or "]" or "}") depth--;
                else if (depth == 1 && t[j].Text == "=>") arms.Add(j);
            }
        }
        for (int k = 0; k < t.Count; k++)
        {
            if (!t[k].Is("=>") || arms.Contains(k)) continue;
            int depth = 0;
            for (int j = k + 1; j < t.Count; j++)
            {
                if (t[j].Kind == Kind.Jsx) yield return t[j].JsxIndex;
                if (t[j].Kind != Kind.Punct) continue;
                if (t[j].Text is "(" or "[" or "{") depth++;
                else if (t[j].Text is ")" or "]" or "}") { if (depth-- == 0) break; }
                else if (depth == 0 && t[j].Text is "," or ";") break;
            }
        }
    }

    /// <summary>code without the spaces and comments around it.</summary>
    private static string Trimmed(string code)
    {
        var t = Tokens(code);
        return t.Count == 0 ? "" : code[t[0].Start..t[^1].End];
    }

    /// <summary>code with its names replaced as map says (null: kept), in its interpolated strings' holes too.</summary>
    internal static string Replace(string code, Func<string, string?> map)
    {
        var sb = new StringBuilder();
        int pos = 0;
        foreach (var n in FreeNames(code).OrderBy(x => x.Start))
        {
            string? to = map(n.Text);
            if (to is null) continue;
            sb.Append(code, pos, n.Start - pos).Append(to);
            pos = n.End;
        }
        return sb.Append(code, pos, code.Length - pos).ToString();
    }

    /// <summary>code on one line, its comments gone (line breaks inside strings stay).</summary>
    internal static string OneLine(string code)
    {
        var sb = new StringBuilder();
        int pos = 0;
        foreach (var t in Tokens(code))
        {
            if (t.Start > pos && sb.Length > 0) sb.Append(' ');
            sb.Append(code, t.Start, t.End - t.Start);
            pos = t.End;
        }
        return sb.ToString();
    }

    internal static string StripParens(string code)
    {
        while (true)
        {
            code = Trimmed(code);
            var t = Tokens(code);
            if (t.Count < 3 || !t[0].Is("(") || Close(t, 0) != t.Count - 1) return code;
            int depth = 0;
            for (int k = 1; k < t.Count - 1; k++)
            {
                if (t[k].Kind != Kind.Punct) continue;
                if (t[k].Text is "(" or "[" or "{") depth++;
                else if (t[k].Text is ")" or "]" or "}") depth--;
                else if (depth == 0 && t[k].Text == ",") return code; // a tuple
            }
            code = code[t[0].End..t[^1].Start];
        }
    }

    /// <summary>The operands of code when its outermost operator is op (|| or &amp;&amp;), or null.</summary>
    internal static List<string>? Operands(string code, string op)
    {
        var t = Tokens(code);
        var parts = new List<string>();
        int depth = 0, from = 0;
        for (int k = 0; k < t.Count; k++)
        {
            if (t[k].Kind != Kind.Punct) continue;
            string x = t[k].Text;
            if (x is "(" or "[" or "{") depth++;
            else if (x is ")" or "]" or "}") depth--;
            else if (depth != 0) continue;
            else if (x is "=>" or "??" || AssignOps.Contains(x)) return null;
            else if (x == "?" && IsTernary(t, k)) return null;
            else if (x == "||" && op == "&&") return null;
            else if (x == op)
            {
                parts.Add(Trimmed(code[from..t[k].Start]));
                from = t[k].End;
            }
        }
        if (parts.Count == 0) return null;
        parts.Add(Trimmed(code[from..]));
        return parts;
    }

    /// <summary>A condition with a &amp; b as a &amp;&amp; b and a | b as a || b: the same, as a condition changes nothing.</summary>
    internal static string ShortCircuited(string code)
    {
        code = StripParens(code);
        if (Operands(code, "||") is not null || Operands(code, "&&") is not null || Ternary(code) is not null) return code;
        var t = Tokens(code);
        foreach (string op in new[] { "|", "&" })
        {
            var parts = new List<string>();
            int depth = 0, from = 0;
            for (int k = 0; k < t.Count; k++)
            {
                if (t[k].Kind != Kind.Punct) continue;
                if (t[k].Text is "(" or "[" or "{") depth++;
                else if (t[k].Text is ")" or "]" or "}") depth--;
                else if (depth == 0 && (t[k].Text is "=>" or "??" || AssignOps.Contains(t[k].Text))) return code;
                else if (depth == 0 && t[k].Text == op)
                {
                    parts.Add(Trimmed(code[from..t[k].Start]));
                    from = t[k].End;
                }
            }
            if (parts.Count == 0) continue;
            parts.Add(Trimmed(code[from..]));
            return string.Join(op == "|" ? " || " : " && ", parts.Select(p => $"({p})"));
        }
        return code;
    }

    /// <summary>The operands of &amp;, | and ^ in code that is nothing but those; null for other code.</summary>
    internal static List<string>? BitOperands(string code)
    {
        var t = Tokens(code);
        var parts = new List<string>();
        int depth = 0, from = 0;
        for (int k = 0; k < t.Count; k++)
        {
            if (t[k].Kind != Kind.Punct) continue;
            string x = t[k].Text;
            if (x is "(" or "[" or "{") depth++;
            else if (x is ")" or "]" or "}") depth--;
            else if (depth != 0) continue;
            else if (x is "=>" or "??" or "&&" or "||" or "," or ";" || AssignOps.Contains(x) || (x == "?" && IsTernary(t, k))) return null;
            else if (k > 0 && x is "&" or "|" or "^")
            {
                parts.Add(Trimmed(code[from..t[k].Start]));
                from = t[k].End;
            }
        }
        if (parts.Count == 0) return null;
        parts.Add(Trimmed(code[from..]));
        return parts;
    }

    /// <summary>Whether code is a comparison, a negation or true or false.</summary>
    internal static bool IsTruthValue(string code)
    {
        code = StripParens(code);
        if (code is "true" or "false" || Negated(code) is not null || Operands(code, "&&") is not null || Operands(code, "||") is not null) return true;
        var t = Tokens(code);
        int depth = 0;
        foreach (var x in t)
        {
            if (x.IsWord("is") && depth == 0) return true;
            if (x.Kind != Kind.Punct) continue;
            if (x.Text is "(" or "[" or "{") depth++;
            else if (x.Text is ")" or "]" or "}") depth--;
            else if (depth == 0 && x.Text is "==" or "!=" or "<=" or ">=") return true;
        }
        // a < b, but not List<int>
        return Ternary(code) is null && t.Count >= 3 && t.Any(x => x.Is("<")) != t.Any(x => x.Is(">"));
    }

    /// <summary>The (groups) in code that aren't a lambda's, whose own variables they could read.</summary>
    internal static IEnumerable<(int Start, int End)> Groups(string code)
    {
        var t = Tokens(code);
        var scopes = LambdaScopes(t);
        for (int k = 0; k < t.Count; k++)
            if (t[k].Is("(") && !scopes.Any(s => k >= s.From && k < s.To)) yield return (t[k].End, t[Close(t, k)].Start);
    }

    /// <summary>a == b for a != b, and x is y for x is not y; null for other code.</summary>
    internal static string? Unequal(string code)
    {
        var t = Tokens(code);
        int depth = 0, at = -1;
        for (int k = 0; k < t.Count; k++)
        {
            if (t[k].IsWord("is") && depth == 0 && k + 1 < t.Count && t[k + 1].IsWord("not"))
            {
                if (at >= 0 || Declared(code).Count > 0 || t.Skip(k).Any(x => x.IsWord("and") || x.IsWord("or"))) return null;
                at = k + 1;
                continue;
            }
            if (t[k].Kind != Kind.Punct) continue;
            string x = t[k].Text;
            if (x is "(" or "[" or "{") depth++;
            else if (x is ")" or "]" or "}") depth--;
            else if (depth != 0) continue;
            else if (x is "=>" or "??" or "&&" or "||" or "," or ";" or "&" or "|" or "^" or "==" || AssignOps.Contains(x) || (x == "?" && IsTernary(t, k))) return null;
            else if (x == "!=")
            {
                if (at >= 0) return null;
                at = k;
            }
        }
        if (at <= 0 || at == t.Count - 1) return null;
        return code[..t[at].Start] + (t[at].Is("!=") ? "==" : "") + code[t[at].End..];
    }

    /// <summary>x and true (or false) for code that is `x == true`, `x != false`, `x is true`, ...; null for other code.</summary>
    internal static (string Code, bool Is)? ComparedToBool(string code)
    {
        var t = Tokens(code);
        if (t.Count < 3 || !(t[^1].IsWord("true") || t[^1].IsWord("false"))) return null;
        bool want = t[^1].IsWord("true");
        int at = t.Count - 2;
        if (t[at].IsWord("not") && t[at - 1].IsWord("is")) { want = !want; at--; }
        else if (t[at].Is("!=")) want = !want;
        else if (!t[at].Is("==") && !t[at].IsWord("is")) return null;
        int depth = 0;
        for (int k = 0; k < at; k++)
        {
            if (t[k].Kind != Kind.Punct) continue;
            if (t[k].Text is "(" or "[" or "{") depth++;
            else if (t[k].Text is ")" or "]" or "}") depth--;
            else if (depth == 0 && t[k].Text is not ("." or "?." or "!")) return null;
        }
        return (Trimmed(code[..t[at].Start]), want);
    }

    /// <summary>Whether the ? at k starts a ?: (and isn't a nullable type's: `x as int?`).</summary>
    private static bool IsTernary(List<Token> t, int k)
    {
        int depth = 0;
        for (int j = k + 1; j < t.Count; j++)
        {
            if (t[j].Kind != Kind.Punct) continue;
            if (t[j].Text is "(" or "[" or "{") depth++;
            else if (t[j].Text is ")" or "]" or "}") { if (depth-- == 0) return false; }
            else if (depth == 0 && t[j].Text == ":") return true;
        }
        return false;
    }

    /// <summary>The operand of a `!x` that covers all of code (x a name, call, member or parentheses), or null.</summary>
    internal static string? Negated(string code)
    {
        var t = Tokens(code);
        if (t.Count < 2 || !t[0].Is("!")) return null;
        int depth = 0;
        for (int k = 1; k < t.Count; k++)
        {
            if (t[k].Kind != Kind.Punct) { if (depth == 0 && k > 1 && t[k - 1].Kind != Kind.Punct) return null; continue; }
            string x = t[k].Text;
            if (x is "(" or "[" or "{") depth++;
            else if (x is ")" or "]" or "}") depth--;
            else if (depth == 0 && x is not ("." or "?." or "!")) return null;
        }
        return Trimmed(code[t[0].End..]);
    }

    /// <summary>[condition, then, else] when code is a ?: at its top level, or null.</summary>
    internal static string[]? Ternary(string code)
    {
        var t = Tokens(code);
        int depth = 0, q = -1, nested = 0;
        for (int k = 0; k < t.Count; k++)
        {
            if (t[k].Kind != Kind.Punct) continue;
            string x = t[k].Text;
            if (x is "(" or "[" or "{") depth++;
            else if (x is ")" or "]" or "}") depth--;
            else if (depth != 0) continue;
            else if (x == "=>" || AssignOps.Contains(x)) return null;
            else if (x == "?" && IsTernary(t, k)) { if (q < 0) q = k; else nested++; }
            else if (x == ":" && q >= 0 && nested-- == 0)
                return new[] { Trimmed(code[..t[q].Start]), Trimmed(code[t[q].End..t[k].Start]), Trimmed(code[t[k].End..]) };
        }
        return null;
    }

    /// <summary>Whether code is one literal (a string, number, bool or null, a negative number too).</summary>
    internal static bool IsLiteral(string code)
    {
        var t = Tokens(StripParens(code));
        if (t.Count == 2 && t[0].Is("-") && t[1].Kind == Kind.Number) return true;
        return t.Count == 1 && (t[0].Kind is Kind.Number or Kind.String || t[0].Text is "true" or "false" or "null" && t[0].Kind == Kind.Ident);
    }

    // ---------------------------------------------------------------------------------------------------------
    // What code changes and declares

    /// <param name="Whole">The variable itself gets another value (x = 1, x++, out x), not what it refers to (x.Add(1))</param>
    internal sealed record Change(string Name, int Start, bool Whole);

    /// <summary>
    /// The variables code changes: assigned, counted (x++), passed as out or ref, or changed through a statement of
    /// its own (items.Add(x), items[0] = x, item.Name = x).
    /// </summary>
    internal static List<Change> Changes(string code)
    {
        var outList = new List<Change>();
        var t = Tokens(code);
        var scopes = LambdaScopes(t);
        for (int k = 0; k < t.Count; k++)
        {
            if (t[k].Is("(") && Close(t, k) is int tc && tc + 1 < t.Count && t[tc + 1].Is("=") && (k == 0 || t[k - 1].Kind == Kind.Punct && t[k - 1].Text is ";" or "{" or "}" or ")" ))
            {
                // (a, b) = (b, a)
                for (int j = k + 1; j < tc; j++)
                    if (t[j].Kind == Kind.Ident && t[j - 1].Kind == Kind.Punct && t[j - 1].Text is "(" or "," && t[j + 1].Kind == Kind.Punct && t[j + 1].Text is ")" or ",")
                        outList.Add(new Change(t[j].Text, t[j].Start, true));
            }
            if (t[k].Kind != Kind.Ident) continue;
            var prev = k > 0 ? t[k - 1] : null;
            if (prev is { Kind: Kind.Punct, Text: "." or "?." or "::" }) continue;
            if (scopes.Any(sc => k >= sc.From && k < sc.To && sc.Names.Contains(t[k].Text))) continue;
            if (prev is { Kind: Kind.Punct, Text: "++" or "--" } && !(k > 1 && (t[k - 2].Kind != Kind.Punct || t[k - 2].Text is ")" or "]"))
                || (prev is { Kind: Kind.Ident, Text: "out" or "ref" } && k + 1 < t.Count && t[k + 1].Kind == Kind.Punct))
            {
                outList.Add(new Change(t[k].Text, t[k].Start, true));
                continue;
            }
            int j2 = k + 1;
            bool chain = false, call = false;
            while (j2 < t.Count && t[j2].Kind == Kind.Punct)
            {
                string x = t[j2].Text;
                if (x is "." or "?." && j2 + 1 < t.Count && t[j2 + 1].Kind == Kind.Ident) { j2 += 2; chain = true; call = false; }
                else if (x == "[" || (x == "(" && chain)) { call = x == "("; chain = true; j2 = Close(t, j2) + 1; }
                else if (x == "!" ) j2++;
                else break;
            }
            string next = j2 < t.Count && t[j2].Kind == Kind.Punct ? t[j2].Text : "";
            bool assigned = AssignOps.Contains(next) || next is "++" or "--";
            bool ownStatement = prev is null || prev is { Kind: Kind.Punct, Text: ";" or "{" or "}" or ")" or "=>" } || prev is { Kind: Kind.Ident, Text: "else" or "do" };
            bool namedInInitializer = !chain && next == "=" && prev is { Kind: Kind.Punct, Text: "," };
            if (!chain && prev is { Kind: Kind.Ident } && next == "=" && prev.Text is not ("else" or "do")) continue; // a declaration
            if (assigned && !namedInInitializer) outList.Add(new Change(t[k].Text, t[k].Start, !chain));
            else if (chain && call && ownStatement && next is ";" or "" or "}" or ")") outList.Add(new Change(t[k].Text, t[k].Start, false));
        }
        return outList;
    }

    /// <summary>The variables an expression or statement declares inside: out var x, x is Foo f, var (a, b) = ...</summary>
    internal static List<string> Declared(string code)
    {
        var outList = new List<string>();
        var t = Tokens(code);
        var scopes = LambdaScopes(t);
        bool InLambda(int k) => scopes.Any(sc => k > sc.From && k < sc.To);
        for (int k = 0; k < t.Count; k++)
        {
            if (InLambda(k)) continue;
            if (t[k].IsWord("out"))
            {
                int j = k + 1, last = -1, n = 0;
                for (; j < t.Count && !(t[j].Is(",") || t[j].Is(")")); j++)
                {
                    if (t[j].Is("<")) { while (j < t.Count && !t[j].Is(">")) j++; continue; }
                    if (t[j].Kind == Kind.Ident && !(j > 0 && t[j - 1].Is("."))) { last = j; n++; }
                }
                if (last >= 0 && n >= 2) outList.Add(t[last].Text);
            }
            else if (t[k].IsWord("is"))
            {
                int depth = 0;
                for (int j = k + 1; j < t.Count; j++)
                {
                    if (t[j].Kind == Kind.Punct)
                    {
                        if (t[j].Text is "(" or "{" or "[") depth++;
                        else if (t[j].Text is ")" or "}" or "]") { if (depth-- == 0) break; }
                        else if (depth == 0 && (t[j].Text is "&&" or "||" or ";" or "," || (t[j].Text == "?" && IsTernary(t, j)))) break;
                        continue;
                    }
                    if (t[j].Kind != Kind.Ident || t[j].Text is "not" or "and" or "or" or "null" or "var" or "true" or "false") continue;
                    bool afterType = t[j - 1].Kind == Kind.Ident ? t[j - 1].Text is not ("not" or "and" or "or" or "is") : t[j - 1].Text is ">" or "}" or ")" or "]";
                    if (afterType) outList.Add(t[j].Text);
                }
            }
            else if (t[k].IsWord("var") && k + 1 < t.Count && t[k + 1].Is("("))
            {
                int close = Close(t, k + 1);
                for (int j = k + 2; j < close; j++) if (t[j].Kind == Kind.Ident && t[j].Text != "_") outList.Add(t[j].Text);
            }
        }
        if (t.Count > 0 && t[0].Is("(") && Close(t, 0) is int tc && tc + 1 < t.Count && t[tc + 1].Is("="))
            for (int j = 2; j < tc; j++) // (int a, string b) = ...
                if (t[j].Kind == Kind.Ident && t[j - 1].Kind == Kind.Ident && t[j + 1].Kind == Kind.Punct && t[j + 1].Text is ")" or ",") outList.Add(t[j].Text);
        return outList;
    }
}
