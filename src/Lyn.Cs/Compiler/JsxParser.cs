using System.Text;
using System.Text.RegularExpressions;

namespace Lyn.Compiler;

/// <summary>
/// C#-aware JSX scanner that extracts inline JSX trees from .lyncs files into AST nodes,
/// replacing each root JSX expression with __lyn_jsx__(N) while preserving C# generics (List&lt;Dict&gt;),
/// comparisons (&lt;, &lt;=), lambdas (=&gt;), interpolated/verbatim/raw strings, and line numbers.
/// </summary>
public sealed class JsxParser
{
    public sealed record ParseResult(string CSharpSource, List<JsxNode> Nodes);

    private static readonly HashSet<string> ExprPrevKeywords = new(StringComparer.Ordinal)
    {
        "return", "case", "yield", "throw", "else", "await"
    };

    private static readonly Regex CollapseNewlineWsRe = new(@"[ \t]*\r?\n[ \t]*", RegexOptions.Compiled);

    private readonly string _src;
    private readonly int _len;
    private readonly string _file;
    private readonly List<JsxNode> _nodes = new();

    public JsxParser(string? source, string? file = "<eval>")
    {
        _src = source ?? "";
        _len = _src.Length;
        _file = string.IsNullOrEmpty(file) ? "<eval>" : file;
    }

    public ParseResult Parse()
    {
        string cs = ScanCSharp(0, _len, false);
        return new ParseResult(cs, _nodes);
    }

    /// <summary>The line on which the code between two braces begins.</summary>
    private int CodeLine(int from, int end)
    {
        while (from < end && char.IsWhiteSpace(_src[from])) from++;
        return LineAt(from);
    }

    private int LineAt(int pos)
    {
        int line = 1;
        int limit = Math.Min(pos, _len);
        for (int i = 0; i < limit; i++)
            if (_src[i] == '\n') line++;
        return line;
    }

    private string ScanCSharp(int start, int end, bool stopAtBrace)
    {
        var outSb = new StringBuilder();
        int i = start;
        int braceDepth = 0;
        bool jsxAllowed = true;

        while (i < end)
        {
            char c = _src[i];

            if (c is ' ' or '\t' or '\r' or '\n')
            {
                outSb.Append(c);
                i++;
                continue;
            }

            // Line comment
            if (c == '/' && i + 1 < end && _src[i + 1] == '/')
            {
                int s = i;
                while (i < end && _src[i] != '\n') i++;
                outSb.Append(_src, s, i - s);
                continue;
            }

            // Block comment
            if (c == '/' && i + 1 < end && _src[i + 1] == '*')
            {
                int s = i;
                i += 2;
                while (i + 1 < end && !(_src[i] == '*' && _src[i + 1] == '/')) i++;
                i = Math.Min(end, i + 2);
                outSb.Append(_src, s, i - s);
                continue;
            }

            // C# raw string literal """...""" or $"""..."""
            if ((c == '"' && i + 2 < end && _src[i + 1] == '"' && _src[i + 2] == '"')
                || (c == '$' && i + 3 < end && _src[i + 1] == '"' && _src[i + 2] == '"' && _src[i + 3] == '"'))
            {
                int s = i;
                if (c == '$') i++;
                int qCount = 0;
                while (i < end && _src[i] == '"') { qCount++; i++; }
                while (i < end)
                {
                    if (_src[i] == '"')
                    {
                        int run = 0;
                        while (i + run < end && _src[i + run] == '"') run++;
                        if (run >= qCount) { i += run; break; }
                        i += run;
                        continue;
                    }
                    i++;
                }
                outSb.Append(_src, s, i - s);
                jsxAllowed = false;
                continue;
            }

            // C# verbatim @"..." or $@"..." or @$"..."
            if ((c == '@' && i + 1 < end && _src[i + 1] == '"')
                || (c == '$' && i + 2 < end && _src[i + 1] == '@' && _src[i + 2] == '"')
                || (c == '@' && i + 2 < end && _src[i + 1] == '$' && _src[i + 2] == '"'))
            {
                int s = i;
                i += (c == '@' && _src[i + 1] == '"') ? 2 : 3;
                while (i < end)
                {
                    if (_src[i] == '"')
                    {
                        if (i + 1 < end && _src[i + 1] == '"') { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                outSb.Append(_src, s, i - s);
                jsxAllowed = false;
                continue;
            }

            // C# interpolated string $"..."
            if (c == '$' && i + 1 < end && _src[i + 1] == '"')
            {
                int s = i;
                i += 2;
                int interpDepth = 0;
                while (i < end)
                {
                    char cc = _src[i++];
                    if (cc == '\\' && i < end) { i++; continue; }
                    if (cc == '{')
                    {
                        if (i < end && _src[i] == '{') { i++; continue; }
                        interpDepth++;
                    }
                    else if (cc == '}')
                    {
                        if (interpDepth > 0) interpDepth--;
                    }
                    else if (cc == '"' && interpDepth == 0)
                    {
                        break;
                    }
                }
                outSb.Append(_src, s, i - s);
                jsxAllowed = false;
                continue;
            }

            // Regular string or char literal
            if (c is '"' or '\'')
            {
                int s = i++;
                while (i < end)
                {
                    char cc = _src[i++];
                    if (cc == '\\' && i < end) { i++; continue; }
                    if (cc == c) break;
                }
                outSb.Append(_src, s, i - s);
                jsxAllowed = false;
                continue;
            }

            if (stopAtBrace)
            {
                if (c == '{') braceDepth++;
                else if (c == '}')
                {
                    if (braceDepth == 0) break;
                    braceDepth--;
                }
            }

            if (c == '<' && jsxAllowed && LooksLikeJsx(i, end))
            {
                var node = ParseJsxElement(i, end, out int nextPos);
                int idx = _nodes.Count;
                _nodes.Add(node);
                outSb.Append("__lyn_jsx__(").Append(idx).Append(')');
                // Preserve exact line count so code after multi-line JSX stays on its original line
                for (int k = i; k < nextPos; k++)
                    if (_src[k] == '\n') outSb.Append('\n');
                i = nextPos;
                jsxAllowed = false;
                continue;
            }

            if (i + 1 < end)
            {
                string two = _src.Substring(i, 2);
                if (two is "=>" or "&&" or "||" or "==" or "!=" or "??")
                {
                    outSb.Append(two);
                    i += 2;
                    jsxAllowed = true;
                    continue;
                }
            }

            if (IsIdentStart(c))
            {
                int s = i++;
                while (i < end && IsIdentPart(_src[i])) i++;
                string word = _src.Substring(s, i - s);
                outSb.Append(word);
                jsxAllowed = ExprPrevKeywords.Contains(word);
                continue;
            }

            if (char.IsDigit(c))
            {
                int s = i++;
                while (i < end && (char.IsDigit(_src[i]) || _src[i] == '.' || _src[i] == '_')) i++;
                outSb.Append(_src, s, i - s);
                jsxAllowed = false;
                continue;
            }

            outSb.Append(c);
            i++;
            jsxAllowed = c is '(' or ',' or '=' or '?' or ':' or '{' or '[' or ';' or '!';
        }

        return outSb.ToString();
    }

    private bool LooksLikeJsx(int pos, int end)
    {
        if (pos + 1 >= end) return false;
        char next = _src[pos + 1];
        if (next == '>') return true;
        if (!char.IsLetter(next)) return false;
        int j = pos + 1;
        while (j < end && (char.IsLetterOrDigit(_src[j]) || _src[j] is '-' or '_')) j++;
        if (j >= end) return false;
        char after = _src[j];
        return after is '>' or '/' or ' ' or '\t' or '\r' or '\n';
    }

    private JsxNode ParseJsxElement(int pos, int end, out int nextOut)
    {
        int startLine = LineAt(pos);
        int i = pos + 1;

        // Fragment <>...</>
        if (i < end && _src[i] == '>')
        {
            i++;
            var fChildren = new List<JsxNode>();
            i = ParseChildren(i, end, "", fChildren, startLine);
            nextOut = i;
            return new JsxFragment(fChildren, startLine);
        }

        int nameStart = i;
        while (i < end && (char.IsLetterOrDigit(_src[i]) || _src[i] is '-' or '_' or ':')) i++;
        string tag = _src.Substring(nameStart, i - nameStart);
        if (tag.Length == 0)
            throw new LynErrors.CompileError("Expected JSX tag name", _file, startLine, 1);

        bool isComp = char.IsUpper(tag[0]);
        var attrs = new List<JsxAttr>();
        bool selfClosing = false;

        while (i < end)
        {
            while (i < end && char.IsWhiteSpace(_src[i])) i++;
            if (i >= end)
                throw new LynErrors.CompileError($"Unclosed JSX opening tag <{tag}>", _file, startLine, 1);

            if (_src[i] == '/' && i + 1 < end && _src[i + 1] == '>')
            {
                selfClosing = true;
                i += 2;
                break;
            }
            if (_src[i] == '>')
            {
                i++;
                break;
            }

            int aStart = i;
            while (i < end && (char.IsLetterOrDigit(_src[i]) || _src[i] is '-' or '_' or ':')) i++;
            string aName = _src.Substring(aStart, i - aStart);
            if (aName.Length == 0)
                throw new LynErrors.CompileError($"Invalid JSX attribute in <{tag}>", _file, LineAt(i), 1);

            while (i < end && char.IsWhiteSpace(_src[i])) i++;
            if (i < end && _src[i] == '=')
            {
                i++;
                while (i < end && char.IsWhiteSpace(_src[i])) i++;
                if (i >= end)
                    throw new LynErrors.CompileError($"Expected attribute value for {aName}", _file, LineAt(i), 1);

                char vc = _src[i];
                if (vc is '"' or '\'')
                {
                    int vs = ++i;
                    while (i < end && _src[i] != vc)
                    {
                        if (_src[i] == '\\' && i + 1 < end) i += 2;
                        else i++;
                    }
                    string val = _src.Substring(vs, i - vs);
                    if (i < end) i++;
                    attrs.Add(new JsxAttr(aName, "string", val, LineAt(aStart)));
                }
                else if (vc == '{')
                {
                    int exprEnd = FindMatchingBrace(i, end);
                    if (exprEnd < 0)
                        throw new LynErrors.CompileError($"Unclosed '{{' in attribute {aName}", _file, LineAt(i), 1);
                    string inner = ScanCSharp(i + 1, exprEnd, false).Trim();
                    attrs.Add(new JsxAttr(aName, "expr", inner, CodeLine(i + 1, exprEnd)));
                    i = exprEnd + 1;
                }
                else
                {
                    throw new LynErrors.CompileError($"Expected quoted string or {{expr}} for attribute {aName}", _file, LineAt(i), 1);
                }
            }
            else
            {
                attrs.Add(new JsxAttr(aName, "bool", "true", LineAt(aStart)));
            }
        }

        var children = new List<JsxNode>();
        if (!selfClosing)
        {
            i = ParseChildren(i, end, tag, children, startLine);
        }
        nextOut = i;
        return isComp
            ? new JsxComponent(tag, attrs, children, startLine)
            : new JsxElement(tag, attrs, children, startLine);
    }

    private int ParseChildren(int pos, int end, string expectedTag, List<JsxNode> children, int openLine)
    {
        int i = pos;
        var textBuf = new StringBuilder();

        while (i < end)
        {
            char c = _src[i];
            if (c == '<')
            {
                FlushText(textBuf, children, LineAt(i));
                if (i + 1 < end && _src[i + 1] == '/')
                {
                    int cs = i + 2;
                    int ce = cs;
                    while (ce < end && _src[ce] != '>') ce++;
                    if (ce >= end)
                        throw new LynErrors.CompileError($"Unclosed closing tag </{expectedTag}>", _file, LineAt(i), 1);
                    string closeTag = _src.Substring(cs, ce - cs).Trim();
                    if (!closeTag.Equals(expectedTag, StringComparison.Ordinal))
                        throw new LynErrors.CompileError($"Mismatched closing tag </{closeTag}>; expected </{expectedTag}>", _file, LineAt(i), 1);
                    return ce + 1;
                }
                children.Add(ParseJsxElement(i, end, out int nextPos));
                i = nextPos;
                continue;
            }
            if (c == '{')
            {
                FlushText(textBuf, children, LineAt(i));
                int exprLine = LineAt(i);
                int exprEnd = FindMatchingBrace(i, end);
                if (exprEnd < 0)
                    throw new LynErrors.CompileError("Unclosed '{' in JSX expression", _file, exprLine, 1);
                string inner = ScanCSharp(i + 1, exprEnd, false).Trim();
                // {/* a note */} shows nothing: only a comment isn't a value
                if (CSharpToJs.StripComments(inner).Trim().Length > 0)
                {
                    children.Add(new JsxExpr(inner, CodeLine(i + 1, exprEnd)));
                }
                i = exprEnd + 1;
                continue;
            }
            textBuf.Append(c);
            i++;
        }

        throw new LynErrors.CompileError($"Unclosed JSX tag <{expectedTag}>", _file, openLine, 1);
    }

    private static void FlushText(StringBuilder buf, List<JsxNode> children, int line)
    {
        if (buf.Length == 0) return;
        string raw = buf.ToString();
        buf.Clear();
        if (raw.Contains('\n') && string.IsNullOrWhiteSpace(raw)) return;
        string norm = CollapseNewlineWsRe.Replace(raw, " ");
        if (norm.Length > 0) children.Add(new JsxText(norm, line));
    }

    public int FindMatchingBrace(int openPos, int end)
    {
        int depth = 0;
        int i = openPos;
        while (i < end)
        {
            char c = _src[i];
            if (c == '/' && i + 1 < end && _src[i + 1] == '/')
            {
                while (i < end && _src[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < end && _src[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < end && !(_src[i] == '*' && _src[i + 1] == '/')) i++;
                i += 2;
                continue;
            }
            if (c == '@' && i + 1 < end && _src[i + 1] == '"')
            {
                i += 2;
                while (i < end)
                {
                    if (_src[i] == '"')
                    {
                        if (i + 1 < end && _src[i + 1] == '"') { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                continue;
            }
            if (c == '$' && i + 1 < end && _src[i + 1] == '"')
            {
                i += 2;
                int interp = 0;
                while (i < end)
                {
                    char cc = _src[i++];
                    if (cc == '\\' && i < end) { i++; continue; }
                    if (cc == '{') { if (i < end && _src[i] == '{') i++; else interp++; }
                    else if (cc == '}' && interp > 0) interp--;
                    else if (cc == '"' && interp == 0) break;
                }
                continue;
            }
            if (c is '"' or '\'')
            {
                i++;
                while (i < end)
                {
                    char cc = _src[i++];
                    if (cc == '\\' && i < end) { i++; continue; }
                    if (cc == c) break;
                }
                continue;
            }
            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
            i++;
        }
        return -1;
    }

    private static bool IsIdentStart(char c) => char.IsLetter(c) || c == '_';
    private static bool IsIdentPart(char c) => char.IsLetterOrDigit(c) || c == '_';
}
