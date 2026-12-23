using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Lyn;
using Lyn.Compiler;
using Lyn.Http;
using Lyn.Json;
using Lyn.Runtime;
using Lyn.Testing;
using Lyn.Util;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// Regression tests for the docs-only challenge (DC-01..DC-26, feedback/doc-challenge-2026-12-17.md). Each test names
/// its finding and fails on the code before the fix.
/// </summary>
public static class DocChallengeTests
{
    private static Dictionary<string, object?> Map(params object?[] kv)
    {
        var m = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (int i = 0; i + 1 < kv.Length; i += 2) m[(string)kv[i]!] = kv[i + 1];
        return m;
    }

    private static Dictionary<string, string> H(params string[] kv)
    {
        var m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i + 1 < kv.Length; i += 2) m[kv[i]] = kv[i + 1];
        return m;
    }

    private static string? RepoRoot()
    {
        for (string? d = AppContext.BaseDirectory; d is not null; d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "runtime", "build.mjs")) && Directory.Exists(Path.Combine(d, "src", "Lyn.Cs"))) return d;
        return null;
    }

    /// <summary>A project from files: path under the project root, then its text.</summary>
    private static string Project(params string[] files)
    {
        string dir = MakeTempDir("lyncs_dc_");
        Directory.CreateDirectory(Path.Combine(dir, "ui", "pages"));
        for (int i = 0; i + 1 < files.Length; i += 2)
        {
            string path = Path.Combine(dir, files[i]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, files[i + 1]);
        }
        return dir;
    }

    private static LynResponse Send(LynApp app, string method, string path, string? body, string contentType = "application/json") =>
        app.Handle(new LynRequest(method, path, "", H("Content-Type", contentType, "X-Lyn-Rpc", "1", "Host", "localhost"),
            body is null ? null : Encoding.UTF8.GetBytes(body), "127.0.0.1"));

    private static bool HasNode()
    {
        try { return ChildProcess.Run(new ProcessStartInfo("node", "--version"), null, TimeSpan.FromSeconds(10)).ExitCode == 0; }
        catch (InvalidOperationException) { Console.WriteLine("    (node not installed: skipped)"); return false; }
    }

    /// <summary>Runs a scenario in Node with runtime/dist, in the fake browser of test/js, on the given pages; <c>before</c> runs before
    /// the page's scripts.</summary>
    private static void InBrowser(Dictionary<string, object?> pages, string scenario, string start = "/", string before = "")
    {
        string root = RepoRoot() ?? throw new InvalidOperationException("repository not found");
        string dir = MakeTempDir("lyncs_dcrt_");
        File.WriteAllText(Path.Combine(dir, "pages.json"), LynJson.Stringify(pages));
        File.WriteAllText(Path.Combine(dir, "run.cjs"), $$"""
            const assert = require('assert');
            const fs = require('fs');
            const { installBrowser, FakeDocument, settle } = require({{LynJson.Quote(Path.Combine(root, "test", "js", "fake-browser.cjs"))}});
            const dist = {{LynJson.Quote(Path.Combine(root, "runtime", "dist"))}};
            const b = installBrowser(JSON.parse(fs.readFileSync(__dirname + '/pages.json', 'utf8')), {{LynJson.Quote(start)}});
            const { $, $$, errors } = b;
            const loadedScripts = [];
            const logged = [];
            console.error = (...a) => { logged.push(a.map(String).join(' ')); };
            console.warn = console.error;
            (async () => {
              {{before}}
              for (const s of $$('script')) {
                const src = s.getAttribute('src');
                if (s.getAttribute('type') === 'application/json' || (src && src.includes('/hmr.js'))) continue;
                (0, eval)(src ? fs.readFileSync(dist + '/' + src.split('?')[0].split('/').pop(), 'utf8') : s.textContent);
                if (window.__lyn) {
                  __lyn.parseHtml = (html) => new FakeDocument(html);
                  __lyn.evalScript = (code) => (0, eval)(code);
                  // A script file SPA navigation loads (a runtime module the new page has and this one doesn't), from runtime/dist
                  __lyn.loadScript = async (src) => { loadedScripts.push(src); (0, eval)(fs.readFileSync(dist + '/' + new URL(src).pathname.split('/').pop(), 'utf8')); };
                }
              }
              await settle();
              {{scenario}}
              assert.deepStrictEqual(logged, [], 'the runtime logged errors');
            })().then(() => { console.log('ok'); process.exit(0); }, (e) => { console.log(e && e.stack || String(e)); console.log(logged.join('\n')); process.exit(1); });
            """);
        string outcome;
        try
        {
            var run = ChildProcess.Run(new ProcessStartInfo("node", new[] { Path.Combine(dir, "run.cjs") }), null, TimeSpan.FromSeconds(120));
            outcome = run.Stdout.Trim() == "ok" ? "ok" : run.Stdout + run.Stderr;
        }
        catch (TimeoutException ex) { outcome = ex.Message; }
        AssertEqual("ok", outcome, outcome + " (" + dir + ")");
    }

    private static Dictionary<string, object?> PageOf(LynApp app, string path, string query = "")
    {
        var res = app.Handle(new LynRequest("GET", path, query));
        AssertEqual(200, res.Status, res.Body());
        return Map("status", 200, "headers", res.Headers.ToDictionary(h => h.Key, h => (object?)h.Value), "body", res.Body());
    }

    private static Dictionary<string, object?> JsonPage(string json, int status = 200) =>
        Map("status", status, "headers", Map("Content-Type", "application/json"), "body", json);

    /// <summary>Runs an action on a thread with a small stack (a thread pool thread has about this much).</summary>
    private static void OnSmallStack(Action a, int bytes = 1024 * 1024)
    {
        Exception? error = null;
        var t = new Thread(() => { try { a(); } catch (Exception ex) { error = ex; } }, bytes);
        t.Start();
        t.Join();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
    }

    /// <summary>The code block of a doc that starts with this line (its file comment), without the fences.</summary>
    internal static string DocSnippet(string doc, string firstLine)
    {
        string text = File.ReadAllText(Path.Combine(RepoRoot()!, "docs", doc)).Replace("\r\n", "\n");
        int at = text.IndexOf("```csharp\n" + firstLine, StringComparison.Ordinal);
        if (at < 0) throw new InvalidOperationException($"docs/{doc} has no snippet starting with {firstLine}");
        at += "```csharp\n".Length;
        int end = text.IndexOf("\n```", at, StringComparison.Ordinal);
        return text[at..end] + "\n";
    }

    public static void Run()
    {
        Suite("Docs-only challenge 2026-12-17: rendering, errors and startup (DC-01, DC-18, DC-19, DC-20, DC-21)", RenderingTests);
        LynReset.All();
        Suite("Docs-only challenge 2026-12-17: the browser compiler (DC-02, DC-03, DC-04, DC-07, DC-17)", CompilerTests);
        LynReset.All();
        Suite("Docs-only challenge 2026-12-17: HTTP binding and errors (DC-08..DC-13, DC-23..DC-26)", HttpTests);
        LynReset.All();
        Suite("Docs-only challenge 2026-12-17: the browser runtime (DC-05, DC-06, DC-14, DC-15, DC-16)", BrowserTests);
        LynReset.All();
        Suite("Docs-only challenge 2026-12-17: the examples added to the docs (DC-13, DC-21, DC-22, browser statements)", DocExampleTests);
        LynReset.All();
        Suite("Shared browser runtime from Lyn PHP: call() code and errorData (DC-20), island isolation (also navigating, hot reload), focus on keyed moves, refused tags", SharedRuntimeTests);
        LynReset.All();
    }

    // ---------------------------------------------------------------------------------------------------------------

    private const string Nest = """
        public LynNode Nest(int depth = 1, int max = 1) {
            return (<div>{depth < max ? <Nest depth={depth + 1} max={max} /> : <i>end</i>}</div>);
        }
        """;

    private static void RenderingTests()
    {
        Test("DC-01 components nested past the documented depth fail the request with a 500; the server lives on", () =>
        {
            var app = LynApp.FromDir(Project(
                "ui/pages/index.lyncs", "public LynNode Home(int n = 1) {\n    return (<main><Nest max={n} /></main>);\n}\n",
                "ui/components/Nest.lyncs", Nest));
            // On a thread pool thread, as DevServer answers requests: the page is one level, Nest n more, and 256 in
            // all is the documented limit
            Task.Run(() =>
            {
                var ok = app.Handle(new LynRequest("GET", "/", "n=" + (LynProject.MaxComponentDepth - 1)));
                AssertEqual(200, ok.Status, ok.Body()[..Math.Min(300, ok.Body().Length)]);
                AssertEqual(LynProject.MaxComponentDepth - 1, Regex.Matches(ok.Body(), "<div>").Count);
                foreach (int n in new[] { LynProject.MaxComponentDepth, 1000, 100000 })
                    AssertEqual(500, app.Handle(new LynRequest("GET", "/", "n=" + n)).Status, "depth " + n);
            }).GetAwaiter().GetResult();
            // A thread with a small stack runs out before the limit: a 500 too, not the end of the process
            OnSmallStack(() =>
            {
                AssertEqual(500, app.Handle(new LynRequest("GET", "/", "n=100000")).Status);
                AssertEqual(200, app.Handle(new LynRequest("GET", "/", "n=3")).Status);
            }, 512 * 1024);
            AssertEqual(256, LynProject.MaxComponentDepth);
        });

        Test("DC-18 an exception in a page or a server function is mapped to its .lyncs line", () =>
        {
            var app = LynApp.FromDir(Project(
                "ui/pages/boom.lyncs",
                "public LynNode Boom() {\n    var x = 1;\n    if (x == 1) throw new InvalidOperationException(\"kaboom\");\n    return <p>never</p>;\n}\n",
                "ui/api/fail.lyncs",
                "public int explode(int a) {\n    var b = a + 1;\n    if (b > 0) throw new InvalidOperationException(\"x\");\n    return b;\n}\n"
                + "public LynNode Explode() => <button onClick={() => { explode(1); }}>x</button>;\n"));
            Exception? pageErr = null;
            try { app.Project.RenderFragment("Boom"); }
            catch (Exception ex) { pageErr = ex; }
            AssertTrue(pageErr is InvalidOperationException, "the page's own exception: " + pageErr);
            var frames = LynSourceMap.MappedFrames(pageErr!);
            AssertTrue(frames.Any(f => f.IsLynSource && f.File.EndsWith("boom.lyncs", StringComparison.Ordinal) && f.Line == 3),
                "no boom.lyncs:3 frame: " + string.Join(" | ", frames.Select(f => f.File + ":" + f.Line)));
            AssertContains(LynSourceMap.Location(pageErr!) ?? "", "boom.lyncs:3");

            Exception? rpcErr = null;
            try { app.Project.ServerRegistry.InvokeRpc("explode", new List<object?> { 1 }, null, "127.0.0.1", null); }
            catch (Exception ex) { rpcErr = ex; }
            AssertTrue(rpcErr is InvalidOperationException, "the function's own exception: " + rpcErr);
            AssertContains(LynSourceMap.Location(rpcErr!) ?? "", "fail.lyncs:3");
        });

        Test("DC-19 a compile error inside JSX names its own line, not the line of return (", () =>
        {
            string dir = Project("ui/pages/index.lyncs", """
                public LynNode Home() {
                    var nothing = "x";
                    return (
                        <div>
                            <p>a</p>
                            <p>b {nothing}</p>
                            {nothing == null && <i>x</i>}
                            <p>c</p>
                        </div>
                    );
                }
                """);
            using var proj = new LynProject(LynConfig.Load(dir));
            var res = proj.CheckAll();
            AssertFalse(res.Ok);
            var d = res.Diagnostics[0];
            AssertEqual(7, Convert.ToInt32(d["line"]), LynJson.Stringify(d));
            AssertTrue(Convert.ToInt32(d["col"]) < 80, "column " + d["col"]);
            AssertContains((string)d["message"]!, "CS0019");
            // Lines after the JSX still map as before
            string dir2 = Project("ui/pages/index.lyncs", "public LynNode Home() {\n    var a = 1;\n    return (\n        <div>\n            <p>{a}</p>\n        </div>\n    );\n}\npublic int f() {\n    int x = \"no\";\n    return x;\n}\n");
            using var proj2 = new LynProject(LynConfig.Load(dir2));
            var res2 = proj2.CheckAll();
            AssertEqual(10, Convert.ToInt32(res2.Diagnostics[0]["line"]), LynJson.Stringify(res2.Diagnostics[0]));
        });

        Test("DC-20 call() status is the call's phase on the server too (\"idle\" before it runs)", () =>
        {
            var app = LynApp.FromDir(Project("ui/pages/index.lyncs", """
                public LynNode Home() {
                    var c = call("/api/x", dict("lazy", true));
                    return (<div><p class="st">{c.status}</p><button onClick={() => c.run()}>go</button></div>);
                }
                """));
            AssertContains(new LynAppTester(app).Get("/").Body, ">idle<");
        });

        Test("DC-21 lyncs serve runs the project's startup class, and a page reads the request it answers", () =>
        {
            string dir = Project(
                "src/LynStartup.cs", """
                    using Lyn.Http;
                    public static class LynStartup
                    {
                        public static int Runs;
                        public static void Configure(LynApp app)
                        {
                            Runs++;
                            app.Use((req, next) => next(req).WithHeader("X-Started", "yes"));
                        }
                    }
                    """,
                "ui/pages/index.lyncs", "public LynNode Home(LynRequest req, string q = \"\") {\n    return (<p id=\"ssr\">cookie={req.Cookie(\"wiz\")} q={q} path={req.Path}</p>);\n}\n");
            var app = LynApp.FromDir(dir);
            AssertTrue(app.RunStartup(), "the startup class wasn't found");
            var res = app.Handle(new LynRequest("GET", "/", "q=1", H("Cookie", "wiz=abc")));
            AssertEqual("yes", res.Header("X-Started"));
            AssertContains(res.Body(), "cookie=abc q=1 path=/");

            // Named in lyn.json; a name that matches nothing is an error, not a silent no-op
            File.WriteAllText(Path.Combine(dir, "lyn.json"), "{\"bootstrap\":\"Missing\"}");
            var named = LynApp.FromDir(dir);
            AssertThrows<InvalidOperationException>(() => named.RunStartup());
            // No startup class at all: nothing to run
            AssertFalse(LynApp.FromDir(Project("ui/pages/index.lyncs", "public LynNode Home() => <p>x</p>;\n")).RunStartup());
            // The request is never sent to the browser as a prop
            var island = LynApp.FromDir(Project("ui/pages/index.lyncs",
                "public LynNode Home(LynRequest req) {\n    var n = state(0);\n    return (<button onClick={() => { n = n + 1; }}>{n} {req.Path}</button>);\n}\n"));
            var got = new LynAppTester(island).Get("/");
            string html = got.Body;
            string shown = Regex.Replace(html, "<!--.*?-->", "");
            int body = Math.Max(0, html.IndexOf("<body", StringComparison.Ordinal));
            AssertEqual(200, got.Status, html[body..]);
            AssertContains(shown, ">0 /</button>", html[body..]);
            AssertNotContains(html, "\"req\"");
        });
    }

    // ---------------------------------------------------------------------------------------------------------------

    private static string Js(string source, IReadOnlySet<string>? serverFns = null)
    {
        var cf = FileCompiler.CompileSource(source, "/tmp/x/ui/pages/index.lyncs", null, serverFns);
        return string.Join("\n", cf.JsComponents.Values);
    }

    private static void CompilerTests()
    {
        Test("DC-02/DC-03/DC-04 loops, typed locals and locals named like the runtime's parameters run in the browser", () =>
        {
            const string Page = """
                public LynNode Home() {
                    var total = state(0);
                    var label = state("");
                    return (<div>
                        <button class="go" onClick={() => {
                            int t = 0;
                            for (int i = 0; i < 4; i++) { t += i; }
                            int k = 0;
                            while (k < 3) { int sq = k * k; t += sq; k++; }
                            var s = "s"; var p = "p"; var e = "e"; string el = "l";
                            foreach (var w in list("x", "y")) { if (w == "y") continue; label = s + p + e + el + w; }
                            total = t;
                        }}>go</button>
                        <span class="t">{total}</span><span class="l">{label}</span>
                    </div>);
                }
                """;
            string js = Js(Page);
            AssertNotContains(js, "int i");
            AssertNotContains(js, "int sq");
            if (!HasNode()) return;
            var app = LynApp.FromDir(Project("ui/pages/index.lyncs", Page));
            InBrowser(Map("/", PageOf(app, "/")), """
                $('.go').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual($('.t').textContent, '11');
                assert.strictEqual($('.l').textContent, 'spelx');
                """);
        });

        Test("DC-07 a handler calls a public server function of another .lyncs file as an RPC", () =>
        {
            const string Page = """
                public LynNode Home() {
                    var msg = state("");
                    return (<div><button class="go" onClick={() => { msg = sharedHello("x"); }}>go</button><p class="m">{msg}</p></div>);
                }
                """;
            string js = Js(Page, new HashSet<string> { "sharedHello" });
            AssertContains(js, "__lyn.callServer(\"sharedHello\"");
            // A name that is no server function anywhere is a compile error (not a ReferenceError when clicked)
            var err = AssertThrows<LynErrors.CompileError>(() => Js(Page, new HashSet<string>()));
            AssertContains(err.Message, "sharedHello");
            AssertEqual(3, err.Line);
            // lyncs check sees the project's functions
            string dir = Project("ui/pages/index.lyncs", Page, "ui/api/shared.lyncs", "public string sharedHello(string n) => \"hello \" + n;\n");
            using (var proj = new LynProject(LynConfig.Load(dir)))
                AssertTrue(proj.CheckAll().Ok, "check failed");
            if (!HasNode()) return;
            var app = LynApp.FromDir(dir);
            InBrowser(Map("/", PageOf(app, "/"), "/_lyn/rpc", JsonPage("{\"ok\":true,\"result\":\"hello x\"}")), """
                $('.go').dispatchEvent({ type: 'click' });
                await settle(30);
                assert.strictEqual($('.m').textContent, 'hello x');
                """);
        });

        Test("Browser code the compiler can't translate is a compile error with its line, never emitted as is", () =>
        {
            foreach (var (code, word) in new[]
            {
                ("lock (this) { n = 1; }", "lock"),
                ("var q = from x in list(1) select x;", "from"),
                ("var o = new { A = 1 };", "new"),
                ("n = typeof(int).Name.Length;", "typeof"),
                ("goto done;", "goto"),
            })
            {
                string src = "public LynNode Home() {\n    var n = state(0);\n    return (<button onClick={() => {\n        " + code + "\n    }}>{n}</button>);\n}\n";
                var err = AssertThrows<LynErrors.CompileError>(() => Js(src), code);
                AssertEqual(4, err.Line, code + ": " + err);
            }
        });

        Test("DC-17 a string literal's .Length is its UTF-16 length in the browser too", () =>
        {
            string js = Js("public LynNode Home() {\n    var n = state(0);\n    return (<button onClick={() => { n = \"\\uD83D\\uDE00\".Length; }}>{n}</button>);\n}\n");
            AssertContains(js, "__pe.cs.size(");
        });
    }

    // ---------------------------------------------------------------------------------------------------------------

    private const string Api = """
        [Route("/api/json", "POST")]
        public object jsonEndpoint(LynRequest req) => dict("echo", req.JsonMap());

        [Route("/api/csv", "POST")]
        public object csv(string text) => dict("n", text.Length);

        [Route("/api/qs")]
        public object qs(List<string> tag, LynRequest req) => dict("tag", tag, "all", req.QueryAll("n"));

        public string parseCsv(string text) => text.ToUpper();
        public string? maybe(string? text) => text;
        public object money(decimal m) => str(m);
        public object echo(object? v) => dict("v", v);
        public int items(List<Dict> rows) => rows.Count;
        public int nums(List<int> xs) => xs.Count;
        public void fail() => throw new LynErrors.ValidationError(new Dictionary<string, string> { ["e"] = "bad" });

        [RateLimit(Max = 1, Per = 60)]
        public int limited() => 1;

        public LynNode ApiCallers() => <button onClick={() => { parseCsv("a"); maybe(null); money(1); echo(1); items(list()); nums(list()); fail(); limited(); }}>x</button>;
        """;

    private static void HttpTests()
    {
        var app = LynApp.FromDir(Project("ui/pages/index.lyncs", "public LynNode Home() => <p>hi</p>;\n", "ui/api/api.lyncs", Api));

        Test("DC-08 a [Route] body that isn't valid JSON, is too deep or isn't an object is a 400, not an empty map", () =>
        {
            string deep = new string('[', 64) + new string(']', 64);
            foreach (string body in new[] { "{\"text\": ", "{\"text\":\"a\",}", "{'text':'a'}", "[1,2]", "{\"text\":\"a\"} trailing",
                "{\"a\":" + deep + "}", "{\"a\":1e999}" })
            {
                var res = Send(app, "POST", "/api/json", body);
                AssertEqual(400, res.Status, body + " -> " + res.Body());
                var json = LynJson.ParseObject(res.Body());
                AssertEqual(false, json["ok"]);
                AssertTrue(json["error"] is string { Length: > 0 }, res.Body());
            }
            AssertContains(Send(app, "POST", "/api/json", "{\"a\":" + deep + "}").Body(), "deeper than 64");
            AssertContains(Send(app, "POST", "/api/json", "{\"text\": ").Body(), "Invalid JSON body");
            // Named parameters: the endpoint doesn't run with null for a field of a body it couldn't read
            AssertEqual(400, Send(app, "POST", "/api/csv", "{\"text\":\"a,b\",\"junk\":" + deep + "}").Status);
            // Still read: a BOM, 63 levels, a lone surrogate (U+FFFD), an empty body, a form
            string ok63 = "{\"a\":" + new string('[', 62) + new string(']', 62) + "}";
            AssertEqual(200, Send(app, "POST", "/api/json", ok63).Status);
            var bom = Send(app, "POST", "/api/json", "﻿{\"text\":\"bom\"}");
            AssertEqual(200, bom.Status, bom.Body());
            AssertContains(bom.Body(), "\"text\":\"bom\"");
            var lone = Send(app, "POST", "/api/json", "{\"text\":\"a\\ud800b\"}");
            AssertEqual(200, lone.Status, lone.Body());
            AssertContains(lone.Body(), "a�b");
            AssertEqual(200, Send(app, "POST", "/api/json", "").Status);
            AssertEqual(200, Send(app, "POST", "/api/csv", "text=a", "application/x-www-form-urlencoded").Status);
        });

        Test("DC-09 RPC says what is wrong with a body it can't read (depth, JSON), not that the envelope is wrong", () =>
        {
            string deep = new string('[', 70) + new string(']', 70);
            var res = Send(app, "POST", "/_lyn/rpc", "{\"fn\":\"echo\",\"args\":[" + deep + "]}");
            AssertEqual(400, res.Status);
            AssertContains(res.Body(), "deeper than 64");
            var bad = Send(app, "POST", "/_lyn/rpc", "{\"fn\":\"echo\",");
            AssertEqual(400, bad.Status);
            AssertContains(bad.Body(), "Invalid JSON body");
            var lone = Send(app, "POST", "/_lyn/rpc", "{\"fn\":\"echo\",\"args\":[\"a\\ud800b\"]}");
            AssertEqual(200, lone.Status, lone.Body());
            AssertContains(lone.Body(), "a�b");
        });

        Test("DC-10 a decimal parameter takes a JSON number as written, not the double nearest to it", () =>
        {
            foreach (var (arg, want) in new[] { ("1.10", "1.10"), ("0.1", "0.1"), ("19.95", "19.95"), ("0.3", "0.3"), ("\"1.10\"", "1.10"), ("7", "7"), ("1e2", "100") })
            {
                var res = Send(app, "POST", "/_lyn/rpc", "{\"fn\":\"money\",\"args\":[" + arg + "]}");
                AssertEqual(200, res.Status, res.Body());
                AssertEqual(want, LynJson.ParseObject(res.Body())["result"], arg);
            }
        });

        Test("DC-11 a missing or null argument for a non-nullable string is a 400; string? takes null", () =>
        {
            foreach (string args in new[] { "[]", "[null]" })
            {
                var res = Send(app, "POST", "/_lyn/rpc", "{\"fn\":\"parseCsv\",\"args\":" + args + "}");
                AssertEqual(400, res.Status, args + " -> " + res.Body());
                AssertContains(res.Body(), "text");
            }
            AssertEqual(400, Send(app, "POST", "/api/csv", "{}").Status);
            var ok = Send(app, "POST", "/_lyn/rpc", "{\"fn\":\"maybe\",\"args\":[null]}");
            AssertEqual(200, ok.Status, ok.Body());
            AssertEqual(200, Send(app, "POST", "/_lyn/rpc", "{\"fn\":\"maybe\",\"args\":[]}").Status);
        });

        Test("DC-12 \"args\" that isn't a list is a 400, alone and in a batch", () =>
        {
            var res = Send(app, "POST", "/_lyn/rpc", "{\"fn\":\"echo\",\"args\":{\"v\":1}}");
            AssertEqual(400, res.Status, res.Body());
            AssertContains(res.Body(), "args must be a list");
            var batch = Send(app, "POST", "/_lyn/rpc", "{\"batch\":[{\"fn\":\"echo\",\"args\":{\"v\":1}},{\"fn\":\"echo\",\"args\":[2]}]}");
            AssertEqual(200, batch.Status);
            var results = (List<object?>)LynJson.ParseObject(batch.Body())["results"]!;
            AssertEqual(false, ((Dictionary<string, object?>)results[0]!)["ok"]);
            AssertEqual(true, ((Dictionary<string, object?>)results[1]!)["ok"]);
        });

        Test("DC-13 repeated query keys: req.QueryAll and List<T> parameters take every value; errors name no CLR type", () =>
        {
            var res = app.Handle(new LynRequest("GET", "/api/qs", "tag=a&tag=b&tag=c&n=1&n=2"));
            AssertEqual(200, res.Status, res.Body());
            var json = LynJson.ParseObject(res.Body());
            AssertEqual("[\"a\",\"b\",\"c\"]", LynJson.Stringify(json["tag"]));
            AssertEqual("[\"1\",\"2\"]", LynJson.Stringify(json["all"]));
            var one = LynJson.ParseObject(app.Handle(new LynRequest("GET", "/api/qs", "tag=x")).Body());
            AssertEqual("[\"x\"]", LynJson.Stringify(one["tag"]));
            var bad = Send(app, "POST", "/_lyn/rpc", "{\"fn\":\"nums\",\"args\":[\"x\"]}");
            AssertEqual(400, bad.Status);
            AssertNotContains(bad.Body(), "`1");
            AssertNotContains(bad.Body(), "System.");
            var bad2 = Send(app, "POST", "/_lyn/rpc", "{\"fn\":\"nums\",\"args\":[[1,\"x\"]]}");
            AssertEqual(400, bad2.Status);
            AssertNotContains(bad2.Body(), "Int32");
        });

        Test("DC-23 an RPC 422 body is { ok, error, errors } as documented", () =>
        {
            var res = Send(app, "POST", "/_lyn/rpc", "{\"fn\":\"fail\",\"args\":[]}");
            AssertEqual(422, res.Status);
            var json = LynJson.ParseObject(res.Body());
            AssertEqual("ok,error,errors", string.Join(",", json.Keys));
        });

        Test("DC-24 an RPC [RateLimit] 429 says when to retry", () =>
        {
            AssertEqual(200, Send(app, "POST", "/_lyn/rpc", "{\"fn\":\"limited\",\"args\":[]}").Status);
            var res = Send(app, "POST", "/_lyn/rpc", "{\"fn\":\"limited\",\"args\":[]}");
            AssertEqual(429, res.Status);
            AssertTrue(int.TryParse(res.Header("Retry-After"), out int secs) && secs is > 0 and <= 60, "Retry-After: " + res.Header("Retry-After"));
        });

        Test("DC-25 a [Route] path with a method it doesn't take is a JSON 405 with Allow", () =>
        {
            var res = app.Handle(new LynRequest("GET", "/api/csv"));
            AssertEqual(405, res.Status, res.Body());
            AssertEqual("POST", res.Header("Allow"));
            AssertEqual(false, LynJson.ParseObject(res.Body())["ok"]);
            AssertEqual(404, app.Handle(new LynRequest("GET", "/api/nothing-here")).Status);
        });

        Test("DC-26 a null element of a List<Dict> or List<int> is a 400", () =>
        {
            foreach (string body in new[] { "{\"fn\":\"items\",\"args\":[[null]]}", "{\"fn\":\"items\",\"args\":[[{\"a\":1},null]]}", "{\"fn\":\"nums\",\"args\":[[1,null]]}" })
            {
                var res = Send(app, "POST", "/_lyn/rpc", body);
                AssertEqual(400, res.Status, body + " -> " + res.Body());
            }
            AssertEqual(200, Send(app, "POST", "/_lyn/rpc", "{\"fn\":\"items\",\"args\":[[{\"a\":1}]]}").Status);
        });
    }

    // ---------------------------------------------------------------------------------------------------------------

    private static void SharedRuntimeTests()
    {
        Test("DC-20 call() keeps the HTTP status (code) and what a failed response said (errorData)", () =>
        {
            if (!HasNode()) return;
            var app = LynApp.FromDir(Project(
                "ui/pages/index.lyncs", """
                    public LynNode Home() {
                        var c = call("/api/ok", dict("lazy", true));
                        var s = call(() => save(), dict("lazy", true));
                        return (<div><p class="code">{c.code}</p><p class="st">{c.status}</p><p class="ed">{c.errorData == null ? "none" : str(c.errorData)}</p>
                            <p class="scode">{s.code}</p><p class="sdata">{s.data}</p><p class="sed">{s.errorData == null ? "none" : str(s.errorData)}</p>
                            <button class="ok" onClick={() => c.run("/api/ok")}>ok</button>
                            <button class="bad" onClick={() => c.run("/api/bad")}>bad</button>
                            <button class="save" onClick={() => s.run()}>save</button></div>);
                    }
                    public string save() => "saved";
                    """));
            string body = Regex.Replace(new LynAppTester(app).Get("/").Body, "<!--.*?-->", "");
            // Before a call has run, on the server as in the browser
            AssertContains(body, "<p class=\"code\">0</p>");
            AssertContains(body, "<p class=\"ed\">none</p>");
            InBrowser(Map("/", PageOf(app, "/"),
                "/api/ok", JsonPage("{\"id\":7}", 201),
                "/api/bad", JsonPage("{\"ok\":false,\"error\":\"Invalid\",\"errors\":{\"name\":\"required\"}}", 422)), """
                const text = (sel) => $(sel).textContent;
                // The server function's answers: one that fails with its data, then one that works
                const realFetch = window.fetch;
                let rpc = { status: 409, body: { ok: false, error: 'Taken', data: { field: 'name' } } };
                window.fetch = async (url, opts) => !String(url).includes('/_lyn/rpc') ? realFetch(url, opts)
                  : { ok: rpc.status < 300, status: rpc.status, headers: { get: () => 'application/json' }, text: async () => JSON.stringify(rpc.body), json: async () => rpc.body };
                $('.save').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual(text('.scode'), '409', 'a server function that failed: its HTTP status');
                assert.strictEqual(text('.sed'), '{"field":"name"}');
                assert.strictEqual(text('.code'), '0', 'no response yet');
                $('.ok').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual(text('.code'), '201');
                assert.strictEqual(text('.st'), 'success');
                assert.strictEqual(text('.ed'), 'none');
                $('.bad').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual(text('.code'), '422');
                assert.strictEqual(text('.st'), 'error');
                assert.strictEqual(text('.ed'), '{"errors":{"name":"required"}}');
                $('.ok').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual(text('.code'), '201');
                assert.strictEqual(text('.ed'), 'none', 'a new call starts without the last one\'s error data');
                rpc = { status: 200, body: { ok: true, result: 'saved' } };
                $('.save').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual(text('.scode'), '200', 'a callback that resolved to a value: 200');
                assert.strictEqual(text('.sdata'), 'saved', "the callback's value is the call's data");
                assert.strictEqual(text('.sed'), 'none');
                assert.ok(logged.some((l) => l.includes('Invalid')) && logged.some((l) => l.includes('Taken')), logged.join('\n'));
                logged.length = 0;
                """);
        });

        string[] twoIslands = { "ui/pages/index.lyncs", "public LynNode Home() => <div><Ca /><Cb /></div>;\n", "ui/components/Ca.lyncs", """
            public LynNode Ca() {
                var n = state(0);
                var items = state(list("p", "q"));
                return (<section><button class="a" onClick={() => { n = n + 1; items = concat(items, list("r")); }}>{n}</button>
                    <ul class="x">{map(items, it => <li>{it}</li>)}</ul><ul class="y">{map(items, it => <li>{it}</li>)}</ul></section>);
            }
            """, "ui/components/Cb.lyncs", """
            public LynNode Cb() {
                var m = state(0);
                return (<button class="b" onClick={() => { m = m + 1; }}>{m}</button>);
            }
            """ };

        Test("Island isolation: a component whose code throws while it registers or hydrates leaves the others working", () =>
        {
            if (!HasNode()) return;
            var app = LynApp.FromDir(Project(twoIslands));
            var page = PageOf(app, "/");
            string body = (string)page["body"]!;
            AssertContains(body, "__lyn.guard(\"Ca\", () => {");
            AssertTrue(body.IndexOf("__lyn.guard(\"Ca\"", StringComparison.Ordinal) < body.IndexOf("__lyn.guard(\"Cb\"", StringComparison.Ordinal), "Ca comes first");
            const string bScenario = """
                $('.b').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual($('.b').textContent, '1', 'the other island works');
                $('.a').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual($('.a').textContent, '0', 'the broken island stays as the server rendered it');
                """;
            // Its code throws while it registers: reported, and the components after it register
            page["body"] = body.Replace("__lyn.guard(\"Ca\", () => {\n", "__lyn.guard(\"Ca\", () => {\nnoSuchFunction();\n");
            InBrowser(Map("/", page), bScenario + """
                assert.deepStrictEqual(errors.map((e) => [e.component, e.where]), [['Ca', 'registering']]);
                logged.length = 0;
                """);
            // Its hydration throws: reported as hydrating that component
            page["body"] = body.Replace("__lyn.guard(\"Ca\", () => {\n", """
                __lyn.guard("Ca", () => {
                const reg = __lyn.register; __lyn.register = (n, d) => { __lyn.register = reg; reg(n, Object.defineProperty(d, 'context', { get() { throw new Error('boom'); } })); };

                """);
            InBrowser(Map("/", page), bScenario + """
                assert.deepStrictEqual(errors.map((e) => [e.component, e.where]), [['Ca', 'hydrating']]);
                // A runtime module that fails to load is reported, and left out
                __lyn.extend('broken', () => { throw new Error('no module'); });
                assert.strictEqual(errors[1].where, 'loading the "broken" runtime module');
                logged.length = 0;
                """);
        });

        Test("Island isolation: a block that fails to update leaves the island's other blocks updating", () =>
        {
            if (!HasNode()) return;
            var app = LynApp.FromDir(Project(twoIslands));
            InBrowser(Map("/", PageOf(app, "/")), """
                const x = $('.x');
                x.insertBefore = () => { throw new Error('the list x refuses rows'); };
                $('.a').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual($('.a').textContent, '1');
                assert.deepStrictEqual($('.y').querySelectorAll('li').map((li) => li.textContent), ['p', 'q', 'r'], 'the next block updated');
                assert.strictEqual(errors.length, 1, JSON.stringify(errors.map((e) => e.where)));
                assert.strictEqual(errors[0].component, 'Ca');
                assert.ok(/^updating block /.test(errors[0].where), errors[0].where);
                $('.b').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual($('.b').textContent, '1');
                logged.length = 0;
                """);
        });

        Test("<textarea value={...}>: the server writes the value as its text, and the browser keeps it and what was typed before its scripts ran", () =>
        {
            var app = LynApp.FromDir(Project("ui/pages/index.lyncs", """
                public LynNode Home() {
                    var t = state("saved </textarea><i> & \"text\"");
                    var lines = state("\nsecond");
                    var none = state(null);
                    var no = state(false);
                    var n = state(0);
                    var open = state(true);
                    var rows = state(list(dict("id", 1, "n", "one"), dict("id", 2, "n", "two")));
                    return (<form>
                        <textarea class="plain" value={t}></textarea>
                        <p>{open ? <b>{n}<textarea class="value" value={t} onInput={e => { t = e.target.value; }}></textarea></b> : <i>closed</i>}</p>
                        <p>{open ? <b>{n}<textarea class="lines" value={lines}></textarea><textarea class="none" value={none}></textarea><textarea class="no" value={no}></textarea></b> : null}</p>
                        <p>{open ? <b>{n}<textarea class="child">{t}</textarea><textarea class="both" value={t}>child {n}</textarea><textarea class="fixed" value="as it is"></textarea></b> : null}</p>
                        <div>{map(rows, r => <p key={get(r, "id")}><textarea class={"row" + str(get(r, "id"))} value={get(r, "n")}></textarea></p>)}</div>
                    </form>);
                }
                """, "ui/pages/still.lyncs", """
                public LynNode Still() {
                    string t = "\n<b>";
                    return (<form><textarea name="a" value={t}></textarea><textarea name="b" value="fixed" rows={3}></textarea><textarea name="c" value={null}>child</textarea><textarea name="d" value></textarea><textarea name="e" value={3 > 2}></textarea><textarea name="f" value={3 > 4}></textarea><input value={"x"} /></form>);
                }
                """));
            // A page without any script: the text is all that shows the value
            AssertContains((string)PageOf(app, "/still")["body"]!, "<form><textarea name=\"a\">\n\n&lt;b&gt;</textarea><textarea name=\"b\" rows=\"3\">fixed</textarea>"
                + "<textarea name=\"c\"></textarea><textarea name=\"d\"></textarea><textarea name=\"e\">1</textarea><textarea name=\"f\"></textarea><input value=\"x\"></form>");

            if (!HasNode()) return;
            const string names = """
                const area = (name) => $('textarea[class="' + name + '"]');
                const names = ['plain', 'value', 'lines', 'none', 'no', 'child', 'both', 'fixed', 'row1', 'row2'];
                const values = () => names.map((name) => area(name).value);
                const S = $$('[data-pe-comp]').map((el) => el.__peState).find(Boolean);
                """;
            var pages = Map("/", PageOf(app, "/"));
            InBrowser(pages, names + """
                const t = 'saved </textarea><i> & "text"';
                const served = [t, t, '\nsecond', '', '', t, t, 'as it is', 'one', 'two'];
                const field = area('value');
                assert.deepStrictEqual(values(), served, 'hydrated');
                assert.strictEqual(field.dirty, false, 'nothing set the value: a form can still reset it');
                S.n = 1;
                await settle();
                assert.deepStrictEqual(values(), served, 'rendered again');
                assert.strictEqual(area('value'), field, 'the same element');
                S.t = 'new';
                S.lines = null;
                S.none = 'x';
                await settle();
                assert.deepStrictEqual(values(), ['new', 'new', '', 'x', '', 'new', 'new', 'as it is', 'one', 'two'], 'changed');
                assert.strictEqual(field.defaultValue, 'new', 'what a reset brings back, as with an <input>');
                S.open = false;
                await settle();
                S.open = true;
                await settle();
                assert.deepStrictEqual([area('value').value, area('both').value, area('both').textContent], ['new', 'new', ''], 'made in the browser');
                """);
            InBrowser(pages, names + """
                assert.deepStrictEqual(values(), names.map(() => 'typed'), 'kept');
                const field = area('value');
                field.value = 'typed on';
                field.dispatchEvent({ type: 'input' });
                await settle();
                assert.strictEqual(S.t, 'typed on');
                assert.deepStrictEqual([field.value, area('both').value], ['typed on', 'typed on']);
                """, before: "for (const area of $$('textarea')) area.value = 'typed';");
        });

        Test("<select value={...}>: the server marks the option of that value, on a page without scripts and in a block", () =>
        {
            const string options = """
                <option value="a">A</option><option value="b" selected>B</option><option value="x &gt; &quot;y&quot;">C</option><option value="1">One</option>
                """;
            var app = LynApp.FromDir(Project("ui/pages/still.lyncs", """
                public LynNode Still() {
                    string b = "b"; string odd = "x > \"y\""; string text = "Two words"; int one = 1; bool yes = true; string? none = null;
                    var many = new List<string> { "a", "b" };
                    var few = new List<string>();
                    var rows = new List<string> { "north", "south" };
                    return (<form>
                        <select id="fixed" value="b"><option value="a">A</option><option value="b">B</option><option value="b">again</option></select>
                        <select id="text" value={text}><option>One</option><option>Two
                            words</option></select>
                        <select id="other" value={"a"}>OPTIONS</select>
                        <select id="odd" value={odd}>OPTIONS</select>
                        <select id="one" value={one}>OPTIONS</select>
                        <select id="yes" value={yes}>OPTIONS</select>
                        <select id="none" value={none}><option value="">Choose</option><option value="b" selected>B</option></select>
                        <select id="nothing" value={"zz"}>OPTIONS</select>
                        <select id="many" multiple value={many}>OPTIONS</select>
                        <select id="few" multiple value={few}>OPTIONS</select>
                        <select id="groups" value={"south"}>{rows.Select(r => <optgroup label={r}><option value={r}>{r}</option></optgroup>)}</select>
                        <select id="own"><option value="a">A</option><option value="b" selected>B</option></select>
                    </form>);
                }
                """.Replace("OPTIONS", options.Trim()), "ui/pages/index.lyncs", """
                public LynNode Home() {
                    string pick = state("b"); bool open = state(true); int n = state(0);
                    return (<form>
                        <select id="plain" value={pick}><option value="a">A</option><option value="b">B</option></select>
                        <p>{open ? <b>{n}<select id="block" value={pick} onChange={e => { pick = e.target.value; }}><option value="a">A</option><option value="b">B</option></select></b> : null}</p>
                    </form>);
                }
                """));
            string body = (string)PageOf(app, "/still")["body"]!;
            string Marked(string html, string id)
            {
                string select = System.Text.RegularExpressions.Regex.Match(html, $"<select[^>]* id=\"{id}\"[^>]*>(.*?)</select>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
                AssertTrue(select != "" && !select[..select.IndexOf('>')].Contains(" value="), id + ": a select has no value attribute: " + select);
                return string.Join("|", System.Text.RegularExpressions.Regex.Matches(select, "<option([^>]*) selected>([^<]*)").Select(m => m.Groups[2].Value.Contains("words") ? "words" : m.Groups[2].Value));
            }
            foreach (var (id, wanted) in new[] { ("fixed", "B"), ("text", "words"), ("other", "A"), ("odd", "C"), ("one", "One"), ("yes", "One"), ("none", "Choose"),
                ("nothing", ""), ("many", "A|B"), ("few", ""), ("groups", "south"), ("own", "B") })
                AssertEqual(wanted, Marked(body, id), id);
            string home = (string)PageOf(app, "/")["body"]!;
            AssertEqual("B B", Marked(home, "plain") + " " + Marked(home, "block"), "with state");
        });

        Test("A focused keyed row keeps its focus when it moves (template rows and element rows)", () =>
        {
            if (!HasNode()) return;
            var app = LynApp.FromDir(Project("ui/pages/index.lyncs", """
                public LynNode Home() {
                    var rows = state(list(dict("id", 1, "n", "a"), dict("id", 2, "n", "b"), dict("id", 3, "n", "c"), dict("id", 4, "n", "d")));
                    var on = state(true);
                    return (<div>
                        <ul class="tl">{map(rows, r => <li key={get(r, "id")}><input value={get(r, "n")} /></li>)}</ul>
                        <div class="vn">{on ? <ol><input class="head" />{map(rows, r => <li key={get(r, "id")}><input value={get(r, "n")} /></li>)}</ol> : null}</div>
                    </div>);
                }
                """));
            InBrowser(Map("/", PageOf(app, "/")), """
                const S = $$('[data-pe-comp]').map((el) => el.__peState).find(Boolean);
                const R = (...ids) => ids.map((id) => ({ id, n: 'abcd'[id - 1] }));
                const value = (el) => el.value !== undefined ? el.value : el.getAttribute('value');
                const tl = () => $('.tl').querySelectorAll('input');
                const vn = () => $('.vn').querySelector('ol').children.slice(1).map((li) => li.querySelector('input'));
                for (const [rows, why] of [[R(4, 3, 2, 1), 'reversed'], [R(3, 2, 1, 4), 'moved up'], [R(2, 1, 4, 3), 'rotated']]) {
                  for (const [inputs, which] of [[tl, 'template rows'], [vn, 'element rows']]) {
                    const before = inputs().find((el) => value(el) === 'c');
                    before.focus();
                    S.rows = rows;
                    await settle();
                    assert.deepStrictEqual(inputs().map(value), rows.map((r) => r.n), which + ' ' + why);
                    assert.ok(inputs().includes(before), which + ': the row keeps its element');
                    assert.strictEqual(document.activeElement, before, which + ': the focused row keeps the focus when ' + why);
                    S.rows = R(1, 2, 3, 4);
                    await settle();
                  }
                }
                // A focused row that goes away gives the focus to no other row
                tl()[2].focus();
                S.rows = R(1, 2, 4);
                await settle();
                assert.ok(!tl().includes(document.activeElement), 'no other row takes the focus');
                assert.deepStrictEqual(errors, []);
                """);
        });

        // Three islands; their code in one <script data-lyn-components> each (as a debugging server writes it), and
        // the second's throws outside its __lyn.guard(), where the guard can't catch it
        string[] threeIslands = { "lyn.json", "{\"navigation\":\"spa\"}",
            "ui/pages/index.lyncs", "public LynNode Home() => <div><Ca /><Cb /><Cc /></div>;\n",
            "ui/pages/a.lyncs", "public LynNode A() => <h1>Page A</h1>;\n",
            "ui/components/Ca.lyncs", "public LynNode Ca() {\n    var n = state(0);\n    return (<button class=\"a\" onClick={() => { n = n + 1; }}>{n}</button>);\n}\n",
            "ui/components/Cb.lyncs", "public LynNode Cb() {\n    var n = state(0);\n    return (<button class=\"b\" onClick={() => { n = n + 1; }}>{n}</button>);\n}\n",
            "ui/components/Cc.lyncs", "public LynNode Cc() {\n    var n = state(0);\n    return (<button class=\"c\" onClick={() => { n = n + 1; }}>{n}</button>);\n}\n" };
        static string BreakSecondScript(string body)
        {
            var m = Regex.Match(body, "<script data-lyn-components>\n(.*?)\n</script>\n", RegexOptions.Singleline);
            AssertTrue(m.Success, "the page has its components' script");
            string[] parts = Regex.Split(m.Groups[1].Value, "(?=__lyn\\.guard\\()");
            AssertEqual(4, parts.Length, "the runtime's part, then one per component");
            AssertTrue(parts[2].StartsWith("__lyn.guard(\"Cb\"", StringComparison.Ordinal), parts[2]);
            var scripts = new StringBuilder();
            foreach (string code in new[] { parts[0] + parts[1], "throw new Error('Cb is broken');\n" + parts[2], parts[3] })
                scripts.Append("<script data-lyn-components>\n").Append(code).Append("\n</script>\n");
            return body.Remove(m.Index, m.Length).Insert(m.Index, scripts.ToString());
        }
        const string othersWork = """
            for (const cls of ['a', 'c']) {
              $('.' + cls).dispatchEvent({ type: 'click' });
              await settle(20);
              assert.strictEqual($('.' + cls).textContent, '1', 'island ' + cls + ' got its code');
            }
            """;

        Test("Island isolation: a component script that throws during SPA navigation leaves the scripts after it running", () =>
        {
            if (!HasNode()) return;
            var app = LynApp.FromDir(Project(threeIslands));
            var home = PageOf(app, "/");
            home["body"] = BreakSecondScript((string)home["body"]!);
            string navigate = """
                await __lyn.navigate('/');
                await settle(30);
                assert.strictEqual(location.pathname, '/');
                assert.deepStrictEqual(b.fullLoads, [], 'swapped in place');
                """ + othersWork + """
                $('.b').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual($('.b').textContent, '0', 'the broken one stays as the server rendered it');
                assert.deepStrictEqual(errors.map((e) => [e.component, e.where, e.error.message]), [['Cb', 'navigating', 'Cb is broken']], 'reported once');
                logged.length = 0;
                """;
            // The harness runs a fetched page's scripts with lyn.evalScript
            InBrowser(Map("/a", PageOf(app, "/a"), "/", home), navigate, "/a");
            // A browser runs an added <script>, and gives its error to the window's "error" event, not to the code that added it
            InBrowser(Map("/a", PageOf(app, "/a"), "/", home), """
                __lyn.evalScript = null;
                const uncaught = [];
                const body = document.body;
                const append = body.appendChild;
                body.appendChild = function (node) {
                  const added = append.call(this, node);
                  if (node.tagName === 'SCRIPT') {
                    try {
                      (0, eval)(node.textContent);
                    } catch (error) {
                      const event = { type: 'error', error, message: error.message, defaultPrevented: false, preventDefault() { this.defaultPrevented = true; } };
                      window.dispatchEvent(event);
                      if (!event.defaultPrevented) uncaught.push(error);
                    }
                  }
                  return added;
                };
                """ + navigate + """
                assert.deepStrictEqual(uncaught, [], 'not also an uncaught error');
                assert.ok(!$$('script').some((s) => s.textContent.includes('Cb is broken')), 'the added scripts are gone');
                """, "/a");
        });

        Test("Island isolation: a component script that throws during a hot reload leaves the scripts after it running", () =>
        {
            if (!HasNode()) return;
            var app = LynApp.FromDir(Project(threeIslands));
            var home = PageOf(app, "/");
            var broken = PageOf(app, "/");
            string body = BreakSecondScript((string)broken["body"]!);
            AssertContains(body, "<meta name=\"lyn-hmr\" content=\"/_lyn/hmr\" />", "the page a dev server renders starts hot reload");
            broken["body"] = body;
            InBrowser(Map("/", home, "/edited", broken), """
                // The fingerprint the dev server answers with, and the page it renders once a file changed
                let fingerprint = { code: '1', css: 'a' };
                let edited = false;
                const realFetch = window.fetch;
                window.fetch = async (url, opts) => {
                  const path = new URL(url, location.href).pathname;
                  if (path === '/_lyn/hmr') return { ok: true, status: 200, headers: { get: () => 'application/json' }, json: async () => fingerprint };
                  return realFetch(edited && path === '/' ? '/edited' : url, opts);
                };
                __lyn.hmrPoll = true;
                __lyn.hmrInterval = 1e9;
                (0, eval)(fs.readFileSync(dist + '/hmr.js', 'utf8')); // reads the page's lyn-hmr tag
                await settle(20);
                $('.c').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual($('.c').textContent, '1');
                fingerprint = { code: '2', css: 'a' };
                edited = true;
                assert.strictEqual(await __lyn.hmrCheck(), 'code', 'hot reloaded');
                await settle(20);
                assert.strictEqual($('.c').textContent, '1', 'its state is kept');
                $('.a').dispatchEvent({ type: 'click' });
                $('.c').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual($('.a').textContent, '1', 'the island before it hydrated');
                assert.strictEqual($('.c').textContent, '2', 'the island after it hydrated');
                assert.deepStrictEqual(errors.map((e) => [e.component, e.where, e.error.message]), [['Cb', 'hot reload', 'Cb is broken']], 'reported once');
                logged.length = 0;
                """);
        });

        Test("__pe.h never makes a <script> or <base>, nor an element for what isn't a tag name; each is reported once", () =>
        {
            if (!HasNode()) return;
            var app = LynApp.FromDir(Project("ui/pages/index.lyncs", """
                public LynNode Home() {
                    var items = state(list("x"));
                    return (<ul class="list">{map(items, it => <li>{it}</li>)}</ul>);
                }
                """));
            var page = PageOf(app, "/");
            string body = (string)page["body"]!;
            AssertContains(body, "/_lyn/assets/blocks.js?v=");
            // An island whose blocks take their tag names from its state, as code that calls __pe.h itself could
            page["body"] = body.Replace("</body>", "<div data-pe-id=\"pe-port\" data-pe-comp=\"Port\">"
                + "<!--pe:b:0--><p>hi</p><!--/pe:b:0--><!--pe:b:1--><b>before</b><p>hi</p><i>after</i><!--/pe:b:1-->"
                + "<!--pe:b:2--><!--/pe:b:2--><svg><!--pe:b:3--><circle></circle><!--/pe:b:3--></svg></div>"
                + "<script type=\"application/json\" data-pe-state=\"pe-port\">{\"state\":{\"tag\":\"p\",\"text\":\"hi\",\"on\":false,\"svgTag\":\"circle\"},\"props\":{}}</script></body>");
            InBrowser(Map("/", page), """
                // Every element the runtime makes, by tag name
                const made = [];
                const createElement = document.createElement;
                const createElementNS = document.createElementNS;
                document.createElement = (t) => { made.push(String(t).toLowerCase()); return createElement(t); };
                document.createElementNS = (ns, t) => { made.push(String(t).toLowerCase()); return createElementNS(ns, t); };
                const tpl = JSON.stringify({ tree: ['div', {}, ['SCRIPT', {}, 'window.ran = true'], ['b', {}, 0]], parts: [[[1, 0], 2, null]] });
                window.__lyn.register('Port', {
                  blocks: {
                    0: (s) => __pe.h(s.tag, null, s.text),
                    1: (s) => __pe.frag(__pe.h('b', null, 'before'), __pe.h(s.tag, null, s.text), __pe.h('i', null, 'after')),
                    2: (s) => (s.on ? __pe.t(tpl, null, [s.text]) : null),
                    3: (s) => __pe.h(s.svgTag, { r: '1' }, s.text),
                  },
                });
                const island = $('[data-pe-comp="Port"]');
                const P = island.__peState;
                const reports = () => errors.map((e) => e.component + ': ' + e.where);
                const tags = (node = island) => node.childNodes.filter((n) => n.nodeType === 1)
                  .flatMap((el) => [el.tagName.toLowerCase(), ...tags(el)]);
                assert.ok(P, 'the island hydrated');
                assert.deepStrictEqual(tags(), ['p', 'b', 'p', 'i', 'svg', 'circle']);

                P.tag = 'script';
                P.text = 'window.ran = true';
                await settle();
                assert.deepStrictEqual(tags(), ['b', 'i', 'svg', 'circle'], 'a <script> from data renders nothing; what is around it stays');
                assert.deepStrictEqual(reports(), ['Port: rendering <script>'], 'reported once');
                for (const tag of ['SCRIPT', 'ScRiPt']) {
                  P.tag = tag;
                  P.text = 'window.ran = "' + tag + '"';
                  await settle();
                  assert.deepStrictEqual(tags(), ['b', 'i', 'svg', 'circle'], 'in any case');
                }
                assert.strictEqual(errors.length, 1, 'still reported once');

                P.tag = 'base';
                P.text = '';
                await settle();
                assert.deepStrictEqual(tags(), ['b', 'i', 'svg', 'circle'], 'nor a <base>');
                P.tag = '#node';
                await settle();
                P.tag = 42;
                await settle();
                assert.deepStrictEqual(tags(), ['b', 'i', 'svg', 'circle'], 'nor what is not a tag name');

                // In an <svg>, where a script is an SVG element that runs as well
                P.svgTag = 'script';
                await settle();
                P.svgTag = 'svg:script';
                await settle();
                assert.deepStrictEqual(tags(), ['b', 'i', 'svg']);

                // A template that holds one: it keeps its shape, with an inert <template> where the script was
                P.on = true;
                P.text = 'hole';
                await settle();
                const div = island.querySelector('div');
                assert.deepStrictEqual(div.childNodes.map((n) => n.tagName.toLowerCase()), ['template', 'b']);
                assert.strictEqual(div.querySelector('b').textContent, 'hole', "the template's values still go where they belong");

                // The island goes on working, and so does the page's own
                P.tag = 'p';
                P.text = 'back';
                P.svgTag = 'circle';
                await settle();
                assert.deepStrictEqual(tags(), ['p', 'b', 'p', 'i', 'div', 'template', 'b', 'svg', 'circle']);
                assert.strictEqual(island.querySelector('p').textContent, 'back');
                assert.ok(!made.includes('script') && !made.includes('base') && !made.includes('svg:script'), 'no such element was ever made: ' + made.join(','));
                assert.strictEqual(window.ran, undefined);
                assert.deepStrictEqual(reports(), [
                  'Port: rendering <script>', 'Port: rendering <base>', 'Port: rendering <#node>', 'Port: rendering <42>', 'Port: rendering <svg:script>',
                ], 'each refused name once (any case)');
                assert.ok(/could run data as code/.test(errors[0].error.message));
                assert.ok(/not a tag name/.test(errors[2].error.message));
                $('.list').closest('[data-pe-comp]').__peState.items = ['x', 'y'];
                await settle();
                assert.deepStrictEqual($('.list').querySelectorAll('li').map((li) => li.textContent), ['x', 'y']);
                logged.length = 0;
                """);
        });
    }

    private static void BrowserTests()
    {
        Test("DC-05/DC-06 SPA navigation brings the runtime modules the new page needs; Page.path follows in a layout", () =>
        {
            if (!HasNode()) return;
            string dir = Project(
                "lyn.json", "{\"navigation\":\"spa\"}",
                "ui/pages/layout.lyncs", """
                    public LynNode Layout(LynNode children) {
                        var o = state(0);
                        return (<div><nav><span data-path="1">{Page.path}</span><a data-nav="a" href="/a" class={eq(Page.path, "/a") ? "active" : ""}>A</a>
                            <button class="lay" onClick={() => { o = o + 1; }}>{o}</button></nav><main>{children}</main></div>);
                    }
                    """,
                "ui/pages/a.lyncs", "public LynNode A() => <h1>Page A <a class=\"tob\" href=\"/b\">to B</a></h1>;\n",
                "ui/pages/b.lyncs", """
                    public LynNode B() {
                        var items = state(list("x", "y"));
                        return (<section><ul>{map(items, it => <li>{it}</li>)}</ul>
                            <button class="add" onClick={() => { items = concat(items, list("z")); }}>add</button></section>);
                    }
                    """);
            var app = LynApp.FromDir(dir);
            var a = PageOf(app, "/a");
            var bPage = PageOf(app, "/b");
            AssertNotContains((string)a["body"]!, "blocks.js");
            // B's modules are files of their own, which a browser caches; navigation loads them (nav.js loadScripts)
            AssertContains((string)bPage["body"]!, "<script src=\"/_lyn/assets/blocks.js?v=");
            AssertNotContains((string)bPage["body"]!, "__lyn.extend(");
            InBrowser(Map("/a", a, "/b", bPage), """
                assert.strictEqual($('span[data-path]').textContent, '/a');
                assert.strictEqual($('a[data-nav]').getAttribute('class'), 'active');
                await __lyn.navigate('/b');
                await settle(30);
                assert.strictEqual(location.pathname, '/b');
                assert.strictEqual($('span[data-path]').textContent, '/b', 'Page.path in the layout');
                assert.strictEqual($('a[data-nav]').getAttribute('class') || '', '', 'the active class');
                $('.add').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual($$('li').length, 3, 'the island of B did not hydrate');
                assert.ok(loadedScripts.some((src) => src.includes('/_lyn/assets/blocks.js?v=')), 'navigation loaded blocks.js: ' + loadedScripts);
                assert.ok(!loadedScripts.some((src) => /\/(lyn|nav)\.js/.test(src)), 'the files the page has are not loaded again');
                """, "/a");
        });

        Test("DC-14 hydration keeps the server's text and attributes until state changes", () =>
        {
            if (!HasNode()) return;
            var app = LynApp.FromDir(Project("ui/pages/index.lyncs", """
                public LynNode Home() {
                    var half = state(7);
                    var avg = half / 2;
                    var res = dict("intdiv", half / 2, "big", str(1e17 + half - 7));
                    return (<div><td class="cli" title={avg}>{avg}</td>
                        <ul>{map(keys(res), k => <li class={k} data-v={get(res, k)}>{get(res, k)}</li>)}</ul>
                        <button class="set" onClick={() => { half = 9; }}>set</button></div>);
                }
                """));
            var page = PageOf(app, "/");
            string ssr = Regex.Replace((string)page["body"]!, "<!--.*?-->", "");
            AssertContains(ssr, ">3</td>");
            AssertContains(ssr, ">1E+17</li>");
            // An int division is 3 on the server and 3.5 in the browser, and the browser writes 1e17 as an int:
            // documented differences, which must not show before anything changed
            InBrowser(Map("/", page), """
                assert.strictEqual($('.cli').textContent, '3', 'hydration rewrote the server text');
                assert.strictEqual($('.cli').getAttribute('title'), '3', 'hydration rewrote the server attribute');
                assert.strictEqual($('li.intdiv').textContent, '3', 'hydration rewrote the text of a block');
                assert.strictEqual($('li.big').textContent, '1E+17');
                assert.strictEqual($('li.big').getAttribute('data-v'), '1E+17');
                $('.set').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual($('.cli').textContent, '4.5');
                assert.strictEqual($('li.intdiv').textContent, '4.5');
                assert.strictEqual($('li.big').textContent, '100000000000000020');
                """);
        });

        Test("DC-15 a double renders in the browser as .NET writes it (shortest round trip)", () =>
        {
            if (!HasNode()) return;
            var app = LynApp.FromDir(Project("ui/pages/index.lyncs", """
                public LynNode Home() {
                    var x = state(0.5);
                    return (<div><p class="x" data-x={x}>{x}</p>
                        <button class="third" onClick={() => { x = 1.0 / 3.0; }}>a</button>
                        <button class="nine" onClick={() => { x = 4.8999999999999995; }}>b</button>
                        <button class="big" onClick={() => { x = 1e21; }}>c</button>
                        <button class="tiny" onClick={() => { x = 1.5e-7; }}>d</button></div>);
                }
                """));
            InBrowser(Map("/", PageOf(app, "/")), """
                const want = { third: '0.3333333333333333', nine: '4.8999999999999995', big: '1E+21', tiny: '1.5E-07' };
                for (const [cls, text] of Object.entries(want)) {
                  $('.' + cls).dispatchEvent({ type: 'click' });
                  await settle(20);
                  assert.strictEqual($('.x').textContent, text, cls);
                  assert.strictEqual($('.x').getAttribute('data-x'), text, cls + ' attribute');
                }
                """);
        });
    }

    // ---------------------------------------------------------------------------------------------------------------

    private static void DocExampleTests()
    {
        Test("docs/browser-stdlib.md: the statements example runs in the browser", () =>
        {
            string code = DocSnippet("browser-stdlib.md", "// Statements in a handler");
            var app = LynApp.FromDir(Project("ui/pages/index.lyncs", code));
            var page = PageOf(app, "/");
            if (!HasNode()) return;
            InBrowser(Map("/", page), """
                $('button').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.strictEqual($('button').textContent, '9 3.00');
                """);
        });

        Test("DC-22 docs/components.md: nested data in JSX compiles, renders and hydrates", () =>
        {
            string code = DocSnippet("components.md", "// ui/components/OrderCard.lyncs");
            var app = LynApp.FromDir(Project(
                "ui/components/OrderCard.lyncs", code,
                "ui/pages/index.lyncs", "public LynNode Home() => <main><OrderCard order={dict(\"title\", \"Tea\", \"tags\", list(\"gift\", \"urgent\"))} /></main>;\n"));
            var page = PageOf(app, "/");
            string html = Regex.Replace((string)page["body"]!, "<!--.*?-->", "");
            AssertContains(html, "<li>gift</li>");
            AssertContains(html, "<strong>Urgent</strong>");
            AssertContains(html, "0 in the cart, 0 picked");
            if (!HasNode()) return;
            InBrowser(Map("/", page), """
                $('button').dispatchEvent({ type: 'click' });
                await settle(20);
                assert.ok($('p').textContent.includes('0 in the cart, 1 picked'), $('p').textContent);
                assert.strictEqual($$('li').length, 2);
                """);
        });

        Test("DC-21 docs/auth-and-middleware.md: the LynStartup example signs Ada in under serve's startup", () =>
        {
            string code = DocSnippet("auth-and-middleware.md", "// app/LynStartup.cs");
            var app = LynApp.FromDir(Project("app/LynStartup.cs", code, "ui/pages/index.lyncs", "public LynNode Home() => <p>hi</p>;\n"));
            AssertTrue(app.RunStartup());
            var user = Lyn.Auth.LynAuth.Attempt("ada@example.com", "secret123", identifierCol: "email");
            AssertTrue(user is not null, "the user registered at startup can't sign in");
        });

        Test("DC-21 docs/pages.md: a page reads its request", () =>
        {
            string code = DocSnippet("pages.md", "// ui/pages/welcome.lyncs");
            var app = LynApp.FromDir(Project("ui/pages/welcome.lyncs", code));
            var res = app.Handle(new LynRequest("GET", "/welcome", "", H("Cookie", "theme=dark")));
            AssertEqual(200, res.Status, res.Body());
            AssertContains(res.Body(), "<p class=\"dark\">Signed in as a guest</p>");
        });

        Test("DC-13 docs/endpoints.md: the repeated query key example", () =>
        {
            string code = DocSnippet("endpoints.md", "// ui/api/search.lyncs");
            var app = LynApp.FromDir(Project("ui/pages/index.lyncs", "public LynNode Home() => <p>hi</p>;\n", "ui/api/search.lyncs", code));
            var res = app.Handle(new LynRequest("GET", "/api/search", "tag=a&tag=b&q=lyn"));
            AssertEqual(200, res.Status, res.Body());
            var json = LynJson.ParseObject(res.Body());
            AssertEqual("[\"a\",\"b\"]", LynJson.Stringify(json["tags"]));
            AssertEqual("[\"a\",\"b\"]", LynJson.Stringify(json["all"]));
            AssertEqual("lyn", json["q"]);
        });
    }
}
