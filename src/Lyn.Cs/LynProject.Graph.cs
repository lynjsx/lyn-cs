using System.Text;
using System.Text.RegularExpressions;
using Lyn.Compiler;

namespace Lyn;

public sealed partial class LynProject
{
    private static readonly Regex GraphJsxRefRe = new(@"__lyn_jsx__\((\d+)\)", RegexOptions.Compiled);
    // Code that uses the request's context store directly: ComponentContext.Current.ContextStore.Get("key"),
    // ContextStore.Define("key", ...) in the startup class
    private static readonly Regex StoreCallRe = new(
        @"\bContextStore\s*\.\s*(Get|Has|Set|Define)\s*\(\s*(?:key\s*:\s*)?@?""((?:[^""\\]|\\.)*)""",
        RegexOptions.Compiled);
    private static readonly Regex ServerOnlyRe = new(@"\bserverOnly\s*:\s*true\b", RegexOptions.Compiled);

    private sealed record ContextUse(string Key, string Who, string Access, string Origin, string? Default, bool ServerOnly = false)
    {
        public string? Variable { get; init; }
    }

    /// <summary>
    /// The component graph Lyn Studio draws: every component with its props, the components it renders (and the props
    /// it passes them), the pages and layouts, and the contexts each component reads or writes: shared browser state
    /// (<c>context("key", default)</c>) and values of the request's context store used on the server only
    /// (<c>ContextStore.Define(..., serverOnly: true)</c>, <c>ContextStore.Get/Set</c>). Built from the compiler's own
    /// parse of each .lyncs file, so a file that doesn't compile is listed in problems and the rest is still drawn.
    /// </summary>
    public Dictionary<string, object?> Graph()
    {
        var paths = DiscoverFiles();
        var problems = new List<Dictionary<string, object?>>();
        var analysed = new List<(string Path, Analyzer.Analysis Analysis)>();
        var rpcNames = FileCompiler.ProjectServerFunctions(paths);
        int seq = 0;
        foreach (string p in paths)
        {
            try
            {
                analysed.Add((p, FileCompiler.CompileFile(p, $"Graph_{++seq}", rpcNames).Analysis));
            }
            catch (Exception e) when (e is LynErrors.CompileError or IOException)
            {
                problems.Add(new Dictionary<string, object?>
                {
                    ["file"] = DisplayPath(p),
                    ["line"] = e is LynErrors.CompileError ce ? ce.Line : 0,
                    ["message"] = e.Message
                });
                // It may still parse: its components are drawn, with the problem listed
                try { analysed.Add((p, new Analyzer(File.ReadAllText(p, Encoding.UTF8), p).Analyze())); }
                catch (Exception again) when (again is LynErrors.CompileError or IOException) { }
            }
        }

        var defined = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, a) in analysed)
            foreach (var cd in a.Components) defined.Add(cd.Name);

        // Pages and layouts, as Rebuild routes them
        var layoutsByDir = LayoutsByDir(analysed);
        var pages = new Dictionary<string, string>(StringComparer.Ordinal);
        var layoutsOf = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var layouts = new HashSet<string>(layoutsByDir.Values, StringComparer.Ordinal);
        foreach (var (p, a) in analysed)
        {
            foreach (var page in PagesOf(p, a))
            {
                if (pages.ContainsKey(page.Comp)) continue;
                pages[page.Comp] = page.Pattern;
                layoutsOf[page.Comp] = LayoutsForFile(p, layoutsByDir);
            }
        }

        var uses = new List<ContextUse>();
        var components = new List<Dictionary<string, object?>>();
        var componentUses = new Dictionary<string, List<ContextUse>>(StringComparer.Ordinal);
        foreach (var (p, a) in analysed)
        {
            string file = DisplayPath(p);
            foreach (var fn in a.Functions)
                uses.AddRange(StoreUses(Code(fn.Body, a.JsxNodes), fn.Name));

            foreach (var cd in a.Components)
            {
                string code = Code(cd.Body, a.JsxNodes);
                var mine = new List<ContextUse>();
                foreach (var cv in cd.ContextVars)
                {
                    string key = Analyzer.Unquote(cv.KeyCode);
                    mine.Add(new ContextUse(key, cd.Name, WritesVariable(code, cv.Name) ? "write" : "read", "context", cv.DefaultCode)
                    {
                        Variable = cv.Name
                    });
                }
                mine.AddRange(StoreUses(code, cd.Name));
                uses.AddRange(mine);
                componentUses[cd.Name] = mine;

                var renders = new List<Dictionary<string, object?>>();
                foreach (Match m in GraphJsxRefRe.Matches(cd.Body))
                    ComponentTags(a.JsxNodes[int.Parse(m.Groups[1].Value)], a.JsxNodes, tag =>
                    {
                        var props = tag.Attrs.Select(x => x.Name).ToList();
                        if (tag.Children.Any(c => c is not JsxText t || !string.IsNullOrWhiteSpace(t.Text))) props.Add("children");
                        renders.Add(new Dictionary<string, object?>
                        {
                            ["component"] = defined.Contains(tag.Name) ? tag.Name : null,
                            ["tag"] = tag.Name,
                            ["props"] = props.Distinct(StringComparer.Ordinal).ToList(),
                            ["line"] = tag.Line
                        });
                    });

                components.Add(new Dictionary<string, object?>
                {
                    ["id"] = cd.Name,
                    ["name"] = cd.Name,
                    ["file"] = file,
                    ["line"] = cd.Line,
                    ["kind"] = pages.ContainsKey(cd.Name) ? "page" : layouts.Contains(cd.Name) ? "layout" : "component",
                    ["route"] = pages.GetValueOrDefault(cd.Name),
                    ["layouts"] = layoutsOf.GetValueOrDefault(cd.Name) ?? new List<string>(),
                    ["props"] = cd.Params.Select(x => new Dictionary<string, object?>
                    {
                        ["name"] = x.Name,
                        ["type"] = x.Type,
                        ["required"] = x.DefaultExpr is null,
                        ["default"] = x.DefaultExpr
                    }).ToList(),
                    ["renders"] = renders,
                    ["contexts"] = new List<Dictionary<string, object?>>()
                });
            }
        }

        // The startup class (src/**/*.cs) defines context keys and their defaults for every request
        string projSrc = Path.Combine(Config.Root, "src");
        if (Directory.Exists(projSrc))
        {
            foreach (string cs in Directory.EnumerateFiles(projSrc, "*.cs", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
            {
                string text;
                try { text = File.ReadAllText(cs, Encoding.UTF8); }
                catch (IOException) { continue; }
                uses.AddRange(StoreUses(text, DisplayPath(cs)));
            }
        }

        // One kind per key: keys kept on the server (serverOnly: true, or only used through the store) are server
        // context, keys a component shares with context() are browser context
        var serverOnly = new HashSet<string>(uses.Where(u => u.ServerOnly).Select(u => u.Key), StringComparer.Ordinal);
        var shared = new HashSet<string>(uses.Where(u => u.Origin == "context").Select(u => u.Key), StringComparer.Ordinal);
        string KindOf(string key) => !serverOnly.Contains(key) && shared.Contains(key) ? "client" : "server";

        var contexts = new SortedDictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        foreach (var u in uses)
        {
            string kind = KindOf(u.Key);
            string id = kind + ":" + u.Key;
            if (!contexts.TryGetValue(id, out var ctx))
            {
                ctx = new Dictionary<string, object?>
                {
                    ["id"] = id, ["key"] = u.Key, ["kind"] = kind, ["default"] = null,
                    ["readers"] = new List<string>(), ["writers"] = new List<string>()
                };
                contexts[id] = ctx;
            }
            if (u.Default is not null && ctx["default"] is null) ctx["default"] = u.Default;
            // A component that writes a context() also reads it
            if (u.Origin == "context" || u.Access == "read") AddOnce((List<string>)ctx["readers"]!, u.Who);
            if (u.Access == "write") AddOnce((List<string>)ctx["writers"]!, u.Who);
        }

        foreach (var c in components)
        {
            var list = (List<Dictionary<string, object?>>)c["contexts"]!;
            foreach (var u in componentUses[(string)c["id"]!])
            {
                string kind = KindOf(u.Key);
                var entry = new Dictionary<string, object?> { ["id"] = kind + ":" + u.Key, ["key"] = u.Key, ["kind"] = kind, ["access"] = u.Access };
                if (u.Variable is not null) entry["variable"] = u.Variable;
                list.Add(entry);
            }
        }

        components.Sort((x, y) =>
        {
            int byFile = string.CompareOrdinal((string)x["file"]!, (string)y["file"]!);
            return byFile != 0 ? byFile : ((int)x["line"]!).CompareTo((int)y["line"]!);
        });
        return new Dictionary<string, object?>
        {
            ["components"] = components,
            ["contexts"] = contexts.Values.ToList(),
            ["problems"] = problems
        };
    }

    private static void AddOnce(List<string> list, string who)
    {
        if (!list.Contains(who)) list.Add(who);
    }

    /// <summary>Calls visit for every component tag in a JSX tree, nested ones (in attribute values and {...}) included.</summary>
    private static void ComponentTags(JsxNode node, List<JsxNode> jsx, Action<JsxComponent> visit)
    {
        void InCode(string code)
        {
            foreach (Match m in GraphJsxRefRe.Matches(code))
                ComponentTags(jsx[int.Parse(m.Groups[1].Value)], jsx, visit);
        }
        switch (node)
        {
            case JsxComponent cp:
                visit(cp);
                foreach (var a in cp.Attrs) if (a.Kind == "expr") InCode(a.Value);
                foreach (var c in cp.Children) ComponentTags(c, jsx, visit);
                break;
            case JsxElement el:
                foreach (var a in el.Attrs) if (a.Kind == "expr") InCode(a.Value);
                foreach (var c in el.Children) ComponentTags(c, jsx, visit);
                break;
            case JsxFragment fr:
                foreach (var c in fr.Children) ComponentTags(c, jsx, visit);
                break;
            case JsxExpr ex:
                InCode(ex.Code);
                break;
        }
    }

    /// <summary>The code of a body with its JSX: the body, and every expression and attribute value in its markup.</summary>
    private static string Code(string body, List<JsxNode> jsx)
    {
        var sb = new StringBuilder(body);
        var seen = new HashSet<int>();
        void InCode(string code)
        {
            foreach (Match m in GraphJsxRefRe.Matches(code))
                if (seen.Add(int.Parse(m.Groups[1].Value))) Walk(jsx[int.Parse(m.Groups[1].Value)]);
        }
        void Walk(JsxNode node)
        {
            switch (node)
            {
                case JsxComponent cp:
                    foreach (var a in cp.Attrs) if (a.Kind == "expr") { sb.Append(";\n").Append(a.Value); InCode(a.Value); }
                    foreach (var c in cp.Children) Walk(c);
                    break;
                case JsxElement el:
                    foreach (var a in el.Attrs) if (a.Kind == "expr") { sb.Append(";\n").Append(a.Value); InCode(a.Value); }
                    foreach (var c in el.Children) Walk(c);
                    break;
                case JsxFragment fr:
                    foreach (var c in fr.Children) Walk(c);
                    break;
                case JsxExpr ex:
                    sb.Append(";\n").Append(ex.Code);
                    InCode(ex.Code);
                    break;
            }
        }
        InCode(body);
        return sb.ToString();
    }

    /// <summary>Whether code assigns to a variable besides declaring it (in a handler: cart = concat(...), n++, s += "x").</summary>
    private static bool WritesVariable(string code, string name)
    {
        string v = Regex.Escape(name);
        int assigns = Regex.Matches(code, @"(?<![\w.@])@?" + v + @"\b(?:\s*\[[^\]\n]*\])*\s*(?:\?\?|<<|>>|[-+*/%|&^])?=(?![=>])").Count;
        return assigns > 1 || Regex.IsMatch(code, @"(?<![\w.@])@?" + v + @"\b(?:\s*\[[^\]\n]*\])*\s*(?:\+\+|--)|(?:\+\+|--)\s*@?" + v + @"\b");
    }

    /// <summary>The direct uses of the request's context store in code, with a literal key.</summary>
    private static IEnumerable<ContextUse> StoreUses(string code, string who)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in StoreCallRe.Matches(code))
        {
            string method = m.Groups[1].Value;
            string key = Regex.Unescape(m.Groups[2].Value);
            string access = method is "Get" or "Has" ? "read" : "write";
            string? def = null;
            bool serverOnly = false;
            if (method == "Define")
            {
                int open = code.IndexOf('(', m.Index);
                var args = Analyzer.SplitArgs(Analyzer.ExtractCallArgs(code[open..]));
                for (int i = 1; i < args.Count; i++)
                {
                    string arg = args[i].Trim();
                    if (arg.StartsWith("defaultValue", StringComparison.Ordinal) && arg.IndexOf(':') is int c and > 0)
                        def = arg[(c + 1)..].Trim();
                    else if (i == 1 && !Regex.IsMatch(arg, @"^[A-Za-z_]\w*\s*:")) def = arg;
                }
                serverOnly = args.Skip(1).Any(x => ServerOnlyRe.IsMatch(x));
            }
            if (seen.Add(key + "|" + access + "|" + serverOnly))
                yield return new ContextUse(key, who, access, "store", def, serverOnly);
        }
    }
}
