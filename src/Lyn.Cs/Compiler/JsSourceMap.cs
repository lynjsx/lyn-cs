using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Lyn.Json;

namespace Lyn.Compiler;

/// <summary>
/// Browser breakpoints: the code of a component as the dev server sends it to the local developer, with an inline source
/// map. Every statement of an event handler stands on a line of its own, so a breakpoint on its .lyncs line stops there
/// and not in code that runs while the page loads.
///
/// The statements are marked before the handler is translated (Mark), and Finish turns the marks into the map. A mark is a
/// line number between two characters of the private use area, which translation leaves alone.
/// </summary>
internal static class JsSourceMap
{
    private const char Open = '\uE000', Close = '\uE001';
    private static readonly Regex MarkRe = new("\uE000(\\d+)\uE001", RegexOptions.Compiled);

    /// <summary>Whether a source can be marked: it has no such characters itself.</summary>
    public static bool Usable(string source) => source.IndexOf(Open) < 0 && source.IndexOf(Close) < 0;

    public static bool IsMark(string statement) => statement.Length > 0 && statement[0] == Open;
    /// <summary>What a marking statement is in the translated code.</summary>
    public static string Translated(string mark) => mark.TrimEnd(';', ' ') + Close;
    public static string LineMark(int line) => $"{Open}{line.ToString(CultureInfo.InvariantCulture)}{Close}";
    /// <summary>Ends the lines of a handler: what comes after it is on a line that the map doesn't have.</summary>
    public const string End = "\uE0000\uE001";

    /// <summary>The statements of a block (without its braces), each with a mark of its line before it. The block starts on line.</summary>
    public static string Mark(string code, int line)
    {
        var inserts = new List<(int At, string Text)>();
        Mark(code, 0, code.Length, line, inserts);
        var sb = new StringBuilder(code);
        for (int i = inserts.Count - 1; i >= 0; i--) sb.Insert(inserts[i].At, inserts[i].Text);
        return sb.ToString();
    }

    private static void Mark(string code, int from, int to, int line, List<(int At, string Text)> inserts)
    {
        string block = code[from..to];
        Mark(block, from, BodyParser.Parse(block, line), line, inserts);
    }

    private static void Mark(string block, int from, List<BodyStmt> stmts, int line, List<(int At, string Text)> inserts)
    {
        foreach (var s in stmts)
        {
            if (s.Kind != StmtKind.Block) inserts.Add((from + s.From, $"{Open}{s.Line.ToString(CultureInfo.InvariantCulture)};"));
            if (s.Kind is StmtKind.Simple or StmtKind.Return or StmtKind.Throw or StmtKind.LocalFunction)
            {
                Lambdas(block, from, s.From, s.To, line, inserts, s.Kind == StmtKind.LocalFunction);
                continue;
            }
            if (s.Body.Count > 0) Mark(block, from, s.Body, line, inserts);
            foreach (var b in s.Branches())
            {
                // (an else's if stays next to it)
                bool brace = !b.Braced && !b.Section && b.Stmts is [{ Kind: not StmtKind.If }];
                if (!b.Braced && !b.Section && !brace) { if (b.Stmts is [{ Kind: StmtKind.If } elseIf]) ElseIf(block, from, elseIf, line, inserts); continue; }
                if (brace) inserts.Add((from + b.From, "{"));
                Mark(block, from, b.Stmts, line, inserts);
                if (brace) inserts.Add((from + b.To, "}"));
            }
        }
    }

    private static void ElseIf(string block, int from, BodyStmt s, int line, List<(int At, string Text)> inserts)
    {
        int first = inserts.Count;
        Mark(block, from, new List<BodyStmt> { s }, line, inserts);
        inserts.RemoveAt(first); // its own mark
    }

    /// <summary>Marks the blocks of the lambdas in a statement, and that of a local function.</summary>
    private static void Lambdas(string block, int from, int start, int end, int line, List<(int At, string Text)> inserts, bool function)
    {
        var t = CSharpScan.Tokens(block, start, end);
        for (int k = 0; k < t.Count; k++)
        {
            if (!t[k].Is("{") || k == 0 || !(t[k - 1].Is("=>") || (function && t[k - 1].Is(")")))) continue;
            int close = CSharpScan.Close(t, k);
            if (close >= t.Count) return;
            Mark(block[..t[close].Start], from, t[k].End, t[close].Start, line, inserts);
            k = close;
            function = false;
        }
    }

    private static void Mark(string block, int from, int start, int end, int line, List<(int At, string Text)> inserts)
    {
        string inner = block[start..end];
        Mark(inner, from + start, BodyParser.Parse(inner, line + Newlines(block, start)), line + Newlines(block, start), inserts);
    }

    public static int Newlines(string s, int to) => s.AsSpan(0, to).Count('\n');

    /// <summary>The code without its marks.</summary>
    public static string Strip(string js) => MarkRe.Replace(js, "");

    /// <summary>
    /// The code to run while debugging; null when it has no marks, or isn't the code of the page otherwise.
    /// </summary>
    /// <param name="plain">The component's code as it runs in production</param>
    /// <param name="handlers">Where the handlers in the code stand in the source: the map has only their text, so nothing
    /// that runs on the server gets to the browser with it</param>
    public static string? Finish(string marked, string plain, string component, string file, string source, IEnumerable<JsxAttr.Place> handlers)
    {
        if (marked.IndexOf(Open) < 0 || Strip(marked) != plain) return null;
        var mappings = new StringBuilder();
        int before = 0;
        string js = MarkRe.Replace(marked, "\n$0");
        string[] lines = js.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) mappings.Append(';');
            var m = MarkRe.Match(lines[i]);
            if (!m.Success || m.Groups[1].Value == "0") continue;
            int src = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) - 1;
            mappings.Append("AA").Append(Vlq(src - before)).Append('A');
            before = src;
        }
        string name = Regex.Replace(Path.GetFileName(file) + "." + component, @"[^\p{L}\p{Nd}._\-\[\]]", "_");
        string map = LynJson.Stringify(new Dictionary<string, object?>
        {
            ["version"] = 3,
            ["sources"] = new List<object?> { new Uri(Path.GetFullPath(file)).AbsoluteUri.Replace("[", "%5B").Replace("]", "%5D") },
            ["sourcesContent"] = new List<object?> { Only(source, handlers) },
            ["names"] = new List<object?>(),
            ["mappings"] = mappings.ToString()
        });
        return Strip(js) + $"//# sourceURL=lyn:///{name}.js\n//# sourceMappingURL=data:application/json;charset=utf-8;base64,{Convert.ToBase64String(Encoding.UTF8.GetBytes(map))}\n";
    }

    public static bool HasMap(string js) => js.Contains("\n//# sourceMappingURL=", StringComparison.Ordinal);

    /// <summary>The source with spaces for all but the code of the handlers (without its comments): lines and columns stay.</summary>
    private static string Only(string source, IEnumerable<JsxAttr.Place> handlers)
    {
        var chars = new char[source.Length];
        for (int i = 0; i < chars.Length; i++) chars[i] = source[i] is '\n' or '\r' ? source[i] : ' ';
        foreach (var h in handlers)
            foreach (var t in CSharpScan.Tokens(source, h.From, h.To))
                source.CopyTo(t.Start, chars, t.Start, t.End - t.Start);
        return new string(chars);
    }

    private static string Vlq(int n)
    {
        const string digits = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
        int v = n < 0 ? (-n << 1) | 1 : n << 1;
        var sb = new StringBuilder();
        do
        {
            int digit = v & 31;
            v >>= 5;
            sb.Append(digits[v > 0 ? digit | 32 : digit]);
        } while (v > 0);
        return sb.ToString();
    }
}
