using Lyn;
using Lyn.Compiler;
using Lyn.Runtime;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

public static class CompilerTests
{
    public static void Run()
    {
        Suite("Compiler & In-Process Roslyn", () =>
        {
            Test("Static component emits 0 bytes JS and renders cleanly", () =>
            {
                string src = """
public LynNode Hero(string title = "Welcome") {
    return (
        <section class="hero">
            <h1>{title}</h1>
            <p>Zero JavaScript shipped.</p>
        </section>
    );
}
""";
                var cf = FileCompiler.CompileSource(src, "Hero.lyncs");
                AssertFalse(cf.Meta["Hero"].Interactive, "Static component must not be interactive");
                AssertEqual(0, cf.Meta["Hero"].JsBytes, "Static component must emit 0 bytes JS");
                AssertEqual("", cf.JsComponents["Hero"]);
            });

            Test("A comment in the markup shows nothing", () =>
            {
                string src = """"
public LynNode Notes(string name = "x") {
    int n = state(1);
    return (
        <div>
            {/* it's a note */}
            {/* say "one */}
            {/* } */}
            {
                // a line that isn't code
            }
            <b title="{/* text */}">{n /* the number's value */}</b>
            <button onClick={() => { n = n + 1; }}>+1</button>
        </div>
    );
}
"""";
                var cf = FileCompiler.CompileSource(src, "Notes.lyncs");
                foreach (string code in new[] { cf.JsComponents["Notes"], cf.CSharpCode })
                {
                    AssertFalse(code.Contains("note */") || code.Contains("isn't code"), code);
                }
                RoslynCompiler.Compile("LynNotes_" + Guid.NewGuid().ToString("N")[..8], [("Notes.cs", cf.CSharpCode)],
                    new() { [cf.ClassName] = cf });
            });

            Test("Interactive component compiles state, derived locals, C# interpolated strings, lambdas, and RPCs", () =>
            {
                string src = """
public string shout(string msg) => upper(msg) + "!";

public LynNode Counter(int start = 1) {
    int count = state(start);
    string reply = state("");
    int doubled = count * 2;
    Page.title($"Count {count}");

    return (
        <div>
            <p>{count} * 2 = {doubled}</p>
            <button onClick={() => { count = count + 1; }}>+1</button>
            <button onClick={() => { reply = shout($"n={count}"); }}>Shout</button>
            {truthy(reply) ? <span class="reply">{reply}</span> : null}
        </div>
    );
}
""";
                var cf = FileCompiler.CompileSource(src, "Counter.lyncs");
                AssertTrue(cf.Meta["Counter"].Interactive);
                string js = cf.JsComponents["Counter"];
                AssertContains(js, "__lyn.register(\"Counter\"");
                AssertContains(js, "await __lyn.callServer(\"shout\"");
                AssertContains(js, "`Count ${__pe.cs.str(s.count)}`");
                AssertContains(js, "((s.count * 2))");
                AssertTrue(cf.Meta["Counter"].Modules.Contains("server"));
                AssertTrue(cf.Meta["Counter"].Modules.Contains("blocks"));
            });

            Test("Security: lowercase onclick={expr} and srcdoc={expr} are compile errors", () =>
            {
                AssertThrows<LynErrors.CompileError>(() => FileCompiler.CompileSource("""
public LynNode Bad1(string js) {
    return <button onclick={js}>Click</button>;
}
""", "Bad1.lyncs"));

                AssertThrows<LynErrors.CompileError>(() => FileCompiler.CompileSource("""
public LynNode Bad2(string html) {
    return <iframe srcdoc={html}></iframe>;
}
""", "Bad2.lyncs"));
            });

            Test("Security: calling private server function from browser handler is a compile error", () =>
            {
                AssertThrows<LynErrors.CompileError>(() => FileCompiler.CompileSource("""
private string secretHelper() => "top-secret";

public LynNode Leak() {
    string s = state("");
    return <button onClick={() => { s = secretHelper(); }}>Go</button>;
}
""", "Leak.lyncs"));
            });

            Test("Security: unsupported new ServerOnlyClass() in browser handler is a compile error", () =>
            {
                var err = AssertThrows<LynErrors.CompileError>(() => FileCompiler.CompileSource("""
public LynNode BadNew() {
    string s = state("");
    return <button onClick={() => { var x = new System.IO.FileInfo("a.txt"); s = str(x); }}>Go</button>;
}
""", "BadNew.lyncs"));
                AssertContains(err.Message, "cannot run in the browser");
            });

            Test("C# collections new List<> / new Dictionary<> / new Exception in browser handlers compile cleanly", () =>
            {
                var cf = FileCompiler.CompileSource("""
public LynNode Cols() {
    var items = state(new List<object?>());
    var map = state(new Dictionary<string, object?>());
    return <button onClick={() => {
        items = new List<object?>();
        map = new Dictionary<string, object?>();
    }}>Reset</button>;
}
""", "Cols.lyncs");
                string js = cf.JsComponents["Cols"];
                AssertContains(js, "s.items = []");
                AssertContains(js, "s.map = ({})");
            });

            Test("Unknown component reference is caught at project build time", () =>
            {
                string dir = MakeTempDir("lyncs_unk_");
                try
                {
                    Directory.CreateDirectory(Path.Combine(dir, "ui", "pages"));
                    File.WriteAllText(Path.Combine(dir, "ui", "pages", "index.lyncs"), """
public LynNode Home() {
    return <main><MissingWidget /></main>;
}
""");
                    var err = AssertThrows<LynErrors.CompileError>(() => LynProject.FromDir(dir));
                    AssertContains(err.Message, "Unknown component <MissingWidget>");
                }
                finally { Directory.Delete(dir, true); }
            });

            Test("Roslyn compiler errors map back to original .lyncs line number", () =>
            {
                string dir = MakeTempDir("lyncs_line_");
                try
                {
                    Directory.CreateDirectory(Path.Combine(dir, "ui", "pages"));
                    File.WriteAllText(Path.Combine(dir, "ui", "pages", "index.lyncs"),
                        "public LynNode Home() {\n" +
                        "    int x = 1;\n" +
                        "    int y = undefinedVariable + 5;\n" +
                        "    return <p>{x + y}</p>;\n" +
                        "}\n");
                    var err = AssertThrows<LynErrors.CompileError>(() => LynProject.FromDir(dir));
                    AssertContains(err.File, "index.lyncs");
                    AssertEqual(3, err.Line, $"Expected .lyncs line 3, got {err.Line} ({err.Message})");
                }
                finally { Directory.Delete(dir, true); }
            });

            Test("Hot reload detects mtime change and reloads into fresh AssemblyLoadContext", () =>
            {
                string dir = MakeTempDir("lyncs_hmr_");
                try
                {
                    Directory.CreateDirectory(Path.Combine(dir, "ui", "pages"));
                    string pageFile = Path.Combine(dir, "ui", "pages", "index.lyncs");
                    File.WriteAllText(pageFile, "public LynNode Home() { return <h1>Version One</h1>; }");
                    using var proj = LynProject.FromDir(dir);
                    string h1 = proj.RenderFragment("Home").Html;
                    AssertContains(h1, "Version One");

                    Thread.Sleep(30);
                    File.WriteAllText(pageFile, "public LynNode Home() { return <h1>Version Two</h1>; }");
                    File.SetLastWriteTimeUtc(pageFile, DateTime.UtcNow.AddSeconds(2));
                    AssertTrue(proj.ReloadIfChanged(), "ReloadIfChanged must detect updated file");
                    string h2 = proj.RenderFragment("Home").Html;
                    AssertContains(h2, "Version Two");
                }
                finally { Directory.Delete(dir, true); }
            });
        });
    }
}
