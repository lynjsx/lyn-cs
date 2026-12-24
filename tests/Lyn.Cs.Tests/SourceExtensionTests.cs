using Lyn.Db;
using Lyn.Http;
using Lyn.Json;
using Lyn.Lsp;
using Lyn.Testing;
using Lyn.Ui;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.ProjectLayoutTests;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>Source files end in .lyncs or .lcs: both are read, side by side, and lyn.json says which one the generators write.</summary>
public static class SourceExtensionTests
{
    private const string Lcs = "{\"extension\":\"lcs\"}";

    public static void Run() => Suite("Source files: .lyncs and .lcs", () =>
    {
        ATest("which names are source files", Names);
        ATest("a project of both: pages, layout, 404 page, components, endpoints; a rename changes no address", Both);
        ATest("two files for one component, page, layout or 404 page: an error that names both", Twice);
        ATest("lyn.json's \"extension\", and a wrong one", Setting);
        ATest("the generators write the project's extension, and never a second file beside the first", Generators);
        ATest("lyncs new --ext", NewApp);
        ATest("components from a repository and from a bundle", Installed);
        ATest("hot reloading sees both", Reloading);
        ATest("errors and the editor name the file as it is called", Errors);
        ATest("Studio", InStudio);
    });

    private static Ran Fails(string part, params string[] args) => ProjectLayoutTests.Failed(part, args);

    private static void Names()
    {
        foreach (var (path, name) in new[] { ("ui/pages/index.lyncs", "index"), ("ui/pages/index.lcs", "index"), ("/a.lyncs/B.lcs", "B"), ("Two.lyncs.lcs", "Two.lyncs"), ("Kärtchen.lcs", "Kärtchen") })
        {
            AssertTrue(SourceFile.Is(path), path);
            AssertEqual(name, SourceFile.Name(path), path);
            AssertEqual(path, SourceFile.Without(path) + Path.GetExtension(path), path);
        }
        foreach (string path in new[] { "Card.cs", "Card.lyncs.bak", "Card.lcs~", "Card.lcs.txt", "Card.lyn-ui.json", "Card.LCS", "lcs", ".lcs", ".lyncs", "Cardlcs", "", "x.lcs/" }) AssertFalse(SourceFile.Is(path), path);
    }

    private static void Both()
    {
        string card(string name) => $"public LynNode {name}(string text) {{ int n = state(0); return <b onClick={{() => {{ n = n + 1; }}}}>{name}: {{text}} {{n}}</b>; }}";
        string dir = App(
            "ui/pages/layout.lcs", "public LynNode Layout(LynNode children) { return <main id=\"own\">{children}</main>; }",
            "ui/pages/index.lyncs", "public LynNode Home() { return <New text=\"from lyncs\" />; }",
            "ui/pages/blog/[slug].lcs", "public LynNode Post(string slug) { return <Old text={slug} />; }",
            "ui/pages/not_found.lcs", "public LynNode Missing() { return <p>nothing here</p>; }",
            "ui/components/New.lcs", card("New"), "ui/components/Old.lyncs", card("Old"), "ui/components/notes.lcs.txt", "not a source",
            "ui/api/time.lcs", "[Route(\"/api/time\")]\npublic Dict time() => dict(\"now\", 1);");
        AssertContains(Done("check", dir).Out, "OK: 7 source files");
        InApp(dir, t =>
        {
            t.Get("/").AssertOk().AssertSee("<main id=\"own\">").AssertSee("from lyncs");
            t.Get("/blog/hello").AssertOk().AssertSee("hello");
            AssertEqual(1L, Convert.ToInt64(t.Get("/api/time").AssertOk().Json()["now"]));
            var missing = t.Get("/nothing");
            AssertEqual(404, missing.Status);
            missing.AssertSee("nothing here");
        });
        File.Move(Path.Combine(dir, "ui", "components", "Old.lyncs"), Path.Combine(dir, "ui", "components", "Old.lcs"));
        File.Move(Path.Combine(dir, "ui", "pages", "index.lyncs"), Path.Combine(dir, "ui", "pages", "index.lcs"));
        InApp(dir, t =>
        {
            t.Get("/blog/hi").AssertOk().AssertSee("Old: ");
            t.Get("/").AssertOk().AssertSee("from lyncs");
        });
        // A file alone, and the functions of the project around it
        string alone = App("ui/a.lcs", "public string saveIt() => \"x\";", "ui/b.lyncs", "public LynNode B() { return <button onClick={() => { saveIt(); }}>b</button>; }");
        AssertContains(Done("compile", Path.Combine(alone, "ui", "b.lyncs"), "--js").Out, "saveIt");
        AssertContains(Done("compile", Path.Combine(alone, "ui", "a.lcs")).Out, "saveIt");
    }

    private static void Twice()
    {
        const string one = "public LynNode {0}() {{ return <p>x</p>; }}";
        foreach (var (first, second, a, b, says) in new[]
        {
            ("components/Card.lyncs", "components/Card.lcs", "Card", "Card", "is also defined at"), ("pages/about.lyncs", "pages/about.lcs", "About", "Other", "are both the page of the same address"),
            ("pages/layout.lyncs", "pages/layout.lcs", "A", "B", "are both the layout of this folder"), ("pages/not_found.lcs", "pages/NotFound.lyncs", "A", "B", "are both the 404 page of this folder"),
            ("pages/about.lyncs", "pages/About/index.lcs", "A", "B", "are both the page of the same address"), ("pages/x/[id].lyncs", "pages/x/[slug].lyncs", "A", "B", "are both the page of the same address"),
            ("pages/[...a].lyncs", "pages/[...b].lcs", "A", "B", "are both the page of the same address")
        })
        {
            string said = Fails(says, "check", App("ui/" + first, string.Format(one, a), "ui/" + second, string.Format(one, b))) is var r ? r.Err + r.Out : "";
            AssertContains(said, "ui/" + first);
            AssertContains(said, "ui/" + second);
        }
        // Other addresses, though one file's would take the other's too; and one that says its own
        AssertContains(Done("check", App("ui/pages/x/[id].lyncs", string.Format(one, "A"), "ui/pages/x/index.lyncs", string.Format(one, "B"), "ui/pages/x/[...rest].lcs", string.Format(one, "C"),
            "ui/pages/x/new.lcs", string.Format(one, "D"), "ui/pages/x/[slug].lyncs", "[Route(\"/by/:slug\")]\n" + string.Format(one, "E"), "ui/pages/index.lcs", string.Format(one, "F"))).Out, "OK: 6");
        // The same names in two folders are two pages
        AssertContains(Done("check", App("ui/pages/a/index.lyncs", string.Format(one, "A"), "ui/pages/b/index.lcs", string.Format(one, "B"), "ui/pages/a/layout.lcs", string.Format(one, "L"), "ui/pages/layout.lcs", string.Format(one, "M"))).Out, "OK: 4");
    }

    private static void Setting()
    {
        foreach (var (json, extension) in new[] { ("{}", "lyncs"), ("{\"extension\":\"lyncs\"}", "lyncs"), (Lcs, "lcs"), ("{\"extension\":null}", "lyncs") })
        {
            var cfg = LynConfig.Load(App("lyn.json", json));
            AssertEqual(extension, cfg.Extension, json);
            AssertEqual(null, cfg.WrongTypesNotice(), json);
        }
        foreach (string wrong in new[] { "\"cs\"", "\".lcs\"", "\"LCS\"", "7", "[\"lcs\"]", "\"\"", "\"../lcs\"" })
        {
            LynConfig cfg = null!;
            string dir = App("lyn.json", $"{{\"extension\":{wrong}}}");
            AssertContains(Stderr(() => cfg = LynConfig.Load(dir)), "\"extension\" must be \"lyncs\" or \"lcs\" (ignored: the default is used)", wrong);
            AssertEqual("lyncs", cfg.Extension, wrong);
        }
        AssertContains(Stderr(() => LynConfig.Load(App("lyn.json", "{\"extention\":\"lcs\"}"))), "did you mean \"extension\"?");
    }

    private static void Generators()
    {
        string dir = App("lyn.json", "{\"extension\":\"lcs\",\"database\":\"app.sqlite\"}"), ui = Path.Combine(dir, "ui"), parts = Path.Combine(ui, "components");
        AssertContains(Done("make:page", "Users/[id]", dir).Out, Path.Combine("users", "[id].lcs"));
        Done("make:page", "about.lcs", dir);
        Done("make:page", "terms.lyncs", dir); // (said with an extension: the project's counts)
        Done("make:component", "badge", dir);
        Done("ui:add", "datatable", dir);
        Done("make:crud", "Book", dir, "--fields=title:string");
        Same(List("ui/components/Badge.lcs", "ui/components/DataTable.lcs", "ui/pages/about.lcs", "ui/pages/books.lcs", "ui/pages/terms.lcs", "ui/pages/users/[id].lcs"), FilesOf(dir).Where(f => f.StartsWith("ui/", StringComparison.Ordinal)), "all of them");
        Done("check", dir);
        LynReset.All();

        // Now the other extension: what is there with the first stays the one file
        File.WriteAllText(Path.Combine(dir, "lyn.json"), "{\"database\":\"app.sqlite\"}");
        Fails("about.lcs exists", "make:page", "about", dir);
        Fails("Badge.lcs exists", "make:component", "Badge", dir);
        Fails("DataTable.lcs", "ui:add", "DataTable", dir);
        Fails("books.lcs", "make:crud", "Book", dir);
        File.WriteAllText(Path.Combine(parts, "Badge.lcs"), "public LynNode Badge() { return <i>old</i>; }");
        foreach (string[] command in new[] { new[] { "make:component", "Badge" }, new[] { "make:page", "about" }, new[] { "ui:add", "DataTable" }, new[] { "make:crud", "Book" } }) Done(command.Append(dir).Append("--force").ToArray());
        AssertNotContains(File.ReadAllText(Path.Combine(parts, "Badge.lcs")), "old", "replaced in its place");
        AssertFalse(FilesOf(dir).Any(f => f.EndsWith(".lyncs", StringComparison.Ordinal)), string.Join(", ", FilesOf(dir)));
        AssertContains(Done("make:component", "Fresh", dir).Out, "Fresh.lyncs");
        Done("check", dir);
    }

    private static void NewApp()
    {
        foreach (string preset in new[] { "", "--minimal", "--api", "--saas" })
        {
            string dir = Temp("new app" + preset);
            Done(new[] { "new", dir, "--ext=lcs", preset }.Where(a => a.Length > 0).ToArray());
            AssertFalse(FilesOf(dir).Any(f => f.EndsWith(".lyncs", StringComparison.Ordinal)), preset);
            AssertTrue(FilesOf(dir).Any(f => f.EndsWith(".lcs", StringComparison.Ordinal)), preset);
            AssertContains(File.ReadAllText(Path.Combine(dir, "lyn.json")), "\"extension\": \"lcs\"");
            Done("check", dir);
            LynReset.All();
        }
        AssertContains(File.ReadAllText(Path.Combine(Temp("x") is var usual && Done("new", usual).Code == 0 ? usual : "", "lyn.json")), "\"extension\": \"lyncs\"");
        foreach (string wrong in new[] { "cs", ".lcs", "", "../x", "LCS" })
        {
            string dir = Temp("wrong");
            Fails($"Unknown extension '{wrong}': Lyn C#'s source files end in .lyncs or .lcs", "new", dir, "--ext=" + wrong);
            AssertFalse(Directory.Exists(dir), "nothing is written");
        }
    }

    private static void Installed()
    {
        const string chip = "public LynNode Chip(string text) { return <i>{text}</i>; }";
        RemoteRegistry.SetFetcher(url => new RemoteRegistry.Answer(200, url.Contains("/commits/") ? $"{{\"sha\":\"{new string('a', 40)}\"}}" : chip));
        try
        {
            string lcs = App("lyn.json", Lcs), plain = App("lyn.json", "{}");
            AssertContains(Done("ui:add", "acme/ui:components/Chip.lyncs", lcs).Out, "Chip.lcs", "the project's extension counts, not the repository's");
            AssertContains(Done("ui:add", "acme/ui:components/Chip/component/Chip.lcs", plain).Out, "Chip.lyncs");
            AssertEqual(chip, File.ReadAllText(Path.Combine(plain, "ui", "components", "Chip.lyncs")));
            foreach (string wrong in new[] { "components/Chip.cs", "components/Chip.lcs.txt" }) Fails("can be installed", "ui:add", "acme/ui:" + wrong, plain);

            string one = Path.Combine(Temp(), "chip.json"), all = Path.Combine(Temp(), "all.json");
            Done("ui:export", "Chip", lcs, "--out=" + one);
            Done("ui:export", Path.Combine(lcs, "ui", "components", "Chip.lcs"), "--out=" + one);
            AssertEqual("Chip", LynJson.ParseObject(File.ReadAllText(one))["name"]);
            Done("ui:export", all, lcs);
            foreach (string bundle in new[] { one, all })
            {
                string to = App("lyn.json", "{}");
                AssertContains(Done("ui:install", bundle, to).Out, "Installed 1 component");
                Same(List("lyn.json", "ui/components/Chip.lyncs"), FilesOf(to), bundle);
            }
            // In a project that has it with the other extension
            Done("ui:install", all, lcs, "--force");
            Done("ui:install", one, lcs, "--force");
            File.WriteAllText(Path.Combine(lcs, "lyn.json"), "{}");
            Done("ui:install", all, lcs, "--force");
            AssertEqual("Chip.lcs", string.Join(",", Directory.GetFiles(Path.Combine(lcs, "ui", "components")).Select(Path.GetFileName)));
        }
        finally { RemoteRegistry.SetFetcher(null); }
    }

    private static void Reloading()
    {
        string dir = App("ui/pages/index.lcs", "public LynNode Home() { return <p>one</p>; }", "ui/pages/notes.txt", "a"), file = Path.Combine(dir, "ui", "pages", "index.lcs");
        using var project = LynProject.FromDir(dir);
        object? before = project.HmrFingerprint()["code"];
        File.WriteAllText(Path.Combine(dir, "ui", "pages", "notes.txt"), "b");
        AssertEqual(before, project.HmrFingerprint()["code"], "not a source");
        File.WriteAllText(file, "public LynNode Home() { return <p>two!</p>; }");
        object? saved = project.HmrFingerprint()["code"];
        AssertFalse(Equals(before, saved), "a save is seen");
        File.WriteAllText(Path.Combine(dir, "ui", "pages", "more.lcs"), "public LynNode More() { return <p>x</p>; }");
        AssertFalse(Equals(saved, project.HmrFingerprint()["code"]), "a new file is seen");
    }

    private static void Errors()
    {
        string dir = App("ui/pages/index.lcs", "public LynNode Home() {\n    return <Tag />;\n}", "ui/components/Tag.lcs", "public LynNode Tag() {\n    int no = 0;\n    return <i>{1 / no}</i>;\n}");
        InApp(dir, t =>
        {
            string page = Said(() => t.Get("/", new() { ["Host"] = "localhost:8080" }).Body);
            AssertContains(page, "ui/components/Tag.lcs:3");
            AssertContains(page, "<span class=\"badge lyn\">.lcs</span>");
        });
        string tag = Path.Combine(dir, "ui", "components", "Tag.lcs"), index = Path.Combine(dir, "ui", "pages", "index.lcs");
        AssertEqual(0, LspServer.DiagnosticsFor(index, File.ReadAllText(index)).Count, "a component of a .lcs file is known");
        AssertTrue(LspServer.DiagnosticsFor(tag, File.ReadAllText(tag).Replace("</i>", "</b>")).Count > 0, "a mistake in one is shown");
        File.WriteAllText(tag, "public LynNode Tag() {\n    return <i>{nope}</i>;\n}");
        Fails(Path.Combine("ui", "components", "Tag.lcs") + ":2:", "check", dir);
    }

    private static string Said(Func<string> work)
    {
        string got = "";
        Stderr(() => got = work());
        return got;
    }

    private static void InStudio()
    {
        string dir = App("lyn.json", Lcs, "ui/pages/index.lyncs", "public LynNode Home() { return <p>hi</p>; }", "ui/components/Chip.lcs", "public LynNode Chip() { return <i>x</i>; }");
        var headers = new Dictionary<string, string> { ["Host"] = "localhost:8080", ["Content-Type"] = "application/json", ["X-Lyn-Studio"] = "1", ["X-Lyn-Admin"] = "1" };
        {
            var app = LynApp.FromDir(dir);
            using var project = app.Project;
            Dictionary<string, object?> Ask(string method, string path, object? body = null)
            {
                var res = Call(app, method, "/_lyn/" + path, headers, body);
                AssertEqual(200, res.Status, path + ": " + res.Body());
                return LynJson.ParseObject(res.Body());
            }
            AssertEqual(".lcs", ((Dictionary<string, object?>)Ask("GET", "studio/api/overview")["framework"]!)["fileExt"]);
            AssertEqual(".lcs", ((Dictionary<string, object?>)Ask("GET", "admin/api/schema")["framework"]!)["fileExt"]);
            Same(List("ui/components/Chip.lcs", "ui/pages/index.lyncs"), Ask("GET", "studio/api/ui/catalog")["files"], "both are listed");
            AssertContains(LynJson.Stringify(Ask("POST", "studio/api/ui/export", Map(("file", "ui/components/Chip.lcs")))), "\"name\":\"Chip\"");
            Same("ui/components/Pagination.lcs", Ask("POST", "studio/api/ui/add", Map(("name", "Pagination")))["path"], "added");
            AssertContains(LynJson.Stringify(Ask("GET", "studio/api/ui/catalog")), "\"installed\":true");
        }
    }
}
