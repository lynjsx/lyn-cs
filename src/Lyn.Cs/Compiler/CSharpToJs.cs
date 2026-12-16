using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Lyn.Json;

namespace Lyn.Compiler;

/// <summary>
/// Compiles C# reactive expressions, => lambdas, $"..." interpolated strings, event handlers,
/// and inline JSX vnodes into minimal ES2020 JavaScript backed by tree-shaken __pe.cs.* helpers.
/// </summary>
public sealed class CSharpToJs
{
    public sealed class UnsupportedCodeException : Exception
    {
        public string Needle { get; }
        public UnsupportedCodeException(string message, string needle) : base(message) => Needle = needle;
    }

    public sealed record HandlerOut(string Code, bool IsAsync);

    private static readonly HashSet<string> CsFuncs = new(StringComparer.Ordinal)
    {
        "truthy", "str", "num", "toInt", "toDouble", "ceilDiv", "eq", "ne", "get", "size", "len", "isEmpty",
        "upper", "lower", "trim", "contains", "startsWith", "endsWith", "replace", "substring", "join", "split",
        "map", "filter", "find", "any", "all", "count", "sort", "sortBy", "reverse", "concat",
        "keys", "values", "min", "max", "sum", "abs", "round", "floor", "ceil", "formatNumber",
        "range", "slice", "unique", "flatten", "chunk", "withKey", "without", "fieldErrors",
        "zIndex", "zIndexNext", "zIndexRelease", "is_allowed", "isAllowed"
    };

    private static readonly Dictionary<string, string> HtmlEntities = new(StringComparer.Ordinal)
    {
        ["amp"] = "&", ["lt"] = "<", ["gt"] = ">", ["quot"] = "\"", ["apos"] = "'",
        ["nbsp"] = "\u00A0", ["rarr"] = "\u2192", ["larr"] = "\u2190",
        ["times"] = "\u00D7", ["mdash"] = "\u2014", ["ndash"] = "\u2013", ["hellip"] = "\u2026", ["middot"] = "\u00B7"
    };

    private static readonly HashSet<string> NewList = new(StringComparer.Ordinal) { "List", "ArrayList", "LinkedList" };
    private static readonly HashSet<string> NewSet = new(StringComparer.Ordinal) { "HashSet", "SortedSet" };
    private static readonly HashSet<string> NewMap = new(StringComparer.Ordinal) { "Dictionary", "Dict", "SortedDictionary", "ConcurrentDictionary" };
    private static readonly HashSet<string> NewBrowser = new(StringComparer.Ordinal)
    {
        "Date", "URL", "URLSearchParams", "RegExp", "Set", "Map", "WeakMap", "WeakSet", "Promise", "FormData",
        "Blob", "File", "FileReader", "Image", "AbortController", "Headers", "Request", "Response", "TextEncoder",
        "TextDecoder", "Intl.NumberFormat", "Intl.DateTimeFormat", "CustomEvent", "Event", "IntersectionObserver",
        "ResizeObserver", "MutationObserver", "BroadcastChannel", "Worker", "WebSocket", "EventSource", "Audio"
    };

    private static readonly HashSet<string> CallSlots = new(StringComparer.Ordinal) { "data", "status", "error", "loading", "progress" };
    private static readonly Regex JsxWholeRe = new(@"\A__lyn_jsx__\((\d+)\)\z", RegexOptions.Compiled);
    private static readonly Regex LocalDeclRe = new(
        @"\A(?:var|string\??|int\??|long\??|double\??|decimal\??|bool\??|object\??|Dict\??|List<[^>]+>\??|Dictionary<[^>]+>\??)\s+([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.+)\z",
        RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex AssignTargetRe = new(@"\A[A-Za-z_$][A-Za-z0-9_$]*(?:\.[A-Za-z_$][A-Za-z0-9_$]*|\[(?:[^\[\]]|\[[^\[\]]*\])*\])*\z", RegexOptions.Compiled); // m["a"][ids[0]]
    private static readonly Regex EventAttrRe = new(@"\Aon[A-Z].*\z", RegexOptions.Compiled);

    private static readonly Regex GenericCastRe = new(@"\A[A-Za-z_][A-Za-z0-9_.]*<[A-Za-z0-9_.<>,\s\?\[\]]+>\??(?:\[\])?\z", RegexOptions.Compiled);
    private static readonly HashSet<string> SimpleCastTypes = new(StringComparer.Ordinal)
    {
        "int", "long", "short", "byte", "sbyte", "uint", "ulong", "ushort",
        "double", "float", "decimal", "string", "bool", "char", "object",
        "Dict", "LynNode", "DateTime", "Guid"
    };
    private static readonly HashSet<string> UnaryPrefixKeywords = new(StringComparer.Ordinal)
    {
        "return", "throw", "case", "await", "else", "typeof", "in", "of", "new", "yield", "delete", "void"
    };

    private readonly List<JsxNode> _jsxNodes;
    private readonly HashSet<string> _stateVars;
    private readonly Dictionary<string, string> _derivedVars;
    private readonly HashSet<string> _propVars;
    private readonly Dictionary<string, int> _callVars;
    private readonly HashSet<string> _serverFns;
    private readonly HashSet<string> _locals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _localRename = new(StringComparer.Ordinal);
    private int _renameSeq;
    private readonly HashSet<string> _derivedActive = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedCs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedModules = new(StringComparer.Ordinal);
    private bool _needsAsync;

    public CSharpToJs(
        List<JsxNode> jsxNodes,
        HashSet<string> stateVars,
        Dictionary<string, string> derivedVars,
        HashSet<string> propVars,
        Dictionary<string, int> callVars,
        HashSet<string> serverFns)
    {
        _jsxNodes = jsxNodes;
        _stateVars = stateVars;
        _derivedVars = derivedVars;
        _propVars = propVars;
        _callVars = callVars;
        _serverFns = serverFns;
    }

    public HashSet<string> UsedCs => _usedCs;
    public HashSet<string> UsedModules => _usedModules;

    private string? EmitNew(string type, List<string> args)
    {
        int dot = type.LastIndexOf('.');
        string simple = dot >= 0 ? type[(dot + 1)..] : type;
        string? first = args.Count == 0 ? null : EmitExpr(args[0]);
        if (NewList.Contains(simple)) return first is null ? "[]" : $"Array.from(({first}) || [])";
        if (NewSet.Contains(simple)) return first is null ? "[]" : $"Array.from(new Set(Array.from(({first}) || [])))";
        if (NewMap.Contains(simple))
        {
            if (first is null) return "({})";
            // A copy keeps the keys in the source's order: {...m} would list "10" and "2" first
            _usedCs.Add("copyMap");
            return $"__pe.cs.copyMap({first})";
        }
        if (simple.EndsWith("Exception", StringComparison.Ordinal) || simple.EndsWith("Error", StringComparison.Ordinal))
        {
            if (first is null) return "new Error()";
            _usedCs.Add("str");
            return $"new Error(__pe.cs.str({first}))";
        }
        if (NewBrowser.Contains(type) || (NewBrowser.Contains(simple) && type == simple))
        {
            var jsArgs = args.Select(EmitExpr);
            return $"new {type}({string.Join(", ", jsArgs)})";
        }
        return null;
    }

    public HandlerOut EmitHandler(string? rawCode, string defaultParam)
    {
        string code = (rawCode ?? "").Trim();
        bool prevAsync = _needsAsync;
        _needsAsync = false;

        string paramName = defaultParam;
        string bodyRaw = code;
        int arrow = FindLambdaArrow(code);
        if (arrow >= 0)
        {
            string lhs = code[..arrow].Trim();
            string rhs = code[(arrow + 2)..].Trim();
            if (lhs.StartsWith("async ", StringComparison.Ordinal)) lhs = lhs[6..].Trim();
            if (lhs.StartsWith('(') && lhs.EndsWith(')')) lhs = lhs[1..^1].Trim();
            if (lhs.Length > 0)
            {
                int sp = lhs.LastIndexOf(' ');
                paramName = sp >= 0 ? lhs[(sp + 1)..].Trim() : lhs;
            }
            bodyRaw = rhs;
        }

        var saved = new HashSet<string>(_locals, StringComparer.Ordinal);
        var savedRenames = new Dictionary<string, string>(_localRename, StringComparer.Ordinal);
        _locals.Add(paramName);
        _localRename.Remove(paramName);
        string bodyJs;
        if (bodyRaw.StartsWith('{') && bodyRaw.EndsWith('}'))
        {
            bodyJs = EmitBlockBody(bodyRaw[1..^1], defaultParam == "el");
        }
        else
        {
            string exprJs = EmitExpr(bodyRaw);
            bodyJs = defaultParam == "el" ? $"return {exprJs};" : $"{exprJs};";
        }
        _locals.Clear();
        foreach (var l in saved) _locals.Add(l);
        _localRename.Clear();
        foreach (var kv in savedRenames) _localRename[kv.Key] = kv.Value;

        bool wasAsync = _needsAsync;
        _needsAsync = prevAsync || wasAsync;
        string prefix = wasAsync ? "async " : "";
        return new HandlerOut($"{prefix}(s, p, {paramName}) => {{ {bodyJs} }}", wasAsync);
    }

    public string EmitBlockBody(string raw, bool returnLast)
    {
        var stmts = Analyzer.SplitTopStatements(raw);
        if (stmts.Count == 0) return "";
        var outSb = new StringBuilder();
        for (int i = 0; i < stmts.Count; i++)
        {
            if (i > 0) outSb.Append(' ');
            outSb.Append(EmitStmt(stmts[i], returnLast && i == stmts.Count - 1));
        }
        return outSb.ToString();
    }

    private string EmitStmt(string raw, bool asReturn)
    {
        string st = raw.Trim();
        if (st.EndsWith(';')) st = st[..^1].Trim();
        if (st.Length == 0) return "";

        if (st == "return") return "return;";
        if (st.StartsWith("return ", StringComparison.Ordinal) || st.StartsWith("return(", StringComparison.Ordinal))
            return $"return {EmitExpr(st[6..].Trim())};";

        if (st.StartsWith("if", StringComparison.Ordinal) && st[2..].TrimStart().StartsWith('('))
            return EmitIfChain(st, asReturn);

        if (st.StartsWith("try", StringComparison.Ordinal) && st[3..].TrimStart().StartsWith('{'))
            return EmitTryCatch(st);

        var vm = LocalDeclRe.Match(st);
        if (vm.Success)
        {
            string vn = vm.Groups[1].Value;
            string valJs = EmitExpr(vm.Groups[2].Value);
            _locals.Add(vn);
            return asReturn ? $"let {vn} = {valJs}; return {vn};" : $"let {vn} = {valJs};";
        }

        string exprJs = EmitExpr(st);
        return asReturn ? $"return {exprJs};" : $"{exprJs};";
    }

    private string EmitIfChain(string st, bool asReturn)
    {
        var outSb = new StringBuilder();
        int pos = 0, len = st.Length;
        while (pos < len)
        {
            pos = Analyzer.SkipWsAndComments(st, pos);
            if (pos >= len) break;
            string rest = st[pos..];
            if (rest.StartsWith("else if", StringComparison.Ordinal))
            {
                int pOpen = st.IndexOf('(', pos + 7);
                string cond = Analyzer.ReadParens(st, pOpen, out int pEnd);
                int bStart = Analyzer.SkipWsAndComments(st, pEnd);
                int bEnd = Analyzer.FindMatchingBrace(st, bStart);
                _usedCs.Add("truthy");
                outSb.Append($" else if (__pe.cs.truthy({EmitExpr(cond)})) {{ {EmitBlockBody(st.Substring(bStart + 1, bEnd - bStart - 1), asReturn)} }}");
                pos = bEnd + 1;
            }
            else if (rest.StartsWith("if", StringComparison.Ordinal))
            {
                int pOpen = st.IndexOf('(', pos + 2);
                string cond = Analyzer.ReadParens(st, pOpen, out int pEnd);
                int bStart = Analyzer.SkipWsAndComments(st, pEnd);
                _usedCs.Add("truthy");
                if (bStart < len && st[bStart] == '{')
                {
                    int bEnd = Analyzer.FindMatchingBrace(st, bStart);
                    outSb.Append($"if (__pe.cs.truthy({EmitExpr(cond)})) {{ {EmitBlockBody(st.Substring(bStart + 1, bEnd - bStart - 1), asReturn)} }}");
                    pos = bEnd + 1;
                }
                else
                {
                    outSb.Append($"if (__pe.cs.truthy({EmitExpr(cond)})) {{ {EmitStmt(st[bStart..], asReturn)} }}");
                    break;
                }
            }
            else if (rest.StartsWith("else", StringComparison.Ordinal))
            {
                int bStart = Analyzer.SkipWsAndComments(st, pos + 4);
                int bEnd = Analyzer.FindMatchingBrace(st, bStart);
                outSb.Append($" else {{ {EmitBlockBody(st.Substring(bStart + 1, bEnd - bStart - 1), asReturn)} }}");
                pos = bEnd + 1;
            }
            else break;
        }
        return outSb.ToString();
    }

    private string EmitTryCatch(string st)
    {
        int bStart = st.IndexOf('{');
        int bEnd = Analyzer.FindMatchingBrace(st, bStart);
        string tryJs = EmitBlockBody(st.Substring(bStart + 1, bEnd - bStart - 1), false);
        int cur = Analyzer.SkipWsAndComments(st, bEnd + 1);
        if (cur < st.Length && st[cur..].StartsWith("catch", StringComparison.Ordinal))
        {
            string errVar = "__err";
            int afterCatch = Analyzer.SkipWsAndComments(st, cur + 5);
            if (afterCatch < st.Length && st[afterCatch] == '(')
            {
                string catchSpec = Analyzer.ReadParens(st, afterCatch, out int pEnd).Trim();
                int sp = catchSpec.LastIndexOf(' ');
                if (sp >= 0) errVar = catchSpec[(sp + 1)..].Trim();
                else if (catchSpec.Length > 0 && !catchSpec.Contains('.')) errVar = catchSpec;
                afterCatch = Analyzer.SkipWsAndComments(st, pEnd);
            }
            int cbEnd = Analyzer.FindMatchingBrace(st, afterCatch);
            var saved = new HashSet<string>(_locals, StringComparer.Ordinal);
            _locals.Add(errVar);
            string catchJs = EmitBlockBody(st.Substring(afterCatch + 1, cbEnd - afterCatch - 1), false);
            _locals.Clear();
            foreach (var l in saved) _locals.Add(l);
            return $"try {{ {tryJs} }} catch ({errVar}) {{ {catchJs} }}";
        }
        return $"try {{ {tryJs} }} catch (__err) {{}}";
    }

    public string EmitExpr(string? raw)
    {
        string code = (raw ?? "").Trim();
        if (code.Length == 0) return "null";

        while (code.StartsWith('(') && code.EndsWith(')') && IsBalancedParens(code[1..^1]))
            code = code[1..^1].Trim();

        var jm = JsxWholeRe.Match(code);
        if (jm.Success)
            return EmitJsxVnode(_jsxNodes[int.Parse(jm.Groups[1].Value)]);

        int asg = FindTopLevelAssignment(code);
        if (asg >= 0)
        {
            int opStart = asg > 0 && "+-*/%".Contains(code[asg - 1]) ? asg - 1 : asg;
            string lhs = code[..opStart].Trim();
            if (AssignTargetRe.IsMatch(lhs))
            {
                string op = code.Substring(opStart, asg - opStart + 1);
                if (op == "=" && lhs.EndsWith(']'))
                {
                    // m[k] = v: a map keeps its keys in the order they were added, as a Dictionary does (a JS
                    // object lists "10" and "2" before the others)
                    int open = lhs.Length - 1; // the '[' of the last index, past any inside it (m[ids[0]])
                    for (int depth = 0; open >= 0; open--)
                    {
                        if (lhs[open] == ']') depth++;
                        else if (lhs[open] == '[' && --depth == 0) break;
                    }
                    _usedCs.Add("put");
                    return $"__pe.cs.put({TranspileTokens(lhs[..open])}, {EmitExpr(lhs[(open + 1)..^1])}, {EmitExpr(code[(asg + 1)..])})";
                }
                return $"{TranspileTokens(lhs)} {op} {EmitExpr(code[(asg + 1)..])}";
            }
        }

        int arrow = FindLambdaArrow(code);
        if (arrow >= 0) return EmitLambdaExpr(code, arrow);

        var tern = SplitTernary(code);
        if (tern is not null)
        {
            _usedCs.Add("truthy");
            return $"(__pe.cs.truthy({EmitExpr(tern[0])}) ? ({EmitExpr(tern[1])}) : ({EmitExpr(tern[2])}))";
        }

        return TranspileTokens(code);
    }

    private string EmitLambdaExpr(string code, int arrow)
    {
        string lhs = code[..arrow].Trim();
        string rhs = code[(arrow + 2)..].Trim();
        if (lhs.StartsWith("async ", StringComparison.Ordinal)) lhs = lhs[6..].Trim();
        if (lhs.StartsWith('(') && lhs.EndsWith(')')) lhs = lhs[1..^1].Trim();

        var parameters = new List<string>();
        if (lhs.Length > 0)
        {
            foreach (string p in lhs.Split(','))
            {
                string t = p.Trim();
                int sp = t.LastIndexOf(' ');
                parameters.Add(sp >= 0 ? t[(sp + 1)..].Trim() : t);
            }
        }

        var saved = new HashSet<string>(_locals, StringComparer.Ordinal);
        var savedRenames = new Dictionary<string, string>(_localRename, StringComparer.Ordinal);
        var jsParams = new List<string>(parameters.Count);
        foreach (var prm in parameters)
        {
            _locals.Add(prm);
            if (prm is "s" or "p")
            {
                string renamed = $"_l_{prm}{++_renameSeq}";
                _localRename[prm] = renamed;
                jsParams.Add(renamed);
            }
            else
            {
                _localRename.Remove(prm);
                jsParams.Add(prm);
            }
        }
        string bodyJs = rhs.StartsWith('{') && rhs.EndsWith('}')
            ? $"{{ {EmitBlockBody(rhs[1..^1], true)} }}"
            : $"({EmitExpr(rhs)})";
        _locals.Clear();
        foreach (var l in saved) _locals.Add(l);
        _localRename.Clear();
        foreach (var kv in savedRenames) _localRename[kv.Key] = kv.Value;
        return $"({string.Join(", ", jsParams)}) => {bodyJs}";
    }

    private string TranspileInterpolatedString(string raw)
    {
        // raw starts with $" and ends with "
        string inner = raw.Substring(2, raw.Length - 3);
        var sb = new StringBuilder("`");
        int i = 0, len = inner.Length;
        while (i < len)
        {
            char c = inner[i];
            if (c == '\\' && i + 1 < len)
            {
                sb.Append(c).Append(inner[i + 1]);
                i += 2;
                continue;
            }
            if (c == '`') { sb.Append("\\`"); i++; continue; }
            if (c == '$') { sb.Append("\\$"); i++; continue; }
            if (c == '{')
            {
                if (i + 1 < len && inner[i + 1] == '{') { sb.Append('{'); i += 2; continue; }
                int depth = 1;
                int start = i + 1;
                int j = start;
                while (j < len && depth > 0)
                {
                    if (inner[j] == '{') depth++;
                    else if (inner[j] == '}') depth--;
                    if (depth > 0) j++;
                }
                string expr = inner.Substring(start, j - start).Trim();
                // As C# writes the value: null is "", true "True" (a template literal writes "null" and "true")
                _usedCs.Add("str");
                sb.Append("${__pe.cs.str(").Append(EmitExpr(expr)).Append(")}");
                i = j + 1;
                continue;
            }
            if (c == '}' && i + 1 < len && inner[i + 1] == '}') { sb.Append('}'); i += 2; continue; }
            sb.Append(c);
            i++;
        }
        sb.Append('`');
        return sb.ToString();
    }

    private string TranspileTokens(string code)
    {
        var outSb = new StringBuilder();
        int len = code.Length, i = 0;

        while (i < len)
        {
            char c = code[i];
            if (char.IsWhiteSpace(c)) { outSb.Append(c); i++; continue; }

            if (code.AsSpan(i).StartsWith("__lyn_jsx__("))
            {
                int close = code.IndexOf(')', i + 12);
                int idx = int.Parse(code.Substring(i + 12, close - i - 12));
                outSb.Append(EmitJsxVnode(_jsxNodes[idx]));
                i = close + 1;
                continue;
            }

            // C# interpolated string $"..."
            if (c == '$' && i + 1 < len && code[i + 1] == '"')
            {
                int s = i;
                Analyzer.SkipString(code, ref i);
                outSb.Append(TranspileInterpolatedString(code.Substring(s, i - s)));
                continue;
            }

            // Verbatim string @"..."
            if (c == '@' && i + 1 < len && code[i + 1] == '"')
            {
                int s = i;
                Analyzer.SkipString(code, ref i);
                string lit = code.Substring(s + 2, i - s - 3).Replace("\"\"", "\"");
                outSb.Append(LynJson.Quote(lit));
                continue;
            }

            if (c is '"' or '\'')
            {
                int s = i;
                Analyzer.SkipString(code, ref i);
                outSb.Append(code, s, i - s);
                continue;
            }

            if (c == '(')
            {
                string inner = Analyzer.ReadParens(code, i, out int pEnd);
                if (IsCSharpCast(inner, code, pEnd))
                {
                    i = pEnd;
                    continue;
                }
                outSb.Append('(').Append(EmitExpr(inner)).Append(')');
                i = pEnd;
                continue;
            }

            if (char.IsDigit(c))
            {
                int s = i++;
                while (i < len && (char.IsDigit(code[i]) || code[i] == '.')) i++;
                // strip C# numeric suffixes like m, d, f, L
                if (i < len && code[i] is 'm' or 'M' or 'd' or 'D' or 'f' or 'F' or 'l' or 'L')
                {
                    outSb.Append(code, s, i - s);
                    i++;
                }
                else
                {
                    outSb.Append(code, s, i - s);
                }
                continue;
            }

            if (char.IsLetter(c) || c == '_')
            {
                int s = i++;
                while (i < len && (char.IsLetterOrDigit(code[i]) || code[i] == '_')) i++;
                string word = code.Substring(s, i - s);

                // `is null` / `is not null`
                if (word == "is")
                {
                    int j = Analyzer.SkipWsAndComments(code, i);
                    if (code.AsSpan(j).StartsWith("not null") && (j + 8 >= len || !char.IsLetterOrDigit(code[j + 8])))
                    {
                        outSb.Append("!== null");
                        i = j + 8;
                        continue;
                    }
                    if (code.AsSpan(j).StartsWith("null") && (j + 4 >= len || !char.IsLetterOrDigit(code[j + 4])))
                    {
                        outSb.Append("=== null");
                        i = j + 4;
                        continue;
                    }
                }

                // `new Type<...>(...)`
                if (word == "new" && i < len && char.IsWhiteSpace(code[i]))
                {
                    int j = i;
                    while (j < len && char.IsWhiteSpace(code[j])) j++;
                    int ts = j;
                    while (j < len && (char.IsLetterOrDigit(code[j]) || code[j] is '_' or '.')) j++;
                    string type = code.Substring(ts, j - ts);
                    int afterType = j;
                    while (j < len && char.IsWhiteSpace(code[j])) j++;
                    if (j < len && code[j] == '<')
                    {
                        int depth = 0;
                        for (; j < len; j++)
                        {
                            if (code[j] == '<') depth++;
                            else if (code[j] == '>' && --depth == 0) { j++; break; }
                        }
                        while (j < len && char.IsWhiteSpace(code[j])) j++;
                    }
                    if (type.Length > 0 && j < len && code[j] == '(')
                    {
                        var args = Analyzer.SplitArgs(Analyzer.ReadParens(code, j, out int pEnd));
                        string? js = EmitNew(type, args);
                        if (js is not null)
                        {
                            outSb.Append(js);
                            i = pEnd;
                            continue;
                        }
                        throw new UnsupportedCodeException(
                            $"`new {type}(...)` cannot run in the browser. In event handlers and other browser code, use list(...) / dict(...) and helpers in docs/browser-stdlib.md, or move this code into a server function.",
                            "new " + type);
                    }
                    outSb.Append(code, s, afterType - s);
                    i = afterType;
                    continue;
                }

                // `list(...)` / `listOf(...)` -> `[...]`
                if ((word == "list" || word == "listOf") && i < len && code[i] == '(')
                {
                    string inner = Analyzer.ReadParens(code, i, out int pEnd);
                    var elems = Analyzer.SplitArgs(inner).Select(EmitExpr);
                    outSb.Append('[').Append(string.Join(", ", elems)).Append(']');
                    i = pEnd;
                    continue;
                }

                // `dict(k1, v1, ...)` / `mapOf(k1, v1, ...)` / `stringMap(...)` -> `({"k1": v1, ...})`, or
                // `__pe.cs.dict(k1, v1, ...)` when a literal can't keep the keys and their order
                if ((word == "dict" || word == "mapOf" || word == "stringMap") && i < len && code[i] == '(')
                {
                    string inner = Analyzer.ReadParens(code, i, out int pEnd);
                    outSb.Append(EmitDict(Analyzer.SplitArgs(inner)));
                    i = pEnd;
                    continue;
                }

                // `Permissions.Allowed(k)` -> `__pe.cs.is_allowed(k)`
                if (word == "Permissions" && code.AsSpan(i).StartsWith(".Allowed("))
                {
                    _usedCs.Add("is_allowed");
                    var args = Analyzer.SplitArgs(Analyzer.ReadParens(code, i + 8, out int pEnd));
                    string kJs = args.Count == 0 ? "\"\"" : EmitExpr(args[0]);
                    outSb.Append($"__pe.cs.is_allowed({kJs})");
                    i = pEnd;
                    continue;
                }

                // `Math.Max/Min/Floor/Ceiling/Round/Abs` -> JS `Math.*`
                if (word == "Math" && i < len && code[i] == '.')
                {
                    int ms = i + 1, me = ms;
                    while (me < len && char.IsLetter(code[me])) me++;
                    string mName = code.Substring(ms, me - ms);
                    string? jsMath = mName switch
                    {
                        "Max" or "max" => "max",
                        "Min" or "min" => "min",
                        "Floor" or "floor" => "floor",
                        "Ceiling" or "ceil" => "ceil",
                        "Round" or "round" => "round",
                        "Abs" or "abs" => "abs",
                        "Pow" or "pow" => "pow",
                        "Sqrt" or "sqrt" => "sqrt",
                        "Truncate" or "trunc" => "trunc",
                        _ => null
                    };
                    if (jsMath is not null && me < len && code[me] == '(')
                    {
                        var args = Analyzer.SplitArgs(Analyzer.ReadParens(code, me, out int pEnd)).Select(EmitExpr);
                        outSb.Append($"Math.{jsMath}({string.Join(", ", args)})");
                        i = pEnd;
                        continue;
                    }
                }

                // `Page.path` / `Page.title(...)` / `Page.head(...)` / `Page.redirect(...)`
                if (word == "Page" && i < len && code[i] == '.')
                {
                    if (code.AsSpan(i).StartsWith(".path") || code.AsSpan(i).StartsWith(".Path"))
                    {
                        _usedModules.Add("nav");
                        outSb.Append("location.pathname");
                        i += 5;
                        if (code.AsSpan(i).StartsWith("()")) i += 2;
                        continue;
                    }
                    bool matched = false;
                    foreach (string pm in new[] { "title", "Title", "head", "Head", "redirect", "Redirect" })
                    {
                        if (code.AsSpan(i).StartsWith("." + pm + "("))
                        {
                            string aJs = EmitExpr(Analyzer.ReadParens(code, i + 1 + pm.Length, out int pEnd));
                            string low = pm.ToLowerInvariant();
                            if (low == "title") outSb.Append($"(document.title = {aJs})");
                            else if (low == "head") outSb.Append($"__lyn.head({aJs})");
                            else { _usedModules.Add("nav"); outSb.Append($"__lyn.navigate({aJs}, {{ replace: true }})"); }
                            i = pEnd;
                            matched = true;
                            break;
                        }
                    }
                    if (matched) continue;
                }

                // `navigate(url, dict("shallow", true))`
                if (word == "navigate" && i < len && code[i] == '(')
                {
                    _usedModules.Add("nav");
                    var args = Analyzer.SplitArgs(Analyzer.ReadParens(code, i, out int pEnd));
                    string urlJs = args.Count == 0 ? "\"\"" : EmitExpr(args[0]);
                    string optsJs = args.Count > 1 ? EmitExpr(args[1]) : "{}";
                    outSb.Append($"__lyn.navigate({urlJs}, {optsJs})");
                    i = pEnd;
                    continue;
                }

                // `callVar.data` / `.status` / `.progress` / `.run(...)`
                if (_callVars.TryGetValue(word, out int callIdx) && i < len && code[i] == '.')
                {
                    if (code.AsSpan(i).StartsWith(".run(") || code.AsSpan(i).StartsWith(".Run("))
                    {
                        _usedModules.Add("call");
                        _needsAsync = true;
                        var aJs = new List<string> { callIdx.ToString(CultureInfo.InvariantCulture) };
                        string callInner = Analyzer.ReadParens(code, i + 4, out int pEnd);
                        foreach (var a in Analyzer.SplitArgs(callInner))
                            aJs.Add(EmitExpr(a));
                        outSb.Append($"await s.__call({string.Join(", ", aJs)})");
                        i = pEnd;
                        continue;
                    }
                    int ps = i + 1, pe = ps;
                    while (pe < len && (char.IsLetterOrDigit(code[pe]) || code[pe] == '_')) pe++;
                    string slot = code.Substring(ps, pe - ps).ToLowerInvariant();
                    if (CallSlots.Contains(slot))
                    {
                        outSb.Append($"s.{word}_{slot}");
                        i = pe;
                        continue;
                    }
                }

                // Function call `fn(...)`
                int wsAfter = Analyzer.SkipWsAndComments(code, i);
                if (wsAfter < len && code[wsAfter] == '(')
                {
                    string inner = Analyzer.ReadParens(code, wsAfter, out int pEnd);
                    var aJs = Analyzer.SplitArgs(inner).Select(EmitExpr).ToList();

                    if (_serverFns.Contains(word))
                    {
                        _usedModules.Add("server");
                        _needsAsync = true;
                        outSb.Append($"await __lyn.callServer({LynJson.Quote(word)}, [{string.Join(", ", aJs)}])");
                    }
                    else if (word is "isAllowed" or "is_allowed")
                    {
                        _usedCs.Add("is_allowed");
                        string kJs = aJs.Count == 0 ? "\"\"" : aJs[0];
                        outSb.Append($"__pe.cs.is_allowed({kJs})");
                    }
                    else if (CsFuncs.Contains(word))
                    {
                        _usedCs.Add(word);
                        outSb.Append($"__pe.cs.{word}({string.Join(", ", aJs)})");
                    }
                    else
                    {
                        outSb.Append($"{word}({string.Join(", ", aJs)})");
                    }
                    i = pEnd;
                    continue;
                }

                // Variable + member chain
                string varRef = ResolveVar(word);
                while (i < len && code[i] == '.')
                {
                    int ms = i + 1, me = ms;
                    while (me < len && (char.IsLetterOrDigit(code[me]) || code[me] == '_')) me++;
                    string member = code.Substring(ms, me - ms);
                    if (me < len && code[me] == '(')
                    {
                        string inner = Analyzer.ReadParens(code, me, out int pEnd);
                        var aJs = Analyzer.SplitArgs(inner).Select(EmitExpr).ToList();
                        varRef = member switch
                        {
                            "Count" or "size" when aJs.Count == 0 => Use("size", $"__pe.cs.size({varRef})"),
                            "ToUpper" or "ToUpperInvariant" when aJs.Count == 0 => Use("upper", $"__pe.cs.upper({varRef})"),
                            "ToLower" or "ToLowerInvariant" when aJs.Count == 0 => Use("lower", $"__pe.cs.lower({varRef})"),
                            "Trim" when aJs.Count == 0 => Use("trim", $"__pe.cs.trim({varRef})"),
                            "Contains" when aJs.Count == 1 => Use("contains", $"__pe.cs.contains({varRef}, {aJs[0]})"),
                            "StartsWith" when aJs.Count == 1 => Use("startsWith", $"__pe.cs.startsWith({varRef}, {aJs[0]})"),
                            "EndsWith" when aJs.Count == 1 => Use("endsWith", $"__pe.cs.endsWith({varRef}, {aJs[0]})"),
                            "Replace" when aJs.Count == 2 => Use("replace", $"__pe.cs.replace({varRef}, {aJs[0]}, {aJs[1]})"),
                            "Equals" when aJs.Count == 1 => Use("eq", $"__pe.cs.eq({varRef}, {aJs[0]})"),
                            "ToString" when aJs.Count == 0 => Use("str", $"__pe.cs.str({varRef})"),
                            _ => $"{varRef}.{member}({string.Join(", ", aJs)})"
                        };
                        i = pEnd;
                    }
                    else
                    {
                        varRef = member switch
                        {
                            "Count" or "Length" => Use("size", $"__pe.cs.size({varRef})"),
                            "Message" => $"({varRef} && {varRef}.message ? {varRef}.message : String({varRef}))",
                            _ => $"{varRef}.{member}"
                        };
                        i = me;
                    }
                }
                outSb.Append(varRef);
                continue;
            }

            if (code.AsSpan(i).StartsWith("==") && !code.AsSpan(i).StartsWith("===")) { outSb.Append("==="); i += 2; continue; }
            if (code.AsSpan(i).StartsWith("!=") && !code.AsSpan(i).StartsWith("!==")) { outSb.Append("!=="); i += 2; continue; }
            if (c == '!' && IsNullForgivingPostfix(code, i)) { i++; continue; }

            outSb.Append(c);
            i++;
        }

        return outSb.ToString();
    }

    /// <summary>
    /// dict(k1, v1, ...): a JS object literal when every key is a plain string or integer literal and JS keeps them
    /// in the order given (it lists integer-like keys such as "10" and "2" first, ascending); otherwise
    /// __pe.cs.dict(...), which converts keys as LynBase.dict does (dict(true, x) has the key "True") and keeps
    /// their order. A computed key, a key given twice and "__proto__" (a literal would set the prototype) take
    /// the helper too.
    /// </summary>
    private string EmitDict(List<string> args)
    {
        var keys = new List<string>();
        bool plain = true;
        bool afterString = false;
        long lastIndex = -1;
        for (int k = 0; k + 1 < args.Count && plain; k += 2)
        {
            string a = args[k].Trim();
            string? key = null;
            if (a.Length >= 2 && a[0] == '"' && a[^1] == '"' && a.IndexOfAny(new[] { '"', '\\' }, 1, a.Length - 2) < 0) key = a[1..^1];
            else if (a.Length > 0 && a.All(char.IsAsciiDigit) && long.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out long n)) key = n.ToString(CultureInfo.InvariantCulture);
            if (key is null || key == "__proto__" || keys.Contains(key)) { plain = false; break; }
            keys.Add(key);
            if (IsIndexKey(key, out long idx))
            {
                if (afterString || idx <= lastIndex) plain = false;
                lastIndex = idx;
            }
            else afterString = true;
        }
        if (plain)
        {
            var pairs = new List<string>();
            for (int k = 0; k + 1 < args.Count; k += 2)
                pairs.Add($"{LynJson.Quote(keys[k / 2])}: {EmitExpr(args[k + 1])}");
            return "({" + string.Join(", ", pairs) + "})";
        }
        _usedCs.Add("dict");
        return $"__pe.cs.dict({string.Join(", ", args.Select(EmitExpr))})";
    }

    /// <summary>Whether JS lists key k among an object's integer keys, ahead of the others ("0", "10"; not "010").</summary>
    private static bool IsIndexKey(string k, out long value)
    {
        value = -1;
        if (k.Length == 0 || k.Length > 10 || !k.All(char.IsAsciiDigit) || (k.Length > 1 && k[0] == '0')) return false;
        value = long.Parse(k, CultureInfo.InvariantCulture);
        return value < 4294967295;
    }

    private static bool IsCSharpCast(string inner, string code, int afterClose)
    {
        string t = inner.Trim();
        if (t.Length == 0) return false;
        int nextIdx = Analyzer.SkipWsAndComments(code, afterClose);
        if (nextIdx >= code.Length) return false;
        char nxt = code[nextIdx];
        if (!(char.IsLetterOrDigit(nxt) || nxt is '_' or '(' or '"' or '\'' or '$' or '@'))
            return false;

        if (GenericCastRe.IsMatch(t)) return true;
        string baseType = t.EndsWith("[]", StringComparison.Ordinal) ? t[..^2] : t;
        if (baseType.EndsWith('?')) baseType = baseType[..^1];
        return SimpleCastTypes.Contains(baseType);
    }

    private static bool IsNullForgivingPostfix(string code, int bangIdx)
    {
        int j = bangIdx - 1;
        while (j >= 0 && char.IsWhiteSpace(code[j])) j--;
        if (j < 0) return false;
        char prev = code[j];
        if (prev is ')' or ']') return true;
        if (char.IsLetterOrDigit(prev) || prev == '_')
        {
            int end = j + 1;
            while (j >= 0 && (char.IsLetterOrDigit(code[j]) || code[j] == '_')) j--;
            string prevWord = code.Substring(j + 1, end - (j + 1));
            return !UnaryPrefixKeywords.Contains(prevWord);
        }
        return false;
    }

    private string Use(string helper, string expr)
    {
        _usedCs.Add(helper);
        return expr;
    }

    private string ResolveVar(string word)
    {
        if (word is "true" or "false" or "null") return word;
        if (_locals.Contains(word)) return _localRename.TryGetValue(word, out var rn) ? rn : word;
        if (_stateVars.Contains(word)) return "s." + word;
        if (_derivedVars.TryGetValue(word, out string? derivedExpr) && !_derivedActive.Contains(word))
        {
            _derivedActive.Add(word);
            var savedLocals = new HashSet<string>(_locals, StringComparer.Ordinal);
            var savedRenames = new Dictionary<string, string>(_localRename, StringComparer.Ordinal);
            _locals.Clear();
            _localRename.Clear();
            try
            {
                return $"({EmitExpr(derivedExpr)})";
            }
            finally
            {
                _locals.Clear();
                foreach (var l in savedLocals) _locals.Add(l);
                _localRename.Clear();
                foreach (var kv in savedRenames) _localRename[kv.Key] = kv.Value;
                _derivedActive.Remove(word);
            }
        }
        if (_propVars.Contains(word)) return "p." + word;
        return word;
    }

    public string EmitJsxVnode(JsxNode node)
    {
        _usedModules.Add("blocks");
        switch (node)
        {
            case JsxText t:
                return LynJson.Quote(DecodeEntities(t.Text));
            case JsxExpr ex:
                return EmitExpr(ex.Code);
            case JsxFragment fr:
                return $"__pe.frag({string.Join(", ", fr.Children.Select(EmitJsxVnode))})";
            case JsxElement el:
            {
                string? permJs = null;
                var pairs = new List<string>();
                foreach (var a in el.Attrs)
                {
                    if (a.Name == "permission")
                    {
                        permJs = a.Kind == "string" ? LynJson.Quote(a.Value) : EmitExpr(a.Value);
                        continue;
                    }
                    string k = LynJson.Quote(a.Name);
                    string v;
                    if (EventAttrRe.IsMatch(a.Name))
                    {
                        v = a.Kind == "expr" ? EmitHandler(a.Value, a.Name == "onMount" ? "el" : "e").Code : "null";
                    }
                    else if (a.Kind == "string") v = LynJson.Quote(a.Value);
                    else if (a.Kind == "bool") v = "true";
                    else v = EmitExpr(a.Value);
                    pairs.Add($"{k}: {v}");
                }
                string attrsJs = pairs.Count == 0 ? "null" : $"{{ {string.Join(", ", pairs)} }}";
                var args = new List<string> { LynJson.Quote(el.Tag), attrsJs };
                args.AddRange(el.Children.Select(EmitJsxVnode));
                string vnode = $"__pe.h({string.Join(", ", args)})";
                if (permJs is not null)
                {
                    _usedCs.Add("is_allowed");
                    return $"(__pe.cs.is_allowed({permJs}) ? {vnode} : null)";
                }
                return vnode;
            }
            case JsxComponent cp:
            {
                _usedModules.Add("components");
                string? permJs = null;
                var pairs = new List<string>();
                foreach (var a in cp.Attrs)
                {
                    if (a.Name == "permission")
                    {
                        permJs = a.Kind == "string" ? LynJson.Quote(a.Value) : EmitExpr(a.Value);
                        continue;
                    }
                    string k = LynJson.Quote(a.Name);
                    string v = a.Kind == "string" ? LynJson.Quote(a.Value)
                        : a.Kind == "bool" ? "true"
                        : EventAttrRe.IsMatch(a.Name) ? EmitHandler(a.Value, "e").Code
                        : EmitExpr(a.Value);
                    pairs.Add($"{k}: {v}");
                }
                if (cp.Children.Count > 0)
                {
                    pairs.Add($"\"children\": __pe.frag({string.Join(", ", cp.Children.Select(EmitJsxVnode))})");
                }
                string vnode = $"__pe.comp({LynJson.Quote(cp.Name)}, {{ {string.Join(", ", pairs)} }})";
                if (permJs is not null)
                {
                    _usedCs.Add("is_allowed");
                    return $"(__pe.cs.is_allowed({permJs}) ? {vnode} : null)";
                }
                return vnode;
            }
            default:
                return "null";
        }
    }

    private static readonly Regex NumEntRe = new(@"&#(\d+);", RegexOptions.Compiled);
    private static readonly Regex HexEntRe = new(@"&#x([0-9a-fA-F]+);", RegexOptions.Compiled);
    private static readonly Regex NamedEntRe = new(@"&([A-Za-z]+);", RegexOptions.Compiled);

    private static string DecodeEntities(string s)
    {
        string outStr = NumEntRe.Replace(s, m => char.ConvertFromUtf32(int.Parse(m.Groups[1].Value)));
        outStr = HexEntRe.Replace(outStr, m => char.ConvertFromUtf32(int.Parse(m.Groups[1].Value, NumberStyles.HexNumber)));
        outStr = NamedEntRe.Replace(outStr, m => HtmlEntities.TryGetValue(m.Groups[1].Value, out var rep) ? rep : m.Value);
        return outStr;
    }

    private static int FindTopLevelAssignment(string code)
    {
        int pd = 0, bd = 0, sd = 0;
        for (int i = 0; i < code.Length; i++)
        {
            char c = code[i];
            if (Analyzer.SkipString(code, ref i)) { i--; continue; }
            if (c == '(') pd++;
            else if (c == ')') pd--;
            else if (c == '{') bd++;
            else if (c == '}') bd--;
            else if (c == '[') sd++;
            else if (c == ']') sd--;
            else if (c == '=' && pd == 0 && bd == 0 && sd == 0)
            {
                char prev = i > 0 ? code[i - 1] : ' ';
                char next = i + 1 < code.Length ? code[i + 1] : ' ';
                if (next is '=' or '>') { i++; continue; }
                if (prev is '=' or '!' or '<' or '>') continue;
                return i;
            }
            else if (pd == 0 && bd == 0 && sd == 0 && c == '?' && !(i + 1 < code.Length && code[i + 1] is '?' or '.'))
            {
                return -1;
            }
        }
        return -1;
    }

    private static int FindLambdaArrow(string code)
    {
        int pd = 0, bd = 0, sd = 0;
        for (int i = 0; i + 1 < code.Length; i++)
        {
            char c = code[i];
            if (Analyzer.SkipString(code, ref i)) { i--; continue; }
            if (c == '(') pd++;
            else if (c == ')') pd--;
            else if (c == '{') bd++;
            else if (c == '}') bd--;
            else if (c == '[') sd++;
            else if (c == ']') sd--;
            else if (c == '=' && code[i + 1] == '>' && pd == 0 && bd == 0 && sd == 0)
                return i;
        }
        return -1;
    }

    private static bool IsBalancedParens(string s)
    {
        int d = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (Analyzer.SkipString(s, ref i)) { i--; continue; }
            if (c == '(') d++;
            else if (c == ')') { d--; if (d < 0) return false; }
        }
        return d == 0;
    }

    private static string[]? SplitTernary(string code)
    {
        int pd = 0, bd = 0, sd = 0, qPos = -1, td = 0;
        for (int i = 0; i < code.Length; i++)
        {
            char c = code[i];
            if (Analyzer.SkipString(code, ref i)) { i--; continue; }
            if (c == '(') pd++;
            else if (c == ')') pd--;
            else if (c == '{') bd++;
            else if (c == '}') bd--;
            else if (c == '[') sd++;
            else if (c == ']') sd--;
            else if (pd == 0 && bd == 0 && sd == 0)
            {
                if (c == '?')
                {
                    if (i + 1 < code.Length && code[i + 1] is '?' or '.') { i++; continue; }
                    if (qPos < 0) qPos = i;
                    else td++;
                }
                else if (c == ':' && qPos >= 0)
                {
                    if (td == 0)
                    {
                        return new[] { code[..qPos].Trim(), code.Substring(qPos + 1, i - qPos - 1).Trim(), code[(i + 1)..].Trim() };
                    }
                    td--;
                }
            }
        }
        return null;
    }
}
