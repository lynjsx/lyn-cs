using System.IO.Pipes;
using System.Reflection;
using System.Text;
using Lyn.Compiler;
using Lyn.Json;
using Lyn.Lsp;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// Edge cases of the C# compiler check (HostCheck) and of how the language server schedules it: Roslyn missing, a
/// timeout, a page outside a project, files read as saved, Windows line endings, non-ASCII text, a large page, a close
/// or a newer edit dropping a check, and the mapping of positions in code Lyn writes. Also the server's other requests
/// in-process (completion, hover, symbols, definition, save, close).
/// </summary>
public static class LspHostCheckEdgeTests
{
    private const string Page = """
namespace App.Ui.Pages;

public List<Dict> listItems() {
    string label = AppStore.Prefix();
    return AppStore.Items(label);
}

public LynNode Items() {
    List<Dict> items = state(listItems());
    string title = state("");
    int total = items.Count;
    return (
        <section>
            <h1>Items ({total})</h1>
            <input value={title} onInput={e => { title = e.target.value; }} />
            <ul>{map(items, it => (<li>{get(it, "name")}</li>))}</ul>
        </section>
    );
}

public LynNode Footer() {
    string year = "2026";
    return (
        <footer>
            <p>Made in {year}</p>
        </footer>
    );
}
""";

    private const string Store = """
using Dict = System.Collections.Generic.Dictionary<string, object?>;

namespace Lyn.Compiled;

public static class AppStore
{
    public static string Prefix() => "item";
    public static List<Dict> Items(string label) => new() { new Dict { ["name"] = label + " 1" } };
}
""";

    private static string Bad => Page.Replace("return AppStore.Items(label);", "return AppStore.Items(lable);");

    private static int Line(Dictionary<string, object?> d) =>
        Convert.ToInt32(((Dictionary<string, object?>)((Dictionary<string, object?>)d["range"]!)["start"]!)["line"]) + 1;

    private static int Col(Dictionary<string, object?> d) =>
        Convert.ToInt32(((Dictionary<string, object?>)((Dictionary<string, object?>)d["range"]!)["start"]!)["character"]) + 1;

    private static int EndCol(Dictionary<string, object?> d) =>
        Convert.ToInt32(((Dictionary<string, object?>)((Dictionary<string, object?>)d["range"]!)["end"]!)["character"]) + 1;

    private static string Describe(List<Dictionary<string, object?>> ds) =>
        string.Join(" | ", ds.Select(d => $"L{Line(d)}:{Col(d)} {d["message"]}"));

    private static string MakeProject()
    {
        string dir = MakeTempDir("lyncs_lsp_edge_");
        File.WriteAllText(Path.Combine(dir, "lyn.json"), "{\"title\": \"Host check\"}\n");
        Directory.CreateDirectory(Path.Combine(dir, "src"));
        File.WriteAllText(Path.Combine(dir, "src", "AppStore.cs"), Store);
        Directory.CreateDirectory(Path.Combine(dir, "ui", "pages"));
        File.WriteAllText(Path.Combine(dir, "ui", "pages", "index.lyncs"), Page);
        return dir;
    }

    private static Dictionary<string, object?> Open(string uri, string text) => new()
    {
        ["jsonrpc"] = "2.0", ["method"] = "textDocument/didOpen",
        ["params"] = new Dictionary<string, object?>
        {
            ["textDocument"] = new Dictionary<string, object?> { ["uri"] = uri, ["languageId"] = "lyncs", ["version"] = 1, ["text"] = text }
        }
    };

    private static Dictionary<string, object?> Change(string uri, string text, int version) => new()
    {
        ["jsonrpc"] = "2.0", ["method"] = "textDocument/didChange",
        ["params"] = new Dictionary<string, object?>
        {
            ["textDocument"] = new Dictionary<string, object?> { ["uri"] = uri, ["version"] = version },
            ["contentChanges"] = new List<object?> { new Dictionary<string, object?> { ["text"] = text } }
        }
    };

    private static Dictionary<string, object?> Doc(string method, string uri, object? id = null, Dictionary<string, object?>? extra = null)
    {
        var p = new Dictionary<string, object?> { ["textDocument"] = new Dictionary<string, object?> { ["uri"] = uri } };
        if (extra is not null) foreach (var kv in extra) p[kv.Key] = kv.Value;
        var m = new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = p };
        if (id is not null) m["id"] = id;
        return m;
    }

    private static Dictionary<string, object?> At(int line, int character) =>
        new() { ["position"] = new Dictionary<string, object?> { ["line"] = line, ["character"] = character } };

    private static List<object?> Diagnostics(Dictionary<string, object?> publication) =>
        ((System.Collections.IEnumerable)((Dictionary<string, object?>)publication["params"]!)["diagnostics"]!).Cast<object?>().ToList();

    /// <summary>What a test writes to stderr while body runs.</summary>
    private static string CaptureError(Action body)
    {
        var old = Console.Error;
        var sw = new StringWriter();
        Console.SetError(sw);
        try { body(); }
        finally { Console.SetError(old); }
        return sw.ToString();
    }

    public static void Run()
    {
        Suite("LSP: C# compiler check edge cases (Roslyn missing, timeout, loose files, CRLF, non-ASCII, large pages, close and newer edits)", () =>
        {
            string app = MakeProject();
            string page = Path.Combine(app, "ui", "pages", "index.lyncs");
            string uri = new Uri(page).AbsoluteUri;
            List<Dictionary<string, object?>> Diags(string text) => LspServer.DiagnosticsFor(page, text);
            try
            {
                Test("A file outside any project is checked alone; ProjectRoot finds lyn.json or the folder above ui/", () =>
                {
                    string dir = MakeTempDir("lyncs_lsp_loose_");
                    try
                    {
                        string loose = Path.Combine(dir, "loose.lyncs");
                        string text = "public LynNode Loose() {\n    string s = nosuch;\n    return (<p>{s}</p>);\n}\n";
                        File.WriteAllText(loose, text);
                        AssertEqual<string?>(null, HostCheck.ProjectRoot(loose), "a loose file has no project");
                        var ds = LspServer.DiagnosticsFor(loose, text);
                        AssertEqual(1, ds.Count, "loose file: the compiler's error (" + Describe(ds) + ")");
                        AssertEqual(2, Line(ds[0]), "loose file: at its line");
                        AssertContains(ds[0]["message"]!.ToString()!, "CS0103");
                        string inUi = Path.Combine(dir, "app", "ui", "pages", "p.lyncs");
                        Directory.CreateDirectory(Path.GetDirectoryName(inUi)!);
                        AssertEqual<string?>(Path.Combine(dir, "app"), HostCheck.ProjectRoot(inUi), "the folder above ui/ is the project");
                        AssertEqual<string?>(app, HostCheck.ProjectRoot(page), "lyn.json marks the project");
                        AssertEqual<string?>(null, HostCheck.ProjectRoot("\0bad"), "not a path: no project");
                    }
                    finally { try { Directory.Delete(dir, true); } catch { /* best effort */ } }

                    // an untitled buffer and a file: URI that doesn't parse: Lyn's compiler only, no crash
                    var s = new LspServer();
                    AssertEqual(1, s.HandleMessage(Open("untitled:Untitled-1", "public LynNode X() { return (<p>{nosuch}</p>); }\n")).Count, "untitled: published");
                    AssertEqual(1, s.HandleMessage(Open("file://a b:c/%%", "public LynNode X() { return (<p>x</p>); }\n")).Count, "bad file: URI: published");
                });

                Test("HostChecks = false: only Lyn's compiler runs", () =>
                {
                    var s = new LspServer { HostChecks = false };
                    var res = s.HandleMessage(Open(uri, Bad));
                    AssertEqual(0, Diagnostics(res[0]).Count, "no C# check");
                });

                Test("Without Roslyn the server logs once and reports Lyn's errors only", () =>
                {
                    var csField = typeof(RoslynCompiler).GetField("_csharpAsm", BindingFlags.NonPublic | BindingFlags.Static)!;
                    var logged = typeof(LspServer).GetField("_loggedNoRoslyn", BindingFlags.NonPublic | BindingFlags.Static)!;
                    AssertTrue(RoslynCompiler.CanCheck, "Roslyn loads here");
                    object? had = csField.GetValue(null);
                    object? hadLogged = logged.GetValue(null);
                    string err = "";
                    try
                    {
                        csField.SetValue(null, null);
                        logged.SetValue(null, 0);
                        err = CaptureError(() =>
                        {
                            AssertTrue(!RoslynCompiler.CanCheck, "Roslyn gone");
                            AssertEqual<object?>(null, RoslynCompiler.Check(new List<(string, string)> { ("a.cs", "class A {}") }, "a.cs"), "Check: null without Roslyn");
                            var cf = FileCompiler.CompileSource(Bad, page, HostCheck.ClassName, null);
                            AssertEqual<object?>(null, HostCheck.Check(cf, Bad, app), "HostCheck: null without Roslyn");
                            var s = new LspServer();
                            AssertEqual(0, Diagnostics(s.HandleMessage(Open(uri, Bad))[0]).Count, "no Roslyn: nothing from C#");
                            AssertEqual(0, Diagnostics(s.HandleMessage(Open(uri, Bad))[0]).Count, "no Roslyn: again");
                            AssertEqual(1, Diagnostics(s.HandleMessage(Open(uri, Page.Replace("</section>", "</div>")))[0]).Count, "no Roslyn: Lyn's own error");
                        });
                    }
                    finally
                    {
                        csField.SetValue(null, had);
                        logged.SetValue(null, hadLogged);
                    }
                    AssertEqual(1, err.Split("doesn't load here").Length - 1, "logged once: " + err);
                    AssertTrue(RoslynCompiler.CanCheck, "Roslyn back");
                });

                Test("A check that takes too long is given up: Lyn's findings (none) are published and the log says so", () =>
                {
                    int had = LspServer.HostCheckTimeout;
                    using var srv = new Server();
                    string err = CaptureError(() =>
                    {
                        try
                        {
                            LspServer.HostCheckTimeout = 1;
                            srv.Send(Open(uri, Bad));
                            AssertEqual(0, srv.WaitFor(uri, 1).Count, "timeout: nothing from the C# check");
                        }
                        finally { LspServer.HostCheckTimeout = had; }
                    });
                    AssertContains(err, "took over 1 ms");
                });

                Test("The project's src/*.cs is read as saved; a helper's own errors stay in its file", () =>
                {
                    string extra = Path.Combine(app, "src", "Extra.cs");
                    string uses = Page.Replace("string label = AppStore.Prefix();", "string label = Extra.Label();");
                    try
                    {
                        var ds = Diags(uses);
                        AssertTrue(ds.Count == 1 && ds[0]["message"]!.ToString()!.Contains("Extra"), "before Extra.cs is saved: unknown (" + Describe(ds) + ")");
                        File.WriteAllText(extra, "namespace Lyn.Compiled;\npublic static class Extra { public static string Label() => \"x\"; }\n");
                        AssertEqual(0, Diags(uses).Count, "after saving it: clean");
                        File.WriteAllText(extra, "namespace Lyn.Compiled;\npublic static class Extra { public static string Label() => \"x\"; static int Broken = \"no\"; }\n");
                        AssertEqual(0, Diags(uses).Count, "a helper's own error is not the page's");
                        File.WriteAllText(extra, "namespace Lyn.Compiled;\npublic static class Extra { public static string Label() => \"x\"; }\n");
                        if (!OperatingSystem.IsWindows())
                        {
                            // a .cs file that can't be read is left out (here: the page then misses Extra)
                            File.SetUnixFileMode(extra, UnixFileMode.None);
                            bool unreadable;
                            try { File.ReadAllText(extra); unreadable = false; } catch (UnauthorizedAccessException) { unreadable = true; }
                            if (unreadable)
                            {
                                var locked = Diags(uses);
                                AssertTrue(locked.Count == 1 && locked[0]["message"]!.ToString()!.Contains("Extra"), "an unreadable .cs file is skipped (" + Describe(locked) + ")");
                            }
                            File.SetUnixFileMode(extra, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                        }
                    }
                    finally { File.Delete(extra); }
                });

                Test("Windows line endings: lines and columns as with \\n", () =>
                {
                    AssertEqual(0, Diags(Page.Replace("\n", "\r\n")).Count, "CRLF: a clean page stays clean");
                    var ds = Diags(Bad.Replace("\n", "\r\n"));
                    AssertEqual(1, ds.Count, "CRLF: one error (" + Describe(ds) + ")");
                    AssertEqual(5, Line(ds[0]), "CRLF: line");
                    AssertEqual(27, Col(ds[0]), "CRLF: column");
                    ds = Diags(Page.Replace("<p>Made in {year}</p>", "<p>Made in {yeer}</p>").Replace("\n", "\r\n"));
                    AssertEqual(1, ds.Count, "CRLF in JSX: one error (" + Describe(ds) + ")");
                    AssertEqual(25, Line(ds[0]), "CRLF in JSX: line");
                    AssertEqual(25, Col(ds[0]), "CRLF in JSX: column");
                });

                Test("Non-ASCII text: columns count UTF-16 code units, as LSP does", () =>
                {
                    string text = Page.Replace("string label = AppStore.Prefix();", "string label = \"h\u00e9llo \U0001F600\" + nosuch;");
                    var ds = Diags(text);
                    AssertEqual(1, ds.Count, "non-ASCII: one error (" + Describe(ds) + ")");
                    string line = text.Split('\n')[3];
                    AssertEqual(line.IndexOf("nosuch", StringComparison.Ordinal) + 1, Col(ds[0]), "non-ASCII: column after an emoji");
                    AssertEqual(line.IndexOf("nosuch", StringComparison.Ordinal) + 1 + "nosuch".Length, EndCol(ds[0]), "non-ASCII: end column");
                    text = Page.Replace("<p>Made in {year}</p>", "<p>\u00c9t\u00e9 \U0001F600 {yeer}</p>");
                    ds = Diags(text);
                    AssertEqual(1, ds.Count, "non-ASCII in JSX: one error (" + Describe(ds) + ")");
                    AssertEqual(text.Split('\n')[24].IndexOf("yeer", StringComparison.Ordinal) + 1, Col(ds[0]), "non-ASCII in JSX: column");
                });

                Test("A 2,000-line page is checked, with the error at its line", () =>
                {
                    var body = new StringBuilder();
                    for (int i = 0; i < 2000; i++) body.Append("    int v").Append(i).Append(" = ").Append(i).Append(";\n");
                    string text = Page.Replace("    string year = \"2026\";\n", body + "    string year = yeer;\n");
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var ds = Diags(text).Where(d => Convert.ToInt32(d["severity"]) == 1).ToList();
                    AssertEqual(1, ds.Count, "large page: one error (" + ds.Count + ")");
                    AssertEqual(22 + 2000, Line(ds[0]), "large page: at its line");
                    AssertTrue(sw.ElapsedMilliseconds < 30000, $"large page: {sw.ElapsedMilliseconds} ms");
                });

                Test("didClose clears the page and drops a check that hasn't run yet; a newer edit drops the older check", () =>
                {
                    using (var srv = new Server())
                    {
                        srv.Send(Change(uri, Bad, 2)); // debounced
                        srv.Send(Doc("textDocument/didClose", uri));
                        AssertEqual(0, srv.WaitFor(uri, 1).Count, "close: clears");
                        Thread.Sleep(LspServer.ChangeDebounceMs * 3);
                        AssertEqual(1, srv.Publications(uri).Count, "close: the pending check never publishes");
                    }
                    string err = CaptureError(() =>
                    {
                    using var srv = new Server();
                    {
                        srv.Send(Open(uri, Bad));
                        srv.Send(Change(uri, Page, 2));
                        var until = DateTime.UtcNow.AddSeconds(60);
                        while (!srv.Publications(uri).Any(p => p.Count == 0) && DateTime.UtcNow < until) Thread.Sleep(20);
                        Thread.Sleep(LspServer.ChangeDebounceMs * 3);
                        var all = srv.Publications(uri);
                        AssertTrue(all.Count >= 1 && all[^1].Count == 0, "the last publish is for the newest (clean) text");
                        AssertTrue(all.Count == 1 || (all.Count == 2 && all[0].Count == 1), "the older check publishes at most once, before the newer (" + all.Count + ")");
                    }
                    });
                    AssertTrue(!err.Contains("check failed"), "a dropped check is not logged as a failure: " + err);
                });

                Test("didSave with text checks that text; completion, hover, symbols and definition work in-process", () =>
                {
                    var s = new LspServer { HostChecks = false };
                    s.HandleMessage(Open(uri, Page));
                    var saved = s.HandleMessage(Doc("textDocument/didSave", uri, null, new() { ["text"] = Page.Replace("</section>", "</div>") }));
                    AssertEqual(1, Diagnostics(saved[0]).Count, "didSave: the saved text is checked");
                    s.HandleMessage(Doc("textDocument/didSave", uri, null, new() { ["text"] = Page }));
                    AssertEqual(0, s.HandleMessage(Doc("textDocument/didSave", "file:///nowhere/x.lyncs")).Count, "didSave of an unknown file: nothing");

                    var comp = (List<Dictionary<string, object?>>)s.HandleMessage(Doc("textDocument/completion", uri, 1, At(9, 4)))[0]["result"]!;
                    AssertTrue(comp.Any(c => Equals(c["label"], "Items")) && comp.Any(c => Equals(c["label"], "listItems")), "completion: the page's components and functions");
                    AssertTrue(((List<Dictionary<string, object?>>)s.HandleMessage(Doc("textDocument/completion", "file:///unknown.lyncs", 2, At(0, 0)))[0]["result"]!).Count > 0,
                        "completion without the document: the built-ins");

                    var hover = s.HandleMessage(Doc("textDocument/hover", uri, 3, At(8, 25)))[0]["result"];
                    AssertTrue(hover is Dictionary<string, object?>, "hover on state");
                    AssertEqual<object?>(null, s.HandleMessage(Doc("textDocument/hover", uri, 4, At(8, 6)))[0]["result"], "hover on a plain name: nothing");
                    AssertEqual<object?>(null, s.HandleMessage(Doc("textDocument/hover", uri, 5, At(1, 0)))[0]["result"], "hover on a blank line: nothing");

                    var syms = (List<Dictionary<string, object?>>)s.HandleMessage(Doc("textDocument/documentSymbol", uri, 6))[0]["result"]!;
                    AssertEqual(3, syms.Count, "symbols: two components and a function");
                    AssertEqual(0, ((List<Dictionary<string, object?>>)s.HandleMessage(Doc("textDocument/documentSymbol", "file:///unknown.lyncs", 7))[0]["result"]!).Count, "symbols: unknown document");

                    var def = s.HandleMessage(Doc("textDocument/definition", uri, 8, At(8, 33)))[0]["result"] as Dictionary<string, object?>;
                    AssertTrue(def is not null && Equals(def["uri"], uri), "definition of listItems");
                    AssertEqual<object?>(null, s.HandleMessage(Doc("textDocument/definition", uri, 9, At(8, 6)))[0]["result"], "definition of a type: nothing");
                    AssertEqual<object?>(null, s.HandleMessage(Doc("textDocument/definition", uri, 10, At(1, 0)))[0]["result"], "definition on a blank line: nothing");

                    // a document that doesn't analyze: completion, symbols and definition still answer
                    s.HandleMessage(Doc("textDocument/didChange", uri, null, new() { ["contentChanges"] = new List<object?> { new Dictionary<string, object?> { ["text"] = "public LynNode Broken( {" } } }));
                    AssertTrue(((List<Dictionary<string, object?>>)s.HandleMessage(Doc("textDocument/completion", uri, 11, At(0, 3)))[0]["result"]!).Count > 0, "completion on broken text");
                    AssertTrue(s.HandleMessage(Doc("textDocument/documentSymbol", uri, 12))[0]["result"] is List<Dictionary<string, object?>>, "symbols on broken text");
                    AssertTrue(s.HandleMessage(Doc("textDocument/definition", uri, 13, At(0, 16))).Count == 1, "definition on broken text");

                    var closed = s.HandleMessage(Doc("textDocument/didClose", uri));
                    AssertEqual(0, Diagnostics(closed[0]).Count, "didClose: cleared");
                });

                Test("The C# check's failures are logged, not thrown", () =>
                {
                    var cf = FileCompiler.CompileSource(Page, page, HostCheck.ClassName, null);
                    var host = typeof(LspServer).GetMethod("HostDiagnostics", BindingFlags.NonPublic | BindingFlags.Static)!;
                    string err = CaptureError(() =>
                    {
                        var list = (List<Dictionary<string, object?>>)host.Invoke(null, new object?[] { cf, null, app, CancellationToken.None })!;
                        AssertEqual(0, list.Count, "a failing check gives nothing");
                    });
                    AssertContains(err, "C# check failed");
                });

                Test("Positions in code Lyn writes, on hand-made line maps", () =>
                {
                    var locate = typeof(HostCheck).GetMethod("Locate", BindingFlags.NonPublic | BindingFlags.Static)!;
                    var cf = FileCompiler.CompileSource(Page, page, HostCheck.ClassName, null);
                    int[] hadMap = cf.LineMap;
                    bool[] hadFlags = cf.RewrittenFlags;
                    HostCheck.Problem? L(RoslynCompiler.CheckDiagnostic d, int[] map, string gen, string[] src, bool[]? flags = null)
                    {
                        cf.LineMap = map;
                        cf.RewrittenFlags = flags ?? new bool[map.Length];
                        return (HostCheck.Problem?)locate.Invoke(null, new object?[] { d, cf, gen, gen.Split('\n'), src });
                    }
                    RoslynCompiler.CheckDiagnostic D(string id, int line, int col, int start = -1, int end = -1, bool error = true) =>
                        new(id, "msg", error, line, col, start, end);
                    try
                    {
                        string gen = "a\nb\nc\nd\ne\n";
                        string[] src = { "x = f(1,", "", "  ", "y" };
                        // generated code (map 0) after the page's line 1: a syntax error there was left open on line 1
                        AssertEqual(new HostCheck.Problem(1, 8, 9, true, "CS1525: msg"), L(D("CS1525", 3, 1), new[] { 0, 1, 0, 0, 0, 0 }, gen, src), "generated code: the page line before it");
                        AssertEqual<HostCheck.Problem?>(null, L(D("CS0103", 3, 1), new[] { 0, 1, 0, 0, 0, 0 }, gen, src), "generated code: other errors are not the page's");
                        AssertEqual<HostCheck.Problem?>(null, L(D("CS1525", 3, 1, error: false), new[] { 0, 1, 0, 0, 0, 0 }, gen, src), "generated code: warnings are not the page's");
                        AssertEqual<HostCheck.Problem?>(null, L(D("CS1525", 3, 1), new[] { 0, 0, 0, 0, 0, 0 }, gen, src), "no page line before it: nothing");
                        AssertEqual<HostCheck.Problem?>(null, L(D("CS1525", 9, 1), new[] { 0, 1, 0, 0, 0, 0 }, gen, src), "past the generated code: nothing");
                        AssertEqual<HostCheck.Problem?>(null, L(D("CS1525", 0, 1), new[] { 0, 1, 0, 0, 0, 0 }, gen, src), "line 0: nothing");
                        // a blank page line, or past the page's end
                        AssertEqual(new HostCheck.Problem(1, 8, 9, true, "CS1002: msg"), L(D("CS1002", 2, 1), new[] { 0, 1, 3, 0, 0, 0 }, gen, src), "blank page line: on the line above");
                        AssertEqual(new HostCheck.Problem(4, 1, 2, true, "CS1002: msg"), L(D("CS1002", 2, 1), new[] { 0, 1, 9, 0, 0, 0 }, gen, src), "past the page's end: its last code line");
                        AssertEqual<HostCheck.Problem?>(null, L(D("CS1002", 2, 1), new[] { 0, 2, 2, 0, 0, 0 }, gen, new[] { "", " " }), "only blank lines above: nothing");
                        // a token that isn't on the page's line: the expected column, one character
                        AssertEqual(new HostCheck.Problem(1, 5, 6, true, "CS0103: msg"), L(D("CS0103", 1, 3, 0, 1), new[] { 0, 1 }, "zz\n", new[] { "    y" }), "token not on the line");
                        // code Lyn wrote for a JSX block: the run of page code before the error places it
                        string[] s2 = { "x", "  <p>{a+bar} xBAR BAR</p>" };
                        var flags = new[] { false, true, false };
                        AssertEqual(new HostCheck.Problem(2, 19, 22, true, "CS0103: msg"), L(D("CS0103", 1, 7, 6, 9), new[] { 0, 2, 0 }, "<p>{a+BAR\n", s2, flags), "JSX block: the name, as a whole word");
                        AssertEqual(new HostCheck.Problem(2, 9, 10, true, "CS0103: msg"), L(D("CS0103", 1, 7, 6, 9), new[] { 0, 2, 0 }, "<p>{a+QQQ\n", s2, flags), "JSX block: a name not on the page");
                    }
                    finally
                    {
                        cf.LineMap = hadMap;
                        cf.RewrittenFlags = hadFlags;
                    }
                });

                Test("Helpers: syntax error ids, messages without the generated class, alignment at the end", () =>
                {
                    AssertTrue(HostCheck.IsSyntaxError("CS1525") && HostCheck.IsSyntaxError("CS1002") && !HostCheck.IsSyntaxError("CS0103"), "CS ids");
                    AssertTrue(!HostCheck.IsSyntaxError("IDE0001") && !HostCheck.IsSyntaxError("CSabc"), "other ids");
                    var d = new RoslynCompiler.CheckDiagnostic("CS0117", "'Lyn.Compiled.LynPage' does not contain a definition for 'X'; see LynPage.Y", true, 1, 1, 0, 1);
                    AssertEqual("CS0117: 'this page' does not contain a definition for 'X'; see Y", HostCheck.Message(d, HostCheck.ClassName), "message");
                    var at = HostCheck.AlignInBlock("abc", 0, 3, new[] { "a b c" }, 1, 1, 1);
                    AssertEqual((1, 5), at!.Value, "alignment at the end");
                    AssertEqual<(int, int)?>(null, HostCheck.AlignInBlock("xyz", 0, 3, new[] { "abc" }, 1, 1, 1), "no alignment");
                    AssertEqual<(int, int)?>(null, HostCheck.AlignInBlock("xyz", 0, 3, new[] { "   " }, 1, 1, 1), "a blank block");
                });
            }
            finally
            {
                try { Directory.Delete(app, true); } catch { /* best effort */ }
            }
        });
    }

    /// <summary>A language server on a background thread, fed through a pipe; what it writes is kept for the test.</summary>
    private sealed class Server : IDisposable
    {
        private readonly AnonymousPipeServerStream _toServer = new(PipeDirection.Out);
        private readonly AnonymousPipeClientStream _serverIn;
        private readonly SyncStream _fromServer = new();
        private readonly Thread _thread;

        public Server()
        {
            _serverIn = new AnonymousPipeClientStream(PipeDirection.In, _toServer.ClientSafePipeHandle);
            var srv = new LspServer();
            _thread = new Thread(() => srv.Run(_serverIn, _fromServer)) { IsBackground = true };
            _thread.Start();
            Send(new() { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "initialize", ["params"] = new Dictionary<string, object?>() });
        }

        public void Send(Dictionary<string, object?> msg)
        {
            byte[] body = Encoding.UTF8.GetBytes(LynJson.Stringify(msg));
            _toServer.Write(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
            _toServer.Write(body);
            _toServer.Flush();
        }

        public List<List<Dictionary<string, object?>>> Publications(string uri)
        {
            byte[] all = _fromServer.Snapshot();
            var found = new List<List<Dictionary<string, object?>>>();
            int i = 0;
            while (i < all.Length)
            {
                int hdrEnd = all.AsSpan(i).IndexOf("\r\n\r\n"u8);
                if (hdrEnd < 0) break;
                hdrEnd += i;
                string hdr = Encoding.ASCII.GetString(all, i, hdrEnd - i);
                int len = int.Parse(hdr[(hdr.IndexOf(':') + 1)..].Trim());
                if (hdrEnd + 4 + len > all.Length) break;
                var msg = LynJson.ParseObject(Encoding.UTF8.GetString(all, hdrEnd + 4, len));
                if (Equals(msg.GetValueOrDefault("method"), "textDocument/publishDiagnostics")
                    && msg["params"] is Dictionary<string, object?> p && Equals(p["uri"], uri))
                    found.Add(((List<object?>)p["diagnostics"]!).Cast<Dictionary<string, object?>>().ToList());
                i = hdrEnd + 4 + len;
            }
            return found;
        }

        public List<Dictionary<string, object?>> WaitFor(string uri, int nth)
        {
            var until = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < until)
            {
                var got = Publications(uri);
                if (got.Count >= nth) return got[nth - 1];
                Thread.Sleep(20);
            }
            throw new InvalidOperationException($"no publishDiagnostics #{nth} for {uri}");
        }

        public void Dispose()
        {
            Send(new() { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "shutdown" });
            Send(new() { ["jsonrpc"] = "2.0", ["method"] = "exit" });
            AssertTrue(_thread.Join(10000), "server: exits");
            _toServer.Dispose();
            _serverIn.Dispose();
        }
    }

    private sealed class SyncStream : Stream
    {
        private readonly MemoryStream _ms = new();
        public byte[] Snapshot() { lock (_ms) return _ms.ToArray(); }
        public override void Write(byte[] buffer, int offset, int count) { lock (_ms) _ms.Write(buffer, offset, count); }
        public override void Flush() { }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => Snapshot().Length;
        public override long Position { get => Length; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
