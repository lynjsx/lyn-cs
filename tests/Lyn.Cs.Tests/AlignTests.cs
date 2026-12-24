using System.Globalization;
using System.Text;
using Lyn;
using Lyn.Compiler;
using Lyn.Http;
using Lyn.Json;
using Lyn.Service;
using Lyn.Testing;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// Regression tests for the feature alignment across the Lyn ports (align-features). Each test fails on the code
/// before its fix.
/// </summary>
public static class AlignTests
{
    private static Dictionary<string, string> H(params string[] kv)
    {
        var m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i + 1 < kv.Length; i += 2) m[kv[i]] = kv[i + 1];
        return m;
    }

    internal static string Project(params string[] files)
    {
        string dir = MakeTempDir("lyncs_align_");
        Directory.CreateDirectory(Path.Combine(dir, "ui", "pages"));
        for (int i = 0; i + 1 < files.Length; i += 2)
        {
            string path = Path.Combine(dir, files[i]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, files[i + 1]);
        }
        return dir;
    }

    private static LynResponse Rpc(LynApp app, string fn, Dictionary<string, string>? extra = null)
    {
        string body = "{\"fn\":\"" + fn + "\",\"args\":[]}";
        var h = H("Content-Type", "application/json", "X-Lyn-Rpc", "1", "Host", "localhost");
        if (extra is not null) foreach (var kv in extra) h[kv.Key] = kv.Value;
        return app.Handle(new LynRequest("POST", "/_lyn/rpc", "", h, Encoding.UTF8.GetBytes(body), "127.0.0.1"));
    }

    private static Dictionary<string, string> Signed(string fn, string secret)
    {
        string body = "{\"fn\":\"" + fn + "\",\"args\":[]}";
        string ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        return H("X-Lyn-Service-Ts", ts, LynService.HeaderV3, LynService.SignV3(ts, "POST", "/_lyn/rpc", body, secret));
    }

    public static void Run()
    {
        Suite("Alignment: only what browser code calls is an RPC (F04)", RpcExposure);
        Suite("Alignment: two server functions or components with one name (F04, F32)", SameNames);
        Suite("Alignment: a namespace in every file", Namespaces);
        Suite("Alignment: the sqlite3 CLI driver binds values (F19)", SqliteBinding);
        Suite("Alignment: queue and schedule commands load the app (F25, F26, F42)", Workers);
        Suite("Alignment: forms (F07)", Forms);
        Suite("Alignment: tokens (F30)", Tokens);
        Suite("Alignment: storage (F28)", Storage);
        Suite("Alignment: --split starts the services (F35)", Split);
        Suite("Alignment: SQL dialects, query builder extras, after-commit (F19, F20, F21, F23)", Dialects);
        Suite("Alignment: generators and migrate (F21, F42)", Generators);
        Suite("Alignment: OAuth callback (F31)", OAuth);
        Suite("Alignment: model dirty tracking (F22)", DirtyTracking);
    }

    private static void SameNames()
    {
        const string Guarded = "[Permission(\"wipe.all\")]\npublic string wipe() {\n    return \"GUARDED\";\n}\n\npublic LynNode GuardedBox() {\n    return <button onClick={() => { wipe(); }}>a</button>;\n}\n";
        const string Open = "public string wipe() {\n    return \"OPEN\";\n}\n\npublic LynNode OpenBox() {\n    return <button onClick={() => { wipe(); }}>z</button>;\n}\n";
        const string Page = "public LynNode Home() {\n    return <p>home</p>;\n}\n";

        string Refused(params string[] files)
        {
            try { LynApp.FromDir(Project(files)); }
            catch (LynErrors.CompileError e) { return e.Message; }
            return "";
        }

        Test("an open function can't take the place of a guarded one, whichever file comes first", () =>
        {
            AssertContains(Refused("ui/pages/index.lyncs", Page, "ui/api/a.lyncs", Guarded, "ui/api/z.lyncs", Open), "wipe() is also defined at");
            AssertContains(Refused("ui/pages/index.lyncs", Page, "ui/api/a.lyncs", Open, "ui/api/z.lyncs", Guarded), "wipe() is also defined at");
        });
        Test("the same within one file: two overloads are one name for the browser", () =>
            AssertContains(Refused("ui/pages/index.lyncs", Page, "ui/api/a.lyncs", Guarded + "\npublic string wipe(int id) {\n    return \"OPEN\";\n}\n"), "wipe() is also defined at"));
        Test("two components with one name", () =>
            AssertContains(Refused("ui/pages/index.lyncs", Page, "ui/components/home.lyncs", Page), "<Home> is also defined at"));
        Test("public helpers that only their own files call may share a name", () =>
            AssertEqual("", Refused("ui/pages/index.lyncs", Page, "ui/api/a.lyncs", "public string slug() {\n    return \"a\";\n}\n", "ui/api/b.lyncs", "public string slug() {\n    return \"b\";\n}\n")));
        Test("private functions and endpoints may share a name", () =>
            AssertEqual("", Refused("ui/pages/index.lyncs", Page,
                "ui/api/a.lyncs", "private string slug() {\n    return \"a\";\n}\n\n[Route(\"/api/a\")]\npublic string index() {\n    return slug();\n}\n",
                "ui/api/b.lyncs", "private string slug() {\n    return \"b\";\n}\n\n[Route(\"/api/b\")]\npublic string index() {\n    return slug();\n}\n")));
    }

    private static void Namespaces()
    {
        const string Card = "public LynNode Card(string title) {\n    return <b class=\"card\">{title}</b>;\n}\n";
        const string Home = "public LynNode Home() {\n    bool open = state(false);\n    string msg = state(\"\");\n    return <main><Card title=\"Tea\" /><button onClick={() => { msg = saveNote(\"x\"); open = true; }}>Save</button>{msg}{open ? <p class=\"open\">open</p> : null}</main>;\n}\n";
        const string Api = "public string saveNote(string text) => \"saved \" + text;\n";

        string Error(string source)
        {
            try { FileCompiler.CompileSource(source, "a.lyncs"); }
            catch (LynErrors.CompileError e) { return e.Message; }
            return "";
        }

        Test("a page, a component and a server function, each in a file with its own namespace", () =>
        {
            var app = LynApp.FromDir(Project(
                "ui/pages/index.lyncs", "using System.Text;\n\n// The home page\nnamespace Shop.Ui.Pages;\n\n" + Home,
                "ui/components/card.lyncs", "namespace Shop.Ui.Components;\n\n" + Card,
                "ui/api/notes.lyncs", "namespace Shop.Ui.Api;\n\n" + Api));
            var res = app.Handle(new LynRequest("GET", "/", "", H("Host", "localhost"), Array.Empty<byte>(), "127.0.0.1"));
            AssertEqual(200, res.Status);
            AssertContains(res.Body(), "<b class=\"card\">Tea</b>");
        });
        Test("line numbers stay those of the file", () =>
        {
            const string Bad = "public LynNode Home() {\n    return <p onclick={() => { }}>x</p>;\n}\n";
            var plain = AssertThrows<LynErrors.CompileError>(() => FileCompiler.CompileSource("\n\n" + Bad, "a.lyncs"));
            var named = AssertThrows<LynErrors.CompileError>(() => FileCompiler.CompileSource("namespace Shop.Ui;\n\n" + Bad, "a.lyncs"));
            AssertEqual(plain.Line, named.Line);
        });
        Test("the same name in two namespaces is still one name for the browser", () =>
        {
            const string Box = "public LynNode {0}() {\n    return <button onClick={() => { wipe(); }}>a</button>;\n}\n";
            var e = AssertThrows<LynErrors.CompileError>(() => LynApp.FromDir(Project(
                "ui/pages/index.lyncs", Home.Replace("<Card title=\"Tea\" />", "").Replace("saveNote(\"x\")", "\"x\""),
                "ui/api/a.lyncs", "namespace Shop.A;\n\npublic string wipe() => \"A\";\n" + Box.Replace("{0}", "BoxA"),
                "ui/api/b.lyncs", "namespace Shop.B;\n\npublic string wipe() => \"B\";\n" + Box.Replace("{0}", "BoxB"))));
            AssertContains(e.Message, "wipe() is also defined at");
        });
        Test("what is not a namespace is a clear compile error", () =>
        {
            AssertContains(Error(Card + "namespace Shop.Ui;\n"), "namespace goes first");
            AssertContains(Error("[Auth]\nnamespace Shop.Ui;\n" + Card), "namespace goes first");
            AssertContains(Error("namespace Shop.Ui;\nnamespace Shop.Api;\n" + Card), "in Shop.Ui already");
            AssertContains(Error("namespace Shop.Ui {\n" + Card + "}\n"), "not a block");
            AssertContains(Error("namespace Lyn.Runtime;\n" + Card), "give the file your own");
            AssertEqual("", Error("namespace Shop;\n" + Card));
        });
    }

    private static void RpcExposure()
    {
        const string Api = """
            public string saveNote() => "saved";
            public string latest() => "rows";
            public string startReport() => "started";

            [Service("billing")]
            public string charge() => "charged";

            [Service("billing")]
            public string refund() => "refunded";

            [Admin(Title = "Wipe")]
            public string wipe() => "wiped";

            [Route("/api/ping", "GET")]
            public string ping() => "pong";

            private string helper() => "inner";
            """;
        const string Page = """
            public LynNode Home() {
                string msg = state("");
                string rows = live(latest());
                return <p><button onClick={() => { msg = saveNote(); }}>Save</button> <button onClick={() => { msg = refund(); }}>Refund</button> {msg} {rows}</p>;
            }
            """;

        Test("F04 a visitor reaches only the functions browser code calls; [Service] ones not called from the browser need a signed mesh call", () =>
        {
            var app = LynApp.FromDir(Project("ui/pages/index.lyncs", Api + "\n" + Page));
            AssertEqual(200, Rpc(app, "saveNote").Status, "called from a handler");
            AssertEqual(200, Rpc(app, "latest").Status, "called again by live()");
            AssertEqual(200, Rpc(app, "refund").Status, "a [Service] function a handler calls (runs here: no split)");
            string unknown = Rpc(app, "noSuchFunction").Body();
            foreach (var (fn, what) in new[]
            {
                ("startReport", "a public function no browser code calls"),
                ("charge", "a [Service] function no browser code calls"),
                ("wipe", "an [Admin] function"),
                ("ping", "a [Route] function"),
                ("helper", "a private function"),
                ("Home", "a component"),
            })
            {
                var res = Rpc(app, fn);
                AssertEqual(404, res.Status, $"{fn}: {what}: {res.Body()}");
                AssertEqual(unknown, res.Body().Replace(fn, "noSuchFunction"), $"{fn} answers as if it didn't exist");
                // In a batch too
                var batch = app.Handle(new LynRequest("POST", "/_lyn/rpc", "", H("Content-Type", "application/json", "X-Lyn-Rpc", "1", "Host", "localhost"),
                    Encoding.UTF8.GetBytes("{\"batch\":[{\"fn\":\"" + fn + "\",\"args\":[]}]}"), "127.0.0.1"));
                AssertContains(batch.Body(), "Unknown server function", fn + " in a batch");
                AssertNotContains(batch.Body(), "\"ok\":true,\"result\"", fn + " in a batch");
            }
            AssertEqual(200, app.Handle(new LynRequest("GET", "/api/ping")).Status, "a [Route] function through its route");
        });
        LynReset.All();

        Test("F04 the service mesh, with its secret, reaches [Service] functions; a bad signature or another function doesn't", () =>
        {
            const string secret = "mesh-secret-0123456789-abcdefghij";
            Environment.SetEnvironmentVariable("LYN_SERVICE_SECRET", secret);
            try
            {
                var app = LynApp.FromDir(Project("ui/pages/index.lyncs", Api + "\n" + Page));
                var ok = Rpc(app, "charge", Signed("charge", secret));
                AssertEqual(200, ok.Status, ok.Body());
                AssertContains(ok.Body(), "charged");
                AssertEqual(401, Rpc(app, "charge", Signed("charge", "wrong-secret-0123456789-abcdefgh")).Status, "a wrong secret");
                AssertEqual(404, Rpc(app, "startReport", Signed("startReport", secret)).Status, "not a [Service] function");
                AssertEqual(404, Rpc(app, "wipe", Signed("wipe", secret)).Status, "an [Admin] function");
                AssertEqual(404, Rpc(app, "charge").Status, "unsigned");
            }
            finally
            {
                Environment.SetEnvironmentVariable("LYN_SERVICE_SECRET", null);
                LynService.Reset();
            }
        });
        LynReset.All();

        Test("F04 browser code can't call an [Admin] function: a compile error that names the caller's line", () =>
        {
            string dir = Project("ui/pages/index.lyncs", "public LynNode Home() {\n    string m = state(\"\");\n    return <button onClick={() => { m = wipe(); }}>x</button>;\n}\n",
                "ui/api/api.lyncs", "[Admin(Title = \"Wipe\")]\npublic string wipe() => \"wiped\";\n");
            var e = AssertThrows<LynErrors.CompileError>(() => LynApp.FromDir(dir));
            AssertContains(e.Message, "wipe() has [Admin]");
            AssertTrue(e.File.EndsWith("index.lyncs", StringComparison.Ordinal) && e.Line == 3, $"{e.File}:{e.Line}");
        });
        LynReset.All();

        Test("F04 lyncs list shows only browser-called functions as RPCs", () =>
        {
            string dir = Project("ui/pages/index.lyncs", Api + "\n" + Page);
            var outW = new StringWriter();
            AssertEqual(0, Lyn.Cli.LynCli.Run(new[] { "list", dir }, outW, new StringWriter()));
            string text = outW.ToString();
            string rpcs = text[text.IndexOf("Server RPCs", StringComparison.Ordinal)..];
            int mesh = rpcs.IndexOf("Service functions", StringComparison.Ordinal);
            string browser = mesh < 0 ? rpcs : rpcs[..mesh];
            AssertContains(browser, "saveNote(");
            AssertNotContains(browser, "startReport(");
            AssertNotContains(browser, "charge(");
            AssertTrue(mesh > 0 && rpcs[mesh..].Contains("[billing] charge("), text);
        });
        LynReset.All();
    }

    private static void SqliteBinding()
    {
        Test("F19 values with quotes, backslashes, newlines and dot-commands are bound, never written into the SQL", () =>
        {
            string dir = MakeTempDir("lyncs_bind_");
            var db = Lyn.Db.LynDb.Connect(Path.Combine(dir, "app.db"));
            try
            {
                db.Execute("CREATE TABLE t (id INTEGER PRIMARY KEY, label TEXT, note TEXT)");
                string canary = Path.Combine(dir, "pwned");
                string[] values =
                {
                    "it's", "''", "\"double\"", "back\\slash\\", "\\'", "'); DROP TABLE t; --", "a?b", "?", "1 OR 1=1",
                    "line\n.shell touch " + canary + "\n", "\n.read /etc/passwd", "tab\there", "\u2028 sep", "Grüße 😀", "",
                    "CAST(X'41' AS TEXT)", "\"CAST(X'41' AS TEXT)\"",
                };
                foreach (string v in values)
                {
                    long id = db.InsertReturningId("INSERT INTO t (label, note) VALUES (?, ?)", new object?[] { v, v + "!" });
                    var row = db.QueryOne("SELECT label, note FROM t WHERE id = ? AND label = ?", new object?[] { id, v });
                    AssertTrue(row is not null, "found by its own value: " + v);
                    AssertEqual(v, row!["label"] as string, "label");
                    AssertEqual(v + "!", row["note"] as string, "note");
                    AssertEqual(v, Lyn.Db.LynDb.Table("t").Where("id", id).First()?["label"] as string, "through the query builder");
                }
                AssertEqual((long)values.Length, Convert.ToInt64(db.QueryOne("SELECT COUNT(*) AS n FROM t")!["n"]), "every row, and the table still there");
                AssertFalse(File.Exists(canary), "a value ran a dot-command");

                // A ? inside a string literal, an identifier or a comment is text, not a placeholder
                var lit = db.QueryOne("SELECT 'why?' AS q, ? AS v /* or? */ -- and?\n", new object?[] { "x'y" });
                AssertEqual("why?", lit!["q"] as string);
                AssertEqual("x'y", lit["v"] as string);

                // Numbers stay numbers, null stays null, bytes are a blob
                var typed = db.QueryOne("SELECT typeof(?) a, typeof(?) b, typeof(?) c, typeof(?) d, typeof(?) e, hex(?) f",
                    new object?[] { 42, 1.5, true, null, "7", new byte[] { 0, 255 } });
                AssertEqual("integer,real,integer,null,text,00FF", string.Join(",", typed!.Values));

                // NUL: sqlite3 prints text only up to it, so it is refused before anything is written
                var e = AssertThrows<ArgumentException>(() => db.Execute("INSERT INTO t (label) VALUES (?)", new object?[] { "a\0b" }));
                AssertContains(e.Message, "NUL");
                AssertEqual((long)values.Length, Convert.ToInt64(db.QueryOne("SELECT COUNT(*) AS n FROM t")!["n"]));

                // Inside a transaction (one sqlite3 process for all statements) too
                Lyn.Db.LynDb.Transaction(c =>
                {
                    c.Execute("INSERT INTO t (label) VALUES (?)", new object?[] { "tx'\\" });
                    AssertEqual("tx'\\", c.QueryOne("SELECT label FROM t WHERE label = ?", new object?[] { "tx'\\" })?["label"] as string);
                });
            }
            finally { Lyn.Db.LynDb.Reset(); }
        });
        LynReset.All();
    }

    private const string WorkerStartup = """
        using System.IO;
        using Lyn.Http;
        using Lyn.Queue;
        using Lyn.Schedule;

        public static class LynStartup
        {
            public static void Configure(LynApp app)
            {
                string root = app.Config.Root;
                LynQueue.Configure(Path.Combine(root, "storage", "queue"));
                LynQueue.Define("send_report", 3, (payload, job) => {
                    job.Progress(50, "half");
                    File.WriteAllText(Path.Combine(root, "report-" + payload["n"] + ".txt"), "sent");
                    return "ok";
                });
                LynSchedule.EveryMinute("tick", () => File.AppendAllText(Path.Combine(root, "tick.txt"), "tick\n"));
            }
        }
        """;

    private static string WorkerApp() => Project(
        "ui/pages/index.lyncs", "public string startReport(int n) => dispatch(\"send_report\", dict(\"n\", n));\n"
            + "public LynNode Home() {\n    string id = state(\"\");\n    return <button onClick={() => { id = startReport(1); }}>Start</button>;\n}\n",
        "src/LynStartup.cs", WorkerStartup);

    private static (int Code, string Out, string Err) Cli(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        int code = Lyn.Cli.LynCli.Run(args, o, e);
        return (code, o.ToString(), e.ToString());
    }

    private static void Workers()
    {
        Test("F25 a job the app dispatched runs with `lyncs queue:work`, in a process that only has the CLI", () =>
        {
            string dir = WorkerApp();
            // The web process: an RPC dispatches the job, which waits in storage/queue
            var web = LynApp.FromDir(dir);
            AssertTrue(web.RunStartup());
            var rpc = new LynAppTester(web).Rpc("startReport", 7).AssertOk().Json();
            string jobId = rpc["result"]!.ToString()!;
            AssertEqual("queued", Lyn.Queue.LynQueue.Progress(jobId)?["status"]);
            web.Project.Dispose();
            LynReset.All(); // what the worker process knows: nothing but the folder

            var (code, output, err) = Cli("queue:work", dir, "--stop-when-empty");
            AssertEqual(0, code, err);
            AssertContains(output, "Processed 1 queued job(s).");
            AssertEqual("sent", File.ReadAllText(Path.Combine(dir, "report-7.txt")));
            var job = LynJson.ParseObject(File.ReadAllText(Path.Combine(dir, "storage", "queue", jobId + ".json")));
            AssertEqual("completed", job["status"]);
            AssertContains(Cli("queue:status", dir).Out, "\"completed\": 1");
        });
        LynReset.All();

        Test("F26 `lyncs schedule:list` and `schedule:run` see the app's tasks; schedule:work --once runs them", () =>
        {
            string dir = WorkerApp();
            var list = Cli("schedule:list", dir);
            AssertEqual(0, list.Code, list.Err);
            AssertContains(list.Out, "tick");
            LynReset.All();
            var run = Cli("schedule:run", dir);
            AssertEqual(0, run.Code, run.Err);
            AssertContains(run.Out, "Ran: tick");
            LynReset.All();
            AssertContains(Cli("schedule:work", dir, "--once").Out, "Ran: tick");
            AssertEqual("tick\ntick\n", File.ReadAllText(Path.Combine(dir, "tick.txt")));
            var none = Cli("schedule:list", Path.Combine(dir, "nowhere"));
            AssertEqual(1, none.Code);
            AssertContains(none.Err, "There is no lyn.json in");
        });
        LynReset.All();

        Test("F25 a job whose worker died is taken again once its lease is over; a live worker keeps renewing it", () =>
        {
            string dir = WorkerApp();
            var web = LynApp.FromDir(dir);
            web.RunStartup();
            string jobId = Lyn.Queue.LynQueue.Dispatch("send_report", new Dictionary<string, object?> { ["n"] = 9 });
            web.Project.Dispose();
            LynReset.All();
            // A worker claimed it and died: "running", lease not renewed
            string file = Path.Combine(dir, "storage", "queue", jobId + ".json");
            var rec = LynJson.ParseObject(File.ReadAllText(file));
            rec["status"] = "running";
            rec["attempts"] = 1;
            rec["reserved_until"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000;
            File.WriteAllText(file, LynJson.Stringify(rec));
            AssertContains(Cli("queue:work", dir, "--stop-when-empty").Out, "Processed 0", "the lease still holds");
            LynReset.All();
            rec["reserved_until"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1;
            File.WriteAllText(file, LynJson.Stringify(rec));
            AssertContains(Cli("queue:work", dir, "--stop-when-empty").Out, "Processed 1", "the lease is over");
            AssertEqual("completed", LynJson.ParseObject(File.ReadAllText(file))["status"]);
            AssertTrue(File.Exists(Path.Combine(dir, "report-9.txt")));

            // A slow job: its worker renews the lease while it runs, so no other worker takes it
            LynReset.All();
            Lyn.Queue.LynQueue.LeaseSeconds = 3;
            try
            {
                string qdir = Path.Combine(dir, "storage", "q2");
                Lyn.Queue.LynQueue.Configure(qdir);
                var other = new Lyn.Queue.LynQueue.Manager(qdir);
                other.Define("slow", 1, (_, _) => "twice");
                Lyn.Queue.LynQueue.Define("slow", 1, (_, _) => { Thread.Sleep(4500); return "once"; });
                string slow = Lyn.Queue.LynQueue.Dispatch("slow");
                var worker = new Thread(() => Lyn.Queue.LynQueue.WorkNext());
                worker.Start();
                Thread.Sleep(3600); // past the first lease: renewed meanwhile
                AssertTrue(other.WorkNext() is null, "a second worker took a job whose worker is alive");
                worker.Join();
                AssertEqual("once", Lyn.Queue.LynQueue.Progress(slow)?["result"]);
            }
            finally { Lyn.Queue.LynQueue.LeaseSeconds = 60; }
        });
        LynReset.All();
    }

    private static void Forms()
    {
        Test("F07 a handler reads e.target.@checked (checked is a C# keyword) as the box's checked", () =>
        {
            const string src = "public LynNode Agree() {\n    bool agree = state(false);\n"
                + "    return <label><input type=\"checkbox\" checked={agree} onChange={e => { agree = e.target.@checked; }} /> {agree ? \"yes\" : \"no\"}</label>;\n}\n";
            var cf = Lyn.Compiler.FileCompiler.CompileSource(src, "/tmp/x/ui/pages/index.lyncs");
            string js = string.Join("\n", cf.JsComponents.Values);
            AssertContains(js, ".target.checked");
            AssertNotContains(js, "@checked");
            var app = LynApp.FromDir(Project("ui/pages/index.lyncs", src));
            new LynAppTester(app).Get("/").AssertOk().AssertSee("no");
        });
    }

    private static void Tokens()
    {
        Test("F30 a token signed for an audience is accepted only for it; leeway accepts one a little past expiry", () =>
        {
            Environment.SetEnvironmentVariable("LYN_APP_SECRET", "align-test-secret-0123456789abcdef0123456789");
            try
            {
                var claims = new Dictionary<string, object?> { ["sub"] = 7 };
                string forBilling = Lyn.Auth.LynAuth.SignToken("invite", claims, 600, audience: "billing");
                AssertEqual(7, Convert.ToInt32(Lyn.Auth.LynAuth.VerifyToken("invite", forBilling, audience: "billing")!["sub"]));
                AssertTrue(Lyn.Auth.LynAuth.VerifyToken("invite", forBilling) is null, "asked for no audience");
                AssertTrue(Lyn.Auth.LynAuth.VerifyToken("invite", forBilling, audience: "reports") is null, "another audience");
                AssertTrue(Lyn.Auth.LynAuth.VerifyToken("other", forBilling, audience: "billing") is null, "another purpose");
                string plain = Lyn.Auth.LynAuth.SignToken("invite", claims, 600);
                AssertTrue(Lyn.Auth.LynAuth.VerifyToken("invite", plain, audience: "billing") is null, "a token for nobody in particular");
                AssertTrue(Lyn.Auth.LynAuth.VerifyToken("invite", plain) is not null);
                // A claim can't set the audience
                string forged = Lyn.Auth.LynAuth.SignToken("invite", new Dictionary<string, object?> { ["_audience"] = "billing" }, 600);
                AssertTrue(Lyn.Auth.LynAuth.VerifyToken("invite", forged, audience: "billing") is null, "_audience from the claims");
                string api = Lyn.Auth.LynAuth.IssueToken(claims, 600, audience: "mobile");
                AssertTrue(Lyn.Auth.LynAuth.VerifyToken(api) is null);
                AssertTrue(Lyn.Auth.LynAuth.VerifyToken(Lyn.Auth.LynAuth.ApiPurpose, api, "mobile") is not null);

                string shortLived = Lyn.Auth.LynAuth.SignToken("invite", claims, 1);
                Thread.Sleep(2100);
                AssertTrue(Lyn.Auth.LynAuth.VerifyToken("invite", shortLived) is null, "expired");
                AssertTrue(Lyn.Auth.LynAuth.VerifyToken("invite", shortLived, leewaySeconds: Lyn.Auth.LynAuth.ClockLeeway) is not null, "within the leeway");
                Lyn.Auth.LynAuth.RevokeToken(shortLived);
                AssertTrue(Lyn.Auth.LynAuth.VerifyToken("invite", shortLived, leewaySeconds: Lyn.Auth.LynAuth.ClockLeeway) is null, "revoked, also within the leeway");
            }
            finally { Environment.SetEnvironmentVariable("LYN_APP_SECRET", null); }
        });
        LynReset.All();
    }

    private static void Storage()
    {
        Test("F28 S3Disk.TemporaryUrl presigns a GET (SigV4 query signing, the AWS documentation's example)", () =>
        {
            var disk = new Lyn.Storage.LynStorage.S3Disk("examplebucket", "us-east-1", null, "AKIAIOSFODNN7EXAMPLE", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY");
            var at = new DateTimeOffset(2013, 5, 24, 0, 0, 0, TimeSpan.Zero);
            // https://docs.aws.amazon.com/AmazonS3/latest/API/sigv4-query-string-auth.html
            string aws = disk.Presign("GET", "https://examplebucket.s3.amazonaws.com/test.txt", 86400, at);
            AssertEqual("https://examplebucket.s3.amazonaws.com/test.txt?X-Amz-Algorithm=AWS4-HMAC-SHA256"
                + "&X-Amz-Credential=AKIAIOSFODNN7EXAMPLE%2F20130524%2Fus-east-1%2Fs3%2Faws4_request&X-Amz-Date=20130524T000000Z"
                + "&X-Amz-Expires=86400&X-Amz-SignedHeaders=host"
                + "&X-Amz-Signature=aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d404", aws);

            var minio = new Lyn.Storage.LynStorage.S3Disk("uploads", "auto", "http://127.0.0.1:4709", "key", "secret");
            string url = minio.TemporaryUrl("reports/q 1.pdf", 300, at);
            AssertTrue(url.StartsWith("http://127.0.0.1:4709/uploads/reports/q%201.pdf?X-Amz-Algorithm=AWS4-HMAC-SHA256", StringComparison.Ordinal), url);
            AssertContains(url, "X-Amz-Expires=300");
            AssertNotContains(url, "secret");
            AssertTrue(url != minio.TemporaryUrl("reports/q 1.pdf", 301, at), "the expiry is signed");
            AssertThrows<ArgumentException>(() => minio.TemporaryUrl("../other-bucket/x", 300));
            AssertThrows<ArgumentOutOfRangeException>(() => minio.TemporaryUrl("x", 604801));
        });
    }

    private static void Split()
    {
        Test("F35 --split=billing starts a `lyncs serve --service` child, and the gateway forwards to it, signed", () =>
        {
            string dir = Project("ui/pages/index.lyncs", """
                [Service("billing")]
                public string charge(int cents) => $"{cents} charged by {System.Environment.GetEnvironmentVariable("LYN_SERVICE")}";

                public LynNode Home() {
                    string msg = state("");
                    return <button onClick={() => { msg = charge(250); }}>Pay</button>;
                }
                """);
            Environment.SetEnvironmentVariable("LYN_CLI", Path.Combine(AppContext.BaseDirectory, "lyncs.dll"));
            Environment.SetEnvironmentVariable("LYN_SERVICE_SECRET", null);
            var children = new List<System.Diagnostics.Process>();
            try
            {
                var log = new StringWriter();
                children = Lyn.Cli.LynCli.StartServices(dir, new[] { "billing" }, 2, 4710, false, log);
                AssertEqual(2, children.Count);
                AssertContains(log.ToString(), "http://127.0.0.1:4710, http://127.0.0.1:4711");
                AssertTrue((Lyn.Service.LynService.ServiceSecret() ?? "").Length >= 32, "a secret was made up for the mesh");

                var gateway = LynApp.FromDir(dir);
                for (int i = 0; i < 2; i++) // round robin over both replicas
                {
                    var res = Rpc(gateway, "charge").Body();
                    AssertContains(res, "Missing required parameter", "the call reached a service node");
                }
                var ok = gateway.Handle(new LynRequest("POST", "/_lyn/rpc", "", H("Content-Type", "application/json", "X-Lyn-Rpc", "1", "Host", "localhost"),
                    Encoding.UTF8.GetBytes("{\"fn\":\"charge\",\"args\":[250]}"), "127.0.0.1"));
                AssertEqual(200, ok.Status, ok.Body());
                AssertContains(ok.Body(), "250 charged by billing");
                for (int i = 0; i < 6; i++) // the same call again within a second is a new call, not a replay of the first
                    AssertEqual("250 charged by billing", Lyn.Service.LynService.Call("billing", "charge", new List<object?> { 250 }));

                // The service node itself refuses unsigned calls
                using var http = new HttpClient();
                var direct = http.PostAsync("http://127.0.0.1:4710/_lyn/rpc", new StringContent("{\"fn\":\"charge\",\"args\":[1]}", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
                AssertTrue((int)direct.StatusCode is 401 or 403, "unsigned call to the service node: " + (int)direct.StatusCode);
            }
            finally
            {
                foreach (var c in children) Lyn.Util.ChildProcess.Kill(c);
                Environment.SetEnvironmentVariable("LYN_CLI", null);
                Environment.SetEnvironmentVariable("LYN_SERVICE_SECRET", null);
                Lyn.Service.LynService.Reset();
            }
            AssertTrue(children.All(c => c.HasExited), "the children are stopped");
        });
        LynReset.All();
    }

    private static string Sqls(FakeAdoConnection f) => string.Join("\n", f.Log.Select(l => l.Sql));

    private static void Dialects()
    {
        Test("F23 MySQL: backtick identifiers, AUTO_INCREMENT ids, LAST_INSERT_ID, ON DUPLICATE KEY UPDATE", () =>
        {
            var f = new FakeAdoConnection { Answer = sql => sql.Contains("LAST_INSERT_ID") ? FakeAdoConnection.Rows("id", 41L) : null };
            var db = Lyn.Db.LynDb.ConnectAdo(f, dialect: Lyn.Db.LynDb.SqlDialect.MySql);
            Lyn.Db.LynDb.Schema.Create("notes", t => t.Id().String("title").Boolean("done").Timestamps().Unique("title"));
            AssertContains(Sqls(f), "CREATE TABLE IF NOT EXISTS `notes` (`id` BIGINT AUTO_INCREMENT PRIMARY KEY, `title` VARCHAR(255) NOT NULL, `done` TINYINT(1) NOT NULL DEFAULT 0, `created_at` VARCHAR(40), `updated_at` VARCHAR(40), UNIQUE(`title`));");
            AssertEqual(41L, Lyn.Db.LynDb.Table("notes").Insert(new Dictionary<string, object?> { ["title"] = "a" }));
            AssertContains(Sqls(f), "INSERT INTO `notes` (`title`) VALUES (@p0);");
            Lyn.Db.LynDb.Table("notes").Where("done", false).OrderBy("id", "DESC").Offset(5).Get();
            AssertContains(Sqls(f), "SELECT * FROM `notes` WHERE `done` = @p0 ORDER BY `id` DESC LIMIT 18446744073709551615 OFFSET 5;");
            Lyn.Db.LynDb.Table("notes").Upsert(new[] { new Dictionary<string, object?> { ["title"] = "a", ["done"] = true } }, new[] { "title" });
            AssertContains(Sqls(f), "INSERT INTO `notes` (`title`, `done`) VALUES (@p0, @p1) ON DUPLICATE KEY UPDATE `done` = VALUES(`done`);");
            f.Answer = sql => sql.Contains("information_schema.tables") ? FakeAdoConnection.Rows("name", "notes") : sql.Contains("information_schema.columns") ? FakeAdoConnection.Rows("name", "id", "title") : null;
            AssertEqual("id,title", string.Join(",", Lyn.Db.LynDb.Columns("notes")));
            AssertContains(Sqls(f), "table_schema = DATABASE()");
            new Lyn.Db.LynDb.Migrator().Add("001", _ => { }).Up();
            AssertContains(Sqls(f), "INSERT INTO `lyn_migrations` (`name`, `ran_at`, `batch`) VALUES (@p0, @p1, @p2);");
            AssertNotContains(Sqls(f), "\"");
        });
        LynReset.All();

        Test("F23 PostgreSQL: BIGSERIAL ids, BOOLEAN, INSERT ... RETURNING id, ON CONFLICT, FOR UPDATE, savepoints", () =>
        {
            var f = new FakeAdoConnection { Answer = sql => sql.Contains("RETURNING") ? FakeAdoConnection.Rows("id", 7L) : null };
            Lyn.Db.LynDb.ConnectAdo(f, dialect: Lyn.Db.LynDb.SqlDialect.Postgres);
            Lyn.Db.LynDb.Schema.Create("notes", t => t.Id().String("title").Boolean("done", true).Float("score"));
            AssertContains(Sqls(f), "\"id\" BIGSERIAL PRIMARY KEY, \"title\" VARCHAR(255) NOT NULL, \"done\" BOOLEAN NOT NULL DEFAULT TRUE, \"score\" DOUBLE PRECISION NOT NULL");
            AssertEqual(7L, Lyn.Db.LynDb.Table("notes").Insert(new Dictionary<string, object?> { ["title"] = "x" }));
            AssertContains(Sqls(f), "INSERT INTO \"notes\" (\"title\") VALUES (@p0) RETURNING \"id\";");
            Lyn.Db.LynDb.Table("notes").Upsert(new[] { new Dictionary<string, object?> { ["title"] = "x", ["done"] = false } }, new[] { "title" });
            AssertContains(Sqls(f), "ON CONFLICT (\"title\") DO UPDATE SET \"done\" = excluded.\"done\";");
            Lyn.Db.LynDb.Transaction(c => {
                c.Table("notes").Where("id", 7).LockForUpdate().First();
                c.Transaction(_ => 1);
            });
            AssertContains(Sqls(f), "SELECT * FROM \"notes\" WHERE \"id\" = @p0 LIMIT 1 FOR UPDATE;");
            AssertContains(Sqls(f), "SAVEPOINT lyn_sp_2;\nRELEASE SAVEPOINT lyn_sp_2;\nCOMMIT");
        });
        LynReset.All();

        Test("F23 SQL Server: IDENTITY ids, OFFSET/FETCH, SCOPE_IDENTITY in the INSERT's batch, SAVE TRANSACTION", () =>
        {
            var f = new FakeAdoConnection { Answer = sql => sql.Contains("SCOPE_IDENTITY") ? FakeAdoConnection.Rows("id", 3L) : null };
            Lyn.Db.LynDb.ConnectAdo(f, dialect: Lyn.Db.LynDb.SqlDialect.SqlServer);
            Lyn.Db.LynDb.Schema.Create("notes", t => t.Id().Text("body"));
            AssertContains(Sqls(f), "IF OBJECT_ID(N'notes', N'U') IS NULL CREATE TABLE \"notes\" (\"id\" BIGINT IDENTITY(1,1) PRIMARY KEY, \"body\" NVARCHAR(MAX));");
            AssertEqual(3L, Lyn.Db.LynDb.Table("notes").Insert(new Dictionary<string, object?> { ["body"] = "b" }));
            AssertContains(Sqls(f), "INSERT INTO \"notes\" (\"body\") VALUES (@p0); SELECT CAST(SCOPE_IDENTITY() AS BIGINT) AS id;");
            Lyn.Db.LynDb.Table("notes").Limit(10).Offset(20).Get();
            AssertContains(Sqls(f), "SELECT * FROM \"notes\" ORDER BY (SELECT NULL) OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY;");
            Lyn.Db.LynDb.Transaction(c => { c.Transaction(_ => 1); });
            AssertContains(Sqls(f), "SAVE TRANSACTION lyn_sp_2;");
            AssertThrows<NotSupportedException>(() => Lyn.Db.LynDb.Table("notes").Upsert(new[] { new Dictionary<string, object?> { ["body"] = "b" } }, new[] { "body" }));
        });
        LynReset.All();

        Test("F23 the dialect comes from the connection's type name", () =>
        {
            AssertEqual(Lyn.Db.LynDb.SqlDialect.Sqlite, new Lyn.Db.LynDb.Conn(":ado:", false, new FakeAdoConnection()).Dialect);
            AssertEqual(Lyn.Db.LynDb.SqlDialect.Sqlite, Lyn.Db.LynDb.Connect(Path.Combine(MakeTempDir("lyncs_d_"), "a.db")).Dialect);
        });
        LynReset.All();

        Test("F20 Pluck, GroupBy/Having, Sum/Avg/Min/Max, Upsert and aliased selects on SQLite", () =>
        {
            Lyn.Db.LynDb.Connect(Path.Combine(MakeTempDir("lyncs_qb_"), "app.db"));
            Lyn.Db.LynDb.Schema.Create("orders", t => t.Id().String("sku").String("customer").Integer("qty").Float("total").Unique("sku"));
            var q = () => Lyn.Db.LynDb.Table("orders");
            foreach (var (sku, cust, qty, total) in new[] { ("a", "ann", 1, 10.0), ("b", "ann", 2, 20.0), ("c", "bob", 5, 5.5) })
                q().Insert(new Dictionary<string, object?> { ["sku"] = sku, ["customer"] = cust, ["qty"] = qty, ["total"] = total });
            AssertEqual("a,b,c", string.Join(",", q().OrderBy("sku").Pluck("sku")));
            AssertEqual(35.5, Convert.ToDouble(q().Sum("total")));
            AssertEqual(8L / 3.0, Convert.ToDouble(q().Avg("qty")), "avg");
            AssertEqual(1L, Convert.ToInt64(q().Min("qty")));
            AssertEqual(5L, Convert.ToInt64(q().Where("customer", "bob").Max("qty")));
            var groups = q().Select("customer", "COUNT(*) AS n", "SUM(total) AS spent").GroupBy("customer").Having("COUNT(*)", ">", 1).Get();
            AssertEqual(1, groups.Count);
            AssertEqual("ann", groups[0]["customer"]);
            AssertEqual(2L, Convert.ToInt64(groups[0]["n"]));
            AssertEqual(30.0, Convert.ToDouble(groups[0]["spent"]));
            AssertThrows<ArgumentException>(() => q().Select("total); DROP TABLE orders; --"));
            AssertThrows<ArgumentException>(() => q().Having("SUM(total) OR 1=1", ">", 1));

            q().Upsert(new[]
            {
                new Dictionary<string, object?> { ["sku"] = "a", ["customer"] = "ann", ["qty"] = 9, ["total"] = 90.0 },
                new Dictionary<string, object?> { ["sku"] = "d", ["customer"] = "cy", ["qty"] = 1, ["total"] = 1.0 },
            }, new[] { "sku" }, new[] { "qty" });
            AssertEqual(4L, q().Count());
            var a = q().Where("sku", "a").First()!;
            AssertEqual(9L, Convert.ToInt64(a["qty"]));
            AssertEqual(10.0, Convert.ToDouble(a["total"]), "only the named columns are updated");
        });
        LynReset.All();

        Test("Count, Exists, Paginate, Sum, Avg, Min and Max see Join and GroupBy", () =>
        {
            Lyn.Db.LynDb.Connect(Path.Combine(MakeTempDir("lyncs_count_"), "app.db"));
            Lyn.Db.LynDb.Schema.Create("people", t => t.Id().String("name"));
            Lyn.Db.LynDb.Schema.Create("sales", t => t.Integer("person_id").Integer("total").String("kind"));
            foreach (string name in new[] { "ann", "bob", "cy" }) Lyn.Db.LynDb.Table("people").Insert(new Dictionary<string, object?> { ["name"] = name });
            foreach (var (who, total, kind) in new[] { (1, 10, "a"), (1, 20, "b"), (1, 30, "a"), (2, 5, "a"), (9, 1000, "a") })
                Lyn.Db.LynDb.Table("sales").Insert(new Dictionary<string, object?> { ["person_id"] = who, ["total"] = total, ["kind"] = kind });
            var people = () => Lyn.Db.LynDb.Table("people");
            var sales = () => Lyn.Db.LynDb.Table("sales");
            foreach (var (what, make, want) in new (string, Func<Lyn.Db.LynDb.Query>, long)[]
            {
                ("nothing", people, 3), ("Join", () => people().Join("sales", "id", "person_id"), 4),
                ("LEFT Join", () => people().Join("sales", "id", "person_id", "LEFT"), 5),
                ("Join and Where on the other table", () => people().Join("sales", "id", "person_id").Where("kind", "a").Where("name", "ann"), 2),
                ("GroupBy", () => sales().Select("person_id").GroupBy("person_id"), 3),
                ("two columns", () => sales().Select("person_id", "kind").GroupBy("person_id", "kind"), 4),
                ("GroupBy, Where and Having", () => sales().Select("person_id", "COUNT(*) AS n").Where("total", ">", 5).GroupBy("person_id").Having("COUNT(*)", ">", 1), 1),
                ("Having by its other name", () => sales().Select("person_id", "SUM(total) AS spent").GroupBy("person_id").Having("spent", ">", 50), 2),
                ("Join and GroupBy", () => people().Select("name", "SUM(total) AS spent").Join("sales", "id", "person_id").GroupBy("name").OrderBy("name"), 2),
                ("no group", () => sales().Select("person_id").GroupBy("person_id").Having("COUNT(*)", ">", 9), 0),
            })
            {
                AssertEqual(want, (long)make().Get().Count, what + ": Get");
                AssertEqual(want, make().Count(), what + ": Count");
                AssertEqual(want > 0, make().Exists(), what + ": Exists");
                AssertEqual(want, make().Limit(1).Count(), what + ": Count leaves out Limit");
                AssertEqual(want, Convert.ToInt64(make().Paginate(1, 2)["total"]), what + ": Paginate");
            }
            AssertEqual(3L, sales().GroupBy("person_id").Count(), "groups without Select");
            var joined = () => people().Join("sales", "id", "person_id");
            AssertEqual("65,16.25,5,30", string.Join(",", new[] { joined().Sum("total"), joined().Avg("total"), joined().Min("total"), joined().Max("total") }
                .Select(v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture))));
            foreach (var (what, act) in new (string, Func<Lyn.Db.LynDb.Query, object?>)[] { ("Sum", q => q.Sum("total")), ("Avg", q => q.Avg("total")), ("Min", q => q.Min("total")), ("Max", q => q.Max("total")) })
            {
                foreach (var (part, q) in new[] { ("GroupBy", sales().GroupBy("person_id")), ("Having", sales().Having("COUNT(*)", ">", 0)) })
                {
                    string said = "";
                    try { act(q); } catch (InvalidOperationException e) { said = e.Message; }
                    AssertEqual($"{what}() can't follow {part}(), which gives a value for each group: use Select(\"{what.ToUpperInvariant()}(total) AS result\") and Get()", said);
                }
            }
        });
        LynReset.All();

        Test("Update and Delete refuse Limit, Offset, Join and GroupBy instead of changing every row that matches", () =>
        {
            Lyn.Db.LynDb.Connect(Path.Combine(MakeTempDir("lyncs_only_"), "app.db"));
            Lyn.Db.LynDb.Schema.Create("notes", t => t.Id().String("title").Integer("user_id"));
            var q = () => Lyn.Db.LynDb.Table("notes").Where("user_id", 1);
            foreach (string title in new[] { "a", "b", "c" })
                q().Insert(new Dictionary<string, object?> { ["title"] = title, ["user_id"] = 1 });
            string Titles() => string.Join(",", Lyn.Db.LynDb.Table("notes").OrderBy("id").Pluck("title"));
            var change = new Dictionary<string, object?> { ["title"] = "x" };
            foreach (var (part, make) in new (string, Func<Lyn.Db.LynDb.Query>)[]
            {
                ("Limit", () => q().Limit(1)), ("Limit", () => q().Limit(0)), ("Offset", () => q().Offset(1)), ("Offset", () => q().Offset(0)),
                ("Join", () => q().Join("notes", "id", "id")), ("GroupBy", () => q().GroupBy("user_id")), ("Having", () => q().Having("COUNT(*)", ">", 0)),
            })
            {
                foreach (var (what, act) in new (string, Action)[] { ("Delete", () => make().Delete()), ("Update", () => make().Update(change)) })
                {
                    string said = "";
                    try { act(); } catch (InvalidOperationException e) { said = e.Message; }
                    AssertTrue(said.StartsWith($"{what}() can't follow {part}()", StringComparison.Ordinal) && said.Contains("WhereIn("), $"{what} after {part}: {said}");
                    AssertEqual("a,b,c", Titles(), $"{what} after {part} changed rows");
                }
            }
            // First and Paginate leave no limit behind: the same query can be used for a change
            var one = q().Where("title", "a");
            AssertEqual("a", one.First()!["title"]);
            AssertEqual(1, one.Update(change));
            var all = q();
            all.Paginate(2, 1);
            AssertEqual(3, all.Get().Count);
            AssertEqual(1, Lyn.Db.LynDb.Table("notes").WhereIn("id", q().OrderBy("id").Limit(1).Pluck("id")).Delete());
            AssertEqual("b,c", Titles());
            AssertEqual(2, all.OrderBy("id").Delete());
            AssertEqual("", Titles());
        });
        LynReset.All();

        Test("F19 AfterCommit runs after the outermost COMMIT, never after a rollback (or a rolled-back savepoint)", () =>
        {
            Lyn.Db.LynDb.Connect(Path.Combine(MakeTempDir("lyncs_ac_"), "app.db"));
            Lyn.Db.LynDb.Schema.Create("t", t => t.Id().String("v"));
            var ran = new List<string>();
            Lyn.Db.LynDb.AfterCommit(() => ran.Add("now"));
            AssertEqual("now", string.Join(",", ran), "no transaction: at once");
            Lyn.Db.LynDb.Transaction(c =>
            {
                c.Table("t").Insert(new Dictionary<string, object?> { ["v"] = "x" });
                c.AfterCommit(() => ran.Add("outer"));
                try
                {
                    c.Transaction<int>(inner => { inner.AfterCommit(() => ran.Add("inner-rolled-back")); throw new InvalidOperationException("no"); });
                }
                catch (InvalidOperationException) { }
                c.Transaction(inner => { inner.AfterCommit(() => ran.Add("inner-kept")); return 0; });
                AssertEqual("now", string.Join(",", ran), "nothing before COMMIT");
            });
            AssertEqual("now,outer,inner-kept", string.Join(",", ran));
            AssertThrows<InvalidOperationException>(() => Lyn.Db.LynDb.Transaction(c =>
            {
                c.AfterCommit(() => ran.Add("rolled-back"));
                throw new InvalidOperationException("abort");
            }));
            AssertEqual("now,outer,inner-kept", string.Join(",", ran));
        });
        LynReset.All();
    }

    private const string DbStartup = """
        using System.IO;
        using Lyn.Db;
        using Lyn.Http;

        public static class LynStartup
        {
            public static void Configure(LynApp app) =>
                LynDb.Connect(Path.Combine(app.Config.Root, "data", "app.sqlite"));
        }
        """;

    private static void Generators()
    {
        Test("F42 make:crud writes a migration and a page; `lyncs migrate` creates the table and the page works", () =>
        {
            string dir = Project("src/LynStartup.cs", DbStartup, "lyn.json", "{}");
            var made = Cli("make:crud", "notes", dir, "--public", "--fields=title:string,done:bool,qty:int");
            AssertEqual(0, made.Code, made.Err);
            AssertTrue(File.Exists(Path.Combine(dir, "ui", "pages", "notes.lyncs")));
            AssertEqual(1, Directory.GetFiles(Path.Combine(dir, "database", "migrations"), "M*_create_notes.cs").Length);
            AssertEqual(1, Cli("make:crud", "notes", dir).Code, "an existing page is kept without --force");

            var status = Cli("migrate:status", dir);
            AssertEqual(0, status.Code, status.Err);
            AssertContains(status.Out, "[pending] ");
            LynReset.All();
            var up = Cli("migrate", dir);
            AssertEqual(0, up.Code, up.Err);
            AssertContains(up.Out, "Migrated: ");
            AssertContains(up.Out, "_create_notes");
            LynReset.All();
            AssertContains(Cli("migrate", dir).Out, "Nothing to migrate.");
            LynReset.All();

            var app = LynApp.FromDir(dir);
            AssertTrue(app.RunStartup());
            var t = new LynAppTester(app);
            t.Get("/notes").AssertOk().AssertSee("<h1>Notes</h1>");
            var created = t.Rpc("createNote", new Dictionary<string, object?> { ["title"] = "Milk", ["done"] = true, ["qty"] = 2 }).AssertOk().Json();
            AssertContains(LynJson.Stringify(created["result"]), "Milk");
            AssertEqual(1L, Lyn.Db.LynDb.Table("notes").Count());
            t.Rpc("createNote", new Dictionary<string, object?> { ["title"] = "", ["done"] = false, ["qty"] = 1 }).AssertStatus(422);
            long id = Convert.ToInt64(Lyn.Db.LynDb.Table("notes").First()!["id"]);
            t.Rpc("deleteNote", id.ToString()).AssertOk();
            AssertEqual(0L, Lyn.Db.LynDb.Table("notes").Count());
            app.Project.Dispose();
            LynReset.All();

            var down = Cli("migrate:rollback", dir);
            AssertEqual(0, down.Code, down.Err);
            AssertContains(down.Out, "Rolled back: ");
            LynReset.All();
            Lyn.Db.LynDb.Connect(Path.Combine(dir, "data", "app.sqlite"));
            AssertFalse(Lyn.Db.LynDb.HasTable("notes"));
        });
        LynReset.All();

        Test("F42 `lyncs new --saas` makes a database app that works after `lyncs migrate`, its projects for people who are signed in", () =>
        {
            string dir = Path.Combine(MakeTempDir("lyncs_saas_"), "app");
            var made = Cli("new", dir, "--saas");
            AssertEqual(0, made.Code, made.Err);
            AssertContains(made.Out, " migrate\n");
            AssertEqual(0, Cli("check", dir).Code);
            var up = Cli("migrate", dir);
            AssertEqual(0, up.Code, up.Err);
            AssertContains(up.Out, "_create_projects");
            LynReset.All();
            var app = LynApp.FromDir(dir);
            AssertTrue(app.RunStartup());
            var t = new LynAppTester(app);
            t.Rpc("addProject", "Apollo").AssertStatus(401);
            AssertEqual(0L, Lyn.Db.LynDb.Table("projects").Count());
            t.ActingAs(new Dictionary<string, object?> { ["id"] = 1L, ["name"] = "Ada" });
            t.Get("/projects").AssertOk().AssertSee("<h1>Projects</h1>");
            t.Rpc("addProject", "Apollo").AssertOk();
            AssertEqual(1L, Lyn.Db.LynDb.Table("projects").Count());
            app.Project.Dispose();
        });
        LynReset.All();

        Test("F42 make:model --migration, make:migration and make:job write code that compiles with the app", () =>
        {
            string dir = Project("src/LynStartup.cs", DbStartup, "lyn.json", "{}",
                "ui/pages/index.lyncs", "public LynNode Home() => <p>{Task.Model.All().Count}</p>;\n");
            AssertEqual(0, Cli("make:model", "Task", dir, "--fields=title:string,priority:int", "--migration").Code);
            AssertTrue(File.Exists(Path.Combine(dir, "src", "Models", "Task.cs")));
            AssertEqual(0, Cli("make:migration", "add_index_to_tasks", dir).Code);
            var job = Cli("make:job", "SendDigest", dir);
            AssertEqual(0, job.Code, job.Err);
            AssertContains(File.ReadAllText(Path.Combine(dir, "src", "Jobs", "SendDigestJob.cs")), "LynQueue.Define(\"send_digest\"");
            var up = Cli("migrate", dir);
            AssertEqual(0, up.Code, up.Err + up.Out);
            AssertContains(up.Out, "_create_tasks");
            AssertContains(up.Out, "_add_index_to_tasks");
            LynReset.All();
            var app = LynApp.FromDir(dir);
            AssertTrue(app.RunStartup());
            Lyn.Db.LynDb.Table("tasks").Insert(new Dictionary<string, object?> { ["title"] = "a", ["priority"] = 1 });
            new LynAppTester(app).Get("/").AssertOk().AssertSee("<p>1</p>");
            app.Project.Dispose();
        });
        LynReset.All();
    }

    /// <summary>A local fake OAuth provider on 127.0.0.1:4712: token, profile and emails endpoints.</summary>
    private sealed class FakeProvider : IDisposable
    {
        private readonly System.Net.HttpListener _listener = new();
        private readonly Thread _thread;
        public readonly List<string> TokenForms = new();
        public string Profile = "{\"id\":42,\"login\":\"octo\",\"email\":\"public@example.com\",\"avatar_url\":\"https://x/a.png\"}";
        public string Emails = "[{\"email\":\"other@example.com\",\"verified\":true,\"primary\":false},{\"email\":\"main@example.com\",\"verified\":true,\"primary\":true}]";
        public int TokenStatus = 200;
        public const string Base = "http://127.0.0.1:4712";

        public FakeProvider()
        {
            _listener.Prefixes.Add(Base + "/");
            _listener.Start();
            _thread = new Thread(Loop) { IsBackground = true };
            _thread.Start();
        }

        private void Loop()
        {
            while (_listener.IsListening)
            {
                System.Net.HttpListenerContext ctx;
                try { ctx = _listener.GetContext(); } catch { return; }
                string path = ctx.Request.Url!.AbsolutePath;
                string auth = ctx.Request.Headers["Authorization"] ?? "";
                string body;
                int status = 200;
                if (path == "/token")
                {
                    using var r = new StreamReader(ctx.Request.InputStream);
                    lock (TokenForms) TokenForms.Add(r.ReadToEnd());
                    status = TokenStatus;
                    body = "{\"access_token\":\"at-1\",\"refresh_token\":\"rt-1\",\"expires_in\":3600}";
                }
                else if (auth != "Bearer at-1") { status = 401; body = "{}"; }
                else body = path == "/user" ? Profile : path == "/emails" ? Emails : "{}";
                ctx.Response.StatusCode = status;
                byte[] bytes = Encoding.UTF8.GetBytes(body);
                ctx.Response.ContentType = "application/json";
                ctx.Response.OutputStream.Write(bytes);
                ctx.Response.Close();
            }
        }

        public void Dispose() { _listener.Stop(); _listener.Close(); }
    }

    private static LynRequest Callback(string query, string? cookie) =>
        new("GET", "/auth/callback", query, cookie is null ? H("Host", "localhost") : H("Host", "localhost", "Cookie", cookie), Array.Empty<byte>(), "127.0.0.1");

    private static void OAuth()
    {
        Test("F31 OAuthRedirect + OAuthCallback: state cookie, code + PKCE exchange, profile, verified email only", () =>
        {
            Environment.SetEnvironmentVariable("LYN_APP_SECRET", "align-test-secret-0123456789abcdef0123456789");
            using var fake = new FakeProvider();
            try
            {
                var gh = new Lyn.Auth.LynAuth.OAuthProvider("github", FakeProvider.Base + "/authorize", FakeProvider.Base + "/token",
                    FakeProvider.Base + "/user", "cid", "csecret", "https://app.example/auth/callback", "read:user", FakeProvider.Base + "/emails");
                var redirect = Lyn.Auth.LynAuth.OAuthRedirect(gh);
                AssertEqual(302, redirect.Status);
                string location = redirect.Header("Location")!;
                AssertContains(location, "code_challenge_method=S256");
                string state = Uri.UnescapeDataString(System.Text.RegularExpressions.Regex.Match(location, "[?&]state=([^&]+)").Groups[1].Value);
                string setCookie = redirect.SetCookies.Single();
                AssertContains(setCookie, "HttpOnly");
                AssertContains(setCookie, "Secure");
                string cookie = setCookie.Split(';')[0];

                var user = Lyn.Auth.LynAuth.OAuthCallback(gh, Callback("code=c-1&state=" + Uri.EscapeDataString(state), cookie));
                AssertEqual("42", user.Id);
                AssertEqual("main@example.com", user.Email, "the verified primary address from the emails list");
                AssertEqual(null, user.UnverifiedEmail);
                AssertEqual("octo", user.Name);
                AssertEqual("https://x/a.png", user.Avatar);
                AssertEqual("at-1", user.AccessToken);
                AssertEqual("rt-1", user.RefreshToken);
                AssertEqual(3600L, user.ExpiresIn);
                string form = fake.TokenForms.Single();
                AssertContains(form, "grant_type=authorization_code");
                AssertContains(form, "code=c-1");
                AssertContains(form, "code_verifier=");
                AssertContains(form, "client_secret=csecret");

                AssertThrows<InvalidOperationException>(() => Lyn.Auth.LynAuth.OAuthCallback(gh, Callback("code=c-1&state=" + Uri.EscapeDataString(state), cookie)),
                    "the state cookie works once");
                var again = Lyn.Auth.LynAuth.OAuthRedirect(gh).SetCookies.Single().Split(';')[0];
                AssertThrows<InvalidOperationException>(() => Lyn.Auth.LynAuth.OAuthCallback(gh, Callback("code=c-1&state=forged", again)), "state mismatch");
                AssertThrows<InvalidOperationException>(() => Lyn.Auth.LynAuth.OAuthCallback(gh, Callback("code=c-1&state=" + Uri.EscapeDataString(state), null)), "no cookie");
                AssertThrows<InvalidOperationException>(() => Lyn.Auth.LynAuth.OAuthCallback(gh, Callback("error=access_denied", again)), "the provider's error");
                var google = gh with { Name = "google", EmailsUrl = null };
                AssertThrows<InvalidOperationException>(() => Lyn.Auth.LynAuth.OAuthCallback(google, Callback("code=c-1&state=" + Uri.EscapeDataString(state), again)),
                    "a cookie for another provider");
                AssertEqual(1, fake.TokenForms.Count, "no exchange happened for a refused callback");

                // Without the provider's word an address is only "unverified"
                fake.Emails = "[{\"email\":\"public@example.com\",\"verified\":false}]";
                var unverified = Lyn.Auth.LynAuth.OAuthCallback(gh, "c-2", "s", "s", "v");
                AssertEqual(null, unverified.Email);
                AssertEqual("public@example.com", unverified.UnverifiedEmail);
                fake.Profile = "{\"sub\":\"g-1\",\"email\":\"g@example.com\",\"email_verified\":true,\"name\":\"G\",\"picture\":\"https://x/g.png\"}";
                var g = Lyn.Auth.LynAuth.OAuthCallback(google, "c-3", "s", "s", "v");
                AssertEqual("g-1", g.Id);
                AssertEqual("g@example.com", g.Email);
                fake.TokenStatus = 400;
                AssertThrows<InvalidOperationException>(() => Lyn.Auth.LynAuth.OAuthCallback(google, "c-4", "s", "s", "v"), "a failed exchange");
            }
            finally
            {
                Environment.SetEnvironmentVariable("LYN_APP_SECRET", null);
            }
        });
        LynReset.All();
    }

    private static void DirtyTracking()
    {
        Test("F22 Model.Dirty/IsDirty/Save: only the changed columns are written; nothing when nothing changed", () =>
        {
            Lyn.Db.LynDb.Connect(Path.Combine(MakeTempDir("lyncs_dirty_"), "app.db"));
            Lyn.Db.LynDb.Schema.Create("tasks", t => t.Id().String("title").Integer("priority", defaultVal: 0).Boolean("done").Float("score", defaultVal: 0));
            var tasks = new Lyn.Db.LynDb.Model("tasks").Fillable("title", "priority", "done", "score");
            var created = tasks.Create(new Dictionary<string, object?> { ["title"] = "a", ["priority"] = 2, ["done"] = false, ["score"] = 1.5 });
            var before = tasks.FindOrFail(created["id"]!);

            var same = new Dictionary<string, object?>(before) { ["priority"] = 2, ["done"] = false, ["score"] = 1.5m };
            AssertFalse(tasks.IsDirty(before, same), "2 == 2L, false == 0, 1.5m == 1.5");
            AssertEqual(0, tasks.Save(before, same));

            var task = new Dictionary<string, object?>(before) { ["title"] = "b", ["done"] = true };
            AssertEqual("done,title", string.Join(",", tasks.Dirty(before, task).Keys.OrderBy(k => k)));
            AssertTrue(tasks.IsDirty(before, task, "title"));
            AssertFalse(tasks.IsDirty(before, task, "priority"));

            // Someone else changes priority meanwhile: Save leaves it alone (Update with the whole row would not)
            Lyn.Db.LynDb.Table("tasks").Where("id", created["id"]).Update(new Dictionary<string, object?> { ["priority"] = 9 });
            AssertEqual(1, tasks.Save(before, task));
            var after = tasks.FindOrFail(created["id"]!);
            AssertEqual("b", after["title"]);
            AssertEqual(9L, Convert.ToInt64(after["priority"]));
            AssertEqual(1L, Convert.ToInt64(after["done"]));
        });
        LynReset.All();
    }
}
