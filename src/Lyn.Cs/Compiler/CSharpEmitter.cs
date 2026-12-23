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

    /// <summary>Something in the markup of a return that the browser runs or computes: its code, as of that return.</summary>
    internal abstract record Bind(Code Code, BodyFlow.Exit Exit, string Mark);
    internal sealed record EventBind(int El, string Event, Code Code, BodyFlow.Exit Exit) : Bind(Code, Exit, $"e{El}");
    internal sealed record TextBind(int Slot, Code Code, BodyFlow.Exit Exit) : Bind(Code, Exit, $"t{Slot}");
    internal sealed record AttrBind(int El, string Attr, Code Code, BodyFlow.Exit Exit) : Bind(Code, Exit, $"e{El}");
    internal sealed record BlockBind(int Slot, Code Code, BodyFlow.Exit Exit) : Bind(Code, Exit, $"b{Slot}");

    /// <summary>What a component's browser code is made from; its slots are the places in the C# that depend on that code.</summary>
    public sealed class BindingPlan
    {
        public Analyzer.CompDef Comp { get; }
        public HashSet<string> StateVars { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> CallVars { get; } = new(StringComparer.Ordinal);
        internal BodyFlow? Flow { get; set; }
        internal List<EventBind> Events { get; } = new();
        internal List<TextBind> Texts { get; } = new();
        internal List<AttrBind> Attrs { get; } = new();
        internal List<BlockBind> Blocks { get; } = new();
        public int ElSeq;
        public int TextSeq;
        public int BlockSeq;

        public BindingPlan(Analyzer.CompDef comp)
        {
            Comp = comp;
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
        }
    }

    public sealed record LineMark(int GenLine, int SrcLine, bool Linear);
    public sealed record EmitResult(string ClassName, string CSharpCode, Dictionary<string, BindingPlan> Plans, List<LineMark> LineMarks)
    {
        internal List<BodyStmt.Slot> Slots { get; init; } = new();

        /// <summary>The C# with its slots filled, once the browser's code is made (it decides what is in them).</summary>
        public (string Code, List<LineMark> Marks) Complete()
        {
            var sb = new StringBuilder(CSharpCode.Length + 1024);
            var marks = new List<LineMark>(LineMarks.Count);
            int line = 1, added = 0, next = 0;
            void Pass()
            {
                for (; next < LineMarks.Count && LineMarks[next].GenLine <= line; next++)
                    marks.Add(LineMarks[next] with { GenLine = LineMarks[next].GenLine + added });
            }
            Pass();
            for (int i = 0; i < CSharpCode.Length; i++)
            {
                char c = CSharpCode[i];
                if (c == SlotStart)
                {
                    int end = CSharpCode.IndexOf(SlotEnd, i);
                    string code = Slots[int.Parse(CSharpCode.AsSpan(i + 1, end - i - 1), System.Globalization.CultureInfo.InvariantCulture)].Code;
                    sb.Append(code);
                    added += code.Count(x => x == '\n'); // (in a string literal)
                    i = end;
                    continue;
                }
                sb.Append(c);
                if (c == '\n') { line++; Pass(); }
            }
            return (sb.ToString(), marks);
        }
    }

    private const char SlotStart = '\u0003', SlotEnd = '\u0004';
    private static string Place(BodyStmt.Slot? slot) => slot is null ? "" : $"{SlotStart}{slot.Id}{SlotEnd}";

    private readonly Analyzer.Analysis _analysis;
    private readonly string _className;
    private readonly List<JsxNode> _jsx;
    private readonly List<LineMark> _marks = new();
    private readonly List<BodyStmt.Slot> _slots = new();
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

        for (int i = 0; i < _analysis.Fields.Count; i++)
        {
            Mark(sb, _analysis.FieldLines[i], true);
            sb.Append("    ").Append(_analysis.Fields[i]).Append('\n');
        }
        if (_analysis.Fields.Count > 0)
        {
            Mark(sb, 0, false);
            sb.Append('\n');
        }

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
        return new EmitResult(_className, code, plans, lineMarks) { Slots = _slots };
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
        sb.Append(body).Append('\n');
        // The closing brace is on the line the body ends on (not the line after it)
        int closing = fn.BodyLine;
        foreach (char c in fn.Body) if (c == '\n') closing++;
        Mark(sb, closing, false);
        sb.Append("    }\n");
    }

    private void EmitComponent(StringBuilder sb, Analyzer.CompDef comp, BindingPlan plan)
    {
        bool interactive = comp.IsInteractive;
        if (interactive)
        {
            plan.Flow = new BodyFlow(comp, _jsx, _analysis.File, _slots);
            plan.Flow.Run();
            foreach (var r in plan.Flow.Regions) r.Block = ++plan.BlockSeq;
        }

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
            sb.Append("        var __lynSeen = new HashSet<string>(StringComparer.Ordinal);\n");
        }

        if (interactive) sb.Append(Place(plan.Flow!.Head)).Append('\n');
        var stmts = interactive ? plan.Flow!.Stmts : BodyParser.Parse(comp.Body, comp.BodyLine);
        Mark(sb, comp.BodyLine, true);
        EmitStatements(sb, stmts, 0, comp.Body.Length, plan, true);

        sb.Append('\n');
        Mark(sb, comp.Line, false);
        sb.Append("    }\n");
    }

    /// <summary>Copies the body's text from..to; a line it starts is the .lyncs line it was.</summary>
    private void CopyBody(StringBuilder sb, Analyzer.CompDef comp, int from, int to)
    {
        if (to <= from) return;
        string text = comp.Body[from..to];
        int nl = text.IndexOf('\n');
        if (nl < 0) { sb.Append(ReplaceStaticJsx(text)); return; }
        sb.Append(ReplaceStaticJsx(text[..(nl + 1)]));
        int line = comp.BodyLine;
        for (int i = 0; i <= from + nl; i++) if (comp.Body[i] == '\n') line++;
        Mark(sb, line, true);
        sb.Append(ReplaceStaticJsx(text[(nl + 1)..]));
    }

    private void EmitStatements(StringBuilder sb, List<BodyStmt> stmts, int from, int to, BindingPlan plan, bool top)
    {
        foreach (var s in stmts)
        {
            CopyBody(sb, plan.Comp, from, s.From);
            sb.Append(Place(s.Before));
            EmitStatement(sb, s, plan, top);
            sb.Append(Place(s.After));
            from = s.To;
        }
        CopyBody(sb, plan.Comp, from, to);
    }

    private void EmitBranch(StringBuilder sb, BodyStmt.Branch b, BindingPlan plan)
    {
        if (b.Braced)
        {
            sb.Append('{').Append(Place(b.Start));
            EmitStatements(sb, b.Stmts, b.From + 1, b.To - 1, plan, false);
            sb.Append('}');
            return;
        }
        sb.Append(b.Section ? "" : "{ ").Append(Place(b.Start));
        EmitStatements(sb, b.Stmts, b.From, b.To, plan, false);
        if (!b.Section) sb.Append(" }");
    }

    private void EmitStatement(StringBuilder sb, BodyStmt s, BindingPlan plan, bool top)
    {
        if (s.Kind == StmtKind.Return)
        {
            EmitReturn(sb, s, plan);
            return;
        }
        if (s.Kind == StmtKind.Block && s.Bodies.Count == 0)
        {
            sb.Append('{');
            EmitStatements(sb, s.Body, s.From + 1, s.To - 1, plan, false);
            sb.Append('}');
            return;
        }
        if (s.Kind is StmtKind.Block or StmtKind.If or StmtKind.Opaque)
        {
            int from = s.From;
            foreach (var b in s.Branches())
            {
                CopyBody(sb, plan.Comp, from, b.From);
                EmitBranch(sb, b, plan);
                from = b.To;
            }
            CopyBody(sb, plan.Comp, from, s.To);
            return;
        }
        if (top && s.Kind == StmtKind.Simple && EmitHook(sb, s, plan.Comp)) return;
        CopyBody(sb, plan.Comp, s.From, s.To);
    }

    private void EmitReturn(StringBuilder sb, BodyStmt s, BindingPlan plan)
    {
        string name = plan.Comp.Name;
        string expr = s.Text.Length == 0 ? "null" : s.Text;
        if (s.Exit is not { Island: true } exit)
        {
            sb.Append($"return rawHtml(_renderChild({ReplaceStaticJsx(expr)}));");
            return;
        }
        sb.Append("{ ");
        EmitStatePopulators(sb, plan.Comp, exit.Hooks);
        if (exit.Region is { } region)
        {
            // The browser renders this return itself when state chooses another one: it is a block of its own
            sb.Append($"string __html = \"<div data-pe-id=\\\"\" + __lynId + \"\\\" data-pe-comp=\\\"{name}\\\" style=\\\"display:contents\\\"><!--pe:b:{region.Block}-->\" + _renderChild({ReplaceStaticJsx(expr)}) + \"<!--/pe:b:{region.Block}--></div>\"; ");
        }
        else
        {
            exit.Late = plan.Flow!.NewSlot();
            exit.Binds = exit.Code with { Anchor = exit.Late };
            sb.Append($"string __html = _renderChild({EmitRoot(expr, plan, exit)}); ");
        }
        exit.Caps = plan.Flow!.NewSlot();
        sb.Append("if (__ctx != null) { var __pMap = new Dictionary<string, object?>(StringComparer.Ordinal); ");
        sb.Append(Place(exit.Late)).Append(Place(exit.Caps));
        sb.Append($"__html += __ctx.RegisterIsland(__lynId, {LynJson.Quote(name)}, __lynState, __pMap, __lynLive, __metaModules({LynJson.Quote(name)}), __metaCs({LynJson.Quote(name)})); }} ");
        sb.Append("return rawHtml(__html); }");
    }

    /// <summary>What a return that the server chooses renders: each element it can be is the island's root.</summary>
    private string EmitRoot(string code, BindingPlan plan, BodyFlow.Exit exit)
    {
        code = CSharpScan.StripParens(code);
        if (CSharpScan.Ternary(code) is { } t) return $"({ReplaceStaticJsx(t[0])} ? {EmitRoot(t[1], plan, exit)} : {EmitRoot(t[2], plan, exit)})";
        var m = JsxRefRe.Match(code);
        if (m.Success && m.Length == code.Length && _jsx[int.Parse(m.Groups[1].Value)] is JsxElement el)
            return EmitInteractiveJsx(el, plan, exit, true);
        return $"rawHtml(string.Concat(\"<div data-pe-id=\\\"\", __lynId, \"\\\" data-pe-comp=\\\"{plan.Comp.Name}\\\">\", _renderChild({EmitInteractiveExpr(code, plan, exit)}), \"</div>\"))";
    }

    /// <summary>state(), context(), live() and call() declarations.</summary>
    private bool EmitHook(StringBuilder sb, BodyStmt s, Analyzer.CompDef comp)
    {
        bool interactive = comp.IsInteractive;
        var vm = VarDeclRe.Match(s.Text);
        if (!vm.Success) return false;
        string declType = vm.Groups[1].Value.Trim();
        string vn = vm.Groups[2].Value.Trim();
        string rhs = vm.Groups[3].Value.Trim();

        if (IsCall(rhs, "state"))
        {
            string init = ReplaceStaticJsx(Analyzer.ExtractCallArgs(rhs));
            if (init.Length == 0) init = "null";
            string emitType = (declType == "var" && init == "null") ? "object?" : declType;
            sb.Append($"{emitType} {vn} = ({init}); ");
            return true;
        }
        if (IsCall(rhs, "context"))
        {
            var args = Analyzer.SplitArgs(Analyzer.ExtractCallArgs(rhs));
            string k = args[0];
            string def = args.Count > 1 ? args[1] : "null";
            string targetType = declType == "var" ? "object?" : declType;
            sb.Append($"{targetType} {vn} = _contextGet<{targetType}>({k}, {def}); ");
            return true;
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
                sb.Append($"{declType} {vn} = ({initCode}); ");
                if (interactive)
                {
                    sb.Append($"__lynLive[{LynJson.Quote(vn)}] = _liveSpec({chCode}, {rpcLit}, {argsList}); ");
                }
            }
            else
            {
                // Auto-track queried DB tables & row IDs during SSR evaluation!
                string trackedVar = $"__tracked_{vn}";
                string fallbackCh = rpcName is not null ? LynJson.Quote(rpcName) : LynJson.Quote(vn);
                string valType = declType == "var" ? "object?" : declType;
                sb.Append($"{valType} {vn} = default!; ");
                sb.Append($"var {trackedVar} = LiveHub.CaptureTrackedChannels(() => {{ {vn} = ({initCode}); }}); ");
                if (interactive)
                {
                    sb.Append($"__lynLive[{LynJson.Quote(vn)}] = _liveSpecMany({trackedVar}, {fallbackCh}, {rpcLit}, {argsList}); ");
                }
            }
            return true;
        }
        if (IsCall(rhs, "call"))
        {
            sb.Append($"var {vn} = new LynCall(); ");
            return true;
        }
        return false;
    }
    internal static bool IsRequestType(string type) => type.Trim().TrimEnd('?') is "LynRequest" or "Lyn.Http.LynRequest";

    private static bool IsCall(string rhs, string fn)
    {
        if (!rhs.StartsWith(fn, StringComparison.Ordinal) || !rhs.EndsWith(')')) return false;
        int i = fn.Length;
        while (i < rhs.Length && char.IsWhiteSpace(rhs[i])) i++;
        if (i >= rhs.Length || rhs[i] != '(') return false;
        Analyzer.ReadParens(rhs, i, out int end);
        return end == rhs.Length;
    }

    private static void EmitStatePopulators(StringBuilder outSb, Analyzer.CompDef comp, List<string> declared)
    {
        foreach (string name in comp.StateVars.Select(v => v.Name).Concat(comp.ContextVars.Select(v => v.Name)).Concat(comp.LiveVars.Select(v => v.Name)))
            if (declared.Contains(name)) outSb.Append($"__lynState[{LynJson.Quote(name)}] = {name}; ");
        foreach (var cs in comp.CallSpecs)
            foreach (string slot in CallSlotNames)
                if (declared.Contains(cs.VarName)) outSb.Append($"__lynState[{LynJson.Quote(cs.VarName + "_" + slot)}] = {cs.VarName}.{slot}; ");
    }

    private string ReplaceStaticJsx(string code) =>
        JsxRefRe.Replace(code, m => EmitStaticJsx(_jsx[int.Parse(m.Groups[1].Value)]));

    private string ReplaceJsx(string code, BindingPlan plan, BodyFlow.Exit exit) =>
        JsxRefRe.Replace(code, m => EmitInteractiveJsx(_jsx[int.Parse(m.Groups[1].Value)], plan, exit, false));

    // Around the code of each JSX node; Emit turns the first into a line break that maps to the node's .lyncs line, so a
    // compile error or a stack frame inside JSX names its own line (not the line of `return (`)
    private const char LineMarkStart = '\u0001', LineMarkEnd = '\u0002', LineMarkOver = '\u0005';

    /// <param name="linear">Whether the code is the file's own from this line on, line for line</param>
    private static string Marked(int line, bool linear, string code) =>
        line > 0 ? $"{LineMarkStart}{(linear ? "+" : "")}{line}{LineMarkEnd}{code}{LineMarkOver}" : code;

    private string EmitStaticJsx(JsxNode node) => Marked(node.Line, node is JsxExpr, EmitStaticJsxCore(node));

    private string EmitInteractiveJsx(JsxNode node, BindingPlan plan, BodyFlow.Exit exit, bool isRoot) =>
        Marked(node.Line, node is JsxExpr, EmitInteractiveJsxCore(node, plan, exit, isRoot));

    /// <summary>
    /// Turns the JSX line marks in the generated code into line breaks, each with a line mark of its own; the line
    /// after one goes on in the code around it. The code of a node may have lines too, which don't count there: the
    /// parser left as many line breaks behind each piece of markup as it has.
    /// </summary>
    private static (string Code, List<LineMark> Marks) ApplyJsxLineMarks(string code, List<LineMark> marks)
    {
        if (code.IndexOf(LineMarkStart) < 0) return (code, marks);
        var outSb = new StringBuilder(code.Length + 256);
        var outMarks = new List<LineMark>();
        int origLine = 1, outLine = 1, mi = 0;
        var inside = new Stack<(int Line, bool Linear)>(); // the first is the code of the file, the others JSX nodes in each other
        inside.Push((0, false));
        void AddMark(LineMark m)
        {
            if (outMarks.Count > 0 && outMarks[^1].GenLine == m.GenLine) outMarks.RemoveAt(outMarks.Count - 1);
            outMarks.Add(m);
        }
        void StartLine()
        {
            var (line, linear) = inside.Pop();
            if (linear && line > 0) line++;
            for (; mi < marks.Count && marks[mi].GenLine <= origLine; mi++) (line, linear) = (marks[mi].SrcLine, marks[mi].Linear);
            inside.Push((line, linear));
            AddMark(new LineMark(outLine, line, linear));
        }
        StartLine();
        for (int i = 0; i < code.Length; i++)
        {
            char c = code[i];
            if (c == LineMarkStart)
            {
                int end = code.IndexOf(LineMarkEnd, i);
                bool linear = code[i + 1] == '+';
                int from = linear ? i + 2 : i + 1;
                int line = int.Parse(code.AsSpan(from, end - from), System.Globalization.CultureInfo.InvariantCulture);
                i = end;
                outSb.Append('\n');
                outLine++;
                AddMark(new LineMark(outLine, line, false));
                inside.Push((line, linear));
                continue;
            }
            if (c == LineMarkOver)
            {
                inside.Pop();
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
                return $"rawHtml(_renderChild({At(ex.Line)}, {ReplaceStaticJsx(ex.Code)}))";
            case JsxFragment fr:
            {
                if (fr.Children.Count == 0) return "rawHtml(\"\")";
                var parts = fr.Children.Select(c => $"_renderChild({EmitStaticJsx(c)})");
                return $"rawHtml(string.Concat({string.Join(", ", parts)}))";
            }
            case JsxElement el:
            {
                string? permExpr = null;
                string? htmlAttr = null, chosen = null;
                var parts = new List<string> { LynJson.Quote("<" + el.Tag) };
                foreach (var a in el.Attrs)
                {
                    if (EventAttrRe.IsMatch(a.Name)) continue;
                    if (a.Name == "permission")
                    {
                        permExpr = AttrCode(a);
                        continue;
                    }
                    if (a.Name == "html")
                    {
                        htmlAttr = AttrCode(a);
                        // As lyn.js applyAttr: marks the content as HTML from elsewhere, so that the browser never
                        // takes data-pe-* attributes or comments in it (sanitizers keep them) for Lyn's own
                        parts.Add(LynJson.Quote(" data-pe-html=\"\""));
                        continue;
                    }
                    if (a.Name == "value" && (IsTextarea(el) || IsSelect(el)))
                    {
                        chosen = a.Kind == "bool" ? "\"\"" : AttrCode(a);
                        continue;
                    }
                    if (a.Kind == "bool")
                        parts.Add(LynJson.Quote(" " + MapAttrName(a.Name)));
                    else if (a.Kind == "string")
                        parts.Add(LynJson.Quote(" " + MapAttrName(a.Name) + "=\"" + EscapeAttrStatic(a.Value) + "\""));
                    else
                        parts.Add($"_renderAttr({LynJson.Quote(a.Name)}, {AttrCode(a)})");
                }
                parts.Add(LynJson.Quote(">"));
                if (!VoidTags.Contains(el.Tag))
                {
                    parts.AddRange(Content(el, htmlAttr, chosen, c => EmitStaticJsx(c)));
                    parts.Add(LynJson.Quote($"</{el.Tag}>"));
                }
                string rendered = $"rawHtml(string.Concat({string.Join(", ", parts)}))";
                return permExpr is not null ? $"(isAllowed(str({permExpr})) ? {rendered} : rawHtml(\"\"))" : rendered;
            }
            case JsxComponent cp:
                return EmitComponentCall(cp, null, null);
            default:
                return "rawHtml(\"\")";
        }
    }

    private string EmitInteractiveJsxCore(JsxNode node, BindingPlan plan, BodyFlow.Exit exit, bool isRoot)
    {
        switch (node)
        {
            case JsxText t:
                return $"rawHtml({LynJson.Quote(EscapeStaticText(t.Text))})";
            case JsxFragment fr:
            {
                if (fr.Children.Count == 0) return "rawHtml(\"\")";
                var parts = fr.Children.Select(c => $"_renderChild({EmitInteractiveJsx(c, plan, exit, false)})");
                return $"rawHtml(string.Concat({string.Join(", ", parts)}))";
            }
            case JsxExpr ex:
                return EmitInteractiveExpr(ex.Code, plan, exit, ex.Line);
            case JsxElement el:
            {
                string? permExpr = null;
                foreach (var a in el.Attrs)
                {
                    if (a.Name == "permission")
                        permExpr = AttrCode(a);
                }

                var parts = new List<string> { LynJson.Quote("<" + el.Tag) };
                if (isRoot)
                {
                    parts.Add($"\" data-pe-id=\\\"\" + __lynId + \"\\\" data-pe-comp=\\\"{plan.Comp.Name}\\\"\"");
                }

                var evAttrs = new List<JsxAttr>();
                var reactAttrs = new List<JsxAttr>();
                foreach (var a in el.Attrs)
                {
                    if (a.Name == "permission") continue;
                    if (EventAttrRe.IsMatch(a.Name)) evAttrs.Add(a);
                    else if (a.Kind == "expr" && plan.Flow!.LevelOf(a.Value, exit.Code.Env) >= Level.Permission) reactAttrs.Add(a);
                }
                if (evAttrs.Count > 0 || reactAttrs.Count > 0)
                {
                    int elId = ++plan.ElSeq;
                    parts.Add(Seen($"e{elId}", $" data-pe-e=\"{elId}\""));
                    var code = exit.Binds! with { Line = el.Line };
                    foreach (var ea in evAttrs)
                    {
                        string evName = ea.Name[2..].ToLowerInvariant();
                        plan.Events.Add(new EventBind(elId, evName, code with { Text = ea.Kind == "expr" ? ea.Value : "" }, exit));
                    }
                    foreach (var ra in reactAttrs)
                    {
                        plan.Attrs.Add(new AttrBind(elId, ra.Name, code with { Text = ra.Value }, exit));
                    }
                }

                string? htmlAttr = null, chosen = null;
                foreach (var a in el.Attrs)
                {
                    if (a.Name == "permission" || EventAttrRe.IsMatch(a.Name)) continue;
                    if (a.Name == "html")
                    {
                        htmlAttr = AttrCode(a);
                        // As lyn.js applyAttr: marks the content as HTML from elsewhere, so that the browser never
                        // takes data-pe-* attributes or comments in it (sanitizers keep them) for Lyn's own
                        parts.Add(LynJson.Quote(" data-pe-html=\"\""));
                        continue;
                    }
                    if (a.Name == "value" && (IsTextarea(el) || IsSelect(el)))
                    {
                        chosen = a.Kind == "bool" ? "\"\"" : AttrCode(a);
                        continue;
                    }
                    if (a.Kind == "bool")
                        parts.Add(LynJson.Quote(" " + MapAttrName(a.Name)));
                    else if (a.Kind == "string")
                        parts.Add(LynJson.Quote(" " + MapAttrName(a.Name) + "=\"" + EscapeAttrStatic(a.Value) + "\""));
                    else
                        parts.Add($"_renderAttr({LynJson.Quote(a.Name)}, {AttrCode(a)})");
                }
                parts.Add(LynJson.Quote(">"));
                if (!VoidTags.Contains(el.Tag))
                {
                    parts.AddRange(Content(el, htmlAttr, chosen, c => EmitInteractiveJsx(c, plan, exit, false)));
                    parts.Add(LynJson.Quote($"</{el.Tag}>"));
                }
                string rendered = $"rawHtml(string.Concat({string.Join(", ", parts)}))";
                return permExpr is not null ? $"(isAllowed(str({permExpr})) ? {rendered} : rawHtml(\"\"))" : rendered;
            }
            case JsxComponent cp:
                return EmitComponentCall(cp, plan, exit);
            default:
                return "rawHtml(\"\")";
        }
    }

    private string EmitComponentCall(JsxComponent cp, BindingPlan? plan, BodyFlow.Exit? exit)
    {
        string? permExpr = null;
        var kv = new List<string>();
        foreach (var a in cp.Attrs)
        {
            if (a.Name == "permission")
            {
                permExpr = AttrCode(a);
                continue;
            }
            string k = LynJson.Quote(a.Name);
            string v = a.Kind == "bool" ? "true" : AttrCode(a);
            kv.Add($"{k}, {v}");
        }
        if (cp.Children.Count > 0)
        {
            var kids = cp.Children.Select(c =>
                $"_renderChild({(plan is not null && exit is not null ? EmitInteractiveJsx(c, plan, exit, false) : EmitStaticJsx(c))})");
            kv.Add($"\"children\", rawHtml(string.Concat({string.Join(", ", kids)}))");
        }
        string rendered = $"renderComponent({At(cp.Line)}, {LynJson.Quote(cp.Name)}, _dict({string.Join(", ", kv)}))";
        return permExpr is not null ? $"(isAllowed(str({permExpr})) ? {rendered} : rawHtml(\"\"))" : rendered;
    }

    /// <summary>{code} in a return that the server chooses: static, or marked as a text or block the browser updates.</summary>
    private string EmitInteractiveExpr(string code, BindingPlan plan, BodyFlow.Exit exit, int line = 0)
    {
        var flow = plan.Flow!;
        var env = exit.Code.Env;
        var level = flow.LevelOf(code, env);
        var bind = exit.Binds! with { Text = code, Line = line > 0 ? line : exit.Code.Line };
        string at = At(bind.Line);
        if (!BodyFlow.IsMarkup(code, env))
        {
            if (level < Level.Permission) return $"rawHtml(_renderChild({at}, {code}))";
            int tid = ++plan.TextSeq;
            plan.Texts.Add(new TextBind(tid, bind, exit));
            return $"rawHtml(string.Concat({Seen($"t{tid}", $"<!--pe:t:{tid}-->")}, _renderChild({at}, {code}), {LynJson.Quote($"<!--/pe:t:{tid}-->")}))";
        }
        bool events = flow.HasEvents(code, env);
        if (level < Level.Permission && (!events || !flow.HasEventsElsewhere(code, env)))
            return $"rawHtml(_renderChild({at}, {ReplaceJsx(code, plan, exit)}))"; // its elements are there to stay: each keeps its handlers
        if (level == Level.Permission && !events && flow.HasComponent(code, env))
            return $"rawHtml(_renderChild({at}, {ReplaceStaticJsx(code)}))"; // the server's decision, and only it renders components
        int bid = ++plan.BlockSeq;
        plan.Blocks.Add(new BlockBind(bid, bind, exit));
        return $"rawHtml(string.Concat({Seen($"b{bid}", $"<!--pe:b:{bid}-->")}, _renderChild({at}, {ReplaceStaticJsx(code)}), {LynJson.Quote($"<!--/pe:b:{bid}-->")}))";
    }

    /// <summary>html, which marks something the browser updates: what that reads is only sent when the server rendered it.</summary>
    private static string Seen(string mark, string html) => $"_seen(__lynSeen, {LynJson.Quote(mark)}, {LynJson.Quote(html)})";

    internal static (string? FnName, string? Args) ExtractRpcCall(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return (null, null);
        var m = RpcCallRe.Match(code.Trim());
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value.Trim()) : (null, null);
    }

    // HTML has no value attribute for these: a textarea's is the text in it, a select's the option that is marked
    private static bool IsTextarea(JsxElement el) => el.Tag.Equals("textarea", StringComparison.OrdinalIgnoreCase);
    private static bool IsSelect(JsxElement el) => el.Tag.Equals("select", StringComparison.OrdinalIgnoreCase);

    /// <summary>What says, at run time, which line of the file is rendered next (a stack trace names only the line of <c>return (</c>).</summary>
    private string At(int line) => $"_at({line}, {LynJson.Quote(_className)})";

    private string AttrCode(JsxAttr a)
    {
        if (a.Kind == "string") return LynJson.Quote(a.Value);
        string code = $"_was({At(a.Line)}, {ReplaceStaticJsx(a.Value)})";
        return a.Value.Contains('\n') ? Marked(a.Line, true, code) : code;
    }

    /// <summary>What stands between an element's tags.</summary>
    private static IEnumerable<string> Content(JsxElement el, string? html, string? value, Func<JsxNode, string> child)
    {
        if (html is null && value is not null && IsTextarea(el)) return new[] { $"_areaText({value})" };
        var parts = html is not null ? new[] { $"str({html})" } : el.Children.Select(c => $"_renderChild({child(c)})");
        return value is not null && IsSelect(el) ? new[] { $"_options({value}, string.Concat({string.Join(", ", parts)}))" } : parts;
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
