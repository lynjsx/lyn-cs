using Lyn;
using Lyn.Http;
using Lyn.Json;
using Lyn.Runtime;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// What an answer tells of an error: everything but passwords for the developer at this computer, nothing for anybody else.
/// And that it names the line of the .lyncs file the error is on, in markup too.
/// </summary>
public static class ErrorDetailsTests
{
    private const string Fail = "string pw = \"hunter\" + 2; throw new InvalidOperationException($\"no route to postgres://bob:{pw}@db.example/x, Password={pw};\"); // the-source-line";

    private static LynApp App(params string[] files) => Open(Project(files));

    private static LynApp Open(string dir, bool dev = true)
    {
        var config = LynConfig.Load(dir);
        config.Dev = dev;
        return new LynApp(config);
    }

    private static string TitleOf(LynApp app, string path)
    {
        var res = Call(app, "GET", path);
        AssertEqual(500, res.Status, path + ": " + res.Body());
        string html = res.Body();
        int from = html.IndexOf("<title>", StringComparison.Ordinal) + 7;
        return System.Net.WebUtility.HtmlDecode(html[from..html.IndexOf("</title>", StringComparison.Ordinal)]);
    }

    /// <summary>The line the error page and the log name, of a page with this source.</summary>
    private static void IsAt(string at, string source, params string[] more)
    {
        var app = App(new[] { "ui/pages/index.lyncs", source }.Concat(more).ToArray());
        string title = TitleOf(app, "/");
        AssertTrue(title.StartsWith(at + ": ", StringComparison.Ordinal), $"\"{title}\" doesn't begin with {at}\n{source}");
    }

    public static void Run()
    {
        Suite("What an error tells, and to whom", () =>
        {
            Test("the developer reads it without its passwords, everybody else that something went wrong", Details);
            Test("a file that doesn't compile is named to the developer only", CompileErrors);
            Test("an app in production tells nobody", Production);
        });
        Suite("Which line an error is on", () =>
        {
            Test("statements, and code of the framework that a page calls", Statements);
            Test("expressions, attributes and components in markup", Markup);
            Test("what was rendered before doesn't count", AfterMarkup);
            Test("statements in code inside markup, and what comes after it", CodeInMarkup);
            Test("every line of the examples that is in the generated C# as it was", UnchangedLines);
            Test("the app's own C# files, also with the .NET SDK's csc", OwnCode);
            Test("behind links: the app, its cache and the temporary folder", Links);
            Test("every mistake in the C# has a diagnostic of its own", EveryMistake);
        });
    }

    private static void Details()
    {
        var app = App(
            "ui/pages/index.lyncs", $$$"""
                public int save() {
                    {{{Fail}}}
                }
                public LynNode Home() { var n = state(0); return <main><button onClick={() => { n = save(); }}>{n}</button></main>; }
                """,
            "ui/pages/boom.lyncs", $$"""
                public LynNode Boom() {
                    {{Fail}}
                }
                """,
            "ui/api/fail.lyncs", $$"""
                [Route("/api/fail")]
                public object Fail() {
                    {{Fail}}
                }
                [Route("/api/gone")]
                public object Gone() { throw new LynErrors.HttpError("It is sold out", 409); }
                """);
        var rpc = new Dictionary<string, string> { ["Content-Type"] = "application/json", ["X-Lyn-Rpc"] = "1" };
        var tunnel = new Dictionary<string, string> { ["X-Forwarded-For"] = "192.0.2.7" };
        foreach (var (method, path, headers, body, details) in new[]
        {
            ("GET", "/boom", new Dictionary<string, string>(), (object?)null, new[] { "no route to postgres://", "@db.example/x", "InvalidOperationException", "the-source-line", "boom.lyncs:2" }),
            ("GET", "/api/fail", new(), null, new[] { "no route to postgres://" }),
            ("POST", "/_lyn/rpc", rpc, Map(("fn", "save"), ("args", List())), new[] { "no route to postgres://" }),
            ("POST", "/_lyn/rpc", rpc, Map(("batch", List(Map(("fn", "save"))))), new[] { "no route to postgres://" })
        })
        {
            var mine = Call(app, method, path, headers, body);
            foreach (string d in details) AssertContains(mine.Body(), d, path);
            AssertNotContains(mine.Body(), "hunter2", path);
            foreach (var (who, theirs) in new[]
            {
                ("through a tunnel", Call(app, method, path, With(headers, "X-Forwarded-For", "192.0.2.7"), body)),
                ("on the network", Call(app, method, path, headers, body, "192.0.2.7"))
            })
            {
                AssertEqual(mine.Status, theirs.Status, who);
                AssertContains(theirs.Body(), path == "/boom" ? "Something went wrong" : "Internal server error", who);
                AssertContains(theirs.Body(), path == "/boom" ? "Reference: <code>" : "\"ref\":", who);
                foreach (string d in new[] { "no route", "Invalid", "the-source-line", ".lyncs", ".cs", "hunter2" }) AssertNotContains(theirs.Body(), d, $"{path} {who}");
            }
        }
        // An error made for the visitor is the same for everybody
        AssertContains(Call(app, "GET", "/api/gone", tunnel).Body(), "It is sold out");
    }

    private static void CompileErrors()
    {
        string dir = Project("ui/pages/index.lyncs", "public LynNode Home() => <p>ok</p>;\n");
        var app = Open(dir);
        AssertEqual(200, Call(app, "GET", "/").Status);
        Write(dir, "ui/pages/index.lyncs", "public LynNode Home() {\n    return <p>{nobody}</p>;\n}\n");
        string title = TitleOf(app, "/");
        AssertContains(title, "ui/pages/index.lyncs:2:");
        AssertContains(title, "CompileError: CS0103: ");
        var theirs = Call(app, "GET", "/", ip: "192.0.2.7");
        AssertEqual(500, theirs.Status);
        AssertContains(theirs.Body(), "in the terminal of the development server");
        AssertNotContains(theirs.Body(), "index.lyncs");
        AssertNotContains(theirs.Body(), "nobody");
    }

    private static void Production()
    {
        var app = Open(Project("ui/pages/index.lyncs", "public LynNode Home() {\n    " + Fail + "\n}\n"), dev: false);
        var res = Call(app, "GET", "/");
        AssertEqual(500, res.Status);
        AssertContains(res.Body(), "500 Internal Server Error");
        AssertNotContains(res.Body(), "no route");
    }

    private const string Boom = "private string boom(object? x = null) { throw new InvalidOperationException(\"boom\"); }\n";

    private static void Statements()
    {
        IsAt("ui/pages/index.lyncs:3", "public LynNode Home() {\n    var a = 1;\n    var rows = LynDb.Table(\"nothing\").Get();\n    return <p>{a}</p>;\n}\n");
        IsAt("ui/pages/index.lyncs:3", "public LynNode Home() {\n    var xs = new List<int> { 1 };\n    var ys = xs.Select(x => x / (x - 1)).ToList();\n    return <p>{ys.Count}</p>;\n}\n");
        IsAt("ui/pages/index.lyncs:5", "public LynNode Home() {\n    return <p>{late().Result}</p>;\n}\nprivate async Task<string> late() {\n    await Task.Yield(); throw new InvalidOperationException(\"late\");\n}\n");
    }

    private static void Markup()
    {
        const string page = "public LynNode Home() {\n    var xs = new List<int> { 1, 2 };\n    return (\n        <main>\n            <h1 title=\"a\">Hi {xs.Count}</h1>\n            ";
        const string end = "\n        </main>\n    );\n}\n";
        IsAt("ui/pages/index.lyncs:1", Boom + page + "<p>{boom()}</p>" + end); // (boom's own line)
        const string zero = "{1 / (xs.Count - 2)}";
        IsAt("ui/pages/index.lyncs:6", page + $"<p>{zero}</p>" + end);
        IsAt("ui/pages/index.lyncs:8", page + "<p>\n                a\n                " + zero + "\n            </p>" + end);
        IsAt("ui/pages/index.lyncs:7", page + "<p>{\n                1 / (xs.Count - 2)\n            }</p>" + end);
        IsAt("ui/pages/index.lyncs:7", page + "<p id=\"x\"\n               title={1 / (xs.Count - 2)}>b</p>" + end);
        IsAt("ui/pages/index.lyncs:7", page + "<ul>\n                {xs.Select(x => <li>{1 / (x - 1)}</li>)}\n            </ul>" + end);
        IsAt("ui/pages/index.lyncs:8", page + "<ul>{xs.Select(x => (\n                <li>\n                    {1 / (x - 1)}\n                </li>))}\n            </ul>" + end);
        IsAt("ui/pages/index.lyncs:7", page + "<textarea\n                value={1 / (xs.Count - 2)} />" + end);
        IsAt("ui/pages/index.lyncs:7", page + "<div\n                html={(1 / (xs.Count - 2)).ToString()} />" + end);
        IsAt("ui/pages/index.lyncs:7", page + "<div\n                permission={(1 / (xs.Count - 2)).ToString()} />" + end);
        // With state: the elements that the browser updates
        string state = page.Replace("    return (", "    var n = state(0); return (");
        IsAt("ui/pages/index.lyncs:7", state + "<button onClick={() => { n = n + 1; }}>\n                {n + 1 / (xs.Count - 2)}</button>" + end);
        IsAt("ui/pages/index.lyncs:7", state + "<button onClick={() => { n = n + 1; }}>+</button>\n            {n >= 0 && 1 / (xs.Count - 2) > 0 ? <b>a</b> : <i>b</i>}" + end);

        // A component of another file: its own line first, then the one it is used on
        var app = App(
            "ui/pages/index.lyncs", page + "<p>\n                <Card title=\"a\" />\n            </p>" + end,
            "ui/components/card.lyncs", "public LynNode Card(string title = \"\") {\n    return (\n        <section>\n            {title}\n            <b>{1 / (title.Length - 1)}</b>\n        </section>\n    );\n}\n");
        string html = Call(app, "GET", "/").Body();
        AssertContains(html, "<title>ui/components/card.lyncs:5: DivideByZeroException");
        AssertTrue(html.Position("card.lyncs:5</code>") < html.Position("index.lyncs:7</code>") && html.Contains("index.lyncs:7</code>"), "both lines are in the stack trace");
        // The same component in itself: each at its own line
        var tree = App("ui/pages/index.lyncs", "public LynNode Home() => <Tree n=\"3\" />;\n",
            "ui/components/tree.lyncs", "public LynNode Tree(int n = 0) {\n    if (n == 0)\n        throw new InvalidOperationException(\"leaf\");\n    return (\n        <ul>\n            <Tree n={n - 1} />\n        </ul>);\n}\n");
        html = Call(tree, "GET", "/").Body();
        AssertContains(html, "<title>ui/components/tree.lyncs:3: InvalidOperationException: leaf");
        AssertEqual(1, html.Split("tree.lyncs:3</code>").Length - 1);
        AssertEqual(3, html.Split("tree.lyncs:6</code>").Length - 1);
        // An endpoint that answers with markup
        var api = App("ui/api/part.lyncs", "[Route(\"/part\")]\npublic LynNode Part() {\n    int zero = 0;\n    return (\n        <p>\n            {1 / zero}\n        </p>);\n}\n");
        AssertContains(TitleOf(api, "/part"), "ui/api/part.lyncs:6: ");
    }

    private static void AfterMarkup()
    {
        // A loop comes back to a line before the markup it made
        IsAt("ui/pages/index.lyncs:4", "public LynNode Home() {\n    var made = new List<LynNode>();\n    for (int i = 1; i >= 0; i--) {\n        int x = 1 / i;\n        made.Add(\n            <b>{x}</b>);\n    }\n    return <p>{made}</p>;\n}\n");
        // Markup that failed, and was caught
        IsAt("ui/pages/index.lyncs:7", "public LynNode Home() {\n    int zero = 0;\n    try {\n        return <b>{1 / zero}</b>;\n    }\n    catch (DivideByZeroException) {\n        throw new InvalidOperationException(\"later\");\n    }\n}\n");
        // Multi-line fields
        IsAt("ui/pages/index.lyncs:4", "private static readonly List<int> A = new() {\n    1\n};\nprivate static readonly int B =\n    int.Parse(\"x\");\npublic LynNode Home() => <p>{A.Count + B}</p>;\n");
        var ce = AssertThrows<LynErrors.CompileError>(() => App("ui/pages/index.lyncs", "private static readonly int A = 1;\n\nprivate static readonly int B = nobody;\npublic LynNode Home() => <p>{A + B}</p>;\n"));
        AssertEqual(3, ce.Line);
    }

    private static void CodeInMarkup()
    {
        const string rows = """
            {xs.Select(x => {
                            var at = new List<string> { "a" };
                            at.Add(
                                "b");
                            BAD1
                            var deep = (
                                <i>
                                    {xs.Select(y => {
                                        int n = y;
                                        BAD2
                                        return <u>{n}</u>;
                                    })}
                                </i>
                            );
                            BAD3
                            return (
                                <li title={string.Join(",",
                                    xs.Select(y =>
                                        y + BAD4))}>
                                    {deep}
                                </li>
                            );
                        })}
            """;
        const string body = $$"""
                var xs = new List<int> { 1 };
                var first = (
                    <ul>
                        {{rows}}
                    </ul>
                );
                BAD5
                return (
                    <main>
                        {first}
                        {x0 > 0
                            ? <b>b</b>
                            : <i>{x0 + BAD6}</i>}
                    </main>
                );
            }
            """;
        // A page, one that the browser updates too, and a function that returns markup
        foreach (string source in new[]
        {
            "public LynNode Home() {\n    int x0 = 0;\n" + body,
            "public LynNode Home() {\n    int x0 = state(0);\n" + body.Replace("<main>", "<main onClick={() => {\n                x0 = 1;\n            }}>"),
            "public LynNode Home() => <p>{part(0)}</p>;\nprivate object part(int x0) {\n" + body
        })
        {
            string With(int bad, string statement, string value) => Enumerable.Range(1, 6).Aggregate(source, (s, n) =>
                s.Replace("BAD" + n, n is 4 or 6 ? (n == bad ? value : "0") : n == bad ? statement : ";"));
            for (int bad = 1; bad <= 6; bad++)
            {
                int line = source[..source.IndexOf("BAD" + bad, StringComparison.Ordinal)].Count(c => c == '\n') + 1;
                IsAt("ui/pages/index.lyncs:" + line, With(bad, "xs[xs.Count] = 1;", "xs[xs.Count]"));
                var ce = AssertThrows<LynErrors.CompileError>(() => App("ui/pages/index.lyncs", With(bad, "int no = \"a\";", "(1 + true)")));
                AssertEqual(line, ce.Line, $"BAD{bad}: {ce.Message}\n{source}");
            }
        }
    }

    private static void UnchangedLines()
    {
        int seen = 0;
        foreach (string file in Directory.GetFiles(Path.Combine(RepoRoot, "examples"), "*.lyncs", SearchOption.AllDirectories))
        {
            var compiled = Lyn.Compiler.FileCompiler.CompileFile(file, null, Lyn.Compiler.FileCompiler.ProjectServerFunctionsAround(file));
            string[] made = compiled.CSharpCode.Split('\n').Select(l => l.Trim()).ToArray(), source = File.ReadAllLines(file).Select(l => l.Trim()).ToArray();
            for (int i = 0; i < source.Length; i++)
            {
                if (source[i].Length < 12 || source.Count(l => l == source[i]) > 1 || made.Count(l => l == source[i]) != 1) continue;
                seen++;
                AssertEqual(i + 1, compiled.SourceLine(Array.IndexOf(made, source[i]) + 1), $"{file}: {source[i]}");
            }
        }
        AssertTrue(seen > 300, seen + " lines were compared");
    }

    private static readonly string[] CodeOfItsOwn =
    {
        "app/Shop.cs", "namespace MyShop;\npublic static class Shop {\n    public static int Price(int zero) =>\n        1 / zero;\n}\n",
        "ui/pages/index.lyncs", "using MyShop;\npublic LynNode Home() => <p>{Shop.Price(0)}</p>;\n"
    };

    private static void OwnCode()
    {
        var app = App(CodeOfItsOwn);
        AssertContains(TitleOf(app, "/"), "app/Shop.cs:4: DivideByZeroException");
        WithCsc(() =>
        {
            var other = App(CodeOfItsOwn);
            AssertContains(TitleOf(other, "/"), "app/Shop.cs:4: DivideByZeroException");
            var e = AssertThrows<LynErrors.CompileError>(() => App("app/Shop.cs", "public static class Shop {\n    static int X() => nobody;\n}\n", "ui/pages/index.lyncs", "public LynNode Home() {\n    return <p>{nobody}</p>;\n}\n"));
            Same(List("Shop.cs:2", "index.lyncs:2"), e.All.Select(x => $"{Path.GetFileName(x.File)}:{x.Line}").Order(StringComparer.Ordinal), "where they are");
        });
    }

    /// <summary>Compiles as where the SDK's compiler can't be loaded into this process.</summary>
    private static void WithCsc(Action what)
    {
        AssertTrue(Lyn.Compiler.RoslynCompiler.CanCheck, "the compiler is loaded");
        var field = typeof(Lyn.Compiler.RoslynCompiler).GetField("_csharpAsm", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        object? kept = field.GetValue(null);
        field.SetValue(null, null);
        try { what(); }
        finally { field.SetValue(null, kept); }
    }

    private static void Links()
    {
        if (OperatingSystem.IsWindows()) return;
        string real = MakeTempDir("lyncs_real_");
        Directory.CreateDirectory(Path.Combine(real, "app"));
        Directory.CreateDirectory(Path.Combine(real, "temp"));
        foreach (var pair in CodeOfItsOwn.Chunk(2)) Write(Path.Combine(real, "app"), pair[0], pair[1]);
        Write(Path.Combine(real, "app"), "ui/pages/b.lyncs", "public LynNode B() {\n    int zero = 0;\n    return (\n        <p>\n            {1 / zero}\n        </p>);\n}\n");
        string links = MakeTempDir("lyncs_links_");
        foreach (string name in new[] { "app", "temp" }) Directory.CreateSymbolicLink(Path.Combine(links, name), Path.Combine(real, name));
        string? temp = Environment.GetEnvironmentVariable("TMPDIR");
        void Look()
        {
            var app = Open(Path.Combine(links, "app"));
            AssertContains(TitleOf(app, "/"), "app/Shop.cs:4: ");
            AssertContains(TitleOf(app, "/b"), "ui/pages/b.lyncs:5: ");
        }
        try
        {
            Environment.SetEnvironmentVariable("TMPDIR", Path.Combine(links, "temp"));
            Look();
            WithCsc(Look);
        }
        finally { Environment.SetEnvironmentVariable("TMPDIR", temp); }
        Same(List(), Directory.GetFileSystemEntries(Path.Combine(real, "temp")).Select(Path.GetFileName), "nothing is left in the temporary folder");
    }

    private static void EveryMistake()
    {
        string dir = Project("ui/pages/index.lyncs", "public LynNode Home() {\n    return <p>{nobody}</p>;\n}\n",
            "ui/pages/b.lyncs", "public LynNode B() {\n    int x = \"a\";\n    return <p>{x}</p>;\n}\n", "ui/pages/c.lyncs", "public LynNode C() => <p>c</p>;\n");
        var o = new StringWriter();
        AssertEqual(1, Lyn.Cli.LynCli.Run(new[] { "check", dir, "--format", "json" }, o, new StringWriter()));
        var found = Items(LynJson.Parse(o.ToString()), "diagnostics").Cast<Dictionary<string, object?>>().ToList();
        Same(List("ui/pages/b.lyncs:2", "ui/pages/index.lyncs:2"), found.Select(d => $"{d["file"]}:{d["line"]}").Order(StringComparer.Ordinal), "each at its place");
        foreach (var d in found) AssertFalse(d["message"]!.ToString()!.Contains(dir) || d["message"]!.ToString()!.Contains('\n'), "a message of its own: " + d["message"]);
        o = new StringWriter();
        AssertEqual(1, Lyn.Cli.LynCli.Run(new[] { "check", dir, "--format=github" }, o, new StringWriter()));
        AssertEqual(2, o.ToString().Trim().Split('\n').Length, o.ToString());
        AssertTrue(o.ToString().Trim().Split('\n').All(l => l.StartsWith("::error file=ui/pages/", StringComparison.Ordinal)));
        // Studio lists both files as broken
        Write(dir, "ui/pages/index.lyncs", "public LynNode Home() => <p>a</p>;\n");
        Write(dir, "ui/pages/b.lyncs", "public LynNode B() => <p>b</p>;\n");
        var app = Open(dir);
        Write(dir, "ui/pages/index.lyncs", "public LynNode Home() => <p>{nobody}</p>;\n");
        Write(dir, "ui/pages/b.lyncs", "public LynNode B() => <p>{nobody}</p>;\n");
        var answer = LynJson.Parse(Call(app, "GET", "/_lyn/studio/api/diagnostics").Body());
        Same(List(1L, 1L, 0L), Items(answer, "checked").Select(f => Value(f, "errors")), "errors of each file");
        AssertEqual(2, Items(answer, "problems").Count);
    }
}
