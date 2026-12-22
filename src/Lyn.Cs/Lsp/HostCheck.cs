using System.Text;
using Lyn.Compiler;

namespace Lyn.Lsp;

/// <summary>
/// What the C# compiler says about a .lyncs page: type-checks the C# that Lyn generates for the editor's text with
/// the SDK's Roslyn in-process (no emit), together with the project's src/**/*.cs and the references a build uses,
/// as `lyncs serve`/`check` compile them. Each error in the page's own code comes back at its .lyncs line; errors
/// in code Lyn generates are never reported. Nothing is written to disk.
/// </summary>
public static class HostCheck
{
    /// <summary>The class the page compiles to here (any name works: nothing is loaded).</summary>
    public const string ClassName = "LynPage";

    /// <summary>One problem the compiler found, at a 1-based .lyncs line and column.</summary>
    public sealed record Problem(int Line, int Column, int EndColumn, bool IsError, string Message);

    /// <summary>The project a .lyncs file belongs to: the nearest folder above it with lyn.json, else the parent of its ui/.</summary>
    public static string? ProjectRoot(string file)
    {
        try
        {
            string abs = Path.GetFullPath(file);
            for (string? d = Path.GetDirectoryName(abs); d is not null; d = Path.GetDirectoryName(d))
                if (File.Exists(Path.Combine(d, "lyn.json"))) return d;
            for (string? d = Path.GetDirectoryName(abs); d is not null; d = Path.GetDirectoryName(d))
                if (Path.GetFileName(d).Equals("ui", StringComparison.OrdinalIgnoreCase)) return Path.GetDirectoryName(d);
        }
        catch (Exception) { /* not a path */ }
        return null;
    }

    /// <summary>
    /// The compiler's findings in the page's own code, or null when Roslyn can't run here. <paramref name="cf"/> is
    /// the page compiled by Lyn's compiler (class <see cref="ClassName"/>), <paramref name="source"/> its text.
    /// </summary>
    public static List<Problem>? Check(FileCompiler.CompiledFile cf, string source, string? projectRoot, CancellationToken cancel = default)
    {
        if (!RoslynCompiler.CanCheck) return null;
        string genName = cf.ClassName + ".cs";
        var sources = new List<(string FileName, string SourceCode)> { (genName, cf.CSharpCode) };
        if (projectRoot is not null)
        {
            string projSrc = Path.Combine(projectRoot, "src");
            if (Directory.Exists(projSrc))
            {
                foreach (string csFile in Directory.EnumerateFiles(projSrc, "*.cs", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
                {
                    try { sources.Add((Path.GetFullPath(csFile), File.ReadAllText(csFile, Encoding.UTF8))); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
        var diags = RoslynCompiler.Check(sources, genName, cancel);
        if (diags is null) return null;

        string gen = cf.CSharpCode;
        string[] genLines = gen.Split('\n');
        string[] srcLines = source.Split('\n');
        var outList = new List<Problem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in diags)
        {
            var p = Locate(d, cf, gen, genLines, srcLines);
            if (p is not null && seen.Add($"{p.Line}:{p.Column}:{p.Message}")) outList.Add(p);
        }
        return outList;
    }

    /// <summary>The compiler's message, with the generated class's name taken out.</summary>
    internal static string Message(RoslynCompiler.CheckDiagnostic d, string className)
    {
        string msg = d.Message.Replace("Lyn.Compiled." + className + ".", "", StringComparison.Ordinal)
            .Replace("Lyn.Compiled." + className, "this page", StringComparison.Ordinal)
            .Replace(className + ".", "", StringComparison.Ordinal)
            .Replace(className, "this page", StringComparison.Ordinal);
        return $"{d.Id}: {msg}";
    }

    /// <summary>
    /// Errors from the parser (CS1001-CS1099 and a few more): when the page's own code is left open, the compiler
    /// may only notice at the code that follows it.
    /// </summary>
    internal static bool IsSyntaxError(string id)
    {
        if (!id.StartsWith("CS", StringComparison.Ordinal) || !int.TryParse(id.AsSpan(2), out int n)) return false;
        return (n >= 1000 && n <= 1099) || n == 1513 || n == 1514 || n == 1519 || n == 1520 || n == 1525 || n == 1026
            || n == 1002 || n == 1003 || n == 1010 || n == 1012 || n == 1022 || n == 1031 || n == 1733;
    }

    private static Problem? Locate(RoslynCompiler.CheckDiagnostic d, FileCompiler.CompiledFile cf, string gen, string[] genLines, string[] srcLines)
    {
        int[] map = cf.LineMap;
        int g = d.Line;
        if (g <= 0 || g >= map.Length) return null;
        int src = map[g];
        string msg = Message(d, cf.ClassName);
        if (src == 0 || src > srcLines.Length || srcLines[src - 1].Trim().Length == 0)
        {
            // Code Lyn generates is never reported. A syntax error the compiler first sees there was made on the
            // page's last line before it (an expression left open, a missing semicolon): report it on that line.
            if (!d.IsError || !IsSyntaxError(d.Id)) return null;
            int l = src;
            if (src == 0)
            {
                int k = g - 1;
                while (k > 0 && (map[k] == 0 || genLines[k - 1].Trim().Length == 0)) k--;
                if (k <= 0 || map[k] == 0) return null;
                l = map[k];
            }
            l = Math.Min(l, srcLines.Length);
            while (l > 1 && srcLines[l - 1].Trim().Length == 0) l--;
            if (l < 1 || srcLines[l - 1].Trim().Length == 0) return null;
            int end = srcLines[l - 1].TrimEnd().Length;
            return new Problem(l, end, end + 1, true, msg);
        }

        string token = "";
        if (d.Start >= 0 && d.End > d.Start && d.End <= gen.Length && d.End - d.Start <= 120) token = gen[d.Start..d.End];
        else if (d.Start >= 0 && d.Start < gen.Length) token = gen[d.Start].ToString();
        int nl = token.IndexOf('\n');
        if (nl >= 0) token = token[..nl];
        string idTok = LeadingIdent(token);

        int line = src;
        if (cf.IsRewritten(g))
        {
            // Code Lyn wrote for this line (and maybe the lines after it): find where the problem is by the page's
            // own code just before it, the longest run of generated text (spaces aside) ending there that the page has
            int runStart = g;
            while (runStart > 1 && map[runStart - 1] == src && cf.IsRewritten(runStart - 1)) runStart--;
            int runEnd = g;
            while (runEnd + 1 < map.Length && map[runEnd + 1] == src && cf.IsRewritten(runEnd + 1)) runEnd++;
            int next = int.MaxValue;
            for (int k = runEnd + 1; k < map.Length; k++) if (map[k] > src) { next = map[k]; break; }
            int last = Math.Min(srcLines.Length, next == int.MaxValue ? srcLines.Length : Math.Max(src, next - 1));
            int est = Math.Min(last, src + (g - runStart));
            line = est;
            var hit = AlignInBlock(gen, OffsetOfLine(gen, runStart), Math.Min(Math.Max(0, d.Start), gen.Length), srcLines, src, last, est);
            if (hit is not null)
            {
                int len = idTok.Length == 0 ? 1 : idTok.Length;
                string hl = srcLines[hit.Value.Line - 1];
                int c = hit.Value.Col;
                if (idTok.Length > 0 && string.CompareOrdinal(hl, c, idTok, 0, idTok.Length) != 0)
                {
                    int w = FindWord(hl, idTok, 0);
                    if (w < 0) len = 1;
                    else c = w;
                }
                return new Problem(hit.Value.Line, c + 1, c + 1 + len, d.IsError, msg);
            }
            if (idTok.Length > 0)
            {
                int found = -1;
                for (int l = est; l <= last && found < 0; l++) if (FindWord(srcLines[l - 1], idTok, 0) >= 0) found = l;
                for (int l = est - 1; l >= src && found < 0; l--) if (FindWord(srcLines[l - 1], idTok, 0) >= 0) found = l;
                if (found > 0) line = found;
            }
        }

        string sl = srcLines[line - 1].TrimEnd('\r');
        string gl = g - 1 < genLines.Length ? genLines[g - 1] : "";
        int expect = Math.Max(0, d.Column - 1 - Indent(gl) + Indent(sl));
        int col = -1;
        bool word = idTok.Length > 0 && idTok.Length == token.Length;
        if (token.Length > 0) col = Closest(sl, word ? idTok : token, expect, word);
        int tlen = token.Length == 0 ? 1 : token.Length;
        if (col < 0)
        {
            col = Math.Min(expect, Math.Max(0, sl.TrimEnd().Length - 1));
            if (col < Indent(sl)) col = Indent(sl);
            tlen = 1;
        }
        return new Problem(line, col + 1, col + 1 + Math.Max(1, tlen), d.IsError, msg);
    }

    private static int OffsetOfLine(string text, int line)
    {
        int off = 0;
        for (int l = 1; l < line; l++)
        {
            int nl = text.IndexOf('\n', off);
            if (nl < 0) return text.Length;
            off = nl + 1;
        }
        return off;
    }

    /// <summary>
    /// Where in the page's lines [from, to] the generated text gen[blockStart, at) ends, compared without white
    /// space. Returns the 1-based line and 0-based column of the first non-space character after the match, or null
    /// when no run of characters matches (2 or more in up to 3 lines, else 3 or more).
    /// </summary>
    internal static (int Line, int Col)? AlignInBlock(string gen, int blockStart, int at, string[] srcLines, int from, int to, int nearLine)
    {
        var p = new StringBuilder();
        for (int i = Math.Max(blockStart, at - 400); i < at; i++) if (!char.IsWhiteSpace(gen[i])) p.Append(gen[i]);
        var s = new StringBuilder();
        var pos = new List<(int Line, int Col)>();
        for (int l = from; l <= to && l <= srcLines.Length; l++)
        {
            string t = srcLines[l - 1];
            for (int c = 0; c < t.Length; c++)
            {
                if (char.IsWhiteSpace(t[c])) continue;
                s.Append(t[c]);
                pos.Add((l, c));
            }
        }
        if (pos.Count == 0) return null;
        string hay = s.ToString(), pre = p.ToString();
        // Short runs only where there is little to confuse them with: in a line or two of the page
        int minRun = to - from <= 2 ? 2 : 3;
        for (int k = Math.Min(pre.Length, 80); k >= minRun; k--)
        {
            string needle = pre[^k..];
            int best = -1, bestDist = int.MaxValue;
            for (int i = hay.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = hay.IndexOf(needle, i + 1, StringComparison.Ordinal))
            {
                int endIdx = i + k;
                int ln = endIdx < pos.Count ? pos[endIdx].Line : to;
                int dist = Math.Abs(ln - nearLine);
                if (dist < bestDist) { best = endIdx; bestDist = dist; }
            }
            if (best >= 0) return best < pos.Count ? pos[best] : (pos[^1].Line, pos[^1].Col + 1);
        }
        return null;
    }

    private static bool IsIdent(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static string LeadingIdent(string s)
    {
        int i = 0;
        if (s.Length > 0 && s[0] == '@') i = 1;
        int start = i;
        while (i < s.Length && IsIdent(s[i])) i++;
        return i > start && (char.IsLetter(s[start]) || s[start] == '_') ? s[..i] : "";
    }

    private static int FindWord(string s, string w, int from)
    {
        for (int i = s.IndexOf(w, from, StringComparison.Ordinal); i >= 0; i = s.IndexOf(w, i + 1, StringComparison.Ordinal))
        {
            bool before = i == 0 || !IsIdent(s[i - 1]);
            bool after = i + w.Length >= s.Length || !IsIdent(s[i + w.Length]);
            if (before && after) return i;
        }
        return -1;
    }

    private static int Closest(string s, string needle, int expect, bool word)
    {
        int best = -1;
        int i = word ? FindWord(s, needle, 0) : s.IndexOf(needle, StringComparison.Ordinal);
        while (i >= 0)
        {
            if (best < 0 || Math.Abs(i - expect) < Math.Abs(best - expect)) best = i;
            i = word ? FindWord(s, needle, i + 1) : s.IndexOf(needle, i + 1, StringComparison.Ordinal);
        }
        return best;
    }

    private static int Indent(string s)
    {
        int i = 0;
        while (i < s.Length && (s[i] == ' ' || s[i] == '\t')) i++;
        return i;
    }
}
