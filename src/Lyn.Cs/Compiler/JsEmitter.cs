using System.Text;
using Lyn.Json;

namespace Lyn.Compiler;

/// <summary>
/// Emits minimal __lyn.register(...) JS bundles for interactive .lyncs components (0 bytes for static).
/// </summary>
public sealed class JsEmitter
{
    public sealed record CompMeta(bool Interactive, List<string> Modules, List<string> CsHelpers, int JsBytes);
    public sealed record JsResult(Dictionary<string, string> Components, Dictionary<string, CompMeta> Meta);

    private static readonly string[] CallOptions = { "method", "body", "headers", "credentials", "lazy" };

    private readonly Analyzer.Analysis _analysis;
    private readonly Dictionary<string, CSharpEmitter.BindingPlan> _plans;
    private readonly IReadOnlySet<string>? _projectServerFns;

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

        return new JsResult(compJs, compMeta);
    }

    private LynErrors.CompileError UnsupportedAt(Analyzer.CompDef comp, CSharpToJs.UnsupportedCodeException u)
    {
        string[] lines = (_analysis.RawSource ?? "").Split('\n');
        int from = Math.Max(0, comp.Line - 1);
        // A name is found as a word of its own (the needle "s" is not the s of "class")
        var re = new System.Text.RegularExpressions.Regex(
            (char.IsLetterOrDigit(u.Needle.FirstOrDefault()) || u.Needle.StartsWith('_') ? @"(?<![A-Za-z0-9_.])" : "")
            + System.Text.RegularExpressions.Regex.Escape(u.Needle)
            + (char.IsLetterOrDigit(u.Needle.LastOrDefault()) || u.Needle.EndsWith('_') ? @"(?![A-Za-z0-9_])" : ""));
        for (int pass = 0; pass < 2; pass++)
        {
            for (int l = pass == 0 ? from : 0; l < lines.Length; l++)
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
        if (!_plans.TryGetValue(comp.Name, out var plan) || !comp.IsInteractive)
        {
            compJs[comp.Name] = "";
            compMeta[comp.Name] = new CompMeta(false, new List<string>(), new List<string>(), 0);
            return;
        }

        var c2j = new CSharpToJs(
            _analysis.JsxNodes,
            plan.StateVars,
            plan.DerivedVars,
            plan.PropVars,
            plan.CallVars,
            serverFns,
            serverOnlyFns);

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
                fields.Add($"vars: {{ \"data\": {LynJson.Quote(vn + "_data")}, \"status\": {LynJson.Quote(vn + "_status")}, \"error\": {LynJson.Quote(vn + "_error")}, \"loading\": {LynJson.Quote(vn + "_loading")}, \"progress\": {LynJson.Quote(vn + "_progress")}, \"errorData\": {LynJson.Quote(vn + "_errorData")}, \"code\": {LynJson.Quote(vn + "_code")} }}");
                if (cs.IsCallback)
                {
                    var h = c2j.EmitHandler(cs.TargetCode, "...__args");
                    string code = h.Code.StartsWith("async ", StringComparison.Ordinal) ? h.Code : "async " + h.Code;
                    fields.Add("fn: " + code);
                }
                else
                {
                    fields.Add($"url: (s, p) => ({c2j.EmitExpr(cs.TargetCode)})");
                    foreach (string opt in CallOptions)
                    {
                        if (cs.Options.TryGetValue(opt, out string? ov))
                            fields.Add($"{opt}: (s, p) => ({c2j.EmitExpr(ov)})");
                    }
                }
                callObjs.Add($"{{ {string.Join(", ", fields)} }}");
            }
            defParts.Add($"calls: [ {string.Join(", ", callObjs)} ]");
        }

        if (plan.Events.Count > 0)
        {
            var evs = plan.Events.Select(ev =>
            {
                var h = c2j.EmitHandler(ev.Code, ev.Event == "mount" ? "el" : "e");
                return $"{{ el: {ev.El}, event: {LynJson.Quote(ev.Event)}, fn: {h.Code} }}";
            });
            defParts.Add($"events: [ {string.Join(", ", evs)} ]");
        }

        if (plan.Texts.Count > 0)
        {
            var txs = plan.Texts.Select(tx => $"{LynJson.Quote(tx.Slot.ToString())}: (s, p) => ({c2j.EmitExpr(tx.Code)})");
            defParts.Add($"texts: {{ {string.Join(", ", txs)} }}");
        }

        if (plan.Attrs.Count > 0)
        {
            var ats = plan.Attrs.Select(at => $"{{ el: {at.El}, attr: {LynJson.Quote(at.Attr)}, fn: (s, p) => ({c2j.EmitExpr(at.Code)}) }}");
            defParts.Add($"attrs: [ {string.Join(", ", ats)} ]");
        }

        if (plan.Blocks.Count > 0)
        {
            modules.Add("blocks");
            var bls = plan.Blocks.Select(bl => $"{LynJson.Quote(bl.Slot.ToString())}: (s, p) => ({c2j.EmitExpr(bl.Code)})");
            defParts.Add($"blocks: {{ {string.Join(", ", bls)} }}");
        }

        if (comp.PageBindings.Count > 0)
        {
            var pbs = new List<string>();
            foreach (var pb in comp.PageBindings)
            {
                pbs.Add($"{{ kind: {LynJson.Quote(pb.Kind)}, fn: (s, p) => ({c2j.EmitExpr(pb.ExprCode)}) }}");
                if (pb.Kind == "redirect") modules.Add("nav");
            }
            defParts.Add($"page: [ {string.Join(", ", pbs)} ]");
        }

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
        string regJs = $"__lyn.guard({name}, () => {{\n__lyn.register({name}, {{ {string.Join(", ", defParts)} }});\n}});\n";
        var modList = modules.ToList();
        var csList = c2j.UsedCs.OrderBy(x => x, StringComparer.Ordinal).ToList();

        compJs[comp.Name] = regJs;
        compMeta[comp.Name] = new CompMeta(true, modList, csList, Encoding.UTF8.GetByteCount(regJs));
    }
}
