using System.Diagnostics;
using System.Net;
using System.Text;
using Lyn;
using Lyn.Json;
using Lyn.Studio;
using Lyn.Ui;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.TestRunner;
using Answer = Lyn.Ui.RemoteRegistry.Answer;

namespace Lyn.Cs.Tests;

/// <summary>The registry of online components (what is read, refused and recorded) and the process their demos run in.</summary>
public static class OnlineComponentTests
{
    private const string Sha = "0123456789abcdef0123456789abcdef01234567", OtherSha = "76543210fedcba9876543210fedcba9876543210";
    private const string CommitOk = "{\"sha\":\"" + Sha + "\"}";
    private const string Card = "public LynNode Card(string title = \"\") { return (<b>{title}</b>); }";

    public static void Run()
    {
        // Under coverage the tests' own copy of the library writes a file when it ends, which a demo's process may not
        foreach (string build in new[] { "Debug", "Release" })
        {
            string plain = Path.Combine(RepoRoot, "src", "Lyn.Cs", "bin", build, "net11.0", "Lyn.Cs.dll");
            if (AppContext.BaseDirectory.Contains(Path.DirectorySeparatorChar + build + Path.DirectorySeparatorChar) && File.Exists(plain)) RemoteDemo.Framework = plain;
        }
        Suite("Online components: the registry", () =>
        {
            ATest("registry.json: both forms, odd values, unsafe links and paths", Registry);
            ATest("the file tree, when there is no registry.json", Tree);
            ATest("no branch, nothing in it, limited, moved, junk, invalid names", Unreachable);
            ATest("the real GET: retries, redirects, size, no network", Download);
            ATest("one file: GitHub's API when its file server is down, bundles, documents", ReadOne);
            ATest("install: twice at once, one that doesn't build, a changed download, the lock file", Installs);
            ATest("the list is kept five minutes; a broken copy is read again", Kept);
        });
        Suite("Online components: demos run in a process of their own", () =>
        {
            ATest("what a demo may use, and what is refused before any of it is loaded", WhatADemoMayUse);
            ATest("the process shows the page, once", ShowsTheDemoOnce);
            ATest("its environment and folder hold nothing of the app", SeesNothingOfTheApp);
            ATest("it is stopped with what it started: too long, too much, a pipe left open", IsStopped);
            ATest("it says what is wrong", SaysWhatIsWrong);
            ATest("macOS's sandbox reads only its own folder and runs nothing else", MacSandbox);
        });
    }

    private static void ATest(string name, Action body) => Test(name, () =>
    {
        try { body(); }
        finally { RemoteRegistry.SetFetcher(null); Lyn.Testing.LynReset.All(); }
    });

    /// <summary>GitHub with these answers (address ending, answer); 404 for everything else. Returns what is asked.</summary>
    private static List<string> GitHub(params (string End, object Answer)[] known)
    {
        var asked = new List<string>();
        RemoteRegistry.SetFetcher(url =>
        {
            lock (asked) asked.Add(url);
            foreach (var (end, a) in known) if (url.EndsWith(end, StringComparison.Ordinal)) return a as Answer ?? new Answer(200, (string)a);
            return new Answer(404, "404: Not Found");
        });
        return asked;
    }

    private static Dictionary<string, object?> List() => (Dictionary<string, object?>)LynJson.Parse(LynJson.Stringify(RemoteRegistry.List("acme/ui", "main", null, false)))!;

    private static object? Pick(Dictionary<string, object?> list, string name, params string[] keys) => By(list, "items", "name", name) is var i ? keys.Select(k => i[k]).ToList() : null;

    private static void Registry()
    {
        string entries = LynJson.Stringify(Contract.List(
            Map(("file", "components/Layout/Card/component/Card.lyncs")),
            Map(("name", "Pröm</script>\n"), ("version", 2), ("file", "/x/Prom.lyn-ui.json"), ("category", "Çards"), ("author", "me"), ("website", "https://example.com/a?b=c"), ("tags", Contract.List("A", 7, " ")),
                ("image", "x/p.PNG"), ("docs", "x/README.md"), ("demo", "x/not-a-demo.txt"), ("contributor", Map(("name", "Ana"), ("date", "2026-01-02")))),
            Map(("file", "x/Js.lyncs"), ("website", "javascript:alert(1)")), Map(("file", "x/Data.lyncs"), ("website", "data:text/html,x")), Map(("file", "x/Quote.lyncs"), ("website", "https://example.com/\"onclick=\"x")),
            Map(("file", "../../etc/Bad.lyncs")), Map(("file", "x\\Bad.lyncs")), Map(("file", "x/Bad.exe")), Map(("file", 7)), Map(("name", "NoFile")), "text", null, 5));
        foreach (string body in new[] { entries, $"{{\"components\":{entries}}}" })
        {
            GitHub(("/commits/main", CommitOk), ("/registry.json", body));
            var list = List();
            Same(Contract.List("registry.json", Sha, 5), Contract.List(list["source"], list["commit"], Items(list, "items").Count), "entries without a component's path are left out");
            Same(Contract.List("1.0.0", "", "General", "acme", null, "", "lyn", null, null), Pick(list, "Card", "version", "description", "category", "author", "website", "contributedAt", "kind", "demo", "image"), "what isn't said");
            Same(Contract.List("2", "Çards", "Ana", "https://example.com/a?b=c", "2026-01-02", "bundle", "x/Prom.lyn-ui.json", "x/README.md", null, "x/p.PNG", Contract.List("A", "7"), $"https://raw.githubusercontent.com/acme/ui/{Sha}/x/p.PNG"),
                Pick(list, "Pröm</script>\n", "version", "category", "author", "website", "contributedAt", "kind", "file", "docs", "demo", "image", "tags", "imageUrl"), "what is said");
            foreach (string odd in new[] { "Js", "Data", "Quote" }) Same(Contract.List((object?)null), Pick(list, odd, "website"), odd + ": only http and https addresses become links");
            Same(Contract.List("7", "a"), list["tags"], "tags");
        }
        // Values of another type say nothing: the next one that does, or the default, is shown
        GitHub(("/commits/main", CommitOk), ("/registry.json", LynJson.Stringify(Contract.List(Map(("file", "x/Odd.lyncs"), ("name", Contract.List("x")), ("version", Map(("a", 1))), ("description", true), ("category", Contract.List()),
            ("author", Map()), ("website", Contract.List("x")), ("date", Map()), ("tags", Contract.List(Contract.List(), Map(), null, true, "", "real")), ("contributor", Map(("name", Contract.List()), ("website", "https://example.com/"), ("date", false))))))));
        Same(Contract.List("1.0.0", "", "General", "acme", "https://example.com/", "", Contract.List("real")), Pick(List(), "Odd", "version", "description", "category", "author", "website", "contributedAt", "tags"), "odd types");
    }

    private static void Tree()
    {
        string nodes = string.Join(',', new[] { "components/Data-display/Card/component/Card.lyncs", "components/Data-display/Card/demo/Demo.lyncs", "components/Data-display/Card/docs/README.md", "components/Data-display/Card/faq/FAQ.md",
            "components/Data-display/Card/preview/shot.png", "components/Data-display/Card/component/notes.txt", "components/Data-display/Empty/docs/README.md", "Badge/component/Badge.lyn-ui.json", "Loose.lyncs", "my_widgets/Clock.lyncs", "src/Main.cs" }
            .Select(p => $"{{\"type\":\"blob\",\"path\":\"{p}\"}}")) + ",{\"type\":\"tree\",\"path\":\"x.lyncs\"},7,{\"type\":\"blob\"}";
        foreach (object registry in new object[] { new Answer(404, ""), "not json <html>", "{\"components\":\"none\"}", "7" })
        {
            GitHub(("/commits/main", CommitOk), ("/registry.json", registry), ("?recursive=1", $"{{\"tree\":[{nodes}]}}"));
            var list = List();
            Same(Contract.List("github-tree", 4), Contract.List(list["source"], Items(list, "items").Count), "each folder with a component, and loose files");
            const string at = "components/Data-display/Card/";
            Same(Contract.List("Data Display", at + "component/Card.lyncs", at + "demo/Demo.lyncs", at + "docs/README.md", at + "faq/FAQ.md", at + "preview/shot.png", Contract.List("data display", "lyn", "demo", "docs", "faq")),
                Pick(list, "Card", "category", "file", "demo", "docs", "faq", "image", "tags"), "the folders of a component");
            Same(Contract.List("Components", "bundle"), Pick(list, "Badge", "category", "kind"), "without a category");
            Same(Contract.List("General", "My Widgets"), Contract.List(By(list, "items", "name", "Loose")["category"], By(list, "items", "name", "Clock")["category"]), "loose files by their folder");
        }
        GitHub(("/commits/main", CommitOk), ("?recursive=1", "{\"tree\":\"none\"}"));
        Same(true, List()["empty"], "a tree without files");
    }

    private static void Unreachable()
    {
        foreach (int status in new[] { 404, 409, 422 })
        {
            GitHub(("/commits/main", new Answer(status, "{}")));
            Same(Contract.List(true, null), Contract.List(List()["empty"], List()["commit"]), $"no such branch, or an empty repository ({status})");
        }
        foreach (int status in new[] { 404, 409 })
        {
            GitHub(("/commits/main", CommitOk), ("?recursive=1", new Answer(status, "{}")));
            Same(Contract.List(true, Sha), Contract.List(List()["empty"], List()["commit"]), $"nothing in it ({status})");
        }
        const string limited = ": GitHub limits requests, try again later)";
        void Says(string message, Action a) => AssertEqual(message, AssertThrows<Exception>(a).Message);
        foreach (int status in new[] { 403, 429 })
        {
            GitHub(("/commits/main", new Answer(status, "{}")));
            Says($"Could not find the commit of acme/ui@main (HTTP {status}{limited}", () => List());
            GitHub(("/commits/main", CommitOk), ("?recursive=1", new Answer(status, "{}")));
            Says($"Could not read GitHub repository acme/ui (HTTP {status}{limited}", () => List());
            GitHub(("/commits/main", CommitOk), ("/Card.lyncs", new Answer(status, "")));
            Says($"Could not fetch x/Card.lyncs from acme/ui (HTTP {status}{limited}", () => RemoteRegistry.ReadFile("x/Card.lyncs", "acme/ui", "main"));
        }
        foreach (string junk in new[] { "<html>captive portal</html>", "", "null", "[]", "{\"sha\":7}", "{\"sha\":\"main\"}", $"{{\"sha\":\"{Sha}/../../x\"}}" })
        {
            GitHub(("/commits/main", junk));
            Says("Could not find the commit of acme/ui@main (HTTP 200)", () => List());
        }
        GitHub(("/commits/main", new Answer(301, "")));
        Says("acme/ui has moved on GitHub: use its current owner/name", () => List());
        GitHub(("/commits/main", CommitOk), ("?recursive=1", "<html>"));
        Says("Could not read GitHub repository acme/ui (its answer is not JSON)", () => List());
        GitHub(("/commits/main", CommitOk), ("?recursive=1", new Answer(500, "")));
        Says("Could not read GitHub repository acme/ui (HTTP 500)", () => List());
        foreach (string? repo in new[] { "acme", "../ui", "acme/..", "acme/ui/x", "a b/c", "", null, "acme/ui?x" }) Throws("Invalid GitHub repository", () => RemoteRegistry.List(repo, "main", null, false), "repository " + repo);
        foreach (string? branch in new[] { "a..b", "a b", "?", "", null, "x#y" }) Throws("Invalid branch name", () => RemoteRegistry.List("acme/ui", branch, null, false), "branch " + branch);
    }

    private static void Download()
    {
        int calls = 0, busy = 1, port = ProjectLayoutTests.FreePort();
        using var server = new HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{port}/");
        server.Start();
        var loop = new Thread(() =>
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = server.GetContext(); } catch { return; }
                Interlocked.Increment(ref calls);
                string path = c.Request.Url!.AbsolutePath;
                c.Response.StatusCode = path switch { "/busy" when busy-- > 0 => 503, "/down" => 502, "/moved" => 302, "/none" => 404, _ => 200 };
                if (path == "/moved") c.Response.RedirectLocation = "/elsewhere";
                try { c.Response.Close(path == "/large" ? new byte[5 * 1024 * 1024 + 1] : Encoding.UTF8.GetBytes(path), true); } catch { /* the reader stopped */ }
            }
        }) { IsBackground = true };
        loop.Start();
        string at = $"http://127.0.0.1:{port}";
        void Asked(int times, string what) => AssertEqual(times, Interlocked.Exchange(ref calls, 0), what);
        AssertEqual("200 /busy", RemoteRegistry.Download(at + "/busy") is var a ? $"{a.Status} {a.Text}" : "");
        Asked(2, "tried again when the server was busy for a moment");
        AssertEqual(502, RemoteRegistry.Download(at + "/down").Status);
        Asked(3, "three times at most");
        AssertEqual(404, RemoteRegistry.Download(at + "/none").Status);
        Asked(1, "a 404 isn't tried again");
        AssertEqual(302, RemoteRegistry.Download(at + "/moved").Status);
        Asked(1, "redirects aren't followed");
        Throws("/large is larger than 5 MB", () => RemoteRegistry.Download(at + "/large"));
        server.Stop();
        Throws($"Could not reach GitHub (http://127.0.0.1:{port}/x)", () => RemoteRegistry.Download(at + "/x"), "no network");
    }

    private static void ReadOne()
    {
        string api = $"https://api.github.com/repos/acme/ui/contents/x%20y/Card%23.lyncs?ref={Sha}";
        GitHub(("/commits/main", CommitOk), ("/Card%23.lyncs", new Answer(503, "")), (api, LynJson.Stringify(Map(("content", Convert.ToBase64String(Encoding.UTF8.GetBytes(Card), Base64FormattingOptions.InsertLineBreaks))))));
        AssertEqual(Card, RemoteRegistry.ReadFile("x y/Card#.lyncs", "acme/ui", "main").Source, "GitHub's file server is down: its API has the file, with the name encoded");
        foreach (object junk in new object[] { "<html>", "{\"content\":7}", "{\"content\":\"*\"}", "[]", new Answer(500, "") })
        {
            GitHub(("/commits/main", CommitOk), ("/Card.lyncs", new Answer(503, "")), ("?ref=" + Sha, junk));
            Throws("Could not fetch x/Card.lyncs from acme/ui (HTTP 503)", () => RemoteRegistry.ReadFile("x/Card.lyncs", "acme/ui", "main"));
        }
        string bundle = LynJson.Stringify(Map(("schema", UiKit.Schema), ("language", "lyncs"), ("name", "Card"), ("source", Card)));
        GitHub(("/commits/main", CommitOk), ("/Card.lyn-ui.json", bundle), ("/Bad.lyn-ui.json", "{"), ("/README.md", "# Card </script>"));
        var p = RemoteRegistry.ReadFile("x/Card.lyn-ui.json", "acme/ui", "main");
        Same(Contract.List("bundle", Card, "Card"), Contract.List(p.Kind, p.Source, p.Fields!["name"]), "a bundle shows its source");
        p = RemoteRegistry.ReadFile("x/Bad.lyn-ui.json", "acme/ui", "main");
        Same(Contract.List("bundle", "{", null), Contract.List(p.Kind, p.Source, p.Fields), "a broken one is shown as it is");
        AssertEqual("markdown", RemoteRegistry.ReadFile("README.md", "acme/ui", "main").Kind);
        foreach (string? bad in new[] { "../x.lyncs", "x.exe", "", null, "a\\b.lyncs", "/" }) Throws("Invalid remote component file path", () => RemoteRegistry.ReadFile(bad, "acme/ui", "main"), "file " + bad);
        GitHub(("/commits/main", new Answer(404, "")));
        Throws("acme/ui has no branch or commit 'main'", () => RemoteRegistry.ReadFile("x/Card.lyncs", "acme/ui", "main"));
    }

    private static void Installs()
    {
        string dir = Project("lyn.json", "{\"name\":\"Shop\"}"), to = Path.Combine(dir, "ui", "components"), lockFile = Path.Combine(dir, RemoteRegistry.LockFile);
        string bundle = LynJson.Stringify(Map(("schema", UiKit.Schema), ("language", "lyncs"), ("name", "Tag"), ("source", Card.Replace("Card", "Tag"))));
        RemoteRegistry.Installed Install(string file, string? commit = null, bool overwrite = false, LynProject? project = null, string? into = null) =>
            RemoteRegistry.InstallPinned(file, into ?? to, "acme/ui", "main", commit, overwrite, project);
        GitHub(("/commits/main", CommitOk), ("/Card.lyncs", Card), ("/Tag.lyn-ui.json", bundle), ("/Broken.lyncs", "public LynNode Broken() { return (<b>); }"), ("/None.lyncs", "public int none() { return 1; }"));

        // Twice at once: one is installed, the other hears that it exists
        var said = new string[2];
        Parallel.For(0, 2, i => { try { said[i] = Install("x/Card.lyncs").Commit; } catch (Exception e) { said[i] = e.Message; } });
        AssertTrue(said.Contains(Sha) && said.Any(s => s.Contains("already exists") || s.Contains("exists")), "installed once: " + string.Join(" / ", said));
        AssertEqual(Card, File.ReadAllText(Path.Combine(to, "Card.lyncs")));
        Install("x/Tag.lyn-ui.json", Sha);
        Same(Contract.List("ui/components/Card.lyncs", "ui/components/Tag.lyncs"), At(LynJson.Parse(File.ReadAllText(lockFile)), "components").Keys, "both in the lock file");

        AssertThrows<Exception>(() => Install("x/Broken.lyncs"));
        AssertFalse(File.Exists(Path.Combine(to, "Broken.lyncs")), "one that doesn't compile isn't written");
        Throws("defines no component", () => Install("x/None.lyncs"));
        Throws("Only .lyncs or .lyn-ui.json", () => Install("README.md"));
        Throws("Not a commit", () => Install("x/Card.lyncs", "main", true));

        // One the project wouldn't build with: neither the file nor an entry in the lock file
        using var project = LynProject.FromDir(dir);
        string before = File.ReadAllText(lockFile);
        GitHub(("/commits/main", CommitOk), ("/Card.lyncs", Card), ("/Needs.lyncs", "public LynNode Needs() { return (<b><Missing /></b>); }"), ("/Fits.lyncs", "public LynNode Fits() { return (<Card />); }"));
        Throws("the app would no longer build", () => Install("x/Needs.lyncs", project: project));
        AssertTrue(!File.Exists(Path.Combine(to, "Needs.lyncs")) && File.ReadAllText(lockFile) == before, "nothing was changed");
        Install("x/Fits.lyncs", project: project);
        AssertContains(File.ReadAllText(lockFile), "ui/components/Fits.lyncs");

        // The same commit with other contents
        GitHub(("/commits/main", CommitOk), ("/Card.lyncs", Card.Replace("b>", "i>")));
        Throws("doesn't match the sha256", () => Install("x/Card.lyncs", Sha, true));
        AssertEqual(Card, File.ReadAllText(Path.Combine(to, "Card.lyncs")), "a changed download is refused");
        Install("x/Card.lyncs", OtherSha, true);
        AssertContains(File.ReadAllText(Path.Combine(to, "Card.lyncs")), "<i>");
        AssertContains(File.ReadAllText(lockFile), OtherSha);

        foreach (string broken in new[] { "{", "[]", "{\"components\":[]}", "" })
        {
            File.WriteAllText(lockFile, broken);
            AssertThrows<Exception>(() => Install("x/Card.lyncs", Sha, true), "a broken lock file");
            AssertEqual(broken, File.ReadAllText(lockFile), "isn't written over");
        }
        File.WriteAllText(lockFile, "{\"components\":{\"x\":7}}");
        Install("x/Card.lyncs", Sha, true);
        AssertContains(File.ReadAllText(lockFile), Sha);

        string alone = Path.Combine(MakeTempDir("lyncs_alone_"), "parts");
        AssertEqual(Path.Combine(alone, RemoteRegistry.LockFile), Install("x/Card.lyncs", Sha, true, into: alone).LockFile, "without a project the lock file is beside the component");
        if (!OperatingSystem.IsWindows())
        {
            string outside = Path.Combine(alone, "outside.lyncs");
            File.WriteAllText(outside, "mine");
            File.Delete(Path.Combine(to, "Card.lyncs"));
            File.CreateSymbolicLink(Path.Combine(to, "Card.lyncs"), outside);
            Throws("symbolic link", () => Install("x/Card.lyncs", Sha, true));
            AssertEqual("mine", File.ReadAllText(outside), "never through a link");
        }
        if (!OperatingSystem.IsWindows() && Environment.UserName != "root")
        {
            string fixedDir = Project("lyn.json", "{}", "ui/components/.gitkeep", "");
            File.SetUnixFileMode(fixedDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try { Throws("could not write ", () => Install("x/Card.lyncs", Sha, true, into: Path.Combine(fixedDir, "ui", "components")), "the lock file can't be written: says that the component was"); }
            finally { File.SetUnixFileMode(fixedDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        }
    }

    private static void Kept()
    {
        string cache = Path.Combine(MakeTempDir("lyncs_kept_"), "cache");
        var asked = GitHub(("/commits/main", CommitOk), ("/registry.json", "[{\"file\":\"x/A.lyncs\"}]"));
        Same(false, RemoteRegistry.List("acme/ui", "main", cache, false)["cached"], "read");
        int before = asked.Count;
        Same(true, RemoteRegistry.List("acme/ui", "main", cache, false)["cached"], "kept");
        AssertEqual(before, asked.Count, "without asking GitHub");
        Same(false, RemoteRegistry.List("acme/ui", "main", cache, true)["cached"], "refresh");
        string file = Directory.GetFiles(cache, "remote-ui-*").Single();
        foreach (string broken in new[] { "{broken", "{\"items\":7}" })
        {
            File.WriteAllText(file, broken);
            Same(false, RemoteRegistry.List("acme/ui", "main", cache, false)["cached"], "a broken copy is read again");
        }
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-6));
        Same(false, RemoteRegistry.List("acme/ui", "main", cache, false)["cached"], "an old one too");
    }

    // -----------------------------------------------------------------------------------------------------------------

    private static string DemoDir(string demo, string component = Card, string title = "Card Demo")
    {
        string dir = MakeTempDir("lyn demo é ");
        Write(dir, "ui/component.lyncs", component);
        Write(dir, "ui/demo.lyncs", demo);
        Write(dir, "title.txt", title);
        return dir;
    }

    /// <summary>The demo's page, compiled, checked and rendered as in its own process, but in this one: only for the code of this file.</summary>
    private static string Rendered(string demo, string title = "Card Demo")
    {
        bool started = false;
        string page = RemoteDemo.Render(DemoDir(demo, title: title), () => started = true);
        AssertTrue(started, "checked before it runs");
        return page;
    }

    private static string Demo(string expression) => $"public LynNode Demo() {{ var it = {expression}; return (<b>{{it}}</b>); }}";

    private static void WhatADemoMayUse()
    {
        string page = Rendered("""
            public record Row(string Name, decimal Price, DateOnly Day);
            public enum Size { Small, Large }
            public LynNode Demo() {
                int n = state(1);
                var rows = new List<Row> { new("Tea", 2.5m, new DateOnly(2026, 1, 2)), new("Cake", 4m, new DateOnly(2026, 1, 3)) };
                int[] numbers = { 1, 2, 3, 4, 5, 6, 7 };
                var found = System.Text.RegularExpressions.Regex.Match("a1", "[0-9]").Value;
                string title = $"{rows.Sum(r => r.Price):0.00} {string.Join(",", numbers.Where(x => x % 2 == 0))} {found} {Size.Large} {rows[0] with { Name = "Mate" }}";
                (string a, string b) = ("x", "y");
                foreach (var r in rows.OrderByDescending(r => r.Name)) title += r.Name switch { "Tea" => "T", _ => "?" };
                try { throw new InvalidOperationException("e"); } catch (Exception e) { title += e.Message; }
                return (<div><Card title={title} /><button onClick={() => { n++; }}>{n}{a}{b}{string.Concat(a, b, a, b, a)}</button></div>);
            }
            """);
        foreach (string part in new[] { "6.50 2,4,6 1 Large", "Mate", "T?e", "xyxyx" }) AssertContains(page, part);
        page = Rendered("public LynNode ShowCard() { return (<Card title=\"named otherwise\" />); }", "</title><script>é ☕");
        AssertContains(page, "named otherwise");
        AssertContains(page, "<title>&lt;/title&gt;&lt;script&gt;é ☕</title>");
        AssertContains(page, "padding:16px");
        Throws("defines no component", () => Rendered("// nothing here\n"));

        foreach (var (code, what) in new[]
        {
            ("System.IO.File.ReadAllText(\"/etc/hosts\")", "System.IO.File"), ("new System.IO.DirectoryInfo(\"/\").Name", "System.IO.DirectoryInfo"),
            ("new System.Net.Http.HttpClient().ToString()", "System.Net.Http.HttpClient"), ("System.Net.Dns.GetHostName()", "System.Net.Dns"),
            ("System.Diagnostics.Process.GetCurrentProcess().Id", "System.Diagnostics.Process"), ("Environment.GetEnvironmentVariable(\"HOME\")", "System.Environment.GetEnvironmentVariable"),
            ("Environment.UserName", "System.Environment.get_UserName"), ("AppContext.BaseDirectory", "System.AppContext"), ("typeof(string).Assembly.Location", "System."),
            ("System.Type.GetType(\"System.IO.File\") == null", "System.Type.GetType"), ("Activator.CreateInstance(typeof(List<int>))", "System.Activator"), ("new System.Threading.Thread(() => { }).Name", "System.Threading.Thread"),
            ("System.Runtime.InteropServices.Marshal.SizeOf<int>()", "System.Runtime.InteropServices.Marshal"), ("System.Runtime.CompilerServices.Unsafe.SizeOf<int>()", "System.Runtime.CompilerServices.Unsafe.SizeOf"),
            ("env(\"APP_KEY\")", "Lyn.Runtime.LynBase.env"), ("config(\"app.name\")", "Lyn.Runtime.LynBase.config"), ("LynDb.HasConnection()", "Lyn.Db.LynDb"), ("Lyn.Env.LynEnv.Get(\"APP_KEY\")", "Lyn.Env.LynEnv"),
            ("((dynamic)\"x\").Length", "System.Runtime.CompilerServices.CallSite"), ("System.Linq.Expressions.Expression.Constant(1).ToString()", "System.Linq.Expressions"), ("GC.GetTotalMemory(false)", "System.GC")
        })
        {
            bool started = false;
            string dir = DemoDir(Demo(code));
            string said = AssertThrows<Exception>(() => RemoteDemo.Render(dir, () => started = true), code).Message;
            AssertContains(said, "a demo may only compute and render its page: it can't use ", code + ": " + said);
            AssertContains(said, what, code + ": " + said);
            AssertFalse(started, code + " ran");
        }
        foreach (var (members, what) in new[]
        {
            ("[System.Runtime.InteropServices.DllImport(\"libc\")] private static extern int getpid();\n" + Demo("getpid()"), "native"),
            ("private static long Peek(string s) => System.Runtime.CompilerServices.Unsafe.As<string, long[]>(ref s)[0];\n" + Demo("Peek(\"x\")"), "unsafe memory access"),
            ("private static Dictionary<string, int> _all = new() { [System.IO.Path.GetTempPath()] = 1 };\n" + Demo("_all.Count"), "System.IO.Path")
        })
            Throws(what, () => Rendered(members));
    }

    private static readonly TimeSpan Long = TimeSpan.FromSeconds(60);
    private const int Large = 4 * 1024 * 1024;

    private static string Fails(string demo, TimeSpan? limit = null, int max = Large) =>
        AssertThrows<InvalidOperationException>(() => RemoteDemo.Run("Card Demo", Card, demo, limit ?? Long, max)).Message;

    private static void ShowsTheDemoOnce()
    {
        const string demo = "public LynNode Demo() { return (<div><Card title=\"From the demo\" /><i>{Guid.NewGuid()}</i></div>); }";
        var pages = new string[2];
        Parallel.For(0, 2, i => pages[i] = RemoteDemo.Page("Card & Co Demo", Card, demo));
        AssertContains(pages[0], "From the demo");
        AssertContains(pages[0], "<title>Card &amp; Co Demo</title>");
        AssertEqual(pages[0], pages[1], "asked for twice at once, it ran once");
        AssertEqual(pages[0], RemoteDemo.Page("Card & Co Demo", Card, demo), "and not again");
        AssertFalse(pages[0] == RemoteDemo.Page("Card & Co Demo", Card + "\n", demo), "until the component changes");
        AssertEqual(0, Directory.GetDirectories(Path.GetTempPath(), "lyn-studio-demo-*").Count(d => Directory.GetCreationTimeUtc(d) > DateTime.UtcNow.AddSeconds(-20) && File.Exists(Path.Combine(d, "title.txt")) && File.ReadAllText(Path.Combine(d, "title.txt")).StartsWith("Card & Co")), "its folders are gone");
    }

    private static void SeesNothingOfTheApp()
    {
        Environment.SetEnvironmentVariable("DEMO_TEST_SECRET", "s3cr3t");
        try
        {
            var psi = RemoteDemo.Command("/tmp/of-its-own", "/tmp/of-its-own/LynDemo.dll");
            var allowed = new[] { "PATH", "LANG", "LC_ALL", "LC_CTYPE", "TZ", "SystemRoot", "SystemDrive", "windir", "PATHEXT", "ComSpec", "HOME", "TMPDIR", "TMP", "TEMP", "USERPROFILE", "DOTNET_CLI_HOME", "DOTNET_ROOT",
                "DOTNET_EnableDiagnostics", "DOTNET_EnableWriteXorExecute", "DOTNET_gcServer" };
            Same(Contract.List(), psi.Environment.Keys.Except(allowed), "no other variable is passed on");
            foreach (string home in new[] { "HOME", "TMPDIR", "USERPROFILE" }) AssertEqual<string?>("/tmp/of-its-own", psi.Environment[home]);
            AssertEqual("/tmp/of-its-own", psi.WorkingDirectory);
            if (!OperatingSystem.IsWindows()) AssertContains(string.Join(' ', psi.ArgumentList), "ulimit -f 0");
        }
        finally { Environment.SetEnvironmentVariable("DEMO_TEST_SECRET", null); }
    }

    private static void IsStopped()
    {
        AssertEqual("The demo was stopped: it took longer than 6 seconds", Fails("public LynNode Demo() { int n = 0; while (n >= 0) n = (n + 1) % 1000; return (<b>{n}</b>); }", TimeSpan.FromSeconds(6)));
        AssertContains(Fails("public LynNode Demo() { return (<b>{new string('x', 300000)}</b>); }", max: 200_000), "The demo was stopped: it wrote more than 195 KB");
        AssertContains(Fails("public LynNode Demo() { var all = new List<long[]>(); while (all.Count >= 0) { var a = new long[1000000]; a[5] = 1; all.Add(a); } return (<b>{all.Count}</b>); }"), "The demo doesn't run: ");
        if (OperatingSystem.IsWindows()) return;

        static ProcessStartInfo Sh(string script)
        {
            var psi = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(script);
            return psi;
        }
        static bool Running(string command)
        {
            var ps = Process.Start(new ProcessStartInfo("ps", "-A -o args=") { RedirectStandardOutput = true })!;
            return ps.StandardOutput.ReadToEnd().Split('\n').Any(l => l.Trim() == command);
        }
        Throws("it took longer than 1 seconds", () => RemoteDemo.Watch(Sh("sleep 86397 & sleep 86396"), TimeSpan.FromSeconds(1), Large));
        AssertFalse(Running("sleep 86397") || Running("sleep 86396"), "stopped with what it started");
        Throws("it wrote more than 4 KB", () => RemoteDemo.Watch(Sh("while :; do echo xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx; done"), Long, 4096));
        // One that ends and leaves a child holding its pipes: not waited for longer than a moment
        var clock = Stopwatch.StartNew();
        string pid = Path.Combine(MakeTempDir("lyncs_pid_"), "pid");
        var (code, _, _) = RemoteDemo.Watch(Sh($"sleep 86395 & echo $! > '{pid}'; exit 7"), TimeSpan.FromSeconds(30), Large);
        AssertEqual(7, code);
        AssertTrue(clock.Elapsed < TimeSpan.FromSeconds(15), "didn't wait for the pipe");
        try
        {
            using var left = Process.GetProcessById(int.Parse(File.ReadAllText(pid)));
            left.Kill();
        }
        catch (ArgumentException) { /* it was stopped too */ }
    }

    private static void SaysWhatIsWrong()
    {
        string said = Fails("public LynNode Demo() { return (<Card title={nothing} />); }");
        AssertTrue(said.StartsWith("The demo doesn't run: ") && said.Contains("nothing") && !said.Contains("lyn-studio-demo"), "a mistake in it: " + said);
        AssertContains(Fails("public LynNode Demo() { if (DateTime.Now.Year > 1) throw new InvalidOperationException(\"no demo today\"); return (<b>x</b>); }"), "no demo today");
        AssertContains(Fails(Demo("System.IO.File.ReadAllText(\"/etc/hosts\")")), "it can't use System.IO.File");
        AssertEqual("it said nothing", RemoteDemo.Problem(" \n", "/tmp/x"));
        AssertEqual("why ui/demo.lyncs", RemoteDemo.Problem("noise\n[lyn-demo] why /tmp/x/ui/demo.lyncs\n", "/tmp/x"));
        AssertEqual(4001, RemoteDemo.Problem("[lyn-demo] " + new string('y', 9000), "/tmp/x").Length, "cut");
    }

    private static void MacSandbox()
    {
        if (!OperatingSystem.IsMacOS()) return;
        string own = Path.GetFullPath(MakeTempDir("lyncs_box_")), real = own.StartsWith("/var/") ? "/private" + own : own;
        string other = MakeTempDir("lyncs_outside_");
        File.WriteAllText(Path.Combine(own, "mine.txt"), "mine");
        File.WriteAllText(Path.Combine(other, "theirs.txt"), "theirs");
        (int Code, string Out) Cat(string file)
        {
            var psi = new ProcessStartInfo("/usr/bin/sandbox-exec");
            foreach (string a in new[] { "-p", RemoteDemo.MacProfile(real, "/bin/cat"), "/bin/cat", file }) psi.ArgumentList.Add(a);
            var r = Lyn.Util.ChildProcess.Run(psi, null, TimeSpan.FromSeconds(10));
            return (r.ExitCode, r.Stdout);
        }
        AssertEqual((0, "mine"), Cat(Path.Combine(own, "mine.txt")));
        AssertTrue(Cat(Path.Combine(other, "theirs.txt")) is { Code: not 0, Out: "" }, "another folder isn't readable");
        var sh = new ProcessStartInfo("/usr/bin/sandbox-exec");
        foreach (string a in new[] { "-p", RemoteDemo.MacProfile(real, "/bin/cat"), "/bin/sh", "-c", "echo ran" }) sh.ArgumentList.Add(a);
        AssertFalse(Lyn.Util.ChildProcess.Run(sh, null, TimeSpan.FromSeconds(10)).Stdout.Contains("ran"), "no other program");
    }
}
