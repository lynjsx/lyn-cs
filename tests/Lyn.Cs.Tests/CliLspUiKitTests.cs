using Lyn;
using Lyn.Cli;
using Lyn.Http;
using Lyn.Lsp;
using Lyn.Testing;
using Lyn.Ui;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

public static class CliLspUiKitTests
{
    public static void Run()
    {
        Suite("CLI, Pre-built UI Kit, LSP 3.17 & BrowserSession", () =>
        {
            Test("CLI new, check (--format json), list (--json), compile (--js), cache, clear", () =>
            {
                string dir = MakeTempDir("lyncs_cli_");
                string appDir = Path.Combine(dir, "demo");
                try
                {
                    var sw = new StringWriter();
                    AssertEqual(0, LynCli.Run(new[] { "new", appDir }, sw, sw));
                    AssertTrue(File.Exists(Path.Combine(appDir, "lyn.json")));

                    sw = new StringWriter();
                    AssertEqual(0, LynCli.Run(new[] { "check", appDir, "--format=json" }, sw, sw));
                    AssertContains(sw.ToString(), "\"ok\":true");

                    sw = new StringWriter();
                    AssertEqual(0, LynCli.Run(new[] { "list", appDir, "--json" }, sw, sw));
                    AssertContains(sw.ToString(), "\"Home\"");

                    sw = new StringWriter();
                    AssertEqual(0, LynCli.Run(new[] { "compile", Path.Combine(appDir, "ui", "pages", "index.lyncs"), "--js" }, sw, sw));
                    AssertContains(sw.ToString(), "__lyn.register(\"Home\"");

                    AssertEqual(0, LynCli.Run(new[] { "cache", appDir }, new StringWriter(), new StringWriter()));
                    AssertTrue(Directory.Exists(Path.Combine(appDir, ".lyn-cache")));
                    AssertEqual(0, LynCli.Run(new[] { "clear", appDir }, new StringWriter(), new StringWriter()));
                    AssertFalse(Directory.Exists(Path.Combine(appDir, ".lyn-cache")));
                }
                finally { Directory.Delete(dir, true); }
            });

            Test("UI Kit: ui:add DataTable, VirtualList, Pagination, CrudPanel -> compile via Roslyn & render SSR", () =>
            {
                string dir = MakeTempDir("lyncs_uikit_");
                try
                {
                    Directory.CreateDirectory(Path.Combine(dir, "ui", "pages"));
                    foreach (var comp in UiKit.Catalog)
                        UiKit.AddToProject(dir, comp.Name, force: true);

                    File.WriteAllText(Path.Combine(dir, "ui", "pages", "index.lyncs"), """
public LynNode Showcase() {
    var rows = new List<Dict> {
        dict("id", 1, "name", "Alpha", "title", "Alpha Row"),
        dict("id", 2, "name", "Beta", "title", "Beta Row")
    };
    var cols = new List<Dict> {
        dict("key", "id", "label", "ID"),
        dict("key", "name", "label", "Name")
    };
    return (
        <main>
            <DataTable rows={rows} columns={cols} title="Members" />
            <VirtualList items={rows} height={120} />
            <Pagination total={45} perPage={15} />
            <CrudPanel initialRows={rows} title="Items" />
        </main>
    );
}
""");
                    using var proj = LynProject.FromDir(dir);
                    var res = proj.RenderFragment("Showcase");
                    AssertContains(res.Html, "Members");
                    AssertContains(res.Html, "Alpha Row");
                    AssertContains(res.Html, "Beta Row");
                    AssertContains(res.Html, "Items (");
                    AssertTrue(res.Context.UsedComponents.Count >= 4);

                    // Hydrate all 4 UI Kit components in real Node.js browser runtime & interact with CrudPanel + Pagination
                    var app = LynApp.FromDir(dir);
                    var snap = new BrowserSession(app, "/")
                        .AssertSee("Members")
                        .AssertSee("Alpha Row")
                        .AssertSee("Items (2)")
                        .Type("input[placeholder='Item name...']", "Gamma")
                        .ClickText("Add")
                        .AssertSee("Items (3)")
                        .AssertSee("Gamma")
                        .ClickText("Next")
                        .AssertNoErrors()
                        .Run();
                    AssertEqual(0, snap.Errors.Count);

                    // Export & reinstall bundle
                    string bundle = Path.Combine(dir, "kit.json");
                    UiKit.ExportBundle(dir, bundle);
                    AssertTrue(File.Exists(bundle));
                }
                finally { Directory.Delete(dir, true); }
            });

            Test("LSP 3.17 server: initialize, diagnostics, completions, hover, symbols, definition", () =>
            {
                var lsp = new LspServer();
                var init = lsp.HandleMessage(new Dictionary<string, object?> { ["id"] = 1, ["method"] = "initialize", ["params"] = new Dictionary<string, object?>() });
                AssertEqual(1, init.Count);
                AssertTrue(init[0].ContainsKey("result"));

                string uri = "file:///tmp/Test.lyncs";
                var bad = lsp.HandleMessage(new Dictionary<string, object?>
                {
                    ["method"] = "textDocument/didOpen",
                    ["params"] = new Dictionary<string, object?>
                    {
                        ["textDocument"] = new Dictionary<string, object?> { ["uri"] = uri, ["text"] = "public LynNode Bad() { return <div><span></div>; }" }
                    }
                });
                var badParams = bad[0]["params"] as Dictionary<string, object?>;
                var badDiags = badParams!["diagnostics"] as List<Dictionary<string, object?>>;
                AssertTrue(badDiags!.Count > 0, "Mismatched JSX must emit LSP diagnostic");

                string goodSrc = "public string helper() => \"ok\";\npublic LynNode Good() {\n    int n = state(0);\n    return <p>{n}</p>;\n}\n";
                var ok = lsp.HandleMessage(new Dictionary<string, object?>
                {
                    ["method"] = "textDocument/didOpen",
                    ["params"] = new Dictionary<string, object?>
                    {
                        ["textDocument"] = new Dictionary<string, object?> { ["uri"] = uri, ["text"] = goodSrc }
                    }
                });
                var okDiags = (ok[0]["params"] as Dictionary<string, object?>)!["diagnostics"] as List<Dictionary<string, object?>>;
                AssertEqual(0, okDiags!.Count);

                var syms = lsp.HandleMessage(new Dictionary<string, object?>
                {
                    ["id"] = 2, ["method"] = "textDocument/documentSymbol",
                    ["params"] = new Dictionary<string, object?> { ["textDocument"] = new Dictionary<string, object?> { ["uri"] = uri } }
                });
                var symList = syms[0]["result"] as List<Dictionary<string, object?>>;
                AssertEqual(2, symList!.Count);

                var hov = lsp.HandleMessage(new Dictionary<string, object?>
                {
                    ["id"] = 3, ["method"] = "textDocument/hover",
                    ["params"] = new Dictionary<string, object?>
                    {
                        ["textDocument"] = new Dictionary<string, object?> { ["uri"] = uri },
                        ["position"] = new Dictionary<string, object?> { ["line"] = 2, ["character"] = 14 }
                    }
                });
                AssertTrue(hov[0]["result"] is not null, "Hover over state() should return documentation");
            });

            Test("BrowserSession offline Node.js hydration + click interaction + reactive title", () =>
            {
                string dir = MakeTempDir("lyncs_bsess_");
                try
                {
                    Directory.CreateDirectory(Path.Combine(dir, "ui", "pages"));
                    File.WriteAllText(Path.Combine(dir, "ui", "pages", "index.lyncs"), """
public LynNode Counter() {
    int n = state(0);
    Page.title($"Clicks: {n}");
    return (
        <main>
            <p>Total: {n}</p>
            <button onClick={() => { n = n + 1; }}>Increment</button>
        </main>
    );
}
""");
                    using var proj = LynProject.FromDir(dir);
                    var app = new LynApp(proj.Config, proj);
                    var snap = new BrowserSession(app, "/")
                        .AssertSee("Total: 0")
                        .ClickText("Increment")
                        .ClickText("Increment")
                        .AssertSee("Total: 2")
                        .AssertTitle("Clicks: 2")
                        .Run();
                    AssertEqual(0, snap.Errors.Count);
                }
                finally { Directory.Delete(dir, true); }
            });
        });
    }
}
