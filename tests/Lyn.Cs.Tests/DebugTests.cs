using System.Diagnostics;
using System.Reflection.Metadata;
using System.Text;
using System.Text.RegularExpressions;
using Lyn.Cli;
using Lyn.Compiler;
using Lyn.Http;
using Lyn.Json;
using Lyn.Runtime;
using static Lyn.Cs.Tests.HardeningRound2Tests;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// Debug in VS Code (docs/studio-lsp-testing.md): source maps for event handlers, #line for server code, lyncs serve
/// --reuse and the .vscode files of lyncs new.
/// </summary>
public static class DebugTests
{
    // Every `n = <number>` in browser code gives its own line
    private const string Source = """
        private string hidden(string a) {
            string t = "HIDDEN" + a
                + "x";
            if (a == "boom") throw new InvalidOperationException("line 4");
            return t;
        }

        public LynNode Home(string q = "") {
            int n = state(0);
            string note = "SERVERONLY" + hidden(q);
            string level = state("low");
            if (n > 2) {
                level = "high";
            }
            return (
                <div title={level}>
                    <button onClick={e => {
                        // COMMENT
                        if (n > 1)
                            n = 20;
                        else if (n == 1) n = 21;
                        else {
                            n = 23;
                        }
                        switch (n) {
                            case 1:
                                n = 27;
                                break;
                            default: n = 29; break;
                        }
                        foreach (var i in new[] { 1, 2 })
                            n = 32;
                        Action f = () => {
                            n = 34;
                        };
                        void g(int k) {
                            n = 37;
                        }
                        f(); g(2);
                    }}>{n}</button>
                    <button onClick={() => n = 41}
                        onInput={ev => {
                            n = 43;
                        }}>{n}</button>
                    {n > 0 ? <b onClick={() => { n = 45; }}>{n}</b> : null}
                </div>
            );
        }

        """;

    private static FileCompiler.CompiledFile Debug(string source, string file)
    {
        var cf = FileCompiler.CompileSource(source, file);
        FileCompiler.AddSourceMaps(cf);
        return cf;
    }

    private static Dictionary<string, object?> MapOf(string js)
    {
        var m = Regex.Match(js, "\n//# sourceMappingURL=data:application/json;charset=utf-8;base64,([A-Za-z0-9+/=]+)\n\\z");
        AssertTrue(m.Success, "no source map at the end of: " + js);
        return (Dictionary<string, object?>)LynJson.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(m.Groups[1].Value)))!;
    }

    /// <summary>Source line to the generated lines that map to it, both from 1.</summary>
    private static SortedDictionary<int, List<int>> Lines(string js)
    {
        var lines = new SortedDictionary<int, List<int>>();
        int gen = 0, src = 0;
        foreach (string line in ((string)MapOf(js)["mappings"]!).Split(';'))
        {
            gen++;
            if (line.Length == 0) continue;
            var f = Vlq(line);
            AssertTrue(f.Count == 4 && f[0] == 0 && f[1] == 0 && f[3] == 0, "one place per line: " + line);
            src += f[2];
            if (!lines.TryGetValue(src + 1, out var at)) lines[src + 1] = at = new();
            at.Add(gen);
        }
        return lines;
    }

    private static List<int> Vlq(string s)
    {
        var outList = new List<int>();
        int shift = 0, v = 0;
        foreach (char c in s)
        {
            int d = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/".IndexOf(c);
            v |= (d & 31) << shift;
            shift += 5;
            if ((d & 32) != 0) continue;
            outList.Add((v & 1) == 1 ? -(v >> 1) : v >> 1);
            shift = v = 0;
        }
        return outList;
    }

    public static void Run()
    {
        Suite("Debugging: source maps of event handlers", SourceMaps);
        Suite("Debugging: server code", ServerCode);
        Suite("Debugging: lyncs serve --reuse, and the .vscode files of lyncs new", Cli);
    }

    private static void SourceMaps()
    {
        Test("each statement of a handler has a line of its own, which maps to its source line", () =>
        {
            var cf = Debug(Source, "/app/ui/li st[id].lyncs");
            AssertEqual(FileCompiler.CompileSource(Source, "/app/ui/li st[id].lyncs").JsComponents["Home"], cf.JsComponents["Home"], "production code is the same");
            AssertNotContains(cf.JsComponents["Home"], "sourceMappingURL");
            string js = cf.DebugJs["Home"];
            AssertContains(js, "\n//# sourceURL=lyn:///li_st[id].lyncs.Home.js\n");
            var at = Lines(js);
            string[] gen = js.Split('\n');
            foreach (int line in new[] { 20, 21, 23, 27, 29, 32, 34, 37, 41, 43, 45 })
            {
                AssertTrue(at.TryGetValue(line, out var g) && Regex.IsMatch(gen[g[0] - 1], $@"^ ?(return )?s\.n = {line};"), $"line {line}: " + (g is null ? "not mapped" : gen[g[0] - 1]));
            }
            AssertEqual("19,20,21,23,25,27,28,29,31,32,33,34,36,37,39,41,43,45", string.Join(",", at.Keys));
            foreach (int g in at.Values.SelectMany(x => x))
                foreach (string load in new[] { "register(", "texts:", "attrs:", "blocks:", "event:", "__pe.h(", "guard(" })
                    AssertNotContains(gen[g - 1], load, "runs at page load too: " + gen[g - 1]);
            AssertEqual(cf.JsComponents["Home"].Replace("\n", "").Replace(" ", ""),
                js[..js.IndexOf("//# sourceURL", StringComparison.Ordinal)].Replace("\n", "").Replace(" ", ""), "the same code");
        });

        Test("the map names the file on disk, and has the handlers' code only", () =>
        {
            var map = MapOf(Debug(Source, "/app/ui/li st[id].lyncs").DebugJs["Home"]);
            AssertEqual("file:///app/ui/li%20st%5Bid%5D.lyncs", ((List<object?>)map["sources"]!)[0]);
            string content = (string)((List<object?>)map["sourcesContent"]!)[0]!;
            string[] shown = content.Split('\n'), src = Source.Split('\n');
            AssertEqual(src.Length, shown.Length);
            AssertEqual(src[19], shown[19]);
            AssertEqual(src[42], shown[42]);
            foreach (string s in new[] { "HIDDEN", "SERVERONLY", "COMMENT", "hidden", "level" }) AssertNotContains(content, s);
        });

        Test("every component of the examples that has handlers has a map", () =>
        {
            int n = 0;
            foreach (string f in Directory.EnumerateFiles(Path.Combine(DocChallengeTests.RepoRoot()!, "examples"), "*.lyncs", SearchOption.AllDirectories))
            {
                var fns = FileCompiler.ProjectServerFunctionsAround(f);
                var cf = FileCompiler.CompileFile(f, null, fns);
                FileCompiler.AddSourceMaps(cf, fns);
                foreach (var (name, js) in cf.JsComponents)
                {
                    if (!js.Contains("(s, p, e) =>", StringComparison.Ordinal)) continue;
                    n++;
                    AssertTrue(cf.DebugJs.ContainsKey(name), $"{f}: <{name}> has no source map");
                }
            }
            AssertTrue(n > 20, "components with handlers: " + n);
        });

        Test("only the dev server sends them, and only to a browser on this computer", () =>
        {
            string dir = NewApp(Source);
            var dev = LynApp.FromDir(dir);
            LynResponse Get(LynApp app, string path, params (string, string)[] headers)
            {
                var req = new LynRequest("GET", path, "");
                req.RemoteAddr = "127.0.0.1";
                foreach (var (k, v) in headers) req.Headers[k] = v;
                return app.Handle(req);
            }
            string page = Get(dev, "/").Body();
            AssertContains(page, "sourceMappingURL=");
            AssertContains(page, "<script data-lyn-components>__lyn.guard(\"Home\"", "the map's first line is the script's");
            AssertEqual(LynProject.ProjectId(dir), Get(dev, "/_lyn/hmr").Headers.GetValueOrDefault("X-Lyn-Project"));
            AssertNotContains(LynProject.ProjectId(dir), "/");
            foreach (var res in new[] { Get(dev, "/", ("x-forwarded-for", "8.8.8.8")), Get(dev, "/", ("host", "evil.example")) })
            {
                AssertNotContains(res.Body(), "sourceMappingURL=");
                AssertContains(res.Body(), "__lyn.register(\"Home\"");
            }
            AssertFalse(Get(dev, "/_lyn/hmr", ("x-forwarded-for", "8.8.8.8")).Headers.ContainsKey("X-Lyn-Project"));
            var cfg = LynConfig.Load(dir);
            cfg.Dev = false;
            var prod = new LynApp(cfg);
            AssertNotContains(Get(prod, "/").Body(), "sourceMappingURL=");
            AssertFalse(Get(prod, "/_lyn/hmr").Headers.ContainsKey("X-Lyn-Project"));
        });

        Test("the code with a map runs", () =>
        {
            var req = new LynRequest("GET", "/", "") { RemoteAddr = "127.0.0.1" };
            var page = LynApp.FromDir(NewApp(Source)).Handle(req).Body();
            if (!HasNode()) return;
            string js = Regex.Match(page, "<script data-lyn-components>(__lyn\\.guard.*?)</script>", RegexOptions.Singleline).Groups[1].Value;
            AssertContains(js, "sourceMappingURL=");
            string file = Path.Combine(MakeTempDir("lyncs_map_"), "t.cjs");
            File.WriteAllText(file, "let def; const __lyn = { guard: (n, f) => f(), register: (n, d) => { def = d; } };\nconst __pe = { cs: { truthy: Boolean, eq: (a, b) => a === b, ne: (a, b) => a !== b, each: (x) => x } };\n"
                + js + "\nconst s = { n: 0 };\ndef.events[0].fn(s, {}, {});\nif (s.n !== 37) throw new Error('n is ' + s.n);\ndef.events[1].fn(s, {}, {});\nif (s.n !== 41) throw new Error('n is ' + s.n);\n");
            var psi = new ProcessStartInfo("node") { RedirectStandardError = true, RedirectStandardOutput = true };
            psi.ArgumentList.Add(file);
            var run = Lyn.Util.ChildProcess.Run(psi, null, TimeSpan.FromSeconds(30));
            AssertEqual(0, run.ExitCode, run.Stderr);
        });
    }

    private static void ServerCode()
    {
        Test("with a debugger, the debug information names the .lyncs file and its lines", () =>
        {
            string file = "/app/ui/home.lyncs";
            string raw = Source.Replace("string note = \"SERVERONLY\"", "string note = @\"two\nlines\" + \"SERVERONLY\"");
            var cf = FileCompiler.CompileSource(raw, file, "F_x");
            cf.AddLineDirectives();
            var built = RoslynCompiler.Compile("LynDebugTest", new[] { ("F_x.cs", cf.CSharpCode) }, new(StringComparer.Ordinal) { ["F_x"] = cf }, true);
            using var provider = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(built.PdbBytes!));
            var pdb = provider.GetMetadataReader();
            var lines = new SortedSet<int>();
            foreach (var h in pdb.MethodDebugInformation)
                foreach (var p in pdb.GetMethodDebugInformation(h).GetSequencePoints())
                    if (!p.IsHidden && pdb.GetString(pdb.GetDocument(p.Document).Name) == file) lines.Add(p.StartLine);
            // (the body's lines from 11 on are one further down, after the string on two lines)
            foreach (int line in new[] { 2, 4, 5, 9, 10, 12, 13, 14, 16 })
                AssertTrue(lines.Contains(line), $"no place to stop on line {line}: {string.Join(",", lines)}");
            foreach (int line in new[] { 3, 6, 1 + raw.Split('\n').Length })
                AssertFalse(lines.Contains(line), $"line {line} has no code: {string.Join(",", lines)}");
            built.LoadContext.Unload();
        });

        Test("a project built for a debugger: stack traces and compile errors keep their lines", () =>
        {
            LynProject.BuildForDebugger = true;
            try
            {
                var project = LynApp.FromDir(NewApp(Source)).Project;
                Exception? err = null;
                try { project.RenderFragment("Home", new() { ["q"] = "boom" }); }
                catch (Exception e) { err = e; }
                AssertContains(LynSourceMap.Location(err!) ?? "", "index.lyncs:4");
                var frames = new StackTrace(err!, true).GetFrames().Select(f => Path.GetFileName(f.GetFileName()) + ":" + f.GetFileLineNumber()).ToList();
                AssertTrue(frames.Contains("index.lyncs:4") && frames.Contains("index.lyncs:10"), "what a debugger sees: " + string.Join(" ", frames));
                var bad = AssertThrows<LynErrors.CompileError>(() => LynApp.FromDir(NewApp(Source.Replace("return t;", "return missing_thing;"))));
                AssertEqual(5, bad.Line, bad.Message);
            }
            finally { LynProject.BuildForDebugger = false; }
            AssertNotContains(FileCompiler.CompileSource(Source, "a.lyncs").CSharpCode, "#line");
        });
    }

    private static (int Code, string Out) Lyncs(params string[] args)
    {
        var o = new StringWriter();
        int code = LynCli.Run(args, o, o);
        return (code, o.ToString());
    }

    private static Dictionary<string, object?> Map(object? o) => (Dictionary<string, object?>)o!;

    private static void Cli()
    {
        Test("lyncs new writes launch.json, tasks.json and settings.json, which fit together and lyncs serve", () =>
        {
            string dir = Path.Combine(MakeTempDir("lyncs_vs_"), "app");
            AssertEqual(0, Lyncs("new", dir).Code);
            string Text(string f) => File.ReadAllText(Path.Combine(dir, ".vscode", f));
            AssertEqual(true, Map(LynJson.Parse(Text("settings.json")))["debug.allowBreakpointsEverywhere"]);
            var tasks = ((List<object?>)Map(LynJson.Parse(Text("tasks.json")))["tasks"]!).Select(Map).ToDictionary(t => (string)t["label"]!);
            var configs = ((List<object?>)Map(LynJson.Parse(Text("launch.json")))["configurations"]!).Select(Map).ToDictionary(c => (string)c["name"]!);
            AssertEqual("Lyn: full stack (server + browser)|Lyn: server only|Lyn: browser only|Lyn: browser for full stack", string.Join("|", configs.Keys));
            foreach (var c in configs.Values)
            {
                if (c.TryGetValue("preLaunchTask", out var t)) AssertTrue(tasks.ContainsKey((string)t!), "task " + t);
                if (c.TryGetValue("serverReadyAction", out var r)) AssertTrue(configs.ContainsKey((string)Map(r)["name"]!), "configuration of " + c["name"]);
                if ((string)c["type"]! == "coreclr") AssertTrue(File.Exists(Path.Combine(Path.GetDirectoryName((string)c["program"]!)!, "Lyn.Cs.dll")) && ((string)c["program"]!).EndsWith("lyncs.dll", StringComparison.Ordinal), "program: " + c["program"]);
            }
            AssertEqual("http://127.0.0.1:8085", configs["Lyn: browser only"]["url"]);
            AssertEqual("http://127.0.0.1:8090", configs["Lyn: browser for full stack"]["url"]);
            AssertEqual("serve --port 8090", string.Join(" ", (List<object?>)configs["Lyn: server only"]["args"]!));
            AssertEqual("lyncs serve --reuse", tasks["lyncs serve"]["command"]);
            var ready = new Regex((string)Map(Map(tasks["lyncs serve"]["problemMatcher"])["background"])["endsPattern"]!);
            var opened = new Regex((string)Map(configs["Lyn: full stack (server + browser)"]["serverReadyAction"])["pattern"]!);

            // The files of docs/studio-lsp-testing.md are these
            string docs = File.ReadAllText(Path.Combine(DocChallengeTests.RepoRoot()!, "docs", "studio-lsp-testing.md")).Replace("\r\n", "\n");
            string program = LynJson.Quote((string)configs["Lyn: server only"]["program"]!);
            foreach (string f in new[] { "launch.json", "tasks.json", "settings.json" })
                AssertContains(docs, "```json\n" + Text(f).Replace("\r\n", "\n").Replace(program, "\"/path/to/lyncs.dll\"").Trim() + "\n```", f + " in the docs");

            // A file that is there stays
            File.WriteAllText(Path.Combine(dir, ".vscode", "launch.json"), "{}");
            AssertContains(Lyncs("new", dir).Out, "Kept existing");
            AssertEqual("{}", Text("launch.json"));

            // Real output: serve and --reuse end the wait, a taken port doesn't
            using (var other = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
            {
                other.Start();
                string taken = ((System.Net.IPEndPoint)other.LocalEndpoint).Port.ToString();
                var r = Lyncs("serve", dir, "--port", taken);
                AssertEqual(1, r.Code);
                AssertContains(r.Out, $"127.0.0.1:{taken} is already in use by another server: stop it, or choose another port with --port");
                AssertFalse(ready.IsMatch(r.Out), r.Out);
            }
            using var first = Process.Start(Serve(dir))!;
            try
            {
                string head = first.StandardOutput.ReadLine() ?? "", app = first.StandardOutput.ReadLine() ?? "";
                AssertTrue(ready.IsMatch(head), "what serve prints first: " + head);
                var url = opened.Match(app);
                AssertTrue(url.Success, "then: " + app);
                string port = new Uri(url.Groups[1].Value).Port.ToString();
                var again = Lyncs("serve", dir, "--reuse", "--port", port);
                AssertEqual(0, again.Code, again.Out);
                AssertTrue(ready.IsMatch(again.Out) && again.Out.Contains("already running at http://127.0.0.1:" + port), again.Out);
                AssertEqual(1, Lyncs("serve", dir, "--port", port).Code);
                string stranger = Path.Combine(MakeTempDir("lyncs_vs2_"), "app");
                Lyncs("new", stranger);
                var no = Lyncs("serve", stranger, "--reuse", "--port", port);
                AssertEqual(1, no.Code);
                AssertContains(no.Out, "already in use by another server");
            }
            finally { Lyn.Util.ChildProcess.Kill(first); }
        });
    }

    /// <summary>lyncs serve --reuse on a free port, as the task runs it.</summary>
    private static ProcessStartInfo Serve(string dir)
    {
        using var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        int port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true };
        foreach (string a in new[] { Path.Combine(AppContext.BaseDirectory, "lyncs.dll"), "serve", dir, "--reuse", "--port", port.ToString() }) psi.ArgumentList.Add(a);
        return psi;
    }
}
