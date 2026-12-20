using System.Text;
using System.Text.RegularExpressions;

namespace Lyn.Compiler;

/// <summary>
/// state() variables that the component's body assigns. Such a variable is computed, so its declaration becomes a plain
/// local's before anything else looks at the body, and the browser recomputes it if it depends on state (see BodyFlow).
/// </summary>
internal static class ComputedState
{
    private static readonly Regex JsxRefRe = new(@"__lyn_jsx__\((\d+)\)", RegexOptions.Compiled);

    private static readonly HashSet<string> Mutators = new(StringComparer.Ordinal)
    {
        "Add", "AddRange", "TryAdd", "Insert", "InsertRange", "Remove", "RemoveAt", "RemoveAll", "RemoveRange", "Clear",
        "Sort", "Reverse", "Push", "Pop", "Enqueue", "Dequeue", "UnionWith", "ExceptWith", "IntersectWith"
    };

    /// <summary>
    /// The body in which `string x = state(init);` is `string x = init;` for each x the body assigns. Lines stay where they
    /// were. An x that an event handler changes too is an error: the next state change would overwrite what it set.
    /// </summary>
    public static string AsLocals(string component, string body, string file, int bodyLine, List<JsxNode> jsx)
    {
        if (!body.Contains("state", StringComparison.Ordinal)) return body;
        var stmts = BodyParser.Parse(body, bodyLine);
        var edits = new List<(int From, int Length, string Text)>();
        for (int i = 0; i < stmts.Count; i++)
        {
            var d = stmts[i];
            if (d.Kind != StmtKind.Simple || !CSharpToJs.TryParseDecl(d.Text, out var decls, out string type)) continue;
            if (decls is not [{ Init: string init } decl] || !Analyzer.IsCallNamed(init, "state")) continue;
            string name = decl.Name.TrimStart('@');
            if (FirstAssignment(stmts.Skip(i + 1), name) is not int line) continue;
            if (ChangedInBrowser(stmts, name, jsx))
                throw new LynErrors.CompileError($"state variable \"{name}\" is computed in the component body and also changed in an event handler. "
                    + $"Change it in one place: compute it in the body, or let handlers change it and compute a second variable from it (in <{component}>)", file, line, 1);

            int from = d.TextFrom + d.Text.Length - init.Length, end = d.TextFrom + d.Text.Length;
            int open = body.IndexOf('(', from);
            string value = Analyzer.ExtractCallArgs(init).Trim();
            bool isNull = value is "" or "null";
            if (type == "var" && isNull) edits.Add((d.TextFrom, 3, "object?")); // (`var x = null` has no type)
            edits.Add((from, open + 1 - from, value.Length == 0 ? "null" : Blank(body[from..(open + 1)])));
            edits.Add((end - 1, 1, " "));
        }
        if (edits.Count == 0) return body;
        var sb = new StringBuilder(body);
        foreach (var (from, length, text) in edits.OrderByDescending(e => e.From)) sb.Remove(from, length).Insert(from, text);
        return sb.ToString();
    }

    private static string Blank(string code) => Regex.Replace(code, @"[^\r\n]", " ");

    /// <summary>The line of the first statement that gives name a new value.</summary>
    private static int? FirstAssignment(IEnumerable<BodyStmt> stmts, string name)
    {
        foreach (var s in stmts)
        {
            if (s.Kind == StmtKind.LocalFunction) continue;
            var code = new List<string>(s.Heads) { s.Header, s.Cond };
            if (!IsClosure(s)) code.Add(s.Text);
            if (code.Any(c => CSharpScan.Changes(c).Any(x => x.Whole && x.Name == name))) return s.Line;
            if (FirstAssignment(s.Body.Concat(s.Branches().SelectMany(b => b.Stmts)), name) is int line) return line;
        }
        return null;
    }

    /// <summary>Whether a statement only keeps code for later: Action save = () => { ... };</summary>
    private static bool IsClosure(BodyStmt s) =>
        s.Kind == StmtKind.Simple && CSharpToJs.TryParseDecl(s.Text, out _, out _) && CSharpToJs.FindLambdaArrow(s.Text) >= 0;

    /// <summary>Whether an event handler, a call() callback or a closure a handler uses changes name, or something in it.</summary>
    private static bool ChangedInBrowser(List<BodyStmt> stmts, string name, List<JsxNode> jsx)
    {
        var closures = new HashSet<string>(StringComparer.Ordinal);
        var code = new List<string>();
        void Walk(IEnumerable<BodyStmt> list)
        {
            foreach (var s in list)
            {
                code.AddRange(s.Heads);
                code.AddRange(new[] { s.Header, s.Cond, s.Text });
                if (s.Kind == StmtKind.LocalFunction && Changes(s.Text, name)) closures.Add(s.Word);
                if (IsClosure(s) && Changes(s.Text, name))
                {
                    CSharpToJs.TryParseDecl(s.Text, out var decls, out _);
                    foreach (var d in decls) closures.Add(d.Name.TrimStart('@'));
                }
                Walk(s.Body.Concat(s.Branches().SelectMany(b => b.Stmts)));
            }
        }
        Walk(stmts);
        if (stmts.Any(s => s.Kind == StmtKind.Simple && CSharpToJs.TryParseDecl(s.Text, out var d, out _)
            && d is [{ Init: string init }] && Analyzer.IsCallNamed(init, "call") && Changes(init, name))) return true;
        return code.SelectMany(c => Handlers(c, jsx))
            .Any(h => Changes(h, name) || (closures.Count > 0 && CSharpScan.FreeNames(h).Any(n => closures.Contains(n.Text))));
    }

    private static bool Changes(string code, string name)
    {
        foreach (var c in CSharpScan.Changes(code))
        {
            if (c.Name != name) continue;
            if (c.Whole) return true;
            // x.Add(1) changes x; x.ForEach(...) doesn't
            var call = Regex.Match(code[c.Start..], @"\A@?\w+(?:\s*!?\??\.\s*\w+|\s*\[[^\]]*\])*?\s*!?\??\.\s*(\w+)\s*\(");
            if (!call.Success || Mutators.Contains(call.Groups[1].Value)) return true;
        }
        return false;
    }

    /// <summary>The code of the event handlers in the JSX that code holds.</summary>
    private static IEnumerable<string> Handlers(string code, List<JsxNode> jsx) =>
        JsxRefRe.Matches(code).SelectMany(m => Handlers(jsx[int.Parse(m.Groups[1].Value)], jsx));

    private static IEnumerable<string> Handlers(JsxNode node, List<JsxNode> jsx)
    {
        IEnumerable<string> Of(List<JsxAttr> attrs, List<JsxNode> children) =>
            attrs.Where(a => a.Kind == "expr").SelectMany(a => BodyFlow.IsEvent(a.Name) ? Handlers(a.Value, jsx).Prepend(a.Value) : Handlers(a.Value, jsx))
                .Concat(children.SelectMany(c => Handlers(c, jsx)));
        return node switch
        {
            JsxElement el => Of(el.Attrs, el.Children),
            JsxComponent cp => Of(cp.Attrs, cp.Children),
            JsxFragment fr => fr.Children.SelectMany(c => Handlers(c, jsx)),
            JsxExpr ex => Handlers(ex.Code, jsx),
            _ => Array.Empty<string>()
        };
    }
}
