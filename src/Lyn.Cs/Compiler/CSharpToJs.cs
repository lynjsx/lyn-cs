using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Lyn.Json;

namespace Lyn.Compiler;

/// <summary>
/// Compiles C# reactive expressions, => lambdas, $"..." interpolated strings, event handlers,
/// and inline JSX vnodes into minimal ES2020 JavaScript backed by tree-shaken __pe.cs.* helpers.
/// Code it can't translate is a compile error (UnsupportedCodeException), never JavaScript that fails in the browser.
/// </summary>
public sealed partial class CSharpToJs
{
    public sealed class UnsupportedCodeException : Exception
    {
        public string Needle { get; }
        /// <summary>The line of the statement or JSX the code is in, when known: Needle is looked for from there.</summary>
        public int Line { get; set; }
        /// <summary>Line is the place to report.</summary>
        public bool AtLine { get; init; }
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

    /// <summary>Browser globals browser code may name (docs/browser-stdlib.md, "Browser DOM Interop").</summary>
    private static readonly HashSet<string> BrowserGlobals = new(StringComparer.Ordinal)
    {
        "window", "document", "location", "navigator", "localStorage", "sessionStorage", "console", "history", "screen",
        "performance", "crypto", "JSON", "Date", "Number", "String", "Boolean", "Object", "Array", "Promise", "Intl", "Symbol",
        "URL", "URLSearchParams", "setTimeout", "setInterval", "clearTimeout", "clearInterval", "requestAnimationFrame",
        "cancelAnimationFrame", "queueMicrotask", "alert", "confirm", "prompt", "fetch", "parseInt", "parseFloat",
        "isNaN", "isFinite", "encodeURIComponent", "decodeURIComponent", "encodeURI", "decodeURI", "structuredClone",
        "btoa", "atob", "getComputedStyle", "matchMedia", "scrollTo", "scrollBy", "innerWidth", "innerHeight",
        "devicePixelRatio", "globalThis", "Event", "CustomEvent", "KeyboardEvent", "MouseEvent", "FormData", "Blob",
        "File", "FileReader", "Image", "Audio", "Notification", "HTMLElement", "Element", "Node", "NaN", "Infinity",
        "undefined", "Math"
    };

    private static readonly Dictionary<string, string> HtmlEntities = new(StringComparer.Ordinal)
    {
        ["amp"] = "&", ["lt"] = "<", ["gt"] = ">", ["quot"] = "\"", ["apos"] = "'",
        ["nbsp"] = " ", ["rarr"] = "→", ["larr"] = "←",
        ["times"] = "×", ["mdash"] = "—", ["ndash"] = "–", ["hellip"] = "…", ["middot"] = "·"
    };

    private static readonly HashSet<string> NewList = new(StringComparer.Ordinal) { "List", "ArrayList", "LinkedList", "IList", "IEnumerable", "ICollection" };
    private static readonly HashSet<string> NewSet = new(StringComparer.Ordinal) { "HashSet", "SortedSet" };
    private static readonly HashSet<string> NewMap = new(StringComparer.Ordinal) { "Dictionary", "Dict", "SortedDictionary", "ConcurrentDictionary" };
    private static readonly HashSet<string> NewBrowser = new(StringComparer.Ordinal)
    {
        "Date", "URL", "URLSearchParams", "RegExp", "Set", "Map", "WeakMap", "WeakSet", "Promise", "FormData",
        "Blob", "File", "FileReader", "Image", "AbortController", "Headers", "Request", "Response", "TextEncoder",
        "TextDecoder", "Intl.NumberFormat", "Intl.DateTimeFormat", "CustomEvent", "Event", "IntersectionObserver",
        "ResizeObserver", "MutationObserver", "BroadcastChannel", "Worker", "WebSocket", "EventSource", "Audio"
    };

    /// <summary>
    /// Names a user's local or parameter can't have in the JavaScript: the generated code's own short names
    /// ((s, p, e) => ...) and JavaScript's reserved words that C# allows as names. Such a local is renamed.
    /// </summary>
    private static readonly HashSet<string> RenamedNames = new(StringComparer.Ordinal)
    {
        "s", "p", "e", "el",
        "arguments", "await", "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete",
        "do", "else", "enum", "eval", "export", "extends", "false", "finally", "for", "function", "if", "implements",
        "import", "in", "instanceof", "interface", "let", "new", "null", "package", "private", "protected", "public",
        "return", "static", "super", "switch", "this", "throw", "true", "try", "typeof", "undefined", "var", "void",
        "while", "with", "yield", "NaN", "Infinity", "async", "of", "get", "set"
    };

    /// <summary>C# words that have no meaning in browser code (a compile error names them).</summary>
    private static readonly Dictionary<string, string> UnsupportedWords = new(StringComparer.Ordinal)
    {
        ["typeof"] = "`typeof(...)`", ["nameof"] = "`nameof(...)`", ["default"] = "`default`", ["sizeof"] = "`sizeof`",
        ["stackalloc"] = "`stackalloc`", ["checked"] = "`checked`", ["unchecked"] = "`unchecked`", ["this"] = "`this`",
        ["base"] = "`base`", ["ref"] = "`ref` arguments", ["out"] = "`out` arguments", ["in"] = "`in`",
        ["switch"] = "a `switch` expression (use a switch statement or ?:)", ["with"] = "a `with` expression",
        ["throw"] = "a `throw` expression (throw in a statement of its own)", ["delegate"] = "an anonymous `delegate` (use a lambda)",
        ["as"] = "the `as` operator (use a cast, str(x) or num(x))", ["lock"] = "`lock`", ["goto"] = "`goto`",
        ["yield"] = "`yield`", ["using"] = "`using`", ["fixed"] = "`fixed`", ["unsafe"] = "`unsafe`",
        ["operator"] = "`operator`", ["implicit"] = "`implicit`", ["explicit"] = "`explicit`", ["event"] = "`event`",
        ["params"] = "`params`", ["foreach"] = "`foreach` in an expression", ["while"] = "`while` in an expression",
        ["for"] = "`for` in an expression", ["if"] = "`if` in an expression (use ?:)", ["return"] = "`return` in an expression",
        ["try"] = "`try` in an expression", ["do"] = "`do` in an expression", ["break"] = "`break`", ["continue"] = "`continue`",
    };

    /// <summary>LINQ methods: C#-only. The ones with a browser helper are mapped, these are compile errors.</summary>
    private static readonly HashSet<string> LinqOnly = new(StringComparer.Ordinal)
    {
        "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending", "GroupBy", "ToDictionary", "ToLookup", "ToHashSet",
        "First", "FirstOrDefault", "Last", "LastOrDefault", "Single", "SingleOrDefault", "Skip", "SkipWhile", "Take",
        "TakeWhile", "Distinct", "DistinctBy", "Aggregate", "Zip", "SelectMany", "Cast", "OfType", "Average", "MinBy",
        "MaxBy", "ElementAt", "ElementAtOrDefault", "SequenceEqual", "Except", "Intersect", "Union", "AsEnumerable",
        "DefaultIfEmpty", "Prepend", "Append", "Chunk", "Join", "GroupJoin", "Reverse", "Order", "OrderDescending"
    };

    private static readonly HashSet<string> NotTypeWords = new(StringComparer.Ordinal)
    {
        "return", "throw", "await", "yield", "using", "goto", "case", "else", "new", "typeof", "nameof", "default", "is", "as",
        "out", "ref", "in", "lock", "checked", "unchecked", "sizeof", "delete", "true", "false", "null", "this", "base",
        "break", "continue", "do", "while", "for", "foreach", "if", "switch", "try", "catch", "finally", "fixed", "unsafe",
        "static", "async", "not", "and", "or", "with", "when", "from", "select", "where"
    };

    private static readonly HashSet<string> IntegralCasts = new(StringComparer.Ordinal)
    {
        "int", "long", "short", "byte", "sbyte", "uint", "ulong", "ushort", "nint", "nuint", "Int32", "Int64", "Int16"
    };

    // A call()'s members as call.js names its slots; written in any case (req.ErrorData is req.errorData)
    private static readonly Dictionary<string, string> CallSlots = new[] { "data", "status", "error", "loading", "progress", "errorData", "code" }
        .ToDictionary(s => s, s => s, StringComparer.OrdinalIgnoreCase);
    private static readonly Regex JsxWholeRe = new(@"\A__lyn_jsx__\((\d+)\)\z", RegexOptions.Compiled);
    private static readonly Regex AssignTargetRe = new(@"\A@?[A-Za-z_$][A-Za-z0-9_$]*(?:\.[A-Za-z_$][A-Za-z0-9_$]*|\[(?:[^\[\]]|\[[^\[\]]*\])*\])*\z", RegexOptions.Compiled); // m["a"][ids[0]]
    private static readonly Regex IdentRe = new(@"\A@?[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.Compiled);
    private static readonly Regex DeclaratorStartRe = new(@"\A\s*@?[A-Za-z_][A-Za-z0-9_]*\s*(?:=(?![=>])|\z)", RegexOptions.Compiled);
    private static readonly Regex DeclaratorRe = new(@"\A(@?[A-Za-z_][A-Za-z0-9_]*)\s*(.*)\z", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex EventAttrRe = new(@"\Aon[A-Z].*\z", RegexOptions.Compiled);
    private static readonly Regex FormatSpecRe = new(@"\A([NnFfDd])(\d{0,2})\z", RegexOptions.Compiled);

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
    private readonly HashSet<string> _serverOnlyFns;
    private readonly HashSet<string> _locals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _localRename = new(StringComparer.Ordinal);
    private int _renameSeq;
    private int _tmpSeq;
    private int _siteSeq;
    private bool _inHandler;
    private int _lambdaDepth;
    private readonly Stack<string> _catchVars = new();
    private readonly HashSet<string> _derivedActive = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedCs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedModules = new(StringComparer.Ordinal);
    private readonly HashSet<string> _serverCalls = new(StringComparer.Ordinal);
    private bool _needsAsync;

    /// <param name="serverFns">Server functions browser code calls over RPC (public ones, of every file)</param>
    /// <param name="serverOnlyFns">Functions that exist on the server only (private ones, [Route] endpoints)</param>
    public CSharpToJs(
        List<JsxNode> jsxNodes,
        HashSet<string> stateVars,
        Dictionary<string, string> derivedVars,
        HashSet<string> propVars,
        Dictionary<string, int> callVars,
        HashSet<string> serverFns,
        HashSet<string>? serverOnlyFns = null)
    {
        _jsxNodes = jsxNodes;
        _stateVars = stateVars;
        _derivedVars = derivedVars;
        _propVars = propVars;
        _callVars = callVars;
        _serverFns = serverFns;
        _serverOnlyFns = serverOnlyFns ?? new HashSet<string>(StringComparer.Ordinal);
    }

    public HashSet<string> UsedCs => _usedCs;
    public HashSet<string> UsedModules => _usedModules;
    /// <summary>The server functions this browser code calls: only these are reachable at /_lyn/rpc.</summary>
    public HashSet<string> ServerCalls => _serverCalls;

    private static UnsupportedCodeException Unsupported(string what, string needle) =>
        new($"{what} can't run in the browser. In event handlers and other browser code use the C# subset in docs/browser-stdlib.md, or move this code into a server function.", needle);

    // ---------------------------------------------------------------------------------------------------------
    // Scopes and names

    private (HashSet<string>, Dictionary<string, string>) SaveScope() =>
        (new HashSet<string>(_locals, StringComparer.Ordinal), new Dictionary<string, string>(_localRename, StringComparer.Ordinal));

    private void RestoreScope((HashSet<string> Locals, Dictionary<string, string> Renames) saved)
    {
        _locals.Clear();
        foreach (var l in saved.Locals) _locals.Add(l);
        _localRename.Clear();
        foreach (var kv in saved.Renames) _localRename[kv.Key] = kv.Value;
    }

    private string Scoped(Func<string> body)
    {
        var saved = SaveScope();
        try { return body(); }
        finally { RestoreScope(saved); }
    }

    /// <summary>Declares a local (or parameter) and gives the name it has in the JavaScript.</summary>
    private string DeclareLocal(string name)
    {
        if (name.StartsWith('@')) name = name[1..];
        _locals.Add(name);
        _inits = _inits.Remove(name);
        _types.Remove(name);
        _fixed.Remove(name);
        _deferred.Remove(name);
        if (RenamedNames.Contains(name) || name.StartsWith("__", StringComparison.Ordinal) || name.StartsWith("_l_", StringComparison.Ordinal))
        {
            string js = $"_l_{name.TrimStart('_')}{++_renameSeq}";
            _localRename[name] = js;
            return js;
        }
        _localRename.Remove(name);
        return name;
    }

    /// <summary>A name for generated code (user names that could clash with it are renamed, see DeclareLocal).</summary>
    private string Temp(string kind)
    {
        string name = $"__{kind}{++_tmpSeq}";
        _locals.Add(name);
        _localRename.Remove(name);
        return name;
    }

    private string Truthy(string cond)
    {
        _usedCs.Add("truthy");
        return $"__pe.cs.truthy({Expr(cond)})";
    }

    // ---------------------------------------------------------------------------------------------------------
    // Handlers and statements

    /// <summary>Set to mark the statements of handlers for a source map; gets where the handlers stand.</summary>
    internal List<JsxAttr.Place>? MarkedHandlers { get; set; }

    internal HandlerOut EmitHandler(string? rawCode, string defaultParam, JsxAttr.Place? at = null)
    {
        bool marks = MarkedHandlers is not null && at is not null;
        if (marks) MarkedHandlers!.Add(at!);
        string code = StripComments(rawCode ?? "").Trim();
        bool prevAsync = _needsAsync;
        bool prevInHandler = _inHandler;
        int prevLambdaDepth = _lambdaDepth;
        bool prevOwn = _handlerText;
        _needsAsync = false;
        _inHandler = true;
        _handlerText = true;
        _lambdaDepth = 0;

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

        var saved = SaveScope();
        string jsParam;
        string bodyJs;
        try
        {
            // (s, p, e): a handler parameter named s or p (or a JavaScript word) gets another name
            if (paramName == defaultParam || paramName.StartsWith("...", StringComparison.Ordinal))
            {
                _locals.Add(paramName);
                _localRename.Remove(paramName);
                jsParam = paramName;
            }
            else jsParam = DeclareLocal(paramName);

            if (bodyRaw.StartsWith('{') && Analyzer.FindMatchingBrace(bodyRaw, 0) == bodyRaw.Length - 1)
            {
                string inner = bodyRaw[1..^1];
                if (marks) inner = JsSourceMap.Mark(inner, at!.Line + JsSourceMap.Newlines(code, code.Length - bodyRaw.Length));
                bodyJs = Block(inner, defaultParam == "el");
            }
            else
            {
                string exprJs = Expr(bodyRaw);
                // A ref callback's value, and a call() callback's (`call(() => save())`: the call's data), is returned
                bodyJs = defaultParam is "el" or "...__args" ? $"return {exprJs};" : $"{exprJs};";
                if (marks) bodyJs = JsSourceMap.LineMark(at!.Line + JsSourceMap.Newlines(code, code.Length - bodyRaw.Length)) + bodyJs;
            }
            if (marks) bodyJs += JsSourceMap.End;
        }
        finally
        {
            RestoreScope(saved);
            _inHandler = prevInHandler;
            _handlerText = prevOwn;
            _lambdaDepth = prevLambdaDepth;
        }

        bool wasAsync = _needsAsync;
        _needsAsync = prevAsync || wasAsync;
        string prefix = wasAsync ? "async " : "";
        return new HandlerOut($"{prefix}(s, p, {jsParam}) => {{ {bodyJs} }}", wasAsync);
    }

    public string EmitBlockBody(string raw, bool returnLast) => Block(StripComments(raw), returnLast);

    private string Block(string raw, bool returnLast)
    {
        return Statements(Analyzer.SplitTopStatements(raw), 0, returnLast);
    }

    private string Statements(List<string> stmts, int from, bool returnLast)
    {
        var outSb = new StringBuilder();
        int marks = 0;
        for (int i = from; i < stmts.Count; i++)
        {
            string st = stmts[i].Trim();
            if (JsSourceMap.IsMark(st))
            {
                string mark = JsSourceMap.Translated(st);
                outSb.Append(mark);
                marks += mark.Length;
                continue;
            }
            if (outSb.Length > marks) outSb.Append(' ');
            if (Follows && Followed(stmts, i, returnLast, out bool rest) is string js)
            {
                outSb.Append(js);
                if (rest) break;
                continue;
            }
            // do { ... } while (cond); comes as two statements
            if (LeadingWord(st) == "do")
            {
                string body = st[2..].Trim();
                string? next = i + 1 < stmts.Count ? stmts[i + 1].Trim() : null;
                if (next is null || LeadingWord(next) != "while")
                    throw Unsupported("A `do` without its `while (...)`", "do");
                int open = Analyzer.SkipWsAndComments(next, 5);
                if (open >= next.Length || next[open] != '(') throw Unsupported("This `do ... while`", "do");
                string cond = Analyzer.ReadParens(next, open, out _);
                outSb.Append($"do {Body(body)} while ({Truthy(cond)});");
                i++;
                continue;
            }
            outSb.Append(Stmt(st, returnLast && i == stmts.Count - 1));
        }
        return outSb.ToString();
    }

    /// <summary>The body of if / while / for / foreach: a block, or one statement.</summary>
    private string Body(string raw, bool asReturn = false)
    {
        string b = raw.Trim();
        if (b.StartsWith('{') && Analyzer.FindMatchingBrace(b, 0) == b.Length - 1)
            return "{ " + Scoped(() => Block(b[1..^1], asReturn)) + " }";
        return "{ " + Scoped(() => Statements(new List<string> { b }, 0, asReturn)) + " }";
    }

    private static string LeadingWord(string s)
    {
        int i = 0;
        while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
        return i > 0 && (i == s.Length || !(char.IsLetterOrDigit(s[i]) || s[i] == '_')) ? s[..i] : "";
    }

    private string Stmt(string raw, bool asReturn)
    {
        string st = raw.Trim();
        if (st.EndsWith(';')) st = st[..^1].Trim();
        if (st.Length == 0) return "";

        if (st[0] == '{' && Analyzer.FindMatchingBrace(st, 0) == st.Length - 1)
            return "{ " + Scoped(() => Block(st[1..^1], asReturn)) + " }";

        string kw = LeadingWord(st);
        switch (kw)
        {
            case "return":
                return st == "return" ? "return;" : $"return {Expr(st[6..].Trim())};";
            case "if":
                return EmitIfChain(st, asReturn);
            case "try":
                return EmitTryCatch(st);
            case "while":
            {
                int open = Analyzer.SkipWsAndComments(st, 5);
                if (open >= st.Length || st[open] != '(') break;
                string cond = Analyzer.ReadParens(st, open, out int end);
                return $"while ({Truthy(cond)}) {Body(st[end..])}";
            }
            case "for":
                return EmitFor(st);
            case "foreach":
                return EmitForeach(st);
            case "switch":
                return EmitSwitch(st);
            case "break":
                if (st == "break") return "break;";
                break;
            case "continue":
                if (st == "continue") return "continue;";
                break;
            case "throw":
                if (st == "throw")
                {
                    if (_catchVars.Count == 0) throw Unsupported("`throw;` outside a catch", "throw");
                    return $"throw {_catchVars.Peek()};";
                }
                return $"throw {Expr(st[5..].Trim())};";
            case "do":
                throw Unsupported("This `do ... while`", "do");
            case "goto": case "lock": case "using": case "fixed": case "unsafe": case "checked": case "unchecked": case "yield":
                throw Unsupported($"`{kw}`", kw);
        }

        if (TryLocalFunction(st, out string? fnJs)) return fnJs!;
        if (TryTupleAssignment(st, out string? tupleJs)) return tupleJs!;

        if (TryParseDecl(st, out var decls))
        {
            var parts = new List<string>();
            foreach (var (name, init) in decls)
            {
                // The value first: in `int x = x0`, x0 isn't the new x
                string? valJs = init is null ? null : Expr(init);
                string js = DeclareLocal(name);
                parts.Add(valJs is null ? js : $"{js} = {valJs}");
            }
            string decl = $"let {string.Join(", ", parts)};";
            if (asReturn && decls.Count == 1) decl += $" return {ResolveVar(decls[0].Name.TrimStart('@'))};";
            return decl;
        }

        string exprJs = Expr(st);
        return asReturn ? $"return {exprJs};" : $"{exprJs};";
    }

    private string EmitIfChain(string st, bool asReturn)
    {
        var outSb = new StringBuilder();
        int pos = 0, len = st.Length;
        var chain = Follows ? new Chain(this) : null;
        while (true)
        {
            pos = Analyzer.SkipWsAndComments(st, pos);
            if (!st.AsSpan(pos).StartsWith("if")) throw Unsupported("This `if`", "if");
            int pOpen = Analyzer.SkipWsAndComments(st, pos + 2);
            if (pOpen >= len || st[pOpen] != '(') throw Unsupported("This `if`", "if");
            string cond = Analyzer.ReadParens(st, pOpen, out int pEnd);
            var (body, next) = ReadBody(st, pEnd);
            outSb.Append(chain is null ? $"if ({Truthy(cond)}) {Body(body, asReturn)}"
                : $"if ({chain.Test(cond)}) {chain.Branch(cond, body, () => Body(body, asReturn))}");
            pos = Analyzer.SkipWsAndComments(st, next);
            if (pos >= len || LeadingWord(st[pos..]) != "else") break;
            int afterElse = Analyzer.SkipWsAndComments(st, pos + 4);
            if (LeadingWord(st[afterElse..]) == "if")
            {
                outSb.Append(" else ");
                pos = afterElse;
                continue;
            }
            var (elseBody, elseEnd) = ReadBody(st, afterElse);
            outSb.Append($" else {(chain is null ? Body(elseBody, asReturn) : chain.Branch(null, elseBody, () => Body(elseBody, asReturn)))}");
            pos = Analyzer.SkipWsAndComments(st, elseEnd);
            break;
        }
        if (pos < len && st[pos..].Trim().TrimEnd(';').Length > 0) throw Unsupported("This `if`", "if");
        chain?.End();
        return outSb.ToString();
    }

    /// <summary>A block or one statement starting at pos, and where it ends.</summary>
    private static (string Body, int End) ReadBody(string st, int pos)
    {
        pos = Analyzer.SkipWsAndComments(st, pos);
        if (pos < st.Length && st[pos] == '{')
        {
            int close = Analyzer.FindMatchingBrace(st, pos);
            if (close < 0) throw Unsupported("An unclosed `{`", st[pos..Math.Min(st.Length, pos + 20)]);
            return (st[pos..(close + 1)], close + 1);
        }
        string one = Analyzer.ReadStatement(st, pos, out int end);
        return (one, end);
    }

    private string EmitFor(string st)
    {
        int open = Analyzer.SkipWsAndComments(st, 3);
        if (open >= st.Length || st[open] != '(') throw Unsupported("This `for`", "for");
        string head = Analyzer.ReadParens(st, open, out int end);
        var parts = SplitTop(head, ';');
        if (parts.Count != 3) throw Unsupported("This `for`", "for");
        return Scoped(() =>
        {
            string init = parts[0].Trim();
            string initJs;
            if (init.Length == 0) initJs = "";
            else if (TryParseDecl(init, out var decls))
            {
                var ds = new List<string>();
                foreach (var (name, val) in decls)
                {
                    string? v = val is null ? null : Expr(val);
                    string js = DeclareLocal(name);
                    ds.Add(v is null ? js : $"{js} = {v}");
                }
                initJs = "let " + string.Join(", ", ds);
            }
            else initJs = string.Join(", ", SplitTop(init, ',').Select(Expr));
            string cond = parts[1].Trim();
            string condJs = cond.Length == 0 ? "" : Truthy(cond);
            string iter = parts[2].Trim();
            string iterJs = iter.Length == 0 ? "" : string.Join(", ", SplitTop(iter, ',').Select(Expr));
            return $"for ({initJs}; {condJs}; {iterJs}) {Body(st[end..])}";
        });
    }

    private string EmitForeach(string st)
    {
        int open = Analyzer.SkipWsAndComments(st, 7);
        if (open >= st.Length || st[open] != '(') throw Unsupported("This `foreach`", "foreach");
        string head = Analyzer.ReadParens(st, open, out int end);
        int inAt = FindTopWord(head, "in");
        if (inAt < 0) throw Unsupported("This `foreach`", "foreach");
        string left = head[..inAt].Trim();
        string source = head[(inAt + 2)..].Trim();
        string sourceJs = Expr(source);
        _usedCs.Add("each");
        return Scoped(() =>
        {
            string binding;
            // foreach (var (k, v) in map): a map's entries are { Key, Value }
            int paren = left.IndexOf('(');
            if (paren >= 0 && left.EndsWith(')'))
            {
                var names = SplitTop(left[(paren + 1)..^1], ',').Select(n => LastWord(n.Trim())).ToList();
                if (names.Count != 2 || names.Any(n => !IdentRe.IsMatch(n))) throw Unsupported("This `foreach` deconstruction", "foreach");
                string k = DeclareLocal(names[0]);
                string v = DeclareLocal(names[1]);
                binding = $"{{ Key: {k}, Value: {v} }}";
            }
            else
            {
                string name = LastWord(left);
                if (!IdentRe.IsMatch(name)) throw Unsupported("This `foreach`", "foreach");
                binding = DeclareLocal(name);
            }
            return $"for (const {binding} of __pe.cs.each({sourceJs})) {Body(st[end..])}";
        });
    }

    private static string LastWord(string s)
    {
        int sp = s.LastIndexOfAny(new[] { ' ', '\t', '\n', '\r', '>', ']', '?' });
        return sp >= 0 ? s[(sp + 1)..].Trim() : s.Trim();
    }

    /// <summary>switch with constant cases (numbers, strings, chars, true/false/null) and default.</summary>
    private string EmitSwitch(string st)
    {
        int open = Analyzer.SkipWsAndComments(st, 6);
        if (open >= st.Length || st[open] != '(') throw Unsupported("This `switch`", "switch");
        string subject = Analyzer.ReadParens(st, open, out int pEnd);
        int bOpen = Analyzer.SkipWsAndComments(st, pEnd);
        int bClose = bOpen < st.Length && st[bOpen] == '{' ? Analyzer.FindMatchingBrace(st, bOpen) : -1;
        if (bClose < 0) throw Unsupported("This `switch`", "switch");
        string body = st[(bOpen + 1)..bClose];

        var sections = new List<(List<string> Labels, List<string> Stmts)>();
        int pos = 0;
        while (true)
        {
            pos = Analyzer.SkipWsAndComments(body, pos);
            if (pos >= body.Length) break;
            string word = LeadingWord(body[pos..]);
            if (word is "case" or "default")
            {
                int colon = FindLabelColon(body, pos + word.Length);
                if (colon < 0) throw Unsupported("This `switch`", "switch");
                string label = body[(pos + word.Length)..colon].Trim();
                if (word == "default" && label.Length > 0) throw Unsupported("This `switch`", "switch");
                if (word == "case" && !IsConstantLabel(label)) throw Unsupported($"The pattern `case {label}:`", "case " + label);
                if (sections.Count == 0 || sections[^1].Stmts.Count > 0) sections.Add((new(), new()));
                sections[^1].Labels.Add(label);
                pos = colon + 1;
                continue;
            }
            if (sections.Count == 0) throw Unsupported("This `switch`", "switch");
            string one = Analyzer.ReadStatement(body, pos, out int end);
            sections[^1].Stmts.Add(one);
            pos = end > pos ? end : pos + 1;
        }

        var sb = new StringBuilder($"switch ({Expr(subject)}) {{");
        var chain = Follows ? new Chain(this) : null;
        string Is(IEnumerable<string> labels) => string.Join(" || ", labels.Where(l => l.Length > 0).Select(l => $"({subject}) == ({l})"));
        foreach (var (labels, stmts) in sections)
        {
            foreach (string label in labels) sb.Append(label.Length == 0 ? " default:" : $" case {Expr(label)}:");
            if (stmts.Count == 0) continue;
            string joined = string.Join("\n", stmts);
            string Section() => Scoped(() => Block(joined, false));
            string any = Is(sections.SelectMany(x => x.Labels));
            sb.Append(" { ").Append(chain is null ? Section()
                : chain.Section(!labels.Contains("") ? Is(labels) : any.Length == 0 ? "true" : $"!({any}) || {(Is(labels) is { Length: > 0 } own ? own : "false")}", joined, Section)).Append(" }");
        }
        if (chain is not null)
        {
            if (!sections.Any(x => x.Labels.Contains(""))) chain.None(Is(sections.SelectMany(x => x.Labels)));
            chain.End(st, sections.All(x => x.Stmts.Count == 0 || !CSharpScan.Tokens(string.Join("\n", x.Stmts.SkipLast(1))).Any(t => t.IsWord("break")) && LeadingWord(x.Stmts[^1]) is "break" or "return" or "throw"));
        }
        sb.Append(" }");
        return sb.ToString();
    }

    private static int FindLabelColon(string s, int from)
    {
        int pd = 0, sd = 0;
        for (int i = from; i < s.Length; i++)
        {
            if (Analyzer.SkipString(s, ref i)) { i--; continue; }
            char c = s[i];
            if (c == '(') pd++;
            else if (c == ')') pd--;
            else if (c == '[') sd++;
            else if (c == ']') sd--;
            else if (c == ':' && pd == 0 && sd == 0 && !(i + 1 < s.Length && s[i + 1] == ':')) return i;
        }
        return -1;
    }

    private static readonly Regex ConstLabelRe = new(@"\A(?:-?\d[\d_]*(?:\.\d+)?[mMdDfFlLuU]*|""(?:[^""\\]|\\.)*""|'(?:[^'\\]|\\.)+'|true|false|null)\z", RegexOptions.Compiled);
    private static bool IsConstantLabel(string label) => ConstLabelRe.IsMatch(label);

    private string EmitTryCatch(string st)
    {
        int bStart = Analyzer.SkipWsAndComments(st, 3);
        if (bStart >= st.Length || st[bStart] != '{') throw Unsupported("This `try`", "try");
        int bEnd = Analyzer.FindMatchingBrace(st, bStart);
        string tryJs = Scoped(() => Block(st.Substring(bStart + 1, bEnd - bStart - 1), false));
        int cur = Analyzer.SkipWsAndComments(st, bEnd + 1);

        var clauses = new List<(string? Type, string? Name, string? Filter, string Body)>();
        string? finallyBody = null;
        while (cur < st.Length)
        {
            string word = LeadingWord(st[cur..]);
            if (word == "catch")
            {
                int p = Analyzer.SkipWsAndComments(st, cur + 5);
                string? type = null, name = null, filter = null;
                if (p < st.Length && st[p] == '(')
                {
                    string spec = Analyzer.ReadParens(st, p, out int pe).Trim();
                    var bits = spec.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (bits.Length >= 1) type = bits[0];
                    if (bits.Length == 2) name = bits[1];
                    if (bits.Length > 2) throw Unsupported("This `catch`", "catch");
                    p = Analyzer.SkipWsAndComments(st, pe);
                }
                if (LeadingWord(st[p..]) == "when")
                {
                    int fo = Analyzer.SkipWsAndComments(st, p + 4);
                    if (fo >= st.Length || st[fo] != '(') throw Unsupported("This `catch ... when`", "when");
                    filter = Analyzer.ReadParens(st, fo, out int fe);
                    p = Analyzer.SkipWsAndComments(st, fe);
                }
                if (p >= st.Length || st[p] != '{') throw Unsupported("This `catch`", "catch");
                int ce = Analyzer.FindMatchingBrace(st, p);
                clauses.Add((type, name, filter, st.Substring(p + 1, ce - p - 1)));
                cur = Analyzer.SkipWsAndComments(st, ce + 1);
            }
            else if (word == "finally")
            {
                int p = Analyzer.SkipWsAndComments(st, cur + 7);
                if (p >= st.Length || st[p] != '{') throw Unsupported("This `finally`", "finally");
                int fe = Analyzer.FindMatchingBrace(st, p);
                finallyBody = st.Substring(p + 1, fe - p - 1);
                cur = Analyzer.SkipWsAndComments(st, fe + 1);
            }
            else throw Unsupported("This `try`", "try");
        }
        if (clauses.Count == 0 && finallyBody is null) throw Unsupported("A `try` without catch or finally", "try");

        var sb = new StringBuilder($"try {{ {tryJs} }}");
        if (clauses.Count > 0)
        {
            string err = Temp("e");
            sb.Append($" catch ({err}) {{ ");
            bool closed = false;
            for (int k = 0; k < clauses.Count; k++)
            {
                var (type, name, filter, body) = clauses[k];
                string simple = type is null ? "Exception" : type[(type.LastIndexOf('.') + 1)..];
                string js = Scoped(() =>
                {
                    // The clause's variable is the caught error itself
                    if (name is not null)
                    {
                        _locals.Add(name.TrimStart('@'));
                        _localRename[name.TrimStart('@')] = err;
                    }
                    var conds = new List<string>();
                    if (simple != "Exception")
                    {
                        _usedCs.Add("isError");
                        conds.Add($"__pe.cs.isError({err}, {LynJson.Quote(simple)})");
                    }
                    if (filter is not null) conds.Add(Truthy(filter));
                    _catchVars.Push(err);
                    try
                    {
                        string bodyJs = Block(body, false);
                        string condJs = conds.Count == 0 ? "" : string.Join(" && ", conds);
                        return condJs.Length == 0 ? $"{{ {bodyJs} }}" : $"if ({condJs}) {{ {bodyJs} }}";
                    }
                    finally { _catchVars.Pop(); }
                });
                if (k > 0) sb.Append(" else ");
                sb.Append(js);
                if (!js.StartsWith("if ", StringComparison.Ordinal)) { closed = true; break; }
            }
            // No clause took it: as in C#, it goes on up
            if (!closed) sb.Append($" else {{ throw {err}; }}");
            sb.Append(" }");
        }
        if (finallyBody is not null)
            sb.Append($" finally {{ {Scoped(() => Block(finallyBody, false))} }}");
        return sb.ToString();
    }

    /// <summary>A local function: `int Twice(int x) => x * 2;` or with a block body.</summary>
    private static readonly Regex LocalFnRe = new(
        @"\A(?:static\s+)?(?:async\s+)?(?:[A-Za-z_][A-Za-z0-9_.]*(?:<[^()=;]*>)?\??(?:\[\])?)\s+(@?[A-Za-z_][A-Za-z0-9_]*)\s*(?:<[A-Za-z0-9_,\s]*>)?\s*\(",
        RegexOptions.Compiled);

    private bool TryLocalFunction(string st, out string? js)
    {
        js = null;
        var m = LocalFnRe.Match(st);
        if (!m.Success || NotTypeWords.Contains(LeadingWord(st)) && LeadingWord(st) is not ("static" or "async")) return false;
        int open = m.Index + m.Length - 1;
        string prms = Analyzer.ReadParens(st, open, out int end);
        int after = Analyzer.SkipWsAndComments(st, end);
        bool expr = st.AsSpan(after).StartsWith("=>");
        bool block = after < st.Length && st[after] == '{' && Analyzer.FindMatchingBrace(st, after) == st.Length - 1;
        if (!expr && !block) return false;
        string name = m.Groups[1].Value;
        string jsName = DeclareLocal(name);
        string lambda = $"({prms}) => {(expr ? st[(after + 2)..].Trim() : st[after..])}";
        string fn = EmitLambdaExpr(lambda, FindLambdaArrow(lambda));
        // (params) => body as a function declaration, so it can be called before it (and from itself)
        int arrow = fn.IndexOf(") => ", StringComparison.Ordinal);
        string paramList = fn[1..arrow];
        string body = fn[(arrow + 5)..];
        js = body.StartsWith('{') ? $"function {jsName}({paramList}) {body}" : $"function {jsName}({paramList}) {{ return {body}; }}";
        return true;
    }

    /// <summary>(a, b) = (b, a); var (x, y) = (1, 2); (int x, string y) = (1, "a");</summary>
    private bool TryTupleAssignment(string st, out string? js)
    {
        js = null;
        string lhs;
        int eq;
        bool allNew = false;
        if (st.StartsWith("var", StringComparison.Ordinal) && Analyzer.SkipWsAndComments(st, 3) is int vp && vp < st.Length && st[vp] == '(' && vp > 3)
        {
            Analyzer.ReadParens(st, vp, out int ve);
            lhs = st[vp..ve];
            eq = Analyzer.SkipWsAndComments(st, ve);
            allNew = true;
        }
        else if (st.StartsWith('('))
        {
            Analyzer.ReadParens(st, 0, out int le);
            lhs = st[..le];
            eq = Analyzer.SkipWsAndComments(st, le);
        }
        else return false;
        if (eq >= st.Length || st[eq] != '=' || (eq + 1 < st.Length && st[eq + 1] is '=' or '>')) return false;
        var targets = SplitTop(lhs[1..^1], ',').Select(t => t.Trim()).ToList();
        if (targets.Count < 2) return false;
        string rhs = st[(eq + 1)..].Trim();
        List<string>? values = null;
        if (rhs.StartsWith('(') && Analyzer.FindMatchingParen(rhs, 0) == rhs.Length - 1)
            values = SplitTop(rhs[1..^1], ',').Select(v => v.Trim()).ToList();
        if (values is null || values.Count != targets.Count)
            throw Unsupported("Deconstructing a value that isn't a tuple literal `(a, b)`", st.Length > 30 ? st[..30] : st);

        var valJs = values.Select(Expr).ToList();
        string tmp = Temp("t");
        var sb = new StringBuilder($"const {tmp} = [{string.Join(", ", valJs)}];");
        for (int k = 0; k < targets.Count; k++)
        {
            string t = targets[k];
            if (t == "_") continue;
            if (allNew || TryParseDecl(t, out _) || t.StartsWith("var ", StringComparison.Ordinal))
            {
                string name = allNew ? t : LastWord(t);
                if (!IdentRe.IsMatch(name)) throw Unsupported("This deconstruction", t);
                sb.Append($" let {DeclareLocal(name)} = {tmp}[{k}];");
            }
            else
            {
                if (!AssignTargetRe.IsMatch(t)) throw Unsupported("This deconstruction", t);
                sb.Append(' ').Append(Expr($"{t} = {tmp}[{k}]")).Append(';');
            }
        }
        js = sb.ToString();
        return true;
    }

    /// <summary>`Type a = 1, b`, `var x = ...`, `const int N = 3`: the declared names and their values.</summary>
    private static bool TryParseDecl(string st, out List<(string Name, string? Init)> decls) => TryParseDecl(st, out decls, out _);

    internal static bool TryParseDecl(string st, out List<(string Name, string? Init)> decls, out string type)
    {
        type = "";
        decls = new List<(string, string?)>();
        int i = 0;
        if (st.StartsWith("const ", StringComparison.Ordinal)) i = Analyzer.SkipWsAndComments(st, 6);
        int typeStart = i;
        if (!TryReadType(st, ref i)) return false;
        type = st[typeStart..i];
        if (NotTypeWords.Contains(type)) return false;
        if (i >= st.Length) return false;
        if (!char.IsWhiteSpace(st[i]) && !(st[i - 1] is '>' or ']' or '?')) return false;
        string rest = st[i..].Trim();
        if (rest.Length == 0) return false;
        // A comma starts the next declarator only where a name (and = or the end) follows: the one in
        // new Dictionary<string, int>() is part of the initializer
        var parts = new List<string>();
        foreach (string piece in SplitTop(rest, ','))
        {
            if (parts.Count > 0 && !DeclaratorStartRe.IsMatch(piece)) parts[^1] += "," + piece;
            else parts.Add(piece);
        }
        foreach (string part in parts)
        {
            var m = DeclaratorRe.Match(part.Trim());
            if (!m.Success) return false;
            string name = m.Groups[1].Value;
            string tail = m.Groups[2].Value.Trim();
            if (NotTypeWords.Contains(name)) return false;
            if (tail.Length == 0) decls.Add((name, null));
            else if (tail[0] == '=' && !(tail.Length > 1 && tail[1] is '=' or '>')) decls.Add((name, tail[1..].Trim()));
            else return false;
        }
        return decls.Count > 0;
    }

    private static bool TryReadType(string s, ref int i)
    {
        int len = s.Length;
        if (i >= len || !(char.IsLetter(s[i]) || s[i] == '_' || s[i] == '@')) return false;
        if (s[i] == '@') i++;
        while (i < len && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '.')) i++;
        if (i < len && s[i] == '<')
        {
            int depth = 0;
            for (; i < len; i++)
            {
                char c = s[i];
                if (c == '<') depth++;
                else if (c == '>') { if (--depth == 0) { i++; break; } }
                else if (!(char.IsLetterOrDigit(c) || c is '_' or '.' or ',' or '?' or '[' or ']' or ' ' or '(' or ')')) return false;
            }
            if (depth != 0) return false;
        }
        if (i < len && s[i] == '?' && !(i + 1 < len && s[i + 1] is '?' or '.' or '[')) i++;
        while (i + 1 < len && s[i] == '[' && s[i + 1] == ']') i += 2;
        if (i < len && s[i] == '?' && !(i + 1 < len && s[i + 1] is '?' or '.' or '[')) i++;
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Expressions

    public string EmitExpr(string? raw) => Expr(StripComments(raw ?? ""));

    private string Expr(string? raw)
    {
        string code = (raw ?? "").Trim();
        if (code.Length == 0) return "null";

        while (code.StartsWith('(') && Analyzer.FindMatchingParen(code, 0) == code.Length - 1)
        {
            string inner = code[1..^1].Trim();
            if (SplitTop(inner, ',').Count > 1) throw Unsupported("A tuple `(a, b)`", code.Length > 30 ? code[..30] : code);
            code = inner;
        }
        if (code.Length == 0) return "null";

        var jm = JsxWholeRe.Match(code);
        if (jm.Success)
            return EmitJsxVnode(_jsxNodes[int.Parse(jm.Groups[1].Value)]);

        int asg = FindTopLevelAssignment(code);
        if (asg >= 0)
        {
            int opStart = asg;
            if (asg > 0 && "+-*/%&|^".Contains(code[asg - 1])) opStart = asg - 1;
            if (asg > 1 && code[asg - 1] == '?' && code[asg - 2] == '?') opStart = asg - 2; // ??=
            if (asg > 1 && code[asg - 1] is '<' or '>' && code[asg - 2] == code[asg - 1]) opStart = asg - 2; // <<= >>=
            string lhs = code[..opStart].Trim();
            if (AssignTargetRe.IsMatch(lhs))
            {
                CheckAssignable(lhs, true);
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
                    return $"__pe.cs.put({TranspileTokens(lhs[..open])}, {Expr(lhs[(open + 1)..^1])}, {Expr(code[(asg + 1)..])})";
                }
                if (op is "&=" or "|=" or "^=" && IdentRe.IsMatch(lhs) && (IsBool(lhs) || IsBool(code[(asg + 1)..])))
                    return $"{TranspileTokens(lhs)} = !!({TranspileTokens(lhs)} {op[..1]} ({Expr(code[(asg + 1)..])}))";
                return $"{TranspileTokens(lhs)} {op} {Expr(code[(asg + 1)..])}";
            }
            if (lhs.StartsWith('(')) throw Unsupported("This assignment", lhs.Length > 30 ? lhs[..30] : lhs);
        }

        int arrow = FindLambdaArrow(code);
        if (arrow >= 0) return EmitLambdaExpr(code, arrow);

        if (_flow is not null)
        {
            CheckAssignable(code);
            if (!_handlerText && FlowExpr(code) is string js) return js;
        }

        var tern = SplitTernary(code);
        if (tern is not null)
        {
            _usedCs.Add("truthy");
            return $"(__pe.cs.truthy({Expr(tern[0])}) ? ({Expr(tern[1])}) : ({Expr(tern[2])}))";
        }

        // In JavaScript, true | false is 1
        return CSharpScan.BitOperands(code) is { } bits && bits.Any(IsBool) ? $"!!({TranspileTokens(code)})" : TranspileTokens(code);
    }

    private string EmitLambdaExpr(string code, int arrow)
    {
        string lhs = code[..arrow].Trim();
        string rhs = code[(arrow + 2)..].Trim();
        bool isAsync = false;
        if (lhs.StartsWith("async ", StringComparison.Ordinal)) { lhs = lhs[6..].Trim(); isAsync = true; }
        if (lhs.StartsWith("static ", StringComparison.Ordinal)) lhs = lhs[7..].Trim();
        if (lhs.StartsWith('(') && lhs.EndsWith(')')) lhs = lhs[1..^1].Trim();
        if (lhs.Length > 0 && !lhs.Split(',').All(p => IdentRe.IsMatch(LastWord(p.Trim()))))
            throw Unsupported("This lambda", code.Length > 30 ? code[..30] : code);

        var parameters = new List<string>();
        if (lhs.Length > 0)
            foreach (string p in lhs.Split(',')) parameters.Add(LastWord(p.Trim()));

        var saved = SaveScope();
        _lambdaDepth++;
        try
        {
            Forget(rhs);
            var jsParams = parameters.Select(p => p == "_" ? "_" : DeclareLocal(p)).ToList();
            var changed = CSharpScan.Changes(rhs).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            foreach (string p in parameters) if (p != "_" && !changed.Contains(p)) _fixed.Add(p);
            string bodyJs = rhs.StartsWith('{') && Analyzer.FindMatchingBrace(rhs, 0) == rhs.Length - 1
                ? $"{{ {Block(rhs[1..^1], true)} }}"
                : $"({Expr(rhs)})";
            return $"{(isAsync ? "async " : "")}({string.Join(", ", jsParams)}) => {bodyJs}";
        }
        finally
        {
            _lambdaDepth--;
            RestoreScope(saved);
            Forget(rhs);
        }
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
                    if (Analyzer.SkipString(inner, ref j)) continue;
                    if (inner[j] == '{') depth++;
                    else if (inner[j] == '}') depth--;
                    if (depth > 0) j++;
                }
                string expr = inner.Substring(start, j - start).Trim();
                sb.Append("${").Append(FormattedValue(expr)).Append('}');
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

    /// <summary>{expr} or {expr:N2} of an interpolated string, as C# writes it.</summary>
    private string FormattedValue(string expr)
    {
        if (FindTopChar(expr, ',') >= 0) throw Unsupported($"The alignment in `{{{expr}}}`", expr);
        int colon = FindTopChar(expr, ':');
        if (colon < 0)
        {
            // As C# writes the value: null is "", true "True" (a template literal writes "null" and "true")
            _usedCs.Add("str");
            return $"__pe.cs.str({Expr(expr)})";
        }
        return FormatJs(Expr(expr[..colon]), expr[(colon + 1)..], expr);
    }

    /// <summary>value.ToString(format) for the formats the browser has: N, F and D (with digits).</summary>
    private string FormatJs(string valueJs, string format, string needle)
    {
        var m = FormatSpecRe.Match(format.Trim());
        if (!m.Success) throw Unsupported($"The format \"{format}\"", needle);
        string digits = m.Groups[2].Value;
        switch (char.ToUpperInvariant(m.Groups[1].Value[0]))
        {
            case 'N':
                _usedCs.Add("formatNumber");
                return $"__pe.cs.formatNumber({valueJs}, {(digits.Length == 0 ? "2" : digits)})";
            case 'F':
                _usedCs.Add("formatFixed");
                return $"__pe.cs.formatFixed({valueJs}, {(digits.Length == 0 ? "2" : digits)})";
            default:
                _usedCs.Add("formatInt");
                return $"__pe.cs.formatInt({valueJs}, {(digits.Length == 0 ? "0" : digits)})";
        }
    }

    /// <summary>Where c is at the top level of an expression (outside brackets and strings), or -1.</summary>
    private static int FindTopChar(string s, char c)
    {
        int pd = 0, bd = 0, sd = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (Analyzer.SkipString(s, ref i)) { i--; continue; }
            char ch = s[i];
            if (ch == '(') pd++;
            else if (ch == ')') pd--;
            else if (ch == '{') bd++;
            else if (ch == '}') bd--;
            else if (ch == '[') sd++;
            else if (ch == ']') sd--;
            else if (ch == c && pd == 0 && bd == 0 && sd == 0)
            {
                if (c == ':' && ((i + 1 < s.Length && s[i + 1] == ':') || (i > 0 && s[i - 1] == ':'))) continue;
                return i;
            }
        }
        return -1;
    }

    /// <summary>s split at top-level sep (outside brackets and strings).</summary>
    private static List<string> SplitTop(string s, char sep)
    {
        var parts = new List<string>();
        int pd = 0, bd = 0, sd = 0, start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (Analyzer.SkipString(s, ref i)) { i--; continue; }
            char c = s[i];
            if (c == '(') pd++;
            else if (c == ')') pd--;
            else if (c == '{') bd++;
            else if (c == '}') bd--;
            else if (c == '[') sd++;
            else if (c == ']') sd--;
            else if (c == sep && pd == 0 && bd == 0 && sd == 0)
            {
                parts.Add(s[start..i]);
                start = i + 1;
            }
        }
        parts.Add(s[start..]);
        if (sep == ',' && parts.Count == 1 && parts[0].Trim().Length == 0) parts.Clear();
        return parts;
    }

    /// <summary>Where word stands at the top level of s, as a word of its own, or -1.</summary>
    private static int FindTopWord(string s, string word)
    {
        int pd = 0, sd = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (Analyzer.SkipString(s, ref i)) { i--; continue; }
            char c = s[i];
            if (c == '(') pd++;
            else if (c == ')') pd--;
            else if (c == '[') sd++;
            else if (c == ']') sd--;
            else if (pd == 0 && sd == 0 && string.CompareOrdinal(s, i, word, 0, word.Length) == 0
                && (i == 0 || !(char.IsLetterOrDigit(s[i - 1]) || s[i - 1] == '_'))
                && (i + word.Length >= s.Length || !(char.IsLetterOrDigit(s[i + word.Length]) || s[i + word.Length] == '_')))
                return i;
        }
        return -1;
    }

    /// <summary>Code with its comments made blanks (strings kept).</summary>
    private static string StripComments(string code)
    {
        if (code.IndexOf('/') < 0) return code;
        var sb = new StringBuilder(code.Length);
        int i = 0, len = code.Length;
        while (i < len)
        {
            int s = i;
            if (Analyzer.SkipString(code, ref i)) { sb.Append(code, s, i - s); continue; }
            char c = code[i];
            if (c == '/' && i + 1 < len && code[i + 1] == '/')
            {
                while (i < len && code[i] != '\n') i++;
                sb.Append(' ');
                continue;
            }
            if (c == '/' && i + 1 < len && code[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < len && !(code[i] == '*' && code[i + 1] == '/')) { if (code[i] == '\n') sb.Append('\n'); i++; }
                i = Math.Min(len, i + 2);
                sb.Append(' ');
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private string TranspileTokens(string code)
    {
        var o = new StringBuilder();
        int len = code.Length, i = 0;
        int operand = -1; // where in o the last operand starts, while nothing but blanks came after it

        while (i < len)
        {
            char c = code[i];
            if (char.IsWhiteSpace(c)) { o.Append(c); i++; continue; }

            if (code.AsSpan(i).StartsWith("__lyn_jsx__("))
            {
                int close = code.IndexOf(')', i + 12);
                int idx = int.Parse(code.Substring(i + 12, close - i - 12));
                operand = o.Length;
                o.Append(EmitJsxVnode(_jsxNodes[idx]));
                i = close + 1;
                continue;
            }

            if (c == '"' && code.AsSpan(i).StartsWith("\"\"\""))
                throw Unsupported("A raw string literal \"\"\"...\"\"\"", "\"\"\"");

            // C# interpolated string $"..."
            if (c == '$' && i + 1 < len && code[i + 1] == '"')
            {
                int s = i;
                Analyzer.SkipString(code, ref i);
                operand = o.Length;
                o.Append(TranspileInterpolatedString(code.Substring(s, i - s)));
                continue;
            }
            if (c == '$' && i + 2 < len && code[i + 1] == '@' && code[i + 2] == '"' || c == '@' && i + 2 < len && code[i + 1] == '$')
                throw Unsupported("A verbatim interpolated string $@\"...\"", "$@\"");

            // Verbatim string @"..."
            if (c == '@' && i + 1 < len && code[i + 1] == '"')
            {
                int s = i;
                Analyzer.SkipString(code, ref i);
                string lit = code.Substring(s + 2, i - s - 3).Replace("\"\"", "\"");
                operand = o.Length;
                o.Append(LynJson.Quote(lit));
                continue;
            }

            if (c is '"' or '\'')
            {
                int s = i;
                Analyzer.SkipString(code, ref i);
                operand = o.Length;
                o.Append(code, s, i - s);
                if (i < len && code[i] == 'u' && i + 1 < len && code[i + 1] == '8') throw Unsupported("A UTF-8 string literal", "u8");
                continue;
            }

            if (c == '(')
            {
                string inner = Analyzer.ReadParens(code, i, out int pEnd);
                if (IsCSharpCast(inner, code, pEnd))
                {
                    string type = inner.Trim();
                    int opEnd = ReadOperandEnd(code, pEnd);
                    string val = Expr(code[pEnd..opEnd]);
                    operand = o.Length;
                    // (int)x drops the fraction, as C# does; other casts are only for the C# compiler
                    o.Append(IntegralCasts.Contains(type.TrimEnd('?')) ? $"Math.trunc({val})" : $"({val})");
                    i = opEnd;
                    continue;
                }
                operand = o.Length;
                o.Append('(').Append(Expr(inner)).Append(')');
                i = pEnd;
                continue;
            }

            if (c == '[')
            {
                int close = Analyzer.FindMatchingBracket(code, i);
                if (close < 0) throw Unsupported("An unclosed `[`", code[i..Math.Min(len, i + 20)]);
                string inner = code[(i + 1)..close];
                if (operand >= 0)
                {
                    if (inner.TrimStart().StartsWith('^') || inner.Contains("..", StringComparison.Ordinal))
                        throw Unsupported("An index from the end or a range (`[^1]`, `[1..]`)", "[" + inner + "]");
                    o.Append('[').Append(Expr(inner)).Append(']');
                }
                else
                {
                    // A collection expression [1, 2, ..xs]
                    operand = o.Length;
                    var items = SplitTop(inner, ',').Select(it => it.Trim()).Where(it => it.Length > 0)
                        .Select(it => it.StartsWith("..", StringComparison.Ordinal) ? "..." + Expr(it[2..]) : Expr(it));
                    o.Append('[').Append(string.Join(", ", items)).Append(']');
                }
                i = close + 1;
                continue;
            }

            if (char.IsDigit(c) || (c == '.' && operand < 0 && i + 1 < len && char.IsDigit(code[i + 1])))
            {
                operand = o.Length;
                o.Append(ReadNumber(code, ref i));
                continue;
            }

            if (char.IsLetter(c) || c == '_' || (c == '@' && i + 1 < len && (char.IsLetter(code[i + 1]) || code[i + 1] == '_')))
            {
                if (c == '@') i++;
                int s = i++;
                while (i < len && (char.IsLetterOrDigit(code[i]) || code[i] == '_')) i++;
                string word = code.Substring(s, i - s);
                int start = o.Length;
                if (Word(code, word, ref i, o))
                {
                    operand = start;
                    continue;
                }
                operand = -1;
                continue;
            }

            // Member access: x.Name, x?.Name
            bool optional = c == '?' && i + 1 < len && code[i + 1] == '.' && !(i + 2 < len && char.IsDigit(code[i + 2]));
            if ((c == '.' || optional) && operand >= 0)
            {
                int ms = i + (optional ? 2 : 1);
                ms = Analyzer.SkipWsAndComments(code, ms);
                // e.target.@checked: a C# keyword written as a name is the DOM property of that name
                if (ms + 1 < len && code[ms] == '@' && (char.IsLetter(code[ms + 1]) || code[ms + 1] == '_')) ms++;
                int me = ms;
                while (me < len && (char.IsLetterOrDigit(code[me]) || code[me] == '_')) me++;
                if (me > ms)
                {
                    string member = code[ms..me];
                    string target = o.ToString(operand, o.Length - operand).TrimEnd();
                    o.Length = operand;
                    int after = Analyzer.SkipWsAndComments(code, me);
                    if (after < len && code[after] == '<' && TrySkipTypeArgs(code, after, out int ta) && ta < len && code[Analyzer.SkipWsAndComments(code, ta)] == '(')
                        throw Unsupported($"The generic method call `.{member}<...>(...)`", "." + member);
                    if (after < len && code[after] == '(')
                    {
                        string inner = Analyzer.ReadParens(code, after, out int pEnd);
                        var args = Analyzer.SplitArgs(inner);
                        o.Append(Method(target, member, args, optional));
                        i = pEnd;
                    }
                    else
                    {
                        o.Append(Property(target, member, optional));
                        i = me;
                    }
                    continue;
                }
            }
            if (optional) { o.Append("?."); i += 2; continue; }
            if (c == '?' && i + 1 < len && code[i + 1] == '[') { o.Append("?.["); i += 2; operand = -1; continue; }

            if (c == '.' && i + 1 < len && code[i + 1] == '.') throw Unsupported("A range `..`", "..");
            if (c == ':' && i + 1 < len && code[i + 1] == ':') throw Unsupported("`::`", "::");
            if (c == '=' && i + 1 < len && code[i + 1] == '>') throw Unsupported("This lambda", "=>");
            if (code.AsSpan(i).StartsWith("==") && !code.AsSpan(i).StartsWith("===")) { o.Append("==="); i += 2; operand = -1; continue; }
            if (code.AsSpan(i).StartsWith("!=") && !code.AsSpan(i).StartsWith("!==")) { o.Append("!=="); i += 2; operand = -1; continue; }
            if (c == '!' && IsNullForgivingPostfix(code, i)) { i++; continue; }
            if ((c == '+' || c == '-') && i + 1 < len && code[i + 1] == c) { o.Append(c).Append(c); i += 2; continue; } // x++ keeps x an operand

            o.Append(c);
            operand = -1;
            i++;
        }

        return o.ToString();
    }

    /// <summary>A numeric literal as JavaScript writes it: C# suffixes and digit separators dropped.</summary>
    private static string ReadNumber(string code, ref int i)
    {
        int len = code.Length, s = i;
        if (code[i] == '0' && i + 1 < len && code[i + 1] is 'x' or 'X' or 'b' or 'B')
        {
            i += 2;
            while (i < len && (char.IsAsciiHexDigit(code[i]) || code[i] == '_')) i++;
        }
        else
        {
            while (i < len && (char.IsDigit(code[i]) || code[i] == '_')) i++;
            if (i + 1 < len && code[i] == '.' && char.IsDigit(code[i + 1]))
            {
                i++;
                while (i < len && (char.IsDigit(code[i]) || code[i] == '_')) i++;
            }
            if (i < len && code[i] is 'e' or 'E' && i + 1 < len && (char.IsDigit(code[i + 1]) || (code[i + 1] is '+' or '-' && i + 2 < len && char.IsDigit(code[i + 2]))))
            {
                i += 2;
                while (i < len && char.IsDigit(code[i])) i++;
            }
        }
        string lit = code[s..i].Replace("_", "");
        while (i < len && code[i] is 'm' or 'M' or 'd' or 'D' or 'f' or 'F' or 'l' or 'L' or 'u' or 'U') i++;
        if (i < len && (char.IsLetter(code[i]) || code[i] == '_')) throw Unsupported($"The literal `{code[s..(i + 1)]}`", code[s..(i + 1)]);
        return lit;
    }

    /// <summary>Where the operand of a cast that starts at pos ends (a unary expression: -x, f(x).y[0], ...).</summary>
    private static int ReadOperandEnd(string code, int pos)
    {
        int len = code.Length;
        int i = Analyzer.SkipWsAndComments(code, pos);
        while (i < len && code[i] is '-' or '+' or '!' or '~') i = Analyzer.SkipWsAndComments(code, i + 1);
        if (i >= len) return len;
        char c = code[i];
        if (c == '(')
        {
            string inner = Analyzer.ReadParens(code, i, out int pe);
            if (IsCSharpCast(inner, code, pe)) return ReadOperandEnd(code, pe);
            i = pe;
        }
        else if (c is '"' or '\'' || (c is '$' or '@' && i + 1 < len && code[i + 1] == '"'))
        {
            Analyzer.SkipString(code, ref i);
        }
        else if (char.IsDigit(c))
        {
            ReadNumber(code, ref i);
        }
        else if (char.IsLetter(c) || c is '_' or '@')
        {
            if (c == '@') i++;
            int ws = i;
            while (i < len && (char.IsLetterOrDigit(code[i]) || code[i] == '_')) i++;
            if (code[ws..i] == "new")
            {
                i = Analyzer.SkipWsAndComments(code, i);
                while (i < len && (char.IsLetterOrDigit(code[i]) || code[i] is '_' or '.')) i++;
                if (i < len && code[i] == '<') TrySkipTypeArgs(code, i, out i);
            }
        }
        // Postfix: .member, ?.member, (args), [index], !
        while (i < len)
        {
            int j = Analyzer.SkipWsAndComments(code, i);
            if (j >= len) return i;
            char d = code[j];
            if (d == '.' && j + 1 < len && (char.IsLetter(code[j + 1]) || code[j + 1] == '_'))
            {
                j++;
                while (j < len && (char.IsLetterOrDigit(code[j]) || code[j] == '_')) j++;
                i = j;
            }
            else if (d == '?' && j + 1 < len && code[j + 1] == '.') { i = j + 2; }
            else if (d == '(') { Analyzer.ReadParens(code, j, out i); }
            else if (d == '[') { i = Analyzer.FindMatchingBracket(code, j) + 1; }
            else if (d == '!' && !(j + 1 < len && code[j + 1] == '=')) { i = j + 1; }
            else return i;
        }
        return i;
    }

    private static bool TrySkipTypeArgs(string code, int lt, out int end)
    {
        end = lt;
        int depth = 0;
        for (int j = lt; j < code.Length; j++)
        {
            char c = code[j];
            if (c == '<') depth++;
            else if (c == '>') { if (--depth == 0) { end = j + 1; return true; } }
            else if (!(char.IsLetterOrDigit(c) || c is '_' or '.' or ',' or '?' or '[' or ']' or ' ')) return false;
        }
        return false;
    }

    /// <summary>
    /// A word in an expression (a name, keyword, call or constructor) at code[..i] = word: appends its JavaScript
    /// and returns whether it is an operand (members may follow it).
    /// </summary>
    private bool Word(string code, string word, ref int i, StringBuilder o)
    {
        int len = code.Length;

        // `is null` / `is not null`
        if (word == "is")
        {
            int j = Analyzer.SkipWsAndComments(code, i);
            if (code.AsSpan(j).StartsWith("not null") && (j + 8 >= len || !char.IsLetterOrDigit(code[j + 8])))
            {
                o.Append("!= null");
                i = j + 8;
                return false;
            }
            if (code.AsSpan(j).StartsWith("null") && (j + 4 >= len || !char.IsLetterOrDigit(code[j + 4])))
            {
                o.Append("== null");
                i = j + 4;
                return false;
            }
            throw Unsupported("A type or value pattern after `is` (only `is null` and `is not null` are translated)", "is");
        }
        if (word is "true" or "false" or "null") { o.Append(word); return true; }
        if (word == "await")
        {
            o.Append("await ");
            if (!_inHandler || _lambdaDepth > 0) throw Unsupported("`await` outside an event handler's own body", "await");
            _needsAsync = true;
            return false;
        }
        if (word == "from")
        {
            int j = Analyzer.SkipWsAndComments(code, i);
            int k = j;
            while (k < len && (char.IsLetterOrDigit(code[k]) || code[k] == '_')) k++;
            if (k > j && LeadingWord(code[Analyzer.SkipWsAndComments(code, k)..]) == "in")
                throw Unsupported("A LINQ query expression (from ... select)", "from");
        }
        if (UnsupportedWords.TryGetValue(word, out string? what) && !_locals.Contains(word))
            throw Unsupported(what, word);

        // `new Type<...>(...)`
        if (word == "new")
        {
            o.Append(EmitNewExpr(code, ref i));
            return true;
        }

        int wsAfter = Analyzer.SkipWsAndComments(code, i);
        bool isCall = wsAfter < len && code[wsAfter] == '(';
        if (!isCall && wsAfter < len && code[wsAfter] == '<' && TrySkipTypeArgs(code, wsAfter, out int ta)
            && Analyzer.SkipWsAndComments(code, ta) is int afterTa && afterTa < len && code[afterTa] == '(')
            throw Unsupported($"The generic method call `{word}<...>(...)`", word + "<");

        // `list(...)` / `listOf(...)` -> `[...]`
        if ((word == "list" || word == "listOf") && isCall)
        {
            string inner = Analyzer.ReadParens(code, wsAfter, out int pEnd);
            var elems = Analyzer.SplitArgs(inner).Select(Expr);
            o.Append('[').Append(string.Join(", ", elems)).Append(']');
            i = pEnd;
            return true;
        }

        // `dict(k1, v1, ...)` / `mapOf(k1, v1, ...)` / `stringMap(...)` -> `({"k1": v1, ...})`, or
        // `__pe.cs.dict(k1, v1, ...)` when a literal can't keep the keys and their order
        if ((word == "dict" || word == "mapOf" || word == "stringMap") && isCall)
        {
            string inner = Analyzer.ReadParens(code, wsAfter, out int pEnd);
            o.Append(EmitDict(Analyzer.SplitArgs(inner)));
            i = pEnd;
            return true;
        }

        // `Permissions.Allowed(k)` -> `__pe.cs.is_allowed(k)`
        if (word == "Permissions" && code.AsSpan(i).StartsWith(".Allowed("))
        {
            _usedCs.Add("is_allowed");
            var args = Analyzer.SplitArgs(Analyzer.ReadParens(code, i + 8, out int pEnd));
            string kJs = args.Count == 0 ? "\"\"" : Expr(args[0]);
            o.Append($"__pe.cs.is_allowed({kJs})");
            i = pEnd;
            return true;
        }

        // `Math.Max/Min/Floor/Ceiling/Round/Abs` -> JS `Math.*`
        if (word == "Math" && i < len && code[i] == '.')
        {
            int ms = i + 1, me = ms;
            while (me < len && char.IsLetterOrDigit(code[me])) me++;
            string mName = code.Substring(ms, me - ms);
            if (mName is "PI" or "E") { o.Append("Math." + mName); i = me; return true; }
            string? jsMath = mName switch
            {
                "Max" or "max" => "max",
                "Min" or "min" => "min",
                "Floor" or "floor" => "floor",
                "Ceiling" or "ceil" => "ceil",
                "Abs" or "abs" => "abs",
                "Pow" or "pow" => "pow",
                "Sqrt" or "sqrt" => "sqrt",
                "Truncate" or "trunc" => "trunc",
                "Sign" => "sign",
                "Log" => "log",
                "Log10" => "log10",
                "Log2" => "log2",
                "Exp" => "exp",
                "Sin" => "sin",
                "Cos" => "cos",
                "Tan" => "tan",
                "Atan" => "atan",
                "Atan2" => "atan2",
                "Cbrt" => "cbrt",
                _ => null
            };
            int open = Analyzer.SkipWsAndComments(code, me);
            if (open < len && code[open] == '(')
            {
                var args = Analyzer.SplitArgs(Analyzer.ReadParens(code, open, out int pEnd)).Select(Expr).ToList();
                if (mName is "Round" or "round")
                {
                    // Math.Round rounds a half to the even digit (Math.round goes up): round(v, d) is AwayFromZero
                    _usedCs.Add("roundEven");
                    o.Append($"__pe.cs.roundEven({string.Join(", ", args)})");
                }
                else if (mName == "Clamp" && args.Count == 3) o.Append($"Math.min(Math.max({args[0]}, {args[1]}), {args[2]})");
                else if (jsMath is null) throw Unsupported($"`Math.{mName}(...)`", "Math." + mName);
                else o.Append($"Math.{jsMath}({string.Join(", ", args)})");
                i = pEnd;
                return true;
            }
            throw Unsupported($"`Math.{mName}`", "Math." + mName);
        }

        // string.IsNullOrEmpty(x) and the like, int.MaxValue
        if (word is "string" or "String" or "int" or "long" or "double" or "decimal" or "bool" or "char" or "float" or "Int32" or "Int64" or "Double"
            && i < len && code[i] == '.')
        {
            int ms = i + 1, me = ms;
            while (me < len && (char.IsLetterOrDigit(code[me]) || code[me] == '_')) me++;
            string member = code[ms..me];
            int open = Analyzer.SkipWsAndComments(code, me);
            int pe2 = me;
            var args = open < len && code[open] == '(' ? Analyzer.SplitArgs(Analyzer.ReadParens(code, open, out pe2)).Select(Expr).ToList() : null;
            int end = args is null ? me : pe2;
            string? js = (word.ToLowerInvariant(), member, args?.Count) switch
            {
                ("string", "Empty", null) => "\"\"",
                ("string", "IsNullOrEmpty", 1) => Use("size", $"(__pe.cs.size({args![0]}) === 0)"),
                ("string", "IsNullOrWhiteSpace", 1) => Use("trim", $"(__pe.cs.trim({args![0]}) === \"\")"),
                ("string", "Join", 2) => Use("join", $"__pe.cs.join({args![0]}, {args![1]})"),
                ("string", "Concat", > 0) => Use("str", "(" + string.Join(" + ", args!.Select(a => $"__pe.cs.str({a})")) + ")"),
                ("int" or "int32", "MaxValue", null) => "2147483647",
                ("int" or "int32", "MinValue", null) => "-2147483648",
                ("long" or "int64", "MaxValue", null) => "9223372036854775807",
                ("long" or "int64", "MinValue", null) => "-9223372036854775808",
                ("double", "NaN", null) => "NaN",
                ("double", "PositiveInfinity", null) => "Infinity",
                ("double", "NegativeInfinity", null) => "-Infinity",
                ("double", "MaxValue", null) => "Number.MAX_VALUE",
                ("double", "Epsilon", null) => "Number.MIN_VALUE",
                ("double", "IsNaN", 1) => $"Number.isNaN({args![0]})",
                _ => null
            };
            if (js is null) throw Unsupported($"`{word}.{member}`{(args is null ? "" : "(...)")} (use toInt(...), num(...) or str(...))", word + "." + member);
            o.Append(js);
            i = end;
            return true;
        }

        // `Page.path` / `Page.title(...)` / `Page.head(...)` / `Page.redirect(...)`
        if (word == "Page" && i < len && code[i] == '.')
        {
            if (code.AsSpan(i).StartsWith(".path") || code.AsSpan(i).StartsWith(".Path"))
            {
                _usedModules.Add("nav");
                o.Append("location.pathname");
                i += 5;
                if (code.AsSpan(i).StartsWith("()")) i += 2;
                return true;
            }
            foreach (string pm in new[] { "title", "Title", "head", "Head", "redirect", "Redirect" })
            {
                if (code.AsSpan(i).StartsWith("." + pm + "("))
                {
                    string aJs = Expr(Analyzer.ReadParens(code, i + 1 + pm.Length, out int pEnd));
                    string low = pm.ToLowerInvariant();
                    if (low == "title") o.Append($"(document.title = {aJs})");
                    else if (low == "head") o.Append($"__lyn.head({aJs})");
                    else { _usedModules.Add("nav"); o.Append($"__lyn.navigate({aJs}, {{ replace: true }})"); }
                    i = pEnd;
                    return true;
                }
            }
            throw Unsupported("This use of `Page`", "Page.");
        }

        // `navigate(url, dict("shallow", true))`
        if (word == "navigate" && isCall && !_locals.Contains(word))
        {
            _usedModules.Add("nav");
            var args = Analyzer.SplitArgs(Analyzer.ReadParens(code, wsAfter, out int pEnd));
            string urlJs = args.Count == 0 ? "\"\"" : Expr(args[0]);
            string optsJs = args.Count > 1 ? Expr(args[1]) : "{}";
            o.Append($"__lyn.navigate({urlJs}, {optsJs})");
            i = pEnd;
            return true;
        }

        // `callVar.data` / `.status` / `.progress` / `.run(...)`
        if (_callVars.TryGetValue(word, out int callIdx) && i < len && code[i] == '.' && !_locals.Contains(word))
        {
            if (code.AsSpan(i).StartsWith(".run(") || code.AsSpan(i).StartsWith(".Run("))
            {
                if (!_inHandler || _lambdaDepth > 0) throw Unsupported($"`{word}.run(...)` outside an event handler's own body", word + ".");
                _usedModules.Add("call");
                _needsAsync = true;
                var aJs = new List<string> { callIdx.ToString(CultureInfo.InvariantCulture) };
                string callInner = Analyzer.ReadParens(code, i + 4, out int pEnd);
                foreach (var a in Analyzer.SplitArgs(callInner))
                    aJs.Add(Expr(a));
                o.Append($"(await s.__call({string.Join(", ", aJs)}))");
                i = pEnd;
                return true;
            }
            int ps = i + 1, pe = ps;
            while (pe < len && (char.IsLetterOrDigit(code[pe]) || code[pe] == '_')) pe++;
            if (CallSlots.TryGetValue(code.Substring(ps, pe - ps), out string? slot))
            {
                o.Append($"s.{word}_{slot}");
                i = pe;
                return true;
            }
        }

        // Function call `fn(...)`
        if (isCall)
        {
            string inner = Analyzer.ReadParens(code, wsAfter, out int pEnd);
            var aJs = Analyzer.SplitArgs(inner).Select(Expr).ToList();
            i = pEnd;

            if (_locals.Contains(word))
            {
                o.Append($"{ResolveVar(word)}({string.Join(", ", aJs)})");
                return true;
            }
            if (_serverFns.Contains(word))
            {
                if (_late is not null)
                    throw new UnsupportedCodeException($"{word}() would run again for it, as a request of its own.", word + "(");
                _usedModules.Add("server");
                _serverCalls.Add(word);
                if (_inHandler)
                {
                    if (_lambdaDepth > 0)
                        throw Unsupported($"Calling the server function {word}() inside a lambda or local function", word + "(");
                    _needsAsync = true;
                    o.Append($"(await __lyn.callServer({LynJson.Quote(word)}, [{string.Join(", ", aJs)}]))");
                }
                else
                {
                    // In markup: the value comes from the server, and the island updates when it arrives
                    string site = _lambdaDepth > 0 ? "null" : (++_siteSeq).ToString(CultureInfo.InvariantCulture);
                    o.Append($"__lyn.serverValue({LynJson.Quote(word)}, [{string.Join(", ", aJs)}], {site})");
                }
                return true;
            }
            if (_serverOnlyFns.Contains(word))
                throw new UnsupportedCodeException($"{word}() is a private function or a [Route] endpoint, so the browser can't call it. Make it a public server function (lowercase, `public`) to call it from browser code.", word + "(");
            if (word is "isAllowed" or "is_allowed")
            {
                _usedCs.Add("is_allowed");
                o.Append($"__pe.cs.is_allowed({(aJs.Count == 0 ? "\"\"" : aJs[0])})");
                return true;
            }
            if (CsFuncs.Contains(word))
            {
                _usedCs.Add(word);
                o.Append($"__pe.cs.{word}({string.Join(", ", aJs)})");
                return true;
            }
            if (BrowserGlobals.Contains(word))
            {
                o.Append($"{word}({string.Join(", ", aJs)})");
                return true;
            }
            throw new UnsupportedCodeException(
                $"{word}() is not available in the browser: it isn't a public server function of any .lyncs file, a helper of docs/browser-stdlib.md or a browser function. Make it a public server function, or compute it on the server.",
                word + "(");
        }

        o.Append(ResolveVar(word));
        return true;
    }

    /// <summary>The JavaScript of `new ...` (code[..i] is "new").</summary>
    private string EmitNewExpr(string code, ref int i)
    {
        int len = code.Length;
        int j = Analyzer.SkipWsAndComments(code, i);
        // new[] { a, b }
        if (j + 1 < len && code[j] == '[' && code[j + 1] == ']')
        {
            int b = Analyzer.SkipWsAndComments(code, j + 2);
            if (b >= len || code[b] != '{') throw Unsupported("This `new[]`", "new[");
            int be = Analyzer.FindMatchingBrace(code, b);
            i = be + 1;
            return "[" + string.Join(", ", Analyzer.SplitArgs(code[(b + 1)..be]).Select(Expr)) + "]";
        }
        if (j < len && code[j] == '(') throw Unsupported("`new()` without a type (write `new List<T>()`, `new Dict()`, ...)", "new(");
        if (j < len && code[j] == '{') throw Unsupported("An anonymous type `new { ... }` (use dict(...))", "new {");
        int ts = j;
        while (j < len && (char.IsLetterOrDigit(code[j]) || code[j] is '_' or '.')) j++;
        string type = code[ts..j];
        if (j < len && code[j] == '<') { if (!TrySkipTypeArgs(code, j, out j)) throw Unsupported($"`new {type}<...>`", "new " + type); }
        j = Analyzer.SkipWsAndComments(code, j);
        if (j < len && code[j] == '[') throw Unsupported($"An array `new {type}[...]` (use list(...))", "new " + type);
        List<string> args = new();
        bool hasArgs = false;
        if (j < len && code[j] == '(')
        {
            args = Analyzer.SplitArgs(Analyzer.ReadParens(code, j, out int pEnd));
            hasArgs = true;
            j = pEnd;
        }
        string? init = null;
        int k = Analyzer.SkipWsAndComments(code, j);
        if (k < len && code[k] == '{')
        {
            int be = Analyzer.FindMatchingBrace(code, k);
            init = code[(k + 1)..be];
            j = be + 1;
        }
        if (type.Length == 0 || (!hasArgs && init is null)) throw Unsupported($"`new {type}`", "new " + type);
        i = j;

        int dot = type.LastIndexOf('.');
        string simple = dot >= 0 ? type[(dot + 1)..] : type;
        string? first = args.Count == 0 ? null : Expr(args[0]);
        var items = init is null ? new List<string>() : Analyzer.SplitArgs(init);
        if (NewList.Contains(simple) || NewSet.Contains(simple))
        {
            string baseJs = first is null ? "" : $"...Array.from(({first}) || [])";
            var all = new List<string>();
            if (baseJs.Length > 0) all.Add(baseJs);
            foreach (var it in items)
            {
                if (it.TrimStart().StartsWith('{') || it.TrimStart().StartsWith('[')) throw Unsupported($"This `new {simple}` initializer", "new " + type);
                all.Add(Expr(it));
            }
            string arr = $"[{string.Join(", ", all)}]";
            return NewSet.Contains(simple) ? $"Array.from(new Set({arr}))" : arr;
        }
        if (NewMap.Contains(simple))
        {
            if (items.Count == 0)
            {
                if (first is null) return "({})";
                // A copy keeps the keys in the source's order: {...m} would list "10" and "2" first
                _usedCs.Add("copyMap");
                return $"__pe.cs.copyMap({first})";
            }
            if (first is not null) throw Unsupported($"A `new {simple}(...)` copy with an initializer", "new " + type);
            var kv = new List<string>();
            foreach (string it in items)
            {
                string e = it.Trim();
                if (e.StartsWith('{') && e.EndsWith('}'))
                {
                    var pair = Analyzer.SplitArgs(e[1..^1]);
                    if (pair.Count != 2) throw Unsupported($"This `new {simple}` initializer", "new " + type);
                    kv.Add(pair[0]);
                    kv.Add(pair[1]);
                }
                else if (e.StartsWith('[') && Analyzer.FindMatchingBracket(e, 0) is int cb && cb > 0
                    && e[(cb + 1)..].TrimStart() is string tail && tail.StartsWith('=') && !tail.StartsWith("=="))
                {
                    kv.Add(e[1..cb]);
                    kv.Add(tail[1..]);
                }
                else throw Unsupported($"This `new {simple}` initializer", "new " + type);
            }
            return EmitDict(kv);
        }
        if (init is not null) throw Unsupported($"An object initializer `new {type} {{ ... }}`", "new " + type);
        if (simple.EndsWith("Exception", StringComparison.Ordinal) || simple.EndsWith("Error", StringComparison.Ordinal))
        {
            // The type's name goes with it, so a catch (FormatException) clause can tell
            _usedCs.Add("error");
            return $"__pe.cs.error({LynJson.Quote(simple)}{(first is null ? "" : ", " + first)})";
        }
        if (NewBrowser.Contains(type) || (NewBrowser.Contains(simple) && type == simple))
        {
            var jsArgs = args.Select(Expr);
            return $"new {type}({string.Join(", ", jsArgs)})";
        }
        throw new UnsupportedCodeException(
            $"`new {type}(...)` cannot run in the browser. In event handlers and other browser code, use list(...) / dict(...) and helpers in docs/browser-stdlib.md, or move this code into a server function.",
            "new " + type);
    }

    /// <summary>target.member(args) for C#'s members that have a browser helper; others are called as they are.</summary>
    private string Method(string target, string member, List<string> rawArgs, bool optional)
    {
        if (LinqOnly.Contains(member))
            throw Unsupported($"The LINQ method .{member}(...) (use map, filter, find, sortBy, ... of docs/browser-stdlib.md)", "." + member + "(");
        if (member == "ToString" && rawArgs.Count == 1 && rawArgs[0].Trim() is string f && f.Length > 2 && f[0] == '"' && f[^1] == '"')
            return Guard(target, optional, t => FormatJs(t, f[1..^1], ".ToString(" + f + ")"));
        var a = rawArgs.Select(Expr).ToList();
        string? helper = (member, a.Count) switch
        {
            ("Count" or "Any", 0) => member == "Count" ? "size" : "any",
            ("ToUpper" or "ToUpperInvariant", 0) => "upper",
            ("ToLower" or "ToLowerInvariant", 0) => "lower",
            ("Trim", 0) => "trim",
            ("ToString", 0) => "str",
            ("Contains", 1) => "contains",
            ("StartsWith", 1) => "startsWith",
            ("EndsWith", 1) => "endsWith",
            ("Replace", 2) => "replace",
            ("Equals", 1) => "eq",
            ("Select", 1) => "map",
            ("Where", 1) => "filter",
            ("Any" or "All" or "Count", 1) => member.ToLowerInvariant(),
            ("Sum", 0 or 1) => "sum",
            ("Min" or "Max", 0) => member.ToLowerInvariant(),
            ("Substring", 1 or 2) => "substring",
            ("Split", 1) => "split",
            ("Add", 1) => "add",
            ("Add", 2) => "put",
            ("ContainsKey", 1) => "hasKey",
            ("Remove", 1) => "remove",
            ("Clear", 0) => "clear",
            ("IndexOf", 1) => "indexOf",
            ("ToList" or "ToArray", 0) => "toList",
            _ => null
        };
        if (helper is null)
        {
            if (char.IsUpper(member[0]) && member is "Insert" or "RemoveAt" or "Sort" or "AddRange" or "TrimStart" or "TrimEnd" or "PadLeft" or "PadRight"
                or "LastIndexOf" or "TryGetValue" or "GetValueOrDefault" or "CompareTo" or "Format" or "Normalize" or "ToCharArray")
                throw Unsupported($"The method .{member}(...)", "." + member + "(");
            return $"{target}{(optional ? "?." : ".")}{member}({string.Join(", ", a)})";
        }
        _usedCs.Add(helper);
        return Guard(target, optional, t => $"__pe.cs.{helper}({string.Join(", ", new[] { t }.Concat(a))})");
    }

    private string Property(string target, string member, bool optional)
    {
        switch (member)
        {
            case "Count" or "Length":
                _usedCs.Add("size");
                return Guard(target, optional, t => $"__pe.cs.size({t})");
            case "Keys" or "Values":
                string h = member.ToLowerInvariant();
                _usedCs.Add(h);
                return Guard(target, optional, t => $"__pe.cs.{h}({t})");
            case "Message":
                return Guard(target, optional, t => $"({t} && {t}.message ? {t}.message : String({t}))");
            case "HasValue":
                return $"({target} != null)";
            default:
                return $"{target}{(optional ? "?." : ".")}{member}";
        }
    }

    private static string Guard(string target, bool optional, Func<string, string> f) =>
        optional ? $"({target} == null ? null : {f(target)})" : f(target);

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
                pairs.Add($"{LynJson.Quote(keys[k / 2])}: {Expr(args[k + 1])}");
            return "({" + string.Join(", ", pairs) + "})";
        }
        _usedCs.Add("dict");
        return $"__pe.cs.dict({string.Join(", ", args.Select(Expr))})";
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
        string baseType = t.EndsWith("[]", StringComparison.Ordinal) ? t[..^2] : t;
        if (baseType.EndsWith('?')) baseType = baseType[..^1];
        bool keywordType = SimpleCastTypes.Contains(baseType);
        // (int)-x is a cast; (a)-b is a subtraction (as C# reads them)
        if (keywordType && nxt is '-' or '+' or '!' or '~') return true;
        if (!(char.IsLetterOrDigit(nxt) || nxt is '_' or '(' or '"' or '\'' or '$' or '@'))
            return false;
        // (x)(y) is a call of x, unless x is a type C# itself knows
        if (GenericCastRe.IsMatch(t)) return true;
        return keywordType;
    }

    private static bool IsNullForgivingPostfix(string code, int bangIdx)
    {
        if (bangIdx + 1 < code.Length && code[bangIdx + 1] == '=') return false;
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
        if (_locals.Contains(word) && _deferred.TryGetValue(word, out var reads)) reads.Add(GuardNow());
        if (_locals.Contains(word)) return _localRename.TryGetValue(word, out var rn) ? rn : word;
        if (_env is not null && _env.TryGetValue(word, out var val) && Read(val) is string read) return read;
        if (_stateVars.Contains(word)) return "s." + word;
        if (_derivedVars.TryGetValue(word, out string? derivedExpr) && !_derivedActive.Contains(word))
        {
            _derivedActive.Add(word);
            var saved = SaveScope();
            _locals.Clear();
            _localRename.Clear();
            try
            {
                return $"({Expr(StripComments(derivedExpr))})";
            }
            finally
            {
                RestoreScope(saved);
                _derivedActive.Remove(word);
            }
        }
        if (_propVars.Contains(word)) return "p." + word;
        if (BrowserGlobals.Contains(word)) return word;
        if (_serverFns.Contains(word) || _serverOnlyFns.Contains(word))
            throw new UnsupportedCodeException($"The server function {word} can only be called in browser code, not passed around as a value.", word);
        throw new UnsupportedCodeException(
            $"`{word}` is not available in the browser: browser code sees its component's state, props and locals, its own locals, the helpers of docs/browser-stdlib.md and browser globals (window, document, ...). Put the value in state() or a prop, or compute it in a server function.",
            word);
    }

    public string EmitJsxVnode(JsxNode node)
    {
        try { return JsxVnode(node); }
        catch (UnsupportedCodeException u) when (u.Line == 0)
        {
            u.Line = node.Line;
            throw;
        }
    }

    private string JsxVnode(JsxNode node)
    {
        _usedModules.Add("blocks");
        switch (node)
        {
            case JsxText t:
                return LynJson.Quote(DecodeEntities(t.Text));
            case JsxExpr ex:
                return Expr(ex.Code);
            case JsxFragment fr:
                return $"__pe.frag({Children(fr.Children)})";
            case JsxElement el:
            {
                if (el.Tag.ToLowerInvariant() is "html" or "head" or "body")
                    throw new UnsupportedCodeException($"The browser can't render <{el.Tag}> again, and here it would: what is returned depends on state. Return one <{el.Tag}>, and put what changes inside it", "<" + el.Tag) { Line = el.Line, AtLine = true };
                var perm = el.Attrs.LastOrDefault(a => a.Name == "permission");
                if (perm is null) return Element(el);
                string key = perm.Kind == "string" ? LynJson.Quote(perm.Value) : perm.Value;
                string permJs = Expr(key);
                _usedCs.Add("is_allowed");
                // The server leaves the element out without the permission, and then what it reads too
                return $"(__pe.cs.is_allowed({permJs}) ? {Guarded(() => Truth($"isAllowed(str({key}))"), () => Element(el))} : null)";
            }
            case JsxComponent cp:
                throw new UnsupportedCodeException(
                    $"<{cp.Name}> is in markup the browser renders again (it depends on state, or is in a list with event handlers), and components render on the server only. Write its markup here, or keep <{cp.Name}> in markup that stays and hide it with an attribute: <div hidden={{...}}><{cp.Name} /></div>",
                    "<" + cp.Name) { Line = cp.Line, AtLine = true };
            default:
                return "null";
        }
    }

    private string Element(JsxElement el)
    {
        var pairs = new List<string>();
        foreach (var a in el.Attrs)
        {
            if (a.Name == "permission") continue;
            string v;
            if (EventAttrRe.IsMatch(a.Name)) v = a.Kind == "expr" ? EmitHandler(a.Value, a.Name == "onMount" ? "el" : "e", a.At).Code : "null";
            else if (a.Kind == "string") v = LynJson.Quote(a.Value);
            else if (a.Kind == "bool") v = "true";
            else v = Expr(a.Value);
            pairs.Add($"{LynJson.Quote(a.Name)}: {v}");
        }
        string attrsJs = pairs.Count == 0 ? "null" : $"{{ {string.Join(", ", pairs)} }}";
        string children = Children(el.Children);
        return $"__pe.h({LynJson.Quote(el.Tag)}, {attrsJs}{(children.Length > 0 ? ", " + children : "")})";
    }

    /// <summary>
    /// Text next to text ({first} {last}) is one text node in the server's page: it has to be one in the browser's
    /// markup too, or the block would add to it the pieces it doesn't find when it takes the server's nodes over.
    /// </summary>
    private const string Kids = "const __kids = (...all) => { const out = []; let text = null; "
        + "const flush = () => { if (text !== null) out.push(text); text = null; }; "
        + "const add = (v) => { if (v === null || v === undefined || typeof v === \"boolean\") return; "
        + "if (Array.isArray(v)) v.forEach(add); "
        + "else if (typeof v === \"object\" && v.tag !== null) { flush(); out.push(v); } "
        + "else text = (text ?? \"\") + (typeof v === \"object\" ? v.text : __pe.php.strval(v)); }; "
        + "all.forEach(add); flush(); return out; };";

    private string Children(List<JsxNode> children)
    {
        string js = string.Join(", ", children.Select(EmitJsxVnode));
        static bool MayBeText(JsxNode n) => n is JsxText or JsxExpr or JsxFragment;
        bool run = false;
        for (int k = 1; k < children.Count; k++) run = run || (MayBeText(children[k - 1]) && MayBeText(children[k]));
        if (!run) return js;
        if (!Shared.Contains(Kids)) Shared.Insert(0, Kids);
        return $"__kids({js})";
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
                if (prev is '=' or '!') continue;
                if (prev is '<' or '>' && !(i > 1 && code[i - 2] == prev)) continue; // <= >=, not <<= >>=
                return i;
            }
            else if (pd == 0 && bd == 0 && sd == 0 && c == '?' && !(i + 1 < code.Length && code[i + 1] is '?' or '.' or '['))
            {
                return -1;
            }
            else if (c == '?' && i + 1 < code.Length && code[i + 1] == '?') i++; // ?? (and ??=)
        }
        return -1;
    }

    internal static int FindLambdaArrow(string code)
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
                    if (i + 1 < code.Length && code[i + 1] is '?' or '.' or '[') { i++; continue; }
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
