using System.Text;
using Lyn.Json;

namespace Lyn.Compiler;

/// <summary>
/// Emits minimal __lyn.register(...) JS bundles for interactive .lyncs components (0 bytes for static).
/// </summary>
public sealed class JsEmitter
{
    public sealed record CompMeta(bool Interactive, List<string> Modules, List<string> CsHelpers, int JsBytes);
    /// <param name="ServerCalls">The server functions the browser code of these components calls</param>
    public sealed record JsResult(Dictionary<string, string> Components, Dictionary<string, CompMeta> Meta, HashSet<string> ServerCalls);

    private static readonly string[] CallOptions = { "method", "body", "headers", "credentials", "lazy" };

    private readonly Analyzer.Analysis _analysis;
    private readonly Dictionary<string, CSharpEmitter.BindingPlan> _plans;
    private readonly IReadOnlySet<string>? _projectServerFns;
    private Dictionary<string, List<JsxAttr.Place>>? _marked;
    private readonly HashSet<string> _serverCalls = new(StringComparer.Ordinal);

    /// <param name="projectServerFns">The public server functions of the project's other files (RPC names are global)</param>
    public JsEmitter(Analyzer.Analysis analysis, Dictionary<string, CSharpEmitter.BindingPlan> plans, IReadOnlySet<string>? projectServerFns = null)
    {
        _analysis = analysis;
        _plans = plans;
        _projectServerFns = projectServerFns;
    }

    /// <summary>The functions of a file that browser code calls over RPC: public ones that are no [Route] endpoint.</summary>
    public static IEnumerable<string> RpcFunctions(Analyzer.Analysis analysis) =>
        analysis.Functions.Where(f => !f.IsPrivate && f.Route is null).Select(f => f.Name);

    /// <summary>Emit() with marks for a source map in the code of the handlers (see JsSourceMap), and where they stand, by component.</summary>
    internal (JsResult Js, Dictionary<string, List<JsxAttr.Place>> Handlers) EmitMarked()
    {
        _marked = new Dictionary<string, List<JsxAttr.Place>>(StringComparer.Ordinal);
        return (Emit(), _marked);
    }

    public JsResult Emit()
    {
        var serverFns = new HashSet<string>(RpcFunctions(_analysis), StringComparer.Ordinal);
        if (_projectServerFns is not null) serverFns.UnionWith(_projectServerFns);
        var serverOnlyFns = new HashSet<string>(_analysis.Functions.Where(f => f.IsPrivate || f.Route is not null).Select(f => f.Name), StringComparer.Ordinal);
        serverOnlyFns.ExceptWith(serverFns);
        var compJs = new Dictionary<string, string>(StringComparer.Ordinal);
        var compMeta = new Dictionary<string, CompMeta>(StringComparer.Ordinal);

        foreach (var comp in _analysis.Components)
        {
            try
            {
                EmitComponent(comp, serverFns, serverOnlyFns, compJs, compMeta);
            }
            catch (CSharpToJs.UnsupportedCodeException u)
            {
                throw UnsupportedAt(comp, u);
            }
        }

        return new JsResult(compJs, compMeta, _serverCalls);
    }

    private LynErrors.CompileError UnsupportedAt(Analyzer.CompDef comp, CSharpToJs.UnsupportedCodeException u)
    {
        if (u.AtLine) return new LynErrors.CompileError(u.Message, _analysis.File, u.Line, 1);
        string[] lines = (_analysis.RawSource ?? "").Split('\n');
        int from = Math.Max(0, (u.Line > 0 ? u.Line : comp.Line) - 1);
        // A name is found as a word of its own (the needle "s" is not the s of "class")
        var re = new System.Text.RegularExpressions.Regex(
            (char.IsLetterOrDigit(u.Needle.FirstOrDefault()) || u.Needle.StartsWith('_') ? @"(?<![A-Za-z0-9_.])" : "")
            + System.Text.RegularExpressions.Regex.Escape(u.Needle)
            + (char.IsLetterOrDigit(u.Needle.LastOrDefault()) || u.Needle.EndsWith('_') ? @"(?![A-Za-z0-9_])" : ""));
        foreach (int start in new[] { from, Math.Max(0, comp.Line - 1), 0 })
        {
            for (int l = start; l < lines.Length; l++)
            {
                var m = re.Match(lines[l]);
                if (m.Success) return new LynErrors.CompileError(u.Message, _analysis.File, l + 1, m.Index + 1);
            }
        }
        return new LynErrors.CompileError(u.Message, _analysis.File, Math.Max(1, comp.Line), 1);
    }

    private void EmitComponent(
        Analyzer.CompDef comp,
        HashSet<string> serverFns,
        HashSet<string> serverOnlyFns,
        Dictionary<string, string> compJs,
        Dictionary<string, CompMeta> compMeta)
    {
        if (!_plans.TryGetValue(comp.Name, out var plan) || plan.Flow is not { } flow)
        {
            compJs[comp.Name] = "";
            compMeta[comp.Name] = new CompMeta(false, new List<string>(), new List<string>(), 0);
            return;
        }

        var c2j = new CSharpToJs(
            _analysis.JsxNodes,
            plan.StateVars,
            new Dictionary<string, string>(),
            new HashSet<string>(),
            plan.CallVars,
            serverFns,
            serverOnlyFns);
        c2j.UseFlow(flow);
        if (_marked is not null) c2j.MarkedHandlers = _marked[comp.Name] = new List<JsxAttr.Place>();

        var modules = new SortedSet<string>(StringComparer.Ordinal);
        var defParts = new List<string>();

        if (comp.ContextVars.Count > 0)
        {
            modules.Add("context");
            var cp = comp.ContextVars.Select(cv => $"{LynJson.Quote(cv.Name)}: {LynJson.Quote(Analyzer.Unquote(cv.KeyCode))}");
            defParts.Add($"context: {{ {string.Join(", ", cp)} }}");
        }

        if (comp.LiveVars.Count > 0)
        {
            // live(fn()) calls fn again from the browser when its channel changes
            foreach (var lv in comp.LiveVars)
                if (CSharpEmitter.ExtractRpcCall(lv.InitCode).FnName is { } rpc && serverFns.Contains(rpc)) _serverCalls.Add(rpc);
            modules.Add("live");
            modules.Add("server");
        }

        if (comp.CallSpecs.Count > 0)
        {
            modules.Add("call");
            var callObjs = new List<string>();
            foreach (var cs in comp.CallSpecs)
            {
                var fields = new List<string>();
                string vn = cs.VarName;
                var at = flow.Calls[vn];
                fields.Add($"vars: {{ \"data\": {LynJson.Quote(vn + "_data")}, \"status\": {LynJson.Quote(vn + "_status")}, \"error\": {LynJson.Quote(vn + "_error")}, \"loading\": {LynJson.Quote(vn + "_loading")}, \"progress\": {LynJson.Quote(vn + "_progress")}, \"errorData\": {LynJson.Quote(vn + "_errorData")}, \"code\": {LynJson.Quote(vn + "_code")} }}");
                if (cs.IsCallback)
                {
                    var h = c2j.At(at, flow.Global, () => c2j.EmitHandler(cs.TargetCode, "...__args"));
                    string code = h.Code.StartsWith("async ", StringComparison.Ordinal) ? h.Code : "async " + h.Code;
                    fields.Add("fn: " + code);
                }
                else
                {
                    fields.Add($"url: (s, p) => ({c2j.At(at, flow.Global, () => c2j.EmitExpr(cs.TargetCode))})");
                    foreach (string opt in CallOptions)
                    {
                        if (cs.Options.TryGetValue(opt, out string? ov))
                            fields.Add($"{opt}: (s, p) => ({c2j.At(at, flow.Global, () => c2j.EmitExpr(ov))})");
                    }
                }
                callObjs.Add($"{{ {string.Join(", ", fields)} }}");
            }
            defParts.Add($"calls: [ {string.Join(", ", callObjs)} ]");
        }

        string Value(CSharpEmitter.Bind b) => c2j.Bound(b.Code, b.Exit, b.Mark, () => c2j.EmitExpr(b.Code.Text));

        if (plan.Events.Count > 0)
        {
            var evs = plan.Events.Select(ev =>
            {
                var h = c2j.Bound(ev.Code, ev.Exit, ev.Mark, () => c2j.EmitHandler(ev.Code.Text, ev.Event == "mount" ? "el" : "e", ev.At));
                return $"{{ el: {ev.El}, event: {LynJson.Quote(ev.Event)}, fn: {h.Code} }}";
            });
            defParts.Add($"events: [ {string.Join(", ", evs)} ]");
        }

        if (plan.Texts.Count > 0)
        {
            var txs = plan.Texts.Select(tx => $"{LynJson.Quote(tx.Slot.ToString())}: (s, p) => ({Value(tx)})");
            defParts.Add($"texts: {{ {string.Join(", ", txs)} }}");
        }

        if (plan.Attrs.Count > 0)
        {
            var ats = plan.Attrs.Select(at => $"{{ el: {at.El}, attr: {LynJson.Quote(at.Attr)}, fn: (s, p) => ({Value(at)}) }}");
            defParts.Add($"attrs: [ {string.Join(", ", ats)} ]");
        }

        if (plan.Blocks.Count + flow.Regions.Count > 0)
        {
            modules.Add("blocks");
            var bls = plan.Blocks.Select(bl => $"{LynJson.Quote(bl.Slot.ToString())}: (s, p) => ({Value(bl)})")
                .Concat(flow.Regions.Select(r => $"{LynJson.Quote(r.Block.ToString())}: (s, p) => ({InRegion(c2j, r, () => c2j.Tree(r.Tree, c2j.Leaf))})"));
            defParts.Add($"blocks: {{ {string.Join(", ", bls)} }}");
        }

        var pbs = new List<string>();
        var (title, ids) = Title(c2j, flow);
        if (title is not null) pbs.Add($"{{ kind: \"title\", fn: (s, p) => ({title}) }}");
        foreach (var ef in flow.Effects)
        {
            string value = c2j.At(ef.Code, flow.Global, () => c2j.Along(ef.Path, 0, () => c2j.EmitExpr(ef.Code.Text)));
            pbs.Add($"{{ kind: {LynJson.Quote(ef.Kind)}, fn: (s, p) => ({value}) }}");
            if (ef.Kind == "redirect") modules.Add("nav");
        }
        if (pbs.Count > 0) defParts.Add($"page: [ {string.Join(", ", pbs)} ]");

        if (comp.UsesPagePath)
        {
            modules.Add("nav");
            defParts.Add("nav: true");
        }
        if (comp.UsesNav) modules.Add("nav");
        foreach (string m in c2j.UsedModules) modules.Add(m);

        // In __lyn.guard(): an exception in this component's code is reported with its name, and the components after it
        // on the page still register (island isolation)
        string name = LynJson.Quote(comp.Name);
        string regJs = $"__lyn.guard({name}, () => {{\n{string.Concat(c2j.Shared.Select(v => v + "\n"))}__lyn.register({name}, {{ {string.Join(", ", defParts)} }});\n}});\n";
        var modList = modules.ToList();
        var csList = c2j.UsedCs.OrderBy(x => x, StringComparer.Ordinal).ToList();

        int names = 0;
        foreach (var e in flow.Exits)
            if (e.Caps is not null && e.Region is null) e.Caps.Code = Captured(e.Scope, flow.Global, ids.GetValueOrDefault(e), c2j.Truths, () => $"__lynG{++names}");
        foreach (var r in flow.Regions)
        {
            // The returns state chooses between need the same values: one function sends them
            var exits = flow.Exits.Where(e => e.Region == r && e.Caps is not null).ToList();
            if (exits.Count == 0) continue;
            flow.Head.Code += $"void __lynSend{r.Id}(Dictionary<string, object?> __pMap) {{ {Captured(r.Scope, flow.Global, ids.GetValueOrDefault(exits[0]), c2j.Truths, () => $"__lynG{++names}")}}} ";
            foreach (var e in exits) e.Caps!.Code = $"__lynSend{r.Id}(__pMap); ";
        }

        compJs[comp.Name] = regJs;
        _serverCalls.UnionWith(c2j.ServerCalls);
        compMeta[comp.Name] = new CompMeta(true, modList, csList, Encoding.UTF8.GetByteCount(regJs));
    }

    private static string InRegion(CSharpToJs c2j, BodyFlow.Region r, Func<string> write)
    {
        var code = new Code("", System.Collections.Immutable.ImmutableDictionary<string, Val>.Empty, r.Anchor, 0);
        return c2j.At(code, r.Scope, write);
    }

    /// <summary>
    /// The title the browser computes, null when no return's title changes there. Returns can have titles of their
    /// own: the server then says which one it chose (p.$r, the number ids gives it).
    /// </summary>
    private static (string? Js, Dictionary<BodyFlow.Exit, int> Ids) Title(CSharpToJs c2j, BodyFlow flow)
    {
        var titles = new List<(string? Js, List<BodyFlow.Exit> Exits)>();
        foreach (var e in flow.Exits.Where(e => e.Island && e.Region is null))
            titles.Add((e.Title.Level < Level.Path ? null : c2j.At(e.Code, e.Scope, () => c2j.TitleOf(e)), new() { e }));
        foreach (var r in flow.Regions)
        {
            var exits = flow.Exits.Where(e => e.Region == r).ToList();
            if (exits.Count == 0) continue;
            bool same = exits.All(e => ReferenceEquals(e.Title, exits[0].Title));
            string? js = !same ? InRegion(c2j, r, () => c2j.Tree(r.Tree, c2j.TitleOf))
                : exits[0].Title.Level < Level.Path ? null : InRegion(c2j, r, () => c2j.TitleOf(exits[0]));
            titles.Add((js, exits));
        }
        var ids = new Dictionary<BodyFlow.Exit, int>();
        if (titles.All(t => t.Js is null)) return (null, ids);
        if (titles.Count == 1) return (titles[0].Js, ids);
        string select = "null";
        for (int k = titles.Count - 1; k >= 0; k--)
        {
            foreach (var e in titles[k].Exits) ids[e] = k + 1;
            if (titles[k].Js is { } js) select = $"(p.$r === {k + 1} ? {js} : {select})";
        }
        return (select, ids);
    }

    /// <summary>The C# that puts what the browser's code reads into the island's props, each value under its conditions.</summary>
    private static string Captured(BodyFlow.Scope own, BodyFlow.Scope global, int id, Truths truths, Func<string> newName)
    {
        var sb = new StringBuilder();
        var all = own.Values.Values.Concat(global.Values.Values).Select(v => v.When).ToList();
        var written = new Dictionary<int, string>();
        if (id > 0) sb.Append($"__pMap[\"$r\"] = {id}; ");
        foreach (var scope in new[] { own, global })
            foreach (string key in scope.Order)
            {
                var (value, optional, when) = scope.Values[key];
                if (when == Truths.False) continue;
                string cond = truths.Text(when, all, written, (_, text) =>
                {
                    string name = newName();
                    sb.Append($"bool {name} = {text}; ");
                    return name;
                });
                if (optional) cond = cond == "true" ? $"{value} is not null" : $"{cond} && {value} is not null";
                sb.Append(cond == "true" ? "" : $"if ({cond}) ").Append($"__pMap[{LynJson.Quote(key)}] = {value}; ");
            }
        return sb.ToString();
    }
}
