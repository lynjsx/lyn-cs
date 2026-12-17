using System.Text;
using System.Text.RegularExpressions;
using Lyn.Json;

namespace Lyn.Compiler;

/// <summary>
/// Emits compilable C# SSR classes extending LynBase + deterministic BindingPlans and source line marks.
/// </summary>
public sealed class CSharpEmitter
{
    private static readonly HashSet<string> VoidTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input",
        "link", "meta", "param", "source", "track", "wbr"
    };

    private static readonly Regex JsxRefRe = new(@"__lyn_jsx__\((\d+)\)", RegexOptions.Compiled);
    private static readonly Regex EventAttrRe = new(@"\Aon[A-Z].*\z", RegexOptions.Compiled);
    private static readonly Regex VarDeclRe = new(
        @"\A(var|[A-Za-z_][A-Za-z0-9_.<>?,\[\]\s]*?)\s+([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.+)\z",
        RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex RpcCallRe = new(@"\A([a-z_][A-Za-z0-9_]*)\s*\((.*)\)\z", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly string[] CallSlotNames = { "data", "status", "error", "loading", "progress", "errorData", "code" };

    public sealed record EventBind(int El, string Event, string Code);
    public sealed record TextBind(int Slot, string Code);
    public sealed record AttrBind(int El, string Attr, string Code);
    public sealed record BlockBind(int Slot, string Code);

    public sealed class BindingPlan
    {
        public Analyzer.CompDef Comp { get; }
        public HashSet<string> StateVars { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> DerivedVars { get; } = new(StringComparer.Ordinal);
        public HashSet<string> PropVars { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> CallVars { get; } = new(StringComparer.Ordinal);
        public List<EventBind> Events { get; } = new();
        public List<TextBind> Texts { get; } = new();
        public List<AttrBind> Attrs { get; } = new();
        public List<BlockBind> Blocks { get; } = new();
        public int ElSeq;
        public int TextSeq;
        public int BlockSeq;
        public bool RootTagged;

        public BindingPlan(Analyzer.CompDef comp)
        {
            Comp = comp;
            foreach (var p in comp.Params) if (!IsRequestType(p.Type)) PropVars.Add(p.Name);
            foreach (var sv in comp.StateVars) StateVars.Add(sv.Name);
            foreach (var cv in comp.ContextVars) StateVars.Add(cv.Name);
            foreach (var lv in comp.LiveVars) StateVars.Add(lv.Name);
            for (int i = 0; i < comp.CallSpecs.Count; i++)
            {
                var cs = comp.CallSpecs[i];
                CallVars[cs.VarName] = i;
                foreach (string slot in CallSlotNames)
                    StateVars.Add(cs.VarName + "_" + slot);
            }
            foreach (var dv in comp.DerivedVars) DerivedVars[dv.Name] = dv.ExprCode;
        }
    }

    public sealed record LineMark(int GenLine, int SrcLine, bool Linear);
    public sealed record EmitResult(string ClassName, string CSharpCode, Dictionary<string, BindingPlan> Plans, List<LineMark> LineMarks);

    private readonly Analyzer.Analysis _analysis;
    private readonly string _className;
    private readonly List<JsxNode> _jsx;
    private readonly List<LineMark> _marks = new();
    private int _scannedUpTo;
    private int _scannedLine = 1;

    public CSharpEmitter(Analyzer.Analysis analysis, string className)
    {
        _analysis = analysis;
        _className = className;
        _jsx = analysis.JsxNodes;
    }

    private int GenLine(StringBuilder sb)
    {
        for (; _scannedUpTo < sb.Length; _scannedUpTo++)
            if (sb[_scannedUpTo] == '\n') _scannedLine++;
        return _scannedLine;
    }

    private void Mark(StringBuilder sb, int sourceLine, bool linear)
    {
        int g = GenLine(sb);
        if (_marks.Count > 0 && _marks[^1].GenLine == g) _marks.RemoveAt(_marks.Count - 1);
        _marks.Add(new LineMark(g, sourceLine, linear));
    }

    public EmitResult Emit()
    {
        var sb = new StringBuilder();
        Mark(sb, 0, false);
        sb.Append("#pragma warning disable CS8600, CS8601, CS8602, CS8603, CS8604, CS8618, CS8625, CS0168, CS0219, CS1998\n");
        sb.Append("using System;\n");
        sb.Append("using System.Collections;\n");
        sb.Append("using System.Collections.Generic;\n");
        sb.Append("using System.Linq;\n");
        sb.Append("using System.Threading.Tasks;\n");
        sb.Append("using Lyn;\n");
        sb.Append("using Lyn.Admin;\n");
        sb.Append("using Lyn.Runtime;\n");
        sb.Append("using Lyn.Http;\n");
        sb.Append("using Lyn.Db;\n");
        sb.Append("using Lyn.Cache;\n");
        sb.Append("using Lyn.Queue;\n");
        sb.Append("using Lyn.Schedule;\n");
        sb.Append("using Lyn.Storage;\n");
        sb.Append("using Lyn.Mail;\n");
        sb.Append("using Lyn.Auth;\n");
        sb.Append("using Lyn.Events;\n");
        sb.Append("using Lyn.Service;\n");
        sb.Append("using Lyn.Env;\n");
        sb.Append("using Lyn.Json;\n");
        sb.Append("using Dict = System.Collections.Generic.Dictionary<string, object?>;\n");
        foreach (string u in _analysis.Usings)
            sb.Append(u).Append('\n');

        sb.Append("\nnamespace Lyn.Compiled;\n\n");
        sb.Append($"public sealed class {_className} : LynBase\n{{\n");

        foreach (string f in _analysis.Fields)
            sb.Append("    ").Append(f).Append('\n');
        if (_analysis.Fields.Count > 0) sb.Append('\n');

        foreach (var fn in _analysis.Functions)
        {
            EmitFunction(sb, fn);
            Mark(sb, 0, false);
            sb.Append('\n');
        }

        var plans = new Dictionary<string, BindingPlan>(StringComparer.Ordinal);
        foreach (var comp in _analysis.Components)
        {
            var plan = new BindingPlan(comp);
            EmitComponent(sb, comp, plan);
            Mark(sb, 0, false);
            plans[comp.Name] = plan;
            sb.Append('\n');
        }

        foreach (var fn in _analysis.Functions) EmitMiddlewareTypes(sb, fn.Name, fn.Line, fn.Middlewares);
        foreach (var comp in _analysis.Components) EmitMiddlewareTypes(sb, comp.Name, comp.Line, comp.Middlewares);

        sb.Append("    // __LYN_META_SLOT__\n");
        sb.Append("}\n");

        var (code, lineMarks) = ApplyJsxLineMarks(sb.ToString(), new List<LineMark>(_marks));
        return new EmitResult(_className, code, plans, lineMarks);
    }

    /// <summary>The generated method that returns the classes named by a target's [Middleware(typeof(...))].</summary>
    internal static string MiddlewareMethod(string target, int line) => $"__lyn_middleware_{target}_{line}";

    // Emitted as typeof(...), so the compiler resolves the name with the file's usings and reports a wrong one
    private void EmitMiddlewareTypes(StringBuilder sb, string target, int line, List<Analyzer.MiddlewareAnn> mws)
    {
        if (mws.Count == 0) return;
        Mark(sb, line, false);
        sb.Append($"    public static System.Type[] {MiddlewareMethod(target, line)}() => new System.Type[] {{ {string.Join(", ", mws.Select(m => $"typeof({m.TypeName})"))} }};\n");
        Mark(sb, 0, false);
    }

    private void EmitFunction(StringBuilder sb, Analyzer.FnDef fn)
    {
        var sigs = new List<string>();
        foreach (var p in fn.Params)
        {
            string sig = $"{p.Type} {p.Name}";
            if (p.DefaultExpr is not null) sig += " = " + p.DefaultExpr;
            sigs.Add(sig);
        }
        string body = ReplaceStaticJsx(fn.Body);
        Mark(sb, fn.Line, false);
        string asyncMod = fn.IsAsync ? "async " : "";
        sb.Append($"    public {asyncMod}{fn.ReturnType} {fn.Name}({string.Join(", ", sigs)})\n    {{\n");
        Mark(sb, fn.BodyLine, true);
        sb.Append(body).Append("\n    }\n");
    }

    private void EmitComponent(StringBuilder sb, Analyzer.CompDef comp, BindingPlan plan)
    {
        bool interactive = comp.IsInteractive;
        var reactive = new HashSet<string>(plan.StateVars, StringComparer.Ordinal);
        foreach (var k in plan.DerivedVars.Keys) reactive.Add(k);
        foreach (var k in plan.CallVars.Keys) reactive.Add(k);

        Mark(sb, comp.Line, false);
        sb.Append($"    public LynNode {comp.Name}(Dictionary<string, object?>? __props)\n    {{\n");
        sb.Append("        __props ??= new Dictionary<string, object?>(StringComparer.Ordinal);\n");

        foreach (var p in comp.Params)
        {
            if (comp.Params.Count == 1 && p.Name == "props"
                && (p.Type.StartsWith("Dict", StringComparison.Ordinal) || p.Type.StartsWith("Dictionary", StringComparison.Ordinal) || p.Type.StartsWith("IDictionary", StringComparison.Ordinal)))
            {
                sb.Append($"        {p.Type} props = __props;\n");
                continue;
            }
            if (IsRequestType(p.Type))
            {
                // The request being answered (never a prop: a caller can't hand one in, and it isn't sent to the browser)
                sb.Append($"        {p.Type} {p.Name} = ComponentContext.Current?.Request!;\n");
                continue;
            }
            string defVal = p.DefaultExpr ?? DefaultForType(p.Type);
            sb.Append($"        {p.Type} {p.Name} = _prop<{p.Type}>(__props, {LynJson.Quote(p.Name)}, {defVal});\n");
        }

        if (interactive)
        {
            sb.Append("        var __ctx = ComponentContext.Current;\n");
            sb.Append("        string __lynId = __ctx != null ? __ctx.NextIslandId() : \"i1\";\n");
            sb.Append("        var __lynLive = new Dictionary<string, object?>(StringComparer.Ordinal);\n");
            sb.Append("        var __lynState = new Dictionary<string, object?>(StringComparer.Ordinal);\n");
        }

        for (int i = 0; i < comp.Stmts.Count; i++)
        {
            string s = comp.Stmts[i].Trim();
            if (s.Length == 0) continue;
            int stmtLine = i < comp.StmtLines.Count ? comp.StmtLines[i] : comp.Line;
            Mark(sb, stmtLine, false);
            string noSemi = s.EndsWith(';') ? s[..^1].Trim() : s;

            if (noSemi.StartsWith("return ", StringComparison.Ordinal) || noSemi.StartsWith("return(", StringComparison.Ordinal))
            {
                string retExpr = noSemi[6..].Trim();
                string compiledRet = ReplaceJsx(retExpr, plan, reactive, interactive, true);
                if (interactive)
                {
                    EmitStatePopulators(sb, comp);
                    sb.Append($"        string __html = _renderChild({compiledRet});\n");
                    if (!plan.RootTagged)
                    {
                        sb.Append($"        __html = \"<div data-pe-id=\\\"\" + __lynId + \"\\\" data-pe-comp=\\\"{comp.Name}\\\">\" + __html + \"</div>\";\n");
                    }
                    sb.Append("        if (__ctx != null)\n        {\n");
                    sb.Append("            var __pMap = new Dictionary<string, object?>(StringComparer.Ordinal);\n");
                    foreach (var p in comp.Params)
                    {
                        if (p.Name != "children" && !IsRequestType(p.Type))
                            sb.Append($"            __pMap[{LynJson.Quote(p.Name)}] = {p.Name};\n");
                    }
                    foreach (string sl in CollectUsedServerLocals(comp, plan))
                    {
                        plan.PropVars.Add(sl);
                        sb.Append($"            __pMap[{LynJson.Quote(sl)}] = {sl};\n");
                    }
                    sb.Append($"            __html += __ctx.RegisterIsland(__lynId, {LynJson.Quote(comp.Name)}, __lynState, __pMap, __lynLive, __metaModules({LynJson.Quote(comp.Name)}), __metaCs({LynJson.Quote(comp.Name)}));\n");
                    sb.Append("        }\n");
                    sb.Append("        return rawHtml(__html);\n");
                }
                else
                {
                    sb.Append($"        return rawHtml(_renderChild({compiledRet}));\n");
                }
                continue;
            }

            var vm = VarDeclRe.Match(noSemi);
            if (vm.Success)
            {
                string declType = vm.Groups[1].Value.Trim();
                string vn = vm.Groups[2].Value.Trim();
                string rhs = vm.Groups[3].Value.Trim();

                if (IsCall(rhs, "state"))
                {
                    string init = ReplaceStaticJsx(Analyzer.ExtractCallArgs(rhs));
                    if (init.Length == 0) init = "null";
                    string emitType = (declType == "var" && init == "null") ? "object?" : declType;
                    sb.Append($"        {emitType} {vn} = ({init});\n");
                    continue;
                }
                if (IsCall(rhs, "context"))
                {
                    var args = Analyzer.SplitArgs(Analyzer.ExtractCallArgs(rhs));
                    string k = args[0];
                    string def = args.Count > 1 ? args[1] : "null";
                    string targetType = declType == "var" ? "object?" : declType;
                    sb.Append($"        {targetType} {vn} = _contextGet<{targetType}>({k}, {def});\n");
                    continue;
                }
                if (IsCall(rhs, "live"))
                {
                    var args = Analyzer.SplitArgs(Analyzer.ExtractCallArgs(rhs));
                    string? chCode = args.Count >= 2 ? args[0] : null;
                    string initCode = args.Count >= 2 ? args[1] : args[0];
                    var (rpcName, rpcArgs) = ExtractRpcCall(initCode);
                    string rpcLit = rpcName is not null ? LynJson.Quote(rpcName) : "null";
                    string argsList = !string.IsNullOrWhiteSpace(rpcArgs)
                        ? $"new List<object?> {{ {rpcArgs} }}"
                        : "new List<object?>()";

                    if (chCode is not null)
                    {
                        sb.Append($"        {declType} {vn} = ({initCode});\n");
                        if (interactive)
                        {
                            sb.Append($"        __lynLive[{LynJson.Quote(vn)}] = _liveSpec({chCode}, {rpcLit}, {argsList});\n");
                        }
                    }
                    else
                    {
                        // Auto-track queried DB tables & row IDs during SSR evaluation!
                        string trackedVar = $"__tracked_{vn}";
                        string fallbackCh = rpcName is not null ? LynJson.Quote(rpcName) : LynJson.Quote(vn);
                        string valType = declType == "var" ? "object?" : declType;
                        sb.Append($"        {valType} {vn} = default!;\n");
                        sb.Append($"        var {trackedVar} = LiveHub.CaptureTrackedChannels(() => {{ {vn} = ({initCode}); }});\n");
                        if (interactive)
                        {
                            sb.Append($"        __lynLive[{LynJson.Quote(vn)}] = _liveSpecMany({trackedVar}, {fallbackCh}, {rpcLit}, {argsList});\n");
                        }
                    }
                    continue;
                }
                if (IsCall(rhs, "call"))
                {
                    sb.Append($"        var {vn} = new LynCall();\n");
                    continue;
                }
            }

            string compiled = ReplaceStaticJsx(s);
            if (!compiled.EndsWith(';') && !compiled.EndsWith('}')) compiled += ";";
            Mark(sb, stmtLine, true);
            sb.Append("        ").Append(compiled).Append('\n');
        }

        Mark(sb, comp.Line, false);
        sb.Append("    }\n");
    }

    internal static bool IsRequestType(string type) => type.Trim().TrimEnd('?') is "LynRequest" or "Lyn.Http.LynRequest";

    private List<string> CollectUsedServerLocals(Analyzer.CompDef comp, BindingPlan plan)
    {
        if (comp.ServerLocals.Count == 0) return new List<string>();
        var candidates = new HashSet<string>(comp.ServerLocals, StringComparer.Ordinal);
        var found = new HashSet<string>(StringComparer.Ordinal);

        void ScanCode(string? code)
        {
            if (string.IsNullOrEmpty(code)) return;
            foreach (string c in candidates)
            {
                if (!found.Contains(c) && Regex.IsMatch(code, $@"\b{Regex.Escape(c)}\b"))
                    found.Add(c);
            }
            foreach (Match m in JsxRefRe.Matches(code))
            {
                int idx = int.Parse(m.Groups[1].Value);
                if (idx >= 0 && idx < _jsx.Count) ScanJsx(_jsx[idx]);
            }
        }

        void ScanJsx(JsxNode node)
        {
            switch (node)
            {
                case JsxExpr ex: ScanCode(ex.Code); break;
                case JsxElement el:
                    foreach (var a in el.Attrs) if (a.Kind == "expr") ScanCode(a.Value);
                    foreach (var ch in el.Children) ScanJsx(ch);
                    break;
                case JsxComponent cp:
                    foreach (var a in cp.Attrs) if (a.Kind == "expr") ScanCode(a.Value);
                    foreach (var ch in cp.Children) ScanJsx(ch);
                    break;
                case JsxFragment fr:
                    foreach (var ch in fr.Children) ScanJsx(ch);
                    break;
            }
        }

        foreach (var ev in plan.Events) ScanCode(ev.Code);
        foreach (var tx in plan.Texts) ScanCode(tx.Code);
        foreach (var at in plan.Attrs) ScanCode(at.Code);
        foreach (var bl in plan.Blocks) ScanCode(bl.Code);
        foreach (var pb in comp.PageBindings) ScanCode(pb.ExprCode);
        foreach (var dv in plan.DerivedVars.Values) ScanCode(dv);

        return comp.ServerLocals.Where(found.Contains).ToList();
    }

    private static bool IsCall(string rhs, string fn)
    {
        if (!rhs.StartsWith(fn, StringComparison.Ordinal) || !rhs.EndsWith(')')) return false;
        int i = fn.Length;
        while (i < rhs.Length && char.IsWhiteSpace(rhs[i])) i++;
        if (i >= rhs.Length || rhs[i] != '(') return false;
        Analyzer.ReadParens(rhs, i, out int end);
        return end == rhs.Length;
    }

    private static void EmitStatePopulators(StringBuilder outSb, Analyzer.CompDef comp)
    {
        foreach (var sv in comp.StateVars)
            outSb.Append($"        __lynState[{LynJson.Quote(sv.Name)}] = {sv.Name};\n");
        foreach (var cv in comp.ContextVars)
            outSb.Append($"        __lynState[{LynJson.Quote(cv.Name)}] = {cv.Name};\n");
        foreach (var lv in comp.LiveVars)
            outSb.Append($"        __lynState[{LynJson.Quote(lv.Name)}] = {lv.Name};\n");
        foreach (var cs in comp.CallSpecs)
        {
            string vn = cs.VarName;
            outSb.Append($"        __lynState[{LynJson.Quote(vn + "_data")}] = {vn}.data;\n");
            outSb.Append($"        __lynState[{LynJson.Quote(vn + "_status")}] = {vn}.status;\n");
            outSb.Append($"        __lynState[{LynJson.Quote(vn + "_error")}] = {vn}.error;\n");
            outSb.Append($"        __lynState[{LynJson.Quote(vn + "_loading")}] = {vn}.loading;\n");
            outSb.Append($"        __lynState[{LynJson.Quote(vn + "_progress")}] = {vn}.progress;\n");
            outSb.Append($"        __lynState[{LynJson.Quote(vn + "_errorData")}] = {vn}.errorData;\n");
            outSb.Append($"        __lynState[{LynJson.Quote(vn + "_code")}] = {vn}.code;\n");
        }
    }

    private string ReplaceStaticJsx(string code) =>
        JsxRefRe.Replace(code, m => EmitStaticJsx(_jsx[int.Parse(m.Groups[1].Value)]));

    private string ReplaceJsx(string code, BindingPlan plan, HashSet<string> reactive, bool interactive, bool isRoot) =>
        JsxRefRe.Replace(code, m =>
        {
            var node = _jsx[int.Parse(m.Groups[1].Value)];
            return interactive ? EmitInteractiveJsx(node, plan, reactive, isRoot) : EmitStaticJsx(node);
        });

    // Put before the code of each JSX node; Emit turns it into a line break that maps to the node's .lyncs line, so a
    // compile error or a stack frame inside JSX names its own line (not the line of `return (`)
    private const char LineMarkStart = '\u0001', LineMarkEnd = '\u0002';
    private static string JsxLineMark(JsxNode node) => node.Line > 0 ? $"{LineMarkStart}{node.Line}{LineMarkEnd}" : "";

    private string EmitStaticJsx(JsxNode node) => JsxLineMark(node) + EmitStaticJsxCore(node);

    private string EmitInteractiveJsx(JsxNode node, BindingPlan plan, HashSet<string> reactive, bool isRoot) =>
        JsxLineMark(node) + EmitInteractiveJsxCore(node, plan, reactive, isRoot);

    /// <summary>
    /// Turns the JSX line marks in the generated code into line breaks, each with a line mark of its own; the line
    /// after one goes back to the mapping it had.
    /// </summary>
    private static (string Code, List<LineMark> Marks) ApplyJsxLineMarks(string code, List<LineMark> marks)
    {
        if (code.IndexOf(LineMarkStart) < 0) return (code, marks);
        var outSb = new StringBuilder(code.Length + 256);
        var outMarks = new List<LineMark>();
        int origLine = 1, outLine = 1, mi = 0;
        LineMark? governing = null;
        bool overridden = false;
        void AddMark(LineMark m)
        {
            if (outMarks.Count > 0 && outMarks[^1].GenLine == m.GenLine) outMarks.RemoveAt(outMarks.Count - 1);
            outMarks.Add(m);
        }
        void StartLine()
        {
            bool own = false;
            while (mi < marks.Count && marks[mi].GenLine <= origLine)
            {
                governing = marks[mi++];
                own = true;
            }
            if (own && governing is not null && governing.GenLine == origLine)
                AddMark(new LineMark(outLine, governing.SrcLine, governing.Linear));
            else if (overridden && governing is not null)
                AddMark(governing.Linear
                    ? new LineMark(outLine, governing.SrcLine == 0 ? 0 : governing.SrcLine + (origLine - governing.GenLine), true)
                    : new LineMark(outLine, governing.SrcLine, false));
            overridden = false;
        }
        StartLine();
        for (int i = 0; i < code.Length; i++)
        {
            char c = code[i];
            if (c == LineMarkStart)
            {
                int end = code.IndexOf(LineMarkEnd, i);
                int line = int.Parse(code.AsSpan(i + 1, end - i - 1), System.Globalization.CultureInfo.InvariantCulture);
                i = end;
                outSb.Append('\n');
                outLine++;
                AddMark(new LineMark(outLine, line, false));
                overridden = true;
                continue;
            }
            outSb.Append(c);
            if (c == '\n')
            {
                origLine++;
                outLine++;
                StartLine();
            }
        }
        return (outSb.ToString(), outMarks);
    }

    private string EmitStaticJsxCore(JsxNode node)
    {
        switch (node)
        {
            case JsxText t:
                return $"rawHtml({LynJson.Quote(EscapeStaticText(t.Text))})";
            case JsxExpr ex:
                return $"rawHtml(_renderChild({ReplaceStaticJsx(ex.Code)}))";
            case JsxFragment fr:
            {
                if (fr.Children.Count == 0) return "rawHtml(\"\")";
                var parts = fr.Children.Select(c => $"_renderChild({EmitStaticJsx(c)})");
                return $"rawHtml(string.Concat({string.Join(", ", parts)}))";
            }
            case JsxElement el:
            {
                string? permExpr = null;
                string? htmlAttr = null;
                var parts = new List<string> { LynJson.Quote("<" + el.Tag) };
                foreach (var a in el.Attrs)
                {
                    if (EventAttrRe.IsMatch(a.Name)) continue;
                    if (a.Name == "permission")
                    {
                        permExpr = a.Kind == "string" ? LynJson.Quote(a.Value) : ReplaceStaticJsx(a.Value);
                        continue;
                    }
                    if (a.Name == "html")
                    {
                        htmlAttr = a.Kind == "string" ? LynJson.Quote(a.Value) : ReplaceStaticJsx(a.Value);
                        // As lyn.js applyAttr: marks the content as HTML from elsewhere, so that the browser never
                        // takes data-pe-* attributes or comments in it (sanitizers keep them) for Lyn's own
                        parts.Add(LynJson.Quote(" data-pe-html=\"\""));
                        continue;
                    }
                    if (a.Kind == "bool")
                        parts.Add(LynJson.Quote(" " + MapAttrName(a.Name)));
                    else if (a.Kind == "string")
                        parts.Add(LynJson.Quote(" " + MapAttrName(a.Name) + "=\"" + EscapeAttrStatic(a.Value) + "\""));
                    else
                        parts.Add($"_renderAttr({LynJson.Quote(a.Name)}, {ReplaceStaticJsx(a.Value)})");
                }
                parts.Add(LynJson.Quote(">"));
                if (!VoidTags.Contains(el.Tag))
                {
                    if (htmlAttr is not null)
                        parts.Add($"str({htmlAttr})");
                    else
                        foreach (var c in el.Children) parts.Add($"_renderChild({EmitStaticJsx(c)})");
                    parts.Add(LynJson.Quote($"</{el.Tag}>"));
                }
                string rendered = $"rawHtml(string.Concat({string.Join(", ", parts)}))";
                return permExpr is not null ? $"(isAllowed(str({permExpr})) ? {rendered} : rawHtml(\"\"))" : rendered;
            }
            case JsxComponent cp:
                return EmitComponentCall(cp, null, null, false);
            default:
                return "rawHtml(\"\")";
        }
    }

    private string EmitInteractiveJsxCore(JsxNode node, BindingPlan plan, HashSet<string> reactive, bool isRoot)
    {
        switch (node)
        {
            case JsxText t:
                return $"rawHtml({LynJson.Quote(EscapeStaticText(t.Text))})";
            case JsxFragment fr:
            {
                if (fr.Children.Count == 0) return "rawHtml(\"\")";
                var parts = fr.Children.Select(c => $"_renderChild({EmitInteractiveJsx(c, plan, reactive, false)})");
                return $"rawHtml(string.Concat({string.Join(", ", parts)}))";
            }
            case JsxExpr ex:
            {
                string code = ex.Code;
                bool hasJsx = JsxRefRe.IsMatch(code);
                bool isReact = ExprReactive(code, reactive);
                if (hasJsx)
                {
                    if (isReact || ExprHasEvents(code))
                    {
                        int bid = ++plan.BlockSeq;
                        plan.Blocks.Add(new BlockBind(bid, code));
                        return $"rawHtml(string.Concat({LynJson.Quote($"<!--pe:b:{bid}-->")}, _renderChild({ReplaceStaticJsx(code)}), {LynJson.Quote($"<!--/pe:b:{bid}-->")}))";
                    }
                    return $"rawHtml(_renderChild({ReplaceJsx(code, plan, reactive, true, false)}))";
                }
                if (isReact)
                {
                    int tid = ++plan.TextSeq;
                    plan.Texts.Add(new TextBind(tid, code));
                    return $"rawHtml(string.Concat({LynJson.Quote($"<!--pe:t:{tid}-->")}, _renderChild({code}), {LynJson.Quote($"<!--/pe:t:{tid}-->")}))";
                }
                return $"rawHtml(_renderChild({code}))";
            }
            case JsxElement el:
            {
                string? permExpr = null;
                foreach (var a in el.Attrs)
                {
                    if (a.Name == "permission")
                        permExpr = a.Kind == "string" ? LynJson.Quote(a.Value) : ReplaceStaticJsx(a.Value);
                }

                var parts = new List<string> { LynJson.Quote("<" + el.Tag) };
                if (isRoot && !plan.RootTagged)
                {
                    plan.RootTagged = true;
                    parts.Add($"\" data-pe-id=\\\"\" + __lynId + \"\\\" data-pe-comp=\\\"{plan.Comp.Name}\\\"\"");
                }

                var evAttrs = new List<JsxAttr>();
                var reactAttrs = new List<JsxAttr>();
                foreach (var a in el.Attrs)
                {
                    if (a.Name == "permission") continue;
                    if (EventAttrRe.IsMatch(a.Name)) evAttrs.Add(a);
                    else if (a.Kind == "expr" && ExprReactive(a.Value, reactive)) reactAttrs.Add(a);
                }
                if (evAttrs.Count > 0 || reactAttrs.Count > 0)
                {
                    int elId = ++plan.ElSeq;
                    parts.Add(LynJson.Quote($" data-pe-e=\"{elId}\""));
                    foreach (var ea in evAttrs)
                    {
                        string evName = ea.Name[2..].ToLowerInvariant();
                        plan.Events.Add(new EventBind(elId, evName, ea.Value));
                    }
                    foreach (var ra in reactAttrs)
                    {
                        plan.Attrs.Add(new AttrBind(elId, ra.Name, ra.Value));
                    }
                }

                string? htmlAttr = null;
                foreach (var a in el.Attrs)
                {
                    if (a.Name == "permission" || EventAttrRe.IsMatch(a.Name)) continue;
                    if (a.Name == "html")
                    {
                        htmlAttr = a.Kind == "string" ? LynJson.Quote(a.Value) : ReplaceStaticJsx(a.Value);
                        // As lyn.js applyAttr: marks the content as HTML from elsewhere, so that the browser never
                        // takes data-pe-* attributes or comments in it (sanitizers keep them) for Lyn's own
                        parts.Add(LynJson.Quote(" data-pe-html=\"\""));
                        continue;
                    }
                    if (a.Kind == "bool")
                        parts.Add(LynJson.Quote(" " + MapAttrName(a.Name)));
                    else if (a.Kind == "string")
                        parts.Add(LynJson.Quote(" " + MapAttrName(a.Name) + "=\"" + EscapeAttrStatic(a.Value) + "\""));
                    else
                        parts.Add($"_renderAttr({LynJson.Quote(a.Name)}, {ReplaceStaticJsx(a.Value)})");
                }
                parts.Add(LynJson.Quote(">"));
                if (!VoidTags.Contains(el.Tag))
                {
                    if (htmlAttr is not null)
                        parts.Add($"str({htmlAttr})");
                    else
                        foreach (var c in el.Children) parts.Add($"_renderChild({EmitInteractiveJsx(c, plan, reactive, false)})");
                    parts.Add(LynJson.Quote($"</{el.Tag}>"));
                }
                string rendered = $"rawHtml(string.Concat({string.Join(", ", parts)}))";
                return permExpr is not null ? $"(isAllowed(str({permExpr})) ? {rendered} : rawHtml(\"\"))" : rendered;
            }
            case JsxComponent cp:
                return EmitComponentCall(cp, plan, reactive, true);
            default:
                return "rawHtml(\"\")";
        }
    }

    private string EmitComponentCall(JsxComponent cp, BindingPlan? plan, HashSet<string>? reactive, bool interactive)
    {
        string? permExpr = null;
        var kv = new List<string>();
        foreach (var a in cp.Attrs)
        {
            if (a.Name == "permission")
            {
                permExpr = a.Kind == "string" ? LynJson.Quote(a.Value) : ReplaceStaticJsx(a.Value);
                continue;
            }
            string k = LynJson.Quote(a.Name);
            string v = a.Kind == "bool" ? "true"
                : a.Kind == "string" ? LynJson.Quote(a.Value)
                : ReplaceStaticJsx(a.Value);
            kv.Add($"{k}, {v}");
        }
        if (cp.Children.Count > 0)
        {
            var kids = cp.Children.Select(c =>
                $"_renderChild({(interactive && plan is not null && reactive is not null ? EmitInteractiveJsx(c, plan, reactive, false) : EmitStaticJsx(c))})");
            kv.Add($"\"children\", rawHtml(string.Concat({string.Join(", ", kids)}))");
        }
        string rendered = $"renderComponent({LynJson.Quote(cp.Name)}, _dict({string.Join(", ", kv)}))";
        return permExpr is not null ? $"(isAllowed(str({permExpr})) ? {rendered} : rawHtml(\"\"))" : rendered;
    }

    private bool ExprReactive(string code, HashSet<string> reactive)
    {
        if (code.Contains("Page.path", StringComparison.Ordinal)
            || code.Contains("Page.Path", StringComparison.Ordinal)
            || code.Contains("isAllowed(", StringComparison.Ordinal)
            || code.Contains("is_allowed(", StringComparison.Ordinal)
            || code.Contains("Permissions.Allowed(", StringComparison.Ordinal))
            return true;
        if (Analyzer.ReadsAny(code, reactive)) return true;
        foreach (Match m in JsxRefRe.Matches(code))
            if (JsxReactive(_jsx[int.Parse(m.Groups[1].Value)], reactive)) return true;
        return false;
    }

    private bool JsxReactive(JsxNode node, HashSet<string> reactive) => node switch
    {
        JsxElement el => el.Attrs.Any(a => a.Kind == "expr" && ExprReactive(a.Value, reactive)) || el.Children.Any(c => JsxReactive(c, reactive)),
        JsxComponent cp => cp.Attrs.Any(a => a.Kind == "expr" && ExprReactive(a.Value, reactive)) || cp.Children.Any(c => JsxReactive(c, reactive)),
        JsxFragment fr => fr.Children.Any(c => JsxReactive(c, reactive)),
        JsxExpr ex => ExprReactive(ex.Code, reactive),
        _ => false
    };

    private bool ExprHasEvents(string code)
    {
        foreach (Match m in JsxRefRe.Matches(code))
            if (JsxHasEvents(_jsx[int.Parse(m.Groups[1].Value)])) return true;
        return false;
    }

    private bool JsxHasEvents(JsxNode node) => node switch
    {
        JsxElement el => el.Attrs.Any(a => EventAttrRe.IsMatch(a.Name)) || el.Children.Any(JsxHasEvents),
        JsxComponent cp => cp.Attrs.Any(a => EventAttrRe.IsMatch(a.Name)) || cp.Children.Any(JsxHasEvents),
        JsxFragment fr => fr.Children.Any(JsxHasEvents),
        JsxExpr ex => ExprHasEvents(ex.Code),
        _ => false
    };

    private static (string? FnName, string? Args) ExtractRpcCall(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return (null, null);
        var m = RpcCallRe.Match(code.Trim());
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value.Trim()) : (null, null);
    }

    private static string MapAttrName(string name) => name switch
    {
        "className" => "class",
        "htmlFor" => "for",
        _ => name
    };

    private static readonly Regex AmpRe = new(@"&(?!#?[A-Za-z0-9]+;)", RegexOptions.Compiled);

    private static string EscapeStaticText(string text) =>
        AmpRe.Replace(text, "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string EscapeAttrStatic(string text) =>
        EscapeStaticText(text).Replace("\"", "&quot;");

    private static string DefaultForType(string type)
    {
        string t = type.Trim();
        return t switch
        {
            "int" or "long" or "short" or "byte" => "0",
            "double" or "float" or "decimal" => "0",
            "bool" => "false",
            "string" => "\"\"",
            _ => "default!"
        };
    }
}
