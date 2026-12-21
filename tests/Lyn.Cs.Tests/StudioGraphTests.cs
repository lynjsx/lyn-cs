using Lyn;
using Lyn.Http;
using Lyn.Testing;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>The component graph Lyn Studio draws: props, what renders what (with the props passed), pages, layouts, contexts.</summary>
public static class StudioGraphTests
{
    private static Dictionary<string, object?> Map(object? o) => (Dictionary<string, object?>)o!;
    private static List<object?> List(object? o) => o switch
    {
        List<object?> l => l,
        System.Collections.IEnumerable e => e.Cast<object?>().ToList(),
        _ => throw new InvalidCastException("not a list")
    };
    private static List<string> Strings(object? o) => List(o).Select(x => x!.ToString()!).ToList();

    private static void Write(string dir, string rel, string text)
    {
        string path = Path.Combine(dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    public static void Run()
    {
        Suite("Studio component graph", () =>
        {
            Test("graph: props with types and defaults, nested tags, pages with layouts, client and server contexts, problems", () =>
            {
                string dir = MakeTempDir("lyncs_graph_");
                try
                {
                    File.WriteAllText(Path.Combine(dir, "lyn.json"), """{ "dev": true }""");
                    Write(dir, "ui/components/card.lyncs", """
public LynNode Card(string title, int? count = 0, LynNode? children = null) {
    string locale = context("locale", "en");
    return <div><h2>{title}</h2>{children}</div>;
}

public LynNode Unused() {
    string tenant = ComponentContext.Current!.ContextStore.Get("tenant")?.ToString() ?? "";
    return <p>x</p>;
}
""");
                    Write(dir, "ui/pages/layout.lyncs", """
public LynNode Layout(LynNode children) {
    List<Dict> cart = context("cart", new List<Dict>());
    return <main><span>{size(cart)}</span>{children}</main>;
}
""");
                    Write(dir, "ui/pages/index.lyncs", """
public LynNode Home() {
    List<Dict> cart = context("cart", new List<Dict>());
    return (
        <section>
            <Card title="Cart" count={size(cart)}>
                <button onClick={() => { cart = concat(cart, dict("id", 1)); }}>Add</button>
            </Card>
            {map(list(1, 2), i => <Card title={toStr(i)} />)}
            <Missing />
        </section>
    );
}
""");
                    Write(dir, "src/LynStartup.cs", """
using Lyn.Http;
using Lyn.Runtime;

public static class LynStartup
{
    public static void Configure(LynApp app)
    {
        ContextStore.Define("locale", defaultValue: "en", serverOnly: true);
        ContextStore.Define("tenant", "acme", serverOnly: true);
    }
}
""");
                    var project = new LynProject(LynConfig.Load(dir));
                    var graph = project.Graph();
                    AssertEqual(0, List(graph["problems"]).Count);
                    var byId = List(graph["components"]).Select(Map).ToDictionary(c => (string)c["id"]!);
                    AssertEqual("Card,Home,Layout,Unused", string.Join(",", byId.Keys.OrderBy(x => x, StringComparer.Ordinal)));
                    // Sorted by file, then line
                    AssertEqual("Card,Unused,Home,Layout", string.Join(",", List(graph["components"]).Select(c => Map(c)["id"])));

                    var card = byId["Card"];
                    AssertEqual("component", card["kind"]);
                    AssertEqual("ui/components/card.lyncs", card["file"]);
                    AssertEqual(1, Convert.ToInt32(card["line"]));
                    var props = List(card["props"]).Select(Map).ToList();
                    AssertEqual("title|string|True|", string.Join("|", props[0]["name"], props[0]["type"], props[0]["required"], props[0]["default"]));
                    AssertEqual("count|int?|False|0", string.Join("|", props[1]["name"], props[1]["type"], props[1]["required"], props[1]["default"]));
                    AssertEqual("children|LynNode?|False|null", string.Join("|", props[2]["name"], props[2]["type"], props[2]["required"], props[2]["default"]));
                    var cardCtx = Map(List(card["contexts"]).Single());
                    AssertEqual("server:locale", cardCtx["id"], "a serverOnly key is server context");
                    AssertEqual("read", cardCtx["access"]);
                    AssertEqual("server:tenant", Map(List(byId["Unused"]["contexts"]).Single())["id"]);

                    var home = byId["Home"];
                    AssertEqual("page", home["kind"]);
                    AssertEqual("/", home["route"]);
                    AssertEqual("Layout", string.Join(",", Strings(home["layouts"])));
                    var renders = List(home["renders"]).Select(Map).ToList();
                    AssertEqual(3, renders.Count, "tags inside {...} count too");
                    AssertEqual("Card", renders[0]["component"]);
                    AssertEqual("title,count,children", string.Join(",", Strings(renders[0]["props"])));
                    AssertEqual(5, Convert.ToInt32(renders[0]["line"]));
                    AssertEqual("Card", renders[1]["component"]);
                    AssertEqual("title", string.Join(",", Strings(renders[1]["props"])));
                    AssertEqual(8, Convert.ToInt32(renders[1]["line"]));
                    AssertEqual(null, renders[2]["component"], "a tag that names no component");
                    AssertEqual("Missing", renders[2]["tag"]);
                    var homeCtx = Map(List(home["contexts"]).Single());
                    AssertEqual("client:cart|write|cart", string.Join("|", homeCtx["id"], homeCtx["access"], homeCtx["variable"]), "a handler assigns to it");

                    var layout = byId["Layout"];
                    AssertEqual("layout", layout["kind"]);
                    AssertEqual("read", Map(List(layout["contexts"]).Single())["access"]);

                    var contexts = List(graph["contexts"]).Select(Map).ToDictionary(c => (string)c["id"]!);
                    AssertEqual("client:cart,server:locale,server:tenant", string.Join(",", contexts.Keys));
                    AssertEqual("new List<Dict>()", contexts["client:cart"]["default"]);
                    AssertEqual("Home", string.Join(",", Strings(contexts["client:cart"]["writers"])));
                    AssertEqual("Home,Layout", string.Join(",", Strings(contexts["client:cart"]["readers"])));
                    AssertEqual("src/LynStartup.cs", string.Join(",", Strings(contexts["server:locale"]["writers"])), "the startup class defines it");
                    AssertEqual("Card", string.Join(",", Strings(contexts["server:locale"]["readers"])));
                    AssertEqual("\"en\"", contexts["server:locale"]["default"]);
                    AssertEqual("\"acme\"", contexts["server:tenant"]["default"]);

                    // A broken file is reported and the rest is still drawn
                    Write(dir, "ui/components/broken.lyncs", "public LynNode Broken() {\n    return <div>;\n}\n");
                    graph = new LynProject(LynConfig.Load(dir)).Graph();
                    var problems = List(graph["problems"]).Select(Map).ToList();
                    AssertEqual(1, problems.Count);
                    AssertEqual("ui/components/broken.lyncs", problems[0]["file"]);
                    AssertEqual(4, List(graph["components"]).Count);
                }
                finally { Directory.Delete(dir, true); }
            });

            Test("Studio: the Components tab, the shared graph view and GET /api/graph", () =>
            {
                string dir = MakeTempDir("lyncs_graph_studio_");
                try
                {
                    File.WriteAllText(Path.Combine(dir, "lyn.json"), """{ "dev": true, "studio": true }""");
                    Write(dir, "ui/pages/layout.lyncs", "public LynNode Layout(LynNode children) {\n    return <main>{children}</main>;\n}\n");
                    Write(dir, "ui/pages/index.lyncs", "public LynNode Home() {\n    string theme = context(\"theme\", \"light\");\n    return <p>{theme}</p>;\n}\n");
                    Write(dir, "ui/pages/about.lyncs", "public LynNode About() {\n    return <Badge label=\"about\" />;\n}\n");
                    Write(dir, "ui/components/badge.lyncs", "public LynNode Badge(string label) {\n    return <span>{label}</span>;\n}\n");
                    using var project = LynProject.FromDir(dir);
                    var tester = new LynAppTester(new LynApp(project.Config, project));

                    var page = tester.FromIp("127.0.0.1").Get("/_lyn/studio").AssertOk();
                    AssertContains(page.Body, "data-tab=\"graph\"", "Studio has the Components tab");
                    AssertContains(page.Body, "window.LynGraph = { mount, layout };", "Studio page carries the shared graph view");
                    AssertContains(page.Body, "LynGraph.mount(box, data)");

                    var res = tester.StudioGet("/api/graph").AssertOk();
                    var data = res.Json();
                    var comps = List(data["components"]).Select(Map).ToList();
                    AssertEqual(2, comps.Count(c => (string)c["kind"]! == "page"), "the pages");
                    AssertEqual("layout", comps.Single(c => (string)c["id"]! == "Layout")["kind"]);
                    AssertEqual("client:theme", Map(List(data["contexts"]).Single())["id"]);
                    AssertEqual(0, List(data["problems"]).Count);
                }
                finally { Directory.Delete(dir, true); }
            });
        });
    }
}
