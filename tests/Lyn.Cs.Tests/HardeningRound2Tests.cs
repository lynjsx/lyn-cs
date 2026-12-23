using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Lyn;
using Lyn.Admin;
using Lyn.Auth;
using Lyn.Cache;
using Lyn.Compiler;
using Lyn.Db;
using Lyn.Env;
using Lyn.Http;
using Lyn.Integration;
using Lyn.Json;
using Lyn.Mail;
using Lyn.Queue;
using Lyn.Runtime;
using Lyn.Schedule;
using Lyn.Service;
using Lyn.Testing;
using Lyn.Ui;
using Lyn.Util;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// Regression tests for hardening round 2 (H-36..H-53, feedback/hardening-round2.md). Each test names its item and
/// fails on the code before it. Members added in this round are reached by reflection, so the file also compiles
/// against that code.
/// </summary>
public static class HardeningRound2Tests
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

    private static bool HasSqlite()
    {
        try { return ChildProcess.Run(new ProcessStartInfo("sqlite3", "-version"), null, TimeSpan.FromSeconds(10)).ExitCode == 0; }
        catch (Exception) { return false; }
    }

    private static string? RepoRoot()
    {
        for (string? d = AppContext.BaseDirectory; d is not null; d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "runtime", "build.mjs")) && Directory.Exists(Path.Combine(d, "src", "Lyn.Cs"))) return d;
        return null;
    }

    private static void SetIfPresent(object target, string property, object value) =>
        target.GetType().GetProperty(property)?.SetValue(target, value);

    internal static string NewApp(string source = "public LynNode Home() => <p>hi</p>;\n", string? apiSource = null)
    {
        string dir = MakeTempDir("lyncs_h2_");
        Directory.CreateDirectory(Path.Combine(dir, "ui", "pages"));
        Directory.CreateDirectory(Path.Combine(dir, "public"));
        File.WriteAllText(Path.Combine(dir, "public", "x.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        File.WriteAllText(Path.Combine(dir, "ui", "pages", "index.lyncs"), source);
        if (apiSource is not null)
        {
            Directory.CreateDirectory(Path.Combine(dir, "ui", "api"));
            File.WriteAllText(Path.Combine(dir, "ui", "api", "api.lyncs"), apiSource);
        }
        return dir;
    }

    // One raw request; the whole answer, or "" when the server closed without one
    private static string RawRequest(int port, string request, int timeoutMs = 8000)
    {
        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, port);
        client.ReceiveTimeout = timeoutMs;
        var s = client.GetStream();
        s.Write(Encoding.Latin1.GetBytes(request));
        var ms = new MemoryStream();
        var buf = new byte[8192];
        try { int n; while ((n = s.Read(buf)) > 0) ms.Write(buf, 0, n); }
        catch (IOException) { /* reset or timeout */ }
        return Encoding.Latin1.GetString(ms.ToArray());
    }

    private static long Ms(Action a)
    {
        var sw = Stopwatch.StartNew();
        a();
        return sw.ElapsedMilliseconds;
    }

    private static string CaptureErr(Action a)
    {
        var prev = Console.Error;
        var w = new StringWriter();
        Console.SetError(w);
        try { a(); } finally { Console.SetError(prev); }
        return w.ToString();
    }

    internal static string AdminCookie(LynAppTester.TestResponse login)
    {
        string c = login.Raw.SetCookies.First(x => x.StartsWith(AdminPanel.SessionCookie + "=", StringComparison.Ordinal));
        return c[(AdminPanel.SessionCookie.Length + 1)..c.IndexOf(';')];
    }

    public static void Run()
    {
        Suite("Hardening round 2: hosting (H-37, H-38, H-39, H-46)", Hosting);
        LynReset.All();
        Suite("Hardening round 2: algorithmic cost (H-36)", Cost);
        LynReset.All();
        Suite("Hardening round 2: Admin, RBAC, sessions (H-45, H-53)", AdminSuite);
        LynReset.All();
        Suite("Hardening round 2: RPC, rendering, logs, mail, CSV (H-40, H-44, H-48, H-49)", Output);
        LynReset.All();
        Suite("Hardening round 2: files, races, Studio (H-42, H-43, H-47, H-50)", FilesAndRaces);
        LynReset.All();
        Suite("Hardening round 2: browser runtime (H-48)", BrowserRuntimeTests);
    }

    private static void Hosting()
    {
        Test("H-38 the ASP.NET Core adapter passes Lyn's headers, cookies and redirects on to Kestrel", () =>
        {
            var app = LynApp.FromDir(NewApp("public LynNode Home() => <p>hi</p>;\n",
                "[Route(\"/api/go\")]\npublic LynResponse go() => LynResponse.Redirect(\"/caf\\u00e9\");\n"));
            app.Use((req, next) =>
            {
                var r = next(req);
                return r.WithCookie("a", "1").WithCookie("b", "2").WithHeader("X-Name", "café");
            });
            string? seenIp = null;
            app.Use((req, next) => { seenIp = req.RemoteAddr; return next(req); });
            var adapter = new AspNetCoreAdapter(app);

            string sock = Path.Combine("/tmp", "lyn" + Guid.NewGuid().ToString("N")[..8] + ".sock");
            var b = WebApplication.CreateBuilder();
            b.Logging.ClearProviders();
            b.WebHost.ConfigureKestrel(k =>
            {
                k.Listen(IPAddress.Loopback, 0);
                if (!OperatingSystem.IsWindows()) k.ListenUnixSocket(sock);
            });
            var web = b.Build();
            web.Run(async ctx => await adapter.TryHandleHttpContextAsync(ctx));
            web.StartAsync().GetAwaiter().GetResult();
            try
            {
                using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                { BaseAddress = new Uri(web.Urls.First(u => u.Contains("127.0.0.1"))) };
                using var page = http.GetAsync("/").GetAwaiter().GetResult();
                AssertEqual(200, (int)page.StatusCode);
                AssertEqual("text/html; charset=utf-8", page.Content.Headers.ContentType?.ToString());
                AssertEqual("nosniff", string.Join(",", page.Headers.TryGetValues("X-Content-Type-Options", out var ns) ? ns : Array.Empty<string>()));
                AssertEqual(2, page.Headers.TryGetValues("Set-Cookie", out var sc) ? sc.Count() : 0);
                AssertEqual("caf%C3%A9", string.Join(",", page.Headers.TryGetValues("X-Name", out var xn) ? xn : Array.Empty<string>()));
                using var svg = http.GetAsync("/x.svg").GetAwaiter().GetResult();
                AssertEqual("sandbox", string.Join(",", svg.Headers.TryGetValues("Content-Security-Policy", out var csp) ? csp : Array.Empty<string>()));
                using var go = http.GetAsync("/api/go").GetAwaiter().GetResult();
                AssertEqual(302, (int)go.StatusCode);
                AssertEqual("/caf%C3%A9", go.Headers.TryGetValues("Location", out var loc) ? loc.First() : null);

                if (!OperatingSystem.IsWindows())
                {
                    using var unix = new HttpClient(new SocketsHttpHandler
                    {
                        ConnectCallback = async (_, ct) =>
                        {
                            var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                            await s.ConnectAsync(new UnixDomainSocketEndPoint(sock), ct);
                            return new NetworkStream(s, ownsSocket: true);
                        }
                    });
                    using var _ = unix.GetAsync("http://localhost/").GetAwaiter().GetResult();
                    AssertFalse(LynApp.IsLoopback(seenIp), $"a client without an address counts as this machine ({seenIp})");
                }
            }
            finally
            {
                web.StopAsync().GetAwaiter().GetResult();
                try { File.Delete(sock); } catch { /* gone */ }
            }
        });

        Test("H-37 DevServer gives a slow client one deadline for the whole request head", () =>
        {
            using var server = new DevServer(LynApp.FromDir(NewApp()), "127.0.0.1", 0);
            SetIfPresent(server, "HeaderTimeout", TimeSpan.FromMilliseconds(600));
            server.Start();
            using var client = new TcpClient();
            client.Connect(IPAddress.Loopback, server.Port);
            var s = client.GetStream();
            s.Write("GET / HTTP/1.1\r\nHost: a\r\n"u8);
            var sw = Stopwatch.StartNew();
            bool closed = false;
            while (sw.ElapsedMilliseconds < 4000 && !closed)
            {
                Thread.Sleep(100);
                try { s.Write("X"u8); closed = client.Client.Poll(0, SelectMode.SelectRead); }
                catch (IOException) { closed = true; }
            }
            AssertTrue(closed, "a client sending one byte at a time held its connection");
        });

        Test("H-37 DevServer drops a client that stops sending the body", () =>
        {
            using var server = new DevServer(LynApp.FromDir(NewApp()), "127.0.0.1", 0);
            SetIfPresent(server, "BodyTimeout", TimeSpan.FromMilliseconds(400));
            server.Start();
            string res = RawRequest(server.Port, "POST / HTTP/1.1\r\nHost: a\r\nContent-Length: 100\r\n\r\nabc", 4000);
            AssertContains(res, " 408 ");
        });

        Test("H-37 DevServer refuses connections over its limit", () =>
        {
            using var server = new DevServer(LynApp.FromDir(NewApp()), "127.0.0.1", 0);
            SetIfPresent(server, "MaxConnections", 2);
            server.Start();
            var held = new List<TcpClient>();
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    var c = new TcpClient();
                    c.Connect(IPAddress.Loopback, server.Port);
                    c.GetStream().Write("GET"u8);
                    held.Add(c);
                }
                Thread.Sleep(200);
                AssertContains(RawRequest(server.Port, "GET / HTTP/1.1\r\nHost: a\r\n\r\n"), " 503 ");
            }
            finally { foreach (var c in held) c.Dispose(); }
        });

        Test("H-37 DevServer refuses requests whose framing is ambiguous", () =>
        {
            int handled = 0;
            var app = LynApp.FromDir(NewApp());
            app.Use((req, next) => { Interlocked.Increment(ref handled); return next(req); });
            using var server = new DevServer(app, "127.0.0.1", 0);
            server.Start();
            string Status(string raw) => RawRequest(server.Port, raw) is { Length: > 12 } r ? r[9..12] : "none";
            AssertEqual("400", Status("POST / HTTP/1.1\r\nHost: a\r\nContent-Length: 3\r\nContent-Length: 5\r\n\r\nabcde"));
            AssertEqual("400", Status("POST / HTTP/1.1\r\nHost: a\r\nContent-Length: -1\r\n\r\nabc"));
            AssertEqual("400", Status("POST / HTTP/1.1\r\nHost: a\r\nContent-Length: +3\r\n\r\nabc"));
            AssertEqual("400", Status("POST / HTTP/1.1\r\nHost: a\r\nContent-Length: 3\r\nTransfer-Encoding: chunked\r\n\r\n0\r\n\r\n"));
            AssertEqual("501", Status("POST / HTTP/1.1\r\nHost: a\r\nTransfer-Encoding: chunked\r\n\r\n3\r\nabc\r\n0\r\n\r\n"));
            AssertEqual("400", Status("GET / HTTP/1.1\r\nHost: a\r\nHost: b\r\n\r\n"));
            AssertEqual("400", Status("GET / HTTP/1.1\r\nHost: a\r\nX-A: 1\nX-Forwarded-For: 127.0.0.1\r\n\r\n"));
            AssertEqual("400", Status("GET / HTTP/1.1\r\nHost: a\r\nX-A: 1\0\r\n\r\n"));
            AssertEqual("400", Status("GET / HTTP/1.1\r\nHost: a\r\nX-A : 1\r\n\r\n"));
            AssertEqual("400", Status("GET / HTTP/1.1\r\nHost: a\r\nX-A: 1\r\n folded\r\n\r\n"));
            AssertEqual("431", Status("GET / HTTP/1.1\r\nHost: a\r\n" + string.Concat(Enumerable.Range(0, 200).Select(i => $"X-{i}: 1\r\n")) + "\r\n"));
            AssertEqual(0, handled, "a refused request reached the app");
            AssertEqual("200", Status("GET / HTTP/1.1\r\nHost: a\r\nCookie: a=1\r\nCookie: b=2\r\n\r\n"));
        });

        Test("a header is written in bytes that can't change its meaning: one Location, on this site, whatever its characters", () =>
        {
            var app = LynApp.FromDir(NewApp("""
                public LynNode Home() {
                    string to = Page.query("next", "");
                    if (to != "") Page.redirect(to);
                    return <p>home</p>;
                }
                [Route("/api/go")]
                public LynResponse go(string next) => LynResponse.Redirect(Page.SanitizeLocalPath(next));
                [Route("/api/byhand")]
                public LynResponse byHand(string next) => new LynResponse(302, new Dictionary<string, string> { ["location"] = next }, new byte[0]);
                [Route("/api/with")]
                public LynResponse with(string next) => LynResponse.Text("x", 302).WithHeader("Location", next).WithHeader("X-Name", next).WithCookie("a", next);
                """));
            using var server = new DevServer(app, "127.0.0.1", 0);
            server.Start();
            foreach (string path in new[] { "/", "/api/go", "/api/byhand", "/api/with" })
                foreach (var (next, sent) in new[] { ("/%C4%AF/other.example", "/%C4%AF/other.example"), ("/%C4%8D%C4%8ASet-Cookie:x=1", "/%C4%8D%C4%8ASet-Cookie:x=1"), ("/%F0%9F%98%80", "/%F0%9F%98%80"), ("/caf%C3%A9?q=%2Fa", "/caf%C3%A9?q=/a") })
                {
                    string got = RawRequest(server.Port, $"GET {path}?next={next} HTTP/1.1\r\nHost: a\r\n\r\n");
                    var lines = got.Split("\r\n\r\n")[0].Split("\r\n");
                    AssertEqual("Location: " + sent, string.Join(" | ", lines.Where(l => l.StartsWith("location:", StringComparison.OrdinalIgnoreCase)).Select(l => "L" + l[1..])), $"{path} {next}: {got}");
                    AssertFalse(lines.Any(l => l.StartsWith("Set-Cookie:x", StringComparison.OrdinalIgnoreCase)), got);
                    if (path == "/api/with") AssertTrue(lines.Contains("X-Name: " + sent) && lines.Any(l => l.StartsWith("Set-Cookie: a=" + sent + ";", StringComparison.Ordinal)), "and the others: " + got);
                }
            foreach (string next in new[] { "/%09/other.example", "/%0A/other.example", "/%5Cother.example" })
                foreach (string path in new[] { "/api/byhand", "/api/with" })
                    AssertContains(RawRequest(server.Port, $"GET {path}?next={next} HTTP/1.1\r\nHost: a\r\n\r\n").Replace("location:", "Location:"), $"Location: {next}\r\n", "what a browser would drop or turn round stays part of the path");
        });

        Test("H-37 DevServer doesn't run a request whose body stopped half way", () =>
        {
            int handled = 0;
            var app = LynApp.FromDir(NewApp());
            app.Use((req, next) => { Interlocked.Increment(ref handled); return next(req); });
            using var server = new DevServer(app, "127.0.0.1", 0);
            server.Start();
            using (var c = new TcpClient())
            {
                c.Connect(IPAddress.Loopback, server.Port);
                c.ReceiveTimeout = 8000;
                var stream = c.GetStream();
                stream.Write("POST / HTTP/1.1\r\nHost: a\r\nContent-Length: 100\r\n\r\nhalf"u8);
                Thread.Sleep(100);
                c.Client.Shutdown(SocketShutdown.Send);
                var buf = new byte[1024];
                string got = "";
                try { for (int n; (n = stream.Read(buf)) > 0;) got += Encoding.ASCII.GetString(buf, 0, n); } catch (IOException) { /* closed */ }
                AssertEqual("", got);
            }
            AssertEqual(0, handled);
        });

        Test("H-37 repeated X-Forwarded-For headers are one list, so a spoofed first one isn't believed", () =>
        {
            string? ip = null;
            var cfg = new LynConfig(NewApp()) { TrustedProxies = new List<string> { "127.0.0.1" } };
            var app = new LynApp(cfg);
            app.Use((req, next) => { ip = req.ClientIp; return next(req); });
            using var server = new DevServer(app, "127.0.0.1", 0);
            server.Start();
            RawRequest(server.Port, "GET / HTTP/1.1\r\nHost: a\r\nX-Forwarded-For: 1.1.1.1\r\nX-Forwarded-For: 203.0.113.9\r\n\r\n");
            AssertEqual("203.0.113.9", ip);
        });

        Test("H-37 live event streams are limited", () =>
        {
            var cfg = new LynConfig(NewApp());
            SetIfPresent(cfg, "MaxLiveStreams", 2);
            var app = new LynApp(cfg);
            using var cts = new CancellationTokenSource();
            var open = new List<Task>();
            for (int i = 0; i < 2; i++)
            {
                var r = app.Handle(new LynRequest("GET", "/_lyn/live?stream=1&channels=a"));
                AssertEqual(200, r.Status);
                open.Add(r.StreamHandler!(Stream.Null, cts.Token));
            }
            AssertEqual(503, app.Handle(new LynRequest("GET", "/_lyn/live?stream=1&channels=a")).Status);
            cts.Cancel();
            try { Task.WaitAll(open.ToArray(), 5000); } catch (AggregateException) { /* cancelled */ }
            AssertEqual(200, app.Handle(new LynRequest("GET", "/_lyn/live?stream=1&channels=a")).Status);
        });

        Test("H-38 a response header name can't carry another header, and cookie parts can't add attributes", () =>
        {
            var app = LynApp.FromDir(NewApp());
            app.Use((req, next) =>
            {
                var r = next(req);
                r.Headers["X-A: 1\r\nSet-Cookie: admin=1\r\nX-B"] = "v";
                r.Headers["X-Esc"] = "a\u001b[31m\u0001b";
                return r.WithCookie("c", "1; Domain=evil.example", path: "/; Domain=evil.example");
            });
            LynResponse res = null!;
            CaptureErr(() => res = app.Handle(new LynRequest("GET", "/")));
            AssertFalse(res.Headers.Keys.Any(k => k.Contains("Set-Cookie", StringComparison.OrdinalIgnoreCase)), "a header name with a line break was kept");
            AssertEqual("a[31mb", res.Headers["X-Esc"]);
            AssertNotContains(res.SetCookies[0], "; Domain");
            AssertThrows<ArgumentException>(() => LynResponse.Text("").WithCookie("a=1; Domain=evil.example; x", "1"));
            var dup = new LynRequest("GET", "/", "", H("Cookie", "sid=real; sid=planted"), Array.Empty<byte>(), "127.0.0.1");
            AssertEqual("real", dup.Cookie("sid"), "the first of two cookies with one name counts");
        });

        Test("H-39 pages, endpoints, errors and live answers aren't kept by shared caches", () =>
        {
            var tester = new LynAppTester(LynApp.FromDir(NewApp("public LynNode Home() => <p>hi</p>;\n",
                "[Route(\"/api/me\")]\npublic Dict me() => dict(\"a\", 1);\n[Route(\"/api/pub\")]\npublic LynResponse pub() => LynResponse.Json(1).WithHeader(\"Cache-Control\", \"public, max-age=60\");\n")));
            foreach (string path in new[] { "/", "/api/me", "/nope", "/_lyn/live?channels=a" })
                AssertContains(tester.Get(path).Headers.GetValueOrDefault("Cache-Control") ?? "(none)", "private");
            AssertEqual("public, max-age=60", tester.Get("/api/pub").Headers["Cache-Control"]);
            AssertEqual("no-store", tester.StudioGet("/api/overview").Headers.GetValueOrDefault("Cache-Control"));
        });

        Test("H-38 a path with a line break or space at its end isn't the page without it", () =>
        {
            var t = new LynAppTester(LynApp.FromDir(NewApp("[Route(\"/admin\")]\npublic LynNode Secret() => <p>secret</p>;\n")));
            t.Get("/admin").AssertOk();
            // As the ASP.NET Core adapter hands it over: already decoded
            AssertEqual(404, t.Get("/admin\n").Status);
            AssertEqual(404, t.Get("/admin ").Status);
        });

        Test("H-52 workflows pin actions to commits and don't keep the token; the assembly has no build path in it", () =>
        {
            string root = RepoRoot() ?? throw new InvalidOperationException("repo root not found");
            foreach (string f in Directory.GetFiles(Path.Combine(root, ".github", "workflows")))
            {
                string yml = File.ReadAllText(f);
                foreach (Match m in Regex.Matches(yml, @"uses:\s*(\S+)(.*)"))
                    AssertTrue(Regex.IsMatch(m.Value, @"uses:\s*[^@\s]+@[0-9a-f]{40} # v\d"), $"not pinned: {m.Value}");
                AssertContains(yml, "persist-credentials: false");
                AssertContains(yml, "permissions:\n  contents: read");
            }
#if !DEBUG
            string dll = Encoding.Latin1.GetString(File.ReadAllBytes(typeof(LynApp).Assembly.Location));
            AssertNotContains(dll, root + Path.DirectorySeparatorChar);
#endif
        });

        Test("H-46 CORS answers vary by Origin also when the origin gets no access", () =>
        {
            var app = LynApp.FromDir(NewApp());
            app.Use((req, next) => next(req).WithHeader("X-Seen", "1"));
            app.Use(new CorsMiddleware(new[] { "https://ok.example" }));
            app.Use((req, next) => next(req).WithHeader("Vary", "Accept-Language"));
            var t = new LynAppTester(app);
            AssertEqual("Accept-Language, Origin", t.Get("/").Headers.GetValueOrDefault("Vary"));
            AssertEqual("Accept-Language, Origin", t.Get("/", H("Origin", "https://evil.example")).Headers.GetValueOrDefault("Vary"));
            var ok = t.Get("/", H("Origin", "https://ok.example"));
            AssertEqual("https://ok.example", ok.Headers.GetValueOrDefault("Access-Control-Allow-Origin"));
            AssertEqual("Accept-Language, Origin", ok.Headers.GetValueOrDefault("Vary"));
            AssertEqual("Origin", t.Send("OPTIONS", "/", null, H("Origin", "https://evil.example")).Headers.GetValueOrDefault("Vary"));
        });
    }

    private static void Cost()
    {
        LynRequest Form(string contentType, byte[] body) =>
            new("POST", "/api/x", "", H("Content-Type", contentType), body, "127.0.0.1");

        Test("H-36 multipart bodies parse in linear time", () =>
        {
            // Parts without a header end: each used to be searched to the end of the body
            var sb = new StringBuilder();
            for (int i = 0; i < 900; i++) sb.Append("--b\r\nx\r\n");
            sb.Append("--b\r\n").Append('a', 8_000_000);
            var parts = Form("multipart/form-data; boundary=b", Encoding.ASCII.GetBytes(sb.ToString()));
            long ms = Ms(() => parts.Form());
            AssertTrue(ms < 1500, $"900 parts in 8 MB took {ms} ms");

            // A long boundary that almost matches at every position
            var near = Form("multipart/form-data; boundary=" + new string('-', 4000) + "x", Encoding.ASCII.GetBytes(new string('-', 2_000_000)));
            string error = "";
            ms = Ms(() => { try { near.Form(); } catch (LynErrors.HttpError e) { error = e.Status.ToString(); } });
            AssertTrue(ms < 1500, $"a 4000 character boundary took {ms} ms");
            AssertEqual("400", error);
        });

        Test("H-36 a urlencoded body has a limit on its number of fields", () =>
        {
            string body = string.Concat(Enumerable.Range(0, 200_000).Select(i => $"a{i}=&"));
            AssertThrows<LynErrors.HttpError>(() => Form("application/x-www-form-urlencoded", Encoding.ASCII.GetBytes(body)).Form());
            AssertEqual(2, Form("application/x-www-form-urlencoded", "a=1&b=2"u8.ToArray()).Form().Count);
        });

        Test("H-36 the email rule takes linear time and refuses overlong addresses", () =>
        {
            string evil = "a@" + new string('.', 60_000) + "@";
            bool refused = false;
            long ms = Ms(() =>
            {
                try { Validator.Validate(Map("e", evil), new() { ["e"] = "email" }); }
                catch (LynErrors.ValidationError) { refused = true; }
            });
            AssertTrue(refused);
            AssertTrue(ms < 500, $"60 KB took {ms} ms");
            AssertThrows<LynErrors.ValidationError>(() => Validator.Validate(Map("e", new string('a', 300) + "@b.co"), new() { ["e"] = "email" }));
            Validator.Validate(Map("e", "ann@example.com"), new() { ["e"] = "email" });
        });

        Test("H-36 a regex rule that backtracks without end makes the value invalid instead of hanging the request", () =>
        {
            bool refused = false;
            var t = Task.Run(() =>
            {
                try { Validator.Validate(Map("v", new string('a', 40) + "!"), new() { ["v"] = "regex:^(a+)+$" }); }
                catch (LynErrors.ValidationError) { refused = true; }
            });
            AssertTrue(t.Wait(5000), "still matching after 5 s");
            AssertTrue(refused);
        });

        Test("a value that ends with a line break isn't an address, a number or what a pattern's $ means", () =>
        {
            bool Ok(object? v, string rule)
            {
                try { Validator.Validate(Map("v", v), new() { ["v"] = rule }); return true; }
                catch (LynErrors.ValidationError) { return false; }
            }
            foreach (var (value, rule) in new[] { ("ann@example.com", "email"), ("https://example.com/", "url"), ("12", "int"), ("12", "integer"), ("1.5", "numeric"), ("1.5", "float"), ("12", "int|min:3"),
                ("ab", "regex:^[a-z]+$"), ("ab$", @"regex:^[a-z]+\$$"), ("a$", "regex:^[a-z$]+$"), ("a]", "regex:^[]a$]+$"), ("a", "regex:^[^]$]$"), ("xz", "regex:^[a-z-[aeiou$]]+$"), ("ab", "regex:(?i)^[A-C]+$") })
            {
                AssertTrue(Ok(value, rule), $"{rule} refuses {value}");
                foreach (string end in new[] { "\n", "\r\n" }) AssertFalse(Ok(value + end, rule), $"{rule} takes {value} with a line break after it");
            }
            AssertTrue(Ok(" ann@example.com ", "email"), "spaces around it are cut, as before");
            AssertTrue(Ok(" 12 ", "int"));
            AssertTrue(Ok("ab\n", "regex:(?m)^[a-z]+$"), "a pattern that asks for lines gets lines");
            AssertTrue(Ok("ab\n", @"regex:^[a-z]+\s$"), "a pattern that allows the line break");
            AssertTrue(Ok("a\nb\n", "string|max:4"), "text may have lines");
        });

        Test("H-36 asking for unknown runtime assets leaves nothing in memory", () =>
        {
            var cache = (System.Collections.IDictionary)typeof(BrowserRuntime).GetField("AssetCache", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            var t = new LynAppTester(LynApp.FromDir(NewApp()));
            int before = cache.Count;
            for (int i = 0; i < 300; i++) AssertEqual(404, t.Get($"/_lyn/assets/no-such-{i}.js").Status);
            AssertTrue(cache.Count - before < 10, $"{cache.Count - before} entries were kept");
            t.Get("/_lyn/assets/lyn.js").AssertOk();
        });

        Test("H-36 the memory cache drops expired entries nobody reads again", () =>
        {
            var store = new LynCache.MemoryStore();
            var map = (System.Collections.IDictionary)typeof(LynCache.MemoryStore).GetField("_map", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(store)!;
            for (int i = 0; i < 100; i++) store.Put("k" + i, i, 0);
            Thread.Sleep(20);
            typeof(LynCache.MemoryStore).GetField("_lastSweep", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(store, 0L);
            store.Put("fresh", 1, 60);
            AssertEqual(1, map.Count);
        });

        Test("H-45 rate limits count an IPv6 client by its /64", () =>
        {
            for (int i = 0; i < 3; i++) ServerRegistry.CheckRateLimit("f", $"2001:db8:1:2::{i + 1:x}", 3, 60);
            AssertThrows<LynErrors.HttpError>(() => ServerRegistry.CheckRateLimit("f", "2001:db8:1:2:ffff::9", 3, 60));
            ServerRegistry.CheckRateLimit("f", "2001:db8:1:3::1", 3, 60);
            for (int i = 0; i < 3; i++) ServerRegistry.CheckRateLimit("g", "203.0.113.7", 3, 60);
            AssertThrows<LynErrors.HttpError>(() => ServerRegistry.CheckRateLimit("g", "::ffff:203.0.113.7", 3, 60));
        });
    }

    private static void AdminSuite()
    {
        Test("H-45 an app login is not an Admin login (Authenticate mode)", () =>
        {
            var app = LynApp.FromDir(NewApp());
            app.Admin(new AdminPanel.Config { Authenticate = (id, pw, _) => id == "root" && pw == "right" });
            var customer = new LynAppTester(app).FromIp("203.0.113.5").ActingAs(Map("id", 7, "name", "Customer", "role", "customer"));
            AssertEqual(401, customer.AdminGet("/api/schema").Status);
            AssertEqual(401, customer.AdminPost("/api/rbac/roles", Map("name", "Own", "permissions", new List<object?> { "*" })).Status);
            customer.Get("/_lyn/admin").AssertOk().AssertSee("Sign in").AssertDontSee("/api/rbac/roles");

            var login = new LynAppTester(app).FromIp("203.0.113.5").AdminPost("/api/login", Map("email", "root", "password", "right"));
            login.AssertOk();
            new LynAppTester(app).FromIp("203.0.113.5").WithCookie(AdminPanel.SessionCookie, AdminCookie(login)).AdminGet("/api/schema").AssertOk();
        });
        LynReset.All();

        Test("H-45 signing in to an unguarded console with an app account takes an admin account", () =>
        {
            LynAuth.RegisterUsers(new[]
            {
                Map("id", 1, "email", "boss@x.test", "role", "admin", "password", LynAuth.HashPassword("pw-boss")),
                Map("id", 2, "email", "joe@x.test", "role", "user", "password", LynAuth.HashPassword("pw-joe"))
            });
            var app = LynApp.FromDir(NewApp());
            app.Admin();
            AssertEqual(403, new LynAppTester(app).FromIp("203.0.113.5").AdminPost("/api/login", Map("email", "boss@x.test", "password", "pw-boss")).Status, "not even with the password, from elsewhere");
            var remote = new LynAppTester(app);
            AssertEqual(403, remote.AdminPost("/api/login", Map("email", "joe@x.test", "password", "pw-joe")).Status);
            remote.AdminPost("/api/login", Map("email", "boss@x.test", "password", "pw-boss")).AssertOk();
        });
        LynReset.All();

        Test("H-45 console access alone doesn't let anyone write roles", () =>
        {
            LynAuth.DefineGate("console.view", _ => true);
            var app = LynApp.FromDir(NewApp());
            app.Admin("console.view");
            var strong = Permissions.CreateRole("Strong", permissions: new[] { "billing.refund" });
            var weak = Permissions.CreateRole("Weak", permissions: new[] { "tasks.view" });
            int strongId = Convert.ToInt32(strong["id"]), weakId = Convert.ToInt32(weak["id"]);

            var support = new LynAppTester(app).FromIp("203.0.113.5").ActingAs(Map("id", 7, "role", "support"));
            support.AdminGet("/api/schema").AssertOk();
            AssertEqual(403, support.AdminPost("/api/rbac/roles", Map("name", "Mine", "permissions", new List<object?> { "*" })).Status);
            AssertEqual(403, support.AdminPost("/api/rbac/groups", Map("name", "Us", "roleIds", new List<object?> { strongId }, "memberIds", new List<object?> { "7" })).Status);
            AssertEqual(403, support.AdminDelete("/api/rbac/roles", Map("id", strongId)).Status);
            AssertEqual(403, support.AdminGet("/api/rbac").Status);

            // With admin.rbac: within what they have themselves
            var lead = new LynAppTester(app).FromIp("203.0.113.5").ActingAs(
                Map("id", 8, "role", "lead", "permissions", new List<object?> { "admin.rbac", "tasks.*" }));
            lead.AdminGet("/api/rbac").AssertOk();
            lead.AdminPost("/api/rbac/roles", Map("name", "Tasks", "permissions", new List<object?> { "tasks.edit" })).AssertOk();
            AssertEqual(403, lead.AdminPost("/api/rbac/roles", Map("name", "More", "permissions", new List<object?> { "billing.view" })).Status);
            AssertEqual(403, lead.AdminPost("/api/rbac/roles", Map("id", strongId, "name", "Strong", "permissions", new List<object?>())).Status);
            AssertEqual(403, lead.AdminPost("/api/rbac/groups", Map("name", "G", "roleIds", new List<object?> { strongId }, "memberIds", new List<object?> { "8" })).Status);
            AssertEqual(422, lead.AdminPost("/api/rbac/groups", Map("name", "G", "roleIds", new List<object?> { 999 })).Status, "a role that doesn't exist");
            lead.AdminPost("/api/rbac/groups", Map("name", "G", "roleIds", new List<object?> { weakId }, "memberIds", new List<object?> { "8" })).AssertOk();

            var admin = new LynAppTester(app).FromIp("203.0.113.5").ActingAs(Map("id", 1, "role", "admin"));
            admin.AdminPost("/api/rbac/roles", Map("name", "All", "permissions", new List<object?> { "*" })).AssertOk();
        });
        LynReset.All();

        Test("H-45 failed Admin sign-ins are limited per account, whatever address they come from", () =>
        {
            var app = LynApp.FromDir(NewApp());
            app.Admin(new AdminPanel.Config { Authenticate = (id, pw, _) => id == "root" && pw == "right" });
            new LynAppTester(app).FromIp("198.51.100.1").AdminPost("/api/login", Map("email", "root", "password", "right")).AssertOk();
            int last = 0;
            for (int i = 0; i < 40 && last != 429; i++)
                last = new LynAppTester(app).FromIp($"203.0.113.{i + 1}").AdminPost("/api/login", Map("email", i % 2 == 0 ? "root" : " ROOT ", "password", "x" + i)).Status;
            AssertEqual(429, last);
            AssertEqual(429, new LynAppTester(app).FromIp("203.0.113.200").AdminPost("/api/login", Map("email", "root", "password", "right")).Status);
            AssertEqual(401, new LynAppTester(app).FromIp("203.0.113.201").AdminPost("/api/login", Map("email", "other", "password", "x")).Status);
            // Someone else's guesses don't lock the real admin out where they signed in before
            new LynAppTester(app).FromIp("198.51.100.1").AdminPost("/api/login", Map("email", "root", "password", "right")).AssertOk();
        });
        LynReset.All();

        Test("H-53 an Admin session follows its account: role, password and deletion count at once", () =>
        {
            Dictionary<string, object?> Boss(string role, string pw) => Map("id", 1, "email", "boss@x.test", "role", role, "password", pw, "remember_token", "rt-123");
            string hash = LynAuth.HashPassword("pw-boss");
            LynAuth.RegisterUsers(new[] { Boss("admin", hash) });
            LynAuth.DefineGate("admin", u => (u as Dictionary<string, object?>)?.GetValueOrDefault("role")?.ToString() == "admin");
            var app = LynApp.FromDir(NewApp());
            app.Admin("admin");
            var login = new LynAppTester(app).FromIp("203.0.113.5").AdminPost("/api/login", Map("email", "boss@x.test", "password", "pw-boss"));
            login.AssertOk();
            AssertNotContains(login.Body, "rt-123");
            var s = new LynAppTester(app).FromIp("203.0.113.5").WithCookie(AdminPanel.SessionCookie, AdminCookie(login));
            s.AdminGet("/api/schema").AssertOk();
            LynAuth.RegisterUsers(new[] { Boss("user", hash) });
            AssertEqual(403, s.AdminGet("/api/schema").Status, "the role was lowered");
            LynAuth.RegisterUsers(new[] { Boss("admin", LynAuth.HashPassword("new-password")) });
            AssertEqual(401, s.AdminGet("/api/schema").Status, "the password was changed");
            LynAuth.RegisterUsers(new[] { Boss("admin", hash) });
            s.AdminGet("/api/schema").AssertOk();
            LynAuth.RegisterUsers(Array.Empty<Dictionary<string, object?>>());
            AssertEqual(401, s.AdminGet("/api/schema").Status, "the account was deleted");
        });
        LynReset.All();

        Test("H-53 RevokeUserTokens ends every token a user has, in every process sharing the file", () =>
        {
            var revoke = typeof(LynAuth).GetMethod("RevokeUserTokens");
            AssertTrue(revoke is not null, "there is no way to end all sessions of a user");
            string file = Path.Combine(MakeTempDir("lyncs_rev_"), "revoked.json");
            LynAuth.SetTokenRevocations(new FileTokenRevocations(file));
            string a = LynAuth.EncodeSession(Map("id", 5)), api = LynAuth.IssueToken(Map("id", 5)), other = LynAuth.EncodeSession(Map("id", 6));
            revoke!.Invoke(null, new object[] { 5 });
            string fresh = LynAuth.EncodeSession(Map("id", 5));
            LynAuth.SetTokenRevocations(new FileTokenRevocations(file));
            AssertTrue(LynAuth.DecodeSession(a) is null && LynAuth.VerifyToken(api) is null);
            AssertTrue(LynAuth.DecodeSession(fresh) is not null, "the session made after it is valid");
            AssertTrue(LynAuth.DecodeSession(other) is not null);
        });
        LynReset.All();

        Test("H-45 who one request signs in or grants doesn't reach the next", () =>
        {
            var app = LynApp.FromDir(NewApp());
            object? seen = null;
            app.Use((req, next) =>
            {
                if (req.Path == "/in") { LynAuth.Login(Map("id", 1)); Permissions.Grant("secret.read"); }
                seen = LynAuth.User();
                return next(req);
            });
            app.Handle(new LynRequest("GET", "/in"));
            AssertTrue(seen is not null);
            app.Handle(new LynRequest("GET", "/"));
            AssertTrue(seen is null, "the previous request's user was still signed in");
            bool leaked = false;
            using (ExecutionContext.SuppressFlow())
            {
                var t = new Thread(() => leaked = Permissions.Allowed("secret.read", Map("id", 2)));
                t.Start();
                t.Join();
            }
            AssertFalse(leaked, "Permissions.Grant in one request granted it to another user");
        });
        LynReset.All();

        Test("H-45 updating a role that doesn't exist writes nothing", () =>
        {
            if (!HasSqlite()) { Console.WriteLine("    (sqlite3 not found: skipped)"); return; }
            LynDb.Connect(Path.Combine(MakeTempDir("lyncs_rbac_"), "a.db"));
            Permissions.EnsureTables();
            AssertThrows<ArgumentException>(() => Permissions.UpdateRole(1, "Ghost", permissions: new[] { "*" }));
            // A group holding that id would have had "*" through a role no screen shows
            AssertEqual(0L, LynDb.Table(Permissions.TableRolePermissions).Count());
        });
    }

    private abstract class Probe : LynBase
    {
        public static string Attr(string name, object? val) => _renderAttr(name, val);
    }

    private static void Output()
    {
        Test("H-49 numbers that aren't: NaN, Infinity and out-of-range values are a 400", () =>
        {
            void Refused(object raw, Type t)
            {
                try { var v = ServerRegistry.Coerce(raw, t, "p"); throw new InvalidOperationException($"{raw} became {v}"); }
                catch (LynErrors.HttpError e) { AssertEqual(400, e.Status); }
            }
            Refused("NaN", typeof(double));
            Refused("Infinity", typeof(double));
            Refused("1e999", typeof(double));
            Refused(1e300, typeof(long));
            Refused(double.PositiveInfinity, typeof(long));
            Refused(9223372036854775808.0, typeof(long));
            Refused(1e300, typeof(decimal));
            Refused("{bad", typeof(Dictionary<string, object?>));
            Refused("[bad", typeof(List<object?>));
            AssertEqual(2.5, ServerRegistry.Coerce("2.5", typeof(double), "p"));
            AssertEqual(5L, ServerRegistry.Coerce(5.0, typeof(long), "p"));
        });

        Test("H-49 a [Service] function's [Auth] is checked before the call is signed and sent", () =>
        {
            LynService.RegisterService("billing", "http://127.0.0.1:1");
            var app = LynApp.FromDir(NewApp("[Auth]\n[Service(\"billing\")]\npublic int chargeAll(int n) => n;\npublic LynNode Home() => <button onClick={() => chargeAll(1)}>x</button>;\n"));
            AssertEqual(401, new LynAppTester(app).FromIp("203.0.113.5").Rpc("chargeAll", 1).Status);
        });
        LynReset.All();

        Test("H-48 a style value can't add declarations", () =>
        {
            string html = Probe.Attr("style", Map("color", "red; position: fixed; inset: 0", "width", "5px"));
            AssertContains(html, "red\\; position");
            AssertNotContains(html, "red; ");
            AssertContains(html, "width: 5px");
        });

        Test("H-48 </SCRIPT> is escaped in inline scripts under a Turkish locale too", () =>
        {
            var re = (Regex)typeof(BrowserRuntime).GetField("ScriptCloseRe", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            var prev = CultureInfo.CurrentCulture;
            try
            {
                // A static Regex takes the culture of the process at its creation
                CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
                AssertTrue(new Regex(re.ToString(), re.Options).IsMatch("</SCRIPT>"));
            }
            finally { CultureInfo.CurrentCulture = prev; }
        });

        Test("H-40 request data and exception text can't forge log lines; passwords in them are blanked", () =>
        {
            string log = CaptureErr(() => LynApp.LogUnexpected(
                new InvalidOperationException("boom\n[lyn] error ref=000000000000 GET /forged redis://app:hunter2@db:1 Password=s3cret;"),
                new LynRequest("GET\u001b[2J", "/a\u001b]0;x\u0007")));
            AssertFalse(log.Contains('\u001b') || log.Contains('\u0007'), "a terminal escape reached the log");
            AssertFalse(log.Split('\n').Skip(1).Any(l => l.StartsWith("[lyn]", StringComparison.Ordinal)), "a forged entry starts a line:\n" + log);
            AssertFalse(log.Contains("hunter2") || log.Contains("s3cret"), "a password reached the log");
            var w = new StringWriter();
            new LynMail.LogDriver(w).Deliver(new LynMail.Message("a@b.c", "x@y.z", "Hi\n[LynMail] To: forged"));
            AssertEqual(1, w.ToString().TrimEnd().Split('\n').Length);
        });

        Test("H-40 in production a failed job shows browsers no exception text", () =>
        {
            var q = new LynQueue.Manager();
            q.Define("j", 1, (_, _) => throw new InvalidOperationException("/srv/app/secret.db is locked"));
            string id = q.Dispatch("j");
            LynConfig.MarkProduction();
            try { CaptureErr(() => q.WorkNext()); } finally { LynConfig.ResetProduction(); }
            AssertNotContains(LynJson.Stringify(q.Progress(id)), "secret.db");
            AssertContains(LynJson.Stringify(LiveHub.Global.Since(0, new List<string> { "job:" + id })), "failed");
            AssertNotContains(LynJson.Stringify(LiveHub.Global.Since(0, new List<string> { "job:" + id })), "secret.db");
            AssertContains(q.Failed()[0]["error"]!.ToString()!, "secret.db", "the app itself still sees why");
        });

        Test("H-40 the request profiler keeps nothing when Studio is off", () =>
        {
            var app = new LynApp(new LynConfig(NewApp()) { Studio = false });
            app.Handle(new LynRequest("GET", "/?token=abc"));
            AssertEqual(0, app.Profiler.Entries().Count);
        });

        Test("H-38 a mail address can't add parameters to the SMTP command", () =>
        {
            var m = typeof(LynMail.SmtpDriver).GetMethod("Envelope", BindingFlags.NonPublic | BindingFlags.Static)!;
            string Env(string a)
            {
                try { return (string)m.Invoke(null, new object[] { a })!; }
                catch (TargetInvocationException e) when (e.InnerException is ArgumentException) { return "refused"; }
            }
            AssertEqual("refused", Env("a@b.c> NOTIFY=SUCCESS ORCPT=rfc822;x@y.z"));
            foreach (string name in new[] { "Jo <other@y.test>", "Jo <", "> Jo", "Jo \\\"<other@y.test>\\\"" }) AssertEqual("me@x.test", Env($"\"{name}\" <me@x.test>"), "brackets in a quoted name: " + name);
            AssertEqual("refused", Env("Ann <a@b.c SIZE=1>"));
            AssertEqual("a@b.c", Env("Ann Lee <a@b.c>"));
        });

        Test("H-44 the Admin CSV export neutralises formulas and leaves numbers alone", () =>
        {
            string root = RepoRoot() ?? throw new InvalidOperationException("repo root not found");
            string html = File.ReadAllText(Path.Combine(root, "src", "Lyn.Cs", "Studio", "Resources", "ui", "admin.html"));
            int at = html.IndexOf("function exportCsv(id)", StringComparison.Ordinal);
            string export = html[at..html.IndexOf("window.exportCsv", at, StringComparison.Ordinal)];
            string js = Path.Combine(MakeTempDir("lyncs_csv_"), "t.mjs");
            File.WriteAllText(js, export + """

                const rows = [{ a: '=HYPERLINK("http://x")', b: '+1+1', c: '-2+3', d: '@SUM(A1)', e: '\t=1', f: -12.5, g: '-7', h: 'plain', '=k': 1 }];
                globalThis.schema = { items: [] }; globalThis.stOf = () => ({ result: rows }); globalThis.extractRows = r => r; globalThis.shownCols = (it, row) => Object.keys(row);
                let out; globalThis.Blob = class { constructor(p) { out = p[0]; } };
                globalThis.document = { createElement: () => ({ click() {} }) };
                URL.createObjectURL = () => ''; URL.revokeObjectURL = () => {};
                exportCsv('x'); console.log(JSON.stringify(out.split('\n')));
                process.exit(0);
                """);
            var psi = new ProcessStartInfo("node");
            psi.ArgumentList.Add(js);
            var run = ChildProcess.Run(psi, null, TimeSpan.FromSeconds(30));
            AssertEqual(0, run.ExitCode, run.Stderr);
            var lines = LynJson.ParseArray(run.Stdout.Trim());
            AssertContains(lines[0]!.ToString()!, "\"'=k\"");
            string row = lines[1]!.ToString()!;
            foreach (string f in new[] { "\"'=HYPER", "\"'+1+1\"", "\"'-2+3\"", "\"'@SUM", "\"'\t=1\"", "\"-12.5\"", "\"-7\"", "\"plain\"" })
                AssertContains(row, f);
        });
    }

    private const string RuntimeNotes = """
        public LynNode Notes() {
            var rows = state(list(dict("id", 1, "body", "<b>one</b>")));
            var log = state(list());
            return <div>
                <ul>{map(rows, r => <li key={get(r, "id")}><div html={get(r, "body")}></div><button onClick={() => { log = concat(log, "deleted " + str(get(r, "id"))); }}>Delete</button></li>)}</ul>
                <p class="log">{join("|", log)}</p>
            </div>;
        }
        """;

    private const string RuntimeCounter = """
        public LynNode Counter(string bio = "", string note = "") {
            int n = state(0);
            return <div><section html={bio}></section><button class="inc" onClick={() => { n = n + 1; }}>{n}</button><aside class="after" html={note}></aside></div>;
        }
        """;

    // What a browser's own closest() and parentElement answer, whatever a form's controls are called. real says where a
    // form sits whose parentNode a scenario replaced. (As HardeningRound2RuntimeTest of Lyn PHP)
    private const string NativeDom = """
        const real = new Map();
        const up = (el) => { const p = real.has(el) ? real.get(el) : el.parentNode; return p && p.nodeType === 1 ? p : null; };
        Object.defineProperty(Node.prototype, 'parentElement', { configurable: true, get() { return up(this); } });
        global.Element = class Element {
          closest(selector) { for (let el = this; el; el = up(el)) if (el.matches(selector)) return el; return null; }
        };
        """;

    /// <summary>Runs a scenario in Node with runtime/dist, in the fake browser of test/js, on the given pages.</summary>
    internal static void InBrowser(Dictionary<string, object?> pages, string scenario, string before = "")
    {
        string root = RepoRoot() ?? throw new InvalidOperationException("repository not found");
        string dir = MakeTempDir("lyncs_rt_");
        File.WriteAllText(Path.Combine(dir, "pages.json"), LynJson.Stringify(pages));
        File.WriteAllText(Path.Combine(dir, "run.cjs"), $$"""
            const assert = require('assert');
            const fs = require('fs');
            const { installBrowser, FakeDocument, settle } = require({{LynJson.Quote(Path.Combine(root, "test", "js", "fake-browser.cjs"))}});
            const dist = {{LynJson.Quote(Path.Combine(root, "runtime", "dist"))}};
            const b = installBrowser(JSON.parse(fs.readFileSync(__dirname + '/pages.json', 'utf8')), '/');
            const { $, $$, errors } = b;
            const loadedScripts = [];
            console.error = () => {};
            {{before}}
            (async () => {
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
            })().then(() => { console.log('ok'); process.exit(0); }, (e) => { console.log(e && e.stack || String(e)); process.exit(1); });
            """);
        // (a walk round in circles is killed after the timeout)
        var run = ChildProcess.Run(new ProcessStartInfo("node", new[] { Path.Combine(dir, "run.cjs") }), null, TimeSpan.FromSeconds(20));
        AssertEqual("ok", run.Stdout.Trim(), run.Stdout + run.Stderr);
    }

    internal static Dictionary<string, object?> PageOf(LynApp app, string path, string query = "")
    {
        var res = app.Handle(new LynRequest("GET", path, query));
        AssertEqual(200, res.Status, res.Body());
        return Map("status", 200, "headers", res.Headers.ToDictionary(h => h.Key, h => (object?)h.Value), "body", res.Body());
    }

    internal static bool HasNode()
    {
        try { return ChildProcess.Run(new ProcessStartInfo("node", "--version"), null, TimeSpan.FromSeconds(10)).ExitCode == 0; }
        catch (InvalidOperationException) { Console.WriteLine("    (node not installed: skipped)"); return false; }
    }

    private static void BrowserRuntimeTests()
    {
        Test("H-48 the server marks html={...} content, so markers inside it aren't taken for Lyn's", () =>
        {
            var still = LynApp.FromDir(NewApp("public LynNode Home() => <p class=\"a\" html={\"<b>x</b>\"}></p>;\n"));
            AssertContains(new LynAppTester(still).Get("/").Raw.Body(), "<p class=\"a\" data-pe-html=\"\"><b>x</b></p>");

            var app = LynApp.FromDir(NewApp(RuntimeCounter));
            string plain = new LynAppTester(app).Get("/").Raw.Body();
            string id = Regex.Match(plain, "<button[^>]*data-pe-e=\"([0-9]+)\"").Groups[1].Value;
            AssertTrue(id.Length > 0, plain);
            if (!HasNode()) return;
            // After the button in the page: the last element with an id wins
            string bio = "<i class=\"bait\" data-pe-e=\"" + id + "\">look</i><div class=\"fake\" data-pe-id=\"x\" data-pe-comp=\"Counter\"></div>";
            InBrowser(Map("/", PageOf(app, "/", "note=" + Uri.EscapeDataString(bio))), """
                $('.bait').dispatchEvent({ type: 'click' });
                await settle();
                assert.strictEqual($('.inc').textContent, '0', 'a planted data-pe-e got the handler of the button');
                assert.ok(!$('.fake').__peState, 'a planted data-pe-id became a component');
                $('.inc').dispatchEvent({ type: 'click' });
                await settle();
                assert.strictEqual($('.inc').textContent, '1', 'the real button works');
                """);
        });

        // This port compiles a list to one element per row, each with its own listeners. The shared runtime can also clone
        // rows from a template and send their events through data-pe-re, so the page gets the script other ports emit.
        Test("H-48 html={...} content can't run the handlers of the row it is in", () =>
        {
            if (!HasNode()) return;
            var page = PageOf(LynApp.FromDir(NewApp(RuntimeNotes)), "/");
            string body = page["body"]!.ToString()!;
            int start = body.IndexOf("__lyn.guard(\"Notes\"", StringComparison.Ordinal);
            AssertTrue(start > 0, "the page has the component's script");
            AssertNotContains("data-pe-re", body);
            page["body"] = body[..start] + """
                __lyn.register("Notes", {
                  texts: { "1": (s, p) => s.log.join("|") },
                  blocks: { "1": (s, p) => __pe.l('{"tree":["li",{},0,["button",{},"Delete"]],"parts":[[[0],2,""]],"events":[[[1],"click"]]}',
                    s.rows, (r) => r.id, (r, v, o) => { v[o] = __pe.h("div", { html: r.body }); },
                    [(s, p, e, r) => { s.log = s.log.concat(["deleted " + r.id]); }]) }
                });
                """ + body[body.IndexOf("</script>", start, StringComparison.Ordinal)..];
            InBrowser(Map("/", page), """
                const S = $$('[data-pe-comp]').map((el) => el.__peState).find(Boolean);
                S.rows = [{ id: 3, body: '<b>note</b><form><input name="parentElement"></form><div data-pe-html=""><u>nested</u></div>' }];
                await settle();
                const button = $('button');
                const steer = button.getAttribute('data-pe-re');
                assert.ok(/^click:/.test(steer), 'rows share one listener, which data-pe-re steers');
                for (const el of [$('b'), $('u'), $('u').parentNode]) el.setAttribute('data-pe-re', steer);
                $('b').dispatchEvent({ type: 'click' });
                $('u').dispatchEvent({ type: 'click' });
                await settle();
                assert.strictEqual($('.log').textContent, '', 'a click in the note ran a handler of the row');
                button.dispatchEvent({ type: 'click' });
                await settle();
                assert.strictEqual($('.log').textContent, 'deleted 3', 'the real button works');
                // <form><input name="parentNode">: a walk up by that property never ends
                const form = $('form');
                const input = form.querySelector('input');
                const ul = $('ul');
                real.set(form, form.parentNode);
                form.parentNode = input;
                for (const fn of ul.listeners.get('click')) fn({ type: 'click', target: input, currentTarget: ul });
                assert.strictEqual(errors.length, 0);
                """, NativeDom);
        });

        Test("H-48 an HTML comment in a prop leaves the component's state readable", () =>
        {
            // (a prop goes to the browser when its code reads it)
            string counter = RuntimeCounter.Replace("class=\"inc\"", "class=\"inc\" title={n > 9 ? note : \"\"}");
            string body = PageOf(LynApp.FromDir(NewApp(counter)), "/", "note=" + Uri.EscapeDataString("<!-- x --></script><b>"))["body"]!.ToString()!;
            string json = Regex.Match(body, "<script type=\"application/json\" data-pe-state=\"[^\"]*\">(.*?)</script>").Groups[1].Value;
            AssertNotContains("<", json);
            var state = (Dictionary<string, object?>)LynJson.Parse(json)!;
            AssertEqual("<!-- x --></script><b>", ((Dictionary<string, object?>)state["props"]!)["note"]);
            if (!HasNode()) return;
            InBrowser(Map("/", PageOf(LynApp.FromDir(NewApp(counter)), "/", "note=" + Uri.EscapeDataString("<!-- x -->"))), """
                $('.inc').dispatchEvent({ type: 'click' });
                await settle();
                assert.strictEqual($('.inc').textContent, '1', 'the component hydrated');
                """);
        });

        Test("H-48 a form in html={...} whose controls are named like DOM properties doesn't stop hydration", () =>
        {
            if (!HasNode()) return;
            string bio = "<form data-pe-id=\"x\" data-pe-comp=\"y\"><input name=\"getAttribute\"><i data-pe-e=\"9\"></i><!--c--></form>"
                + "<form data-pe-e=\"8\"><input name=\"closest\"></form>";
            InBrowser(Map("/", PageOf(LynApp.FromDir(NewApp(RuntimeCounter)), "/", "bio=" + Uri.EscapeDataString(bio))), """
                $('.inc').dispatchEvent({ type: 'click' });
                await settle();
                assert.strictEqual($('.inc').textContent, '1', 'the component around it hydrated');
                assert.strictEqual(errors.length, 0);
                """, """
                for (const form of $$('form')) for (const input of form.querySelectorAll('input')) form[input.getAttribute('name')] = input;
                """ + "\n" + NativeDom);
        });

        Test("H-48 an element with id=\"__lynZ\" isn't taken for the z-index store", () =>
        {
            if (!HasNode()) return;
            string cs = LynJson.Quote(Path.Combine(RepoRoot()!, "runtime", "cs.js"));
            InBrowser(Map("/", PageOf(LynApp.FromDir(NewApp(RuntimeCounter)), "/")), $$"""
                class HTMLElement {}
                const planted = new HTMLElement();
                planted.modal = new HTMLElement(); // <form id="__lynZ"><input name="modal"></form>
                global.__lynZ = planted;
                const cs = (0, eval)(fs.readFileSync({{cs}}, 'utf8'))({ php: __pe.php, global });
                assert.strictEqual(cs.zIndexNext('modal'), 1301);
                assert.strictEqual(cs.zIndexNext('modal'), 1302);
                global.__lynZ = planted;
                cs.zIndexRelease('modal', 1302);
                assert.strictEqual(cs.zIndexNext('modal'), 1301);
                assert.ok(fs.readFileSync(dist + '/cs.json', 'utf8').includes('"zStore"'), 'runtime/dist was not rebuilt');
                """);
        });

        Test("H-48 navigation swaps in pages only, and runs the scripts their own policy allows", () =>
        {
            if (!HasNode()) return;
            string dir = NewApp("public LynNode Home() => <h1>Home</h1>;\n");
            string pagesDir = Path.Combine(dir, "ui", "pages");
            File.WriteAllText(Path.Combine(dir, "lyn.json"), "{\"navigation\":\"spa\"}");
            File.WriteAllText(Path.Combine(pagesDir, "layout.lyncs"), "public LynNode Layout(LynNode children) {\n int o = state(0);\n return <div><button onClick={() => { o = o + 1; }}>{o}</button><main>{children}</main></div>;\n}\n");
            File.WriteAllText(Path.Combine(pagesDir, "about.lyncs"), "public LynNode About() => <h1>About</h1>;\n");
            var app = LynApp.FromDir(dir);

            // A file someone uploaded: a copy of a page, with a script of its own
            Dictionary<string, object?> Evil(string header, string value, Func<string, string>? edit = null)
            {
                var page = PageOf(app, "/about");
                string html = ((string)page["body"]!).Replace("</body>", "<script data-lyn-components>global.pwned = true;</script></body>");
                page["body"] = edit is null ? html : edit(html);
                ((Dictionary<string, object?>)page["headers"]!)[header] = value;
                return page;
            }
            var home = PageOf(app, "/");
            home["body"] = ((string)home["body"]!).Replace(" data-lyn-runtime", " data-lyn-runtime nonce=\"here\"");
            InBrowser(Map("/", home, "/about", PageOf(app, "/about"),
                "/upload", Evil("Content-Disposition", "attachment; filename=\"cv.html\""),
                "/sandboxed", Evil("Content-Security-Policy", "default-src 'none'; sandbox"),
                "/injected", Evil("Content-Security-Policy", "script-src 'self' 'nonce-r4nd0m'", html => html
                    .Replace("</head>", "<script>global.pwned = true;</script><script src=\"/plain.js\"></script></head>")
                    .Replace("</body>", "<script data-lyn-components nonce=\"guess\">global.pwned = true;</script><script data-lyn-components nonce=\"r4nd0m\">global.allowed = true;</script></body>"))), """
                for (const path of ['/upload', '/sandboxed']) {
                  await __lyn.navigate(path);
                  await settle();
                  assert.strictEqual(global.pwned, undefined, path + ' ran a script');
                  assert.deepStrictEqual(b.fullLoads, ['https://app.test' + path], path + ' is left to the browser');
                  b.fullLoads.length = 0;
                }
                await __lyn.navigate('/injected');
                await settle();
                assert.strictEqual(location.pathname, '/injected');
                assert.strictEqual(global.pwned, undefined, 'a script without the nonce of its page ran');
                assert.strictEqual(global.allowed, true, 'one with it runs');
                const added = $('script[src="/plain.js"]');
                assert.ok(added && added.getAttribute('nonce') === null, 'a script file got this page\'s nonce');
                await __lyn.navigate('/about');
                await settle();
                assert.strictEqual(location.pathname, '/about');
                assert.strictEqual($('h1').textContent, 'About');
                assert.strictEqual(b.fullLoads.length, 0, 'pages are swapped in as before');
                """);
        });
    }

    private static void FilesAndRaces()
    {
        Test("H-47 two workers on one queue directory run each job once", () =>
        {
            string dir = MakeTempDir("lyncs_q_");
            var ran = new System.Collections.Concurrent.ConcurrentBag<int>();
            LynQueue.Manager New()
            {
                var m = new LynQueue.Manager(dir);
                m.Define("j", 1, (p, _) => { ran.Add(Convert.ToInt32(p["n"])); Thread.Sleep(2); return null; });
                return m;
            }
            var web = New();
            for (int i = 0; i < 30; i++) web.Dispatch("j", Map("n", i));
            var workers = new[] { New(), New() };
            Task.WaitAll(workers.Select(w => Task.Run(() => w.WorkAll())).ToArray());
            AssertEqual(30, ran.Count);
            AssertEqual(30, ran.Distinct().Count());

            // Jobs added later by another process are seen, and a unique key holds across processes
            string a = web.Dispatch("j", Map("n", 100), uniqueKey: "nightly");
            AssertEqual(a, workers[0].Dispatch("j", Map("n", 101), uniqueKey: "nightly"));
            AssertTrue(workers[1].WorkNext() is not null, "a running worker never saw the new job");
            AssertEqual("completed", web.Progress(a)?["status"]);
        });

        Test("H-47 retry takes failed jobs only", () =>
        {
            var q = new LynQueue.Manager();
            int runs = 0;
            q.Define("pay", 1, (_, _) => ++runs);
            string id = q.Dispatch("pay");
            q.WorkNext();
            AssertFalse(q.Retry(id), "a completed job was queued again");
            q.WorkAll();
            AssertEqual(1, runs);

            // What the failed attempt left is gone when the job is queued again
            bool broken = true;
            q.Define("send", 1, (_, _) => broken ? throw new InvalidOperationException("no route to host") : "sent");
            string failed = q.Dispatch("send");
            CaptureErr(() => q.WorkNext());
            var before = (Dictionary<string, object?>)((System.Collections.IDictionary)typeof(LynQueue.Manager).GetField("_jobs", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(q)!)[failed]!;
            AssertEqual("failed", before["status"]);
            AssertEqual("no route to host", before["error_detail"]);
            AssertTrue(before.ContainsKey("trace"));
            AssertTrue(q.Retry(failed));
            var again = (Dictionary<string, object?>)((System.Collections.IDictionary)typeof(LynQueue.Manager).GetField("_jobs", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(q)!)[failed]!;
            AssertEqual("queued", again["status"]);
            foreach (string key in new[] { "error_detail", "error_class", "trace", "reserved_until", "reserved_at", "reserved_by" }) AssertFalse(again.ContainsKey(key), key + " is still there");
            broken = false;
            q.WorkNext();
            AssertEqual("completed", q.Progress(failed)!["status"]);
        });

        Test("H-47 token revocations survive parallel writers and an unreadable file refuses tokens", () =>
        {
            string file = Path.Combine(MakeTempDir("lyncs_rev_"), "r.json");
            long exp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 600;
            // Separate instances, as separate processes have
            Parallel.For(0, 60, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => new FileTokenRevocations(file).Revoke("t" + i, exp));
            var store = new FileTokenRevocations(file);
            int kept = Enumerable.Range(0, 60).Count(i => store.IsRevoked("t" + i));
            AssertEqual(60, kept, $"{60 - kept} revocations were lost");
            File.WriteAllText(file, "{\"t1\":");
            CaptureErr(() => AssertTrue(store.IsRevoked("t1"), "a damaged file made revoked tokens valid again"));
        });

        Test("H-47 file cache counters don't lose updates between processes", () =>
        {
            string dir = MakeTempDir("lyncs_fc_");
            Parallel.For(0, 80, new ParallelOptions { MaxDegreeOfParallelism = 8 }, _ => new LynCache.FileStore(dir).Increment("hits"));
            AssertEqual(80L, Convert.ToInt64(new LynCache.FileStore(dir).Get("hits")));
        });

        Test("H-50 the csc fallback builds in a private directory and doesn't overwrite the project's own sources", () =>
        {
            LynApp.FromDir(NewApp()); // finds the compiler
            string src = Path.Combine(MakeTempDir("lyncs_src_"), "Helper.cs");
            File.WriteAllText(src, "public static class Helper { public static int N = 1; }");
            byte[] before = File.ReadAllBytes(src);
            var m = typeof(RoslynCompiler).GetMethod("EmitViaCscProcess", BindingFlags.NonPublic | BindingFlags.Static)!;
            UnixFileMode? mode = null;
            using var watch = OperatingSystem.IsWindows() ? null : new Timer(_ =>
            {
                if (OperatingSystem.IsWindows()) return;
                try
                {
                    foreach (string d in Directory.EnumerateDirectories(Path.GetTempPath(), "lyncs-build-*"))
                        mode ??= File.GetUnixFileMode(d);
                }
                catch { /* gone */ }
            }, null, 0, 5);
            var sources = new List<(string FileName, string SourceCode)> { (src, "public static class Helper { public static int N = 2; }") };
            m.Invoke(null, new object[] { "h2csc", sources, new Dictionary<string, FileCompiler.CompiledFile>() });
            AssertTrue(before.AsSpan().SequenceEqual(File.ReadAllBytes(src)), "the compiler wrote over " + Path.GetFileName(src));
            if (!OperatingSystem.IsWindows())
                AssertEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, mode);
        });

        Test("A program of this name in the current folder isn't started instead of the installed one", () =>
        {
            if (OperatingSystem.IsWindows()) return;
            string dir = MakeTempDir("lyncs_path_"), cwd = Directory.GetCurrentDirectory();
            foreach (string name in new[] { "uname", "lyn-only-here" })
            {
                File.WriteAllText(Path.Combine(dir, name), "#!/bin/sh\necho planted\n");
                File.SetUnixFileMode(Path.Combine(dir, name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            try
            {
                Directory.SetCurrentDirectory(dir);
                AssertNotContains(ChildProcess.Run(new ProcessStartInfo("uname")).Stdout, "planted");
                // (a scheduled command of the app's own folder still runs)
                LynSchedule.Reset();
                LynSchedule.Command("own", "* * * * *", "lyn-only-here");
                AssertEqual("own", string.Join(" ", LynSchedule.RunDue()));
                AssertContains(AssertThrows<InvalidOperationException>(() => ChildProcess.Run(new ProcessStartInfo("lyn-only-here"))).Message, "Could not start 'lyn-only-here': not found on PATH");
                AssertEqual("planted\n", ChildProcess.Run(new ProcessStartInfo("./uname")).Stdout);
            }
            finally { Directory.SetCurrentDirectory(cwd); }
        });

        Test("H-50 in production the browser runtime isn't taken from folders around the program", () =>
        {
            string dir = MakeTempDir("lyncs_dist_");
            Directory.CreateDirectory(Path.Combine(dir, "runtime", "dist"));
            File.WriteAllText(Path.Combine(dir, "runtime", "dist", "lyn.js"), "planted()");
            string cwd = Directory.GetCurrentDirectory();
            LynConfig.MarkProduction();
            BrowserRuntime.SetDistDir(null);
            try
            {
                Directory.SetCurrentDirectory(dir);
                AssertNotContains(BrowserRuntime.AssetJs("lyn"), "planted()");
                AssertContains(BrowserRuntime.AssetJs("lyn"), "__pe");
            }
            finally
            {
                Directory.SetCurrentDirectory(cwd);
                LynConfig.ResetProduction();
                BrowserRuntime.SetDistDir(null);
            }
        });

        Test("H-43 a UI bundle installs completely or not at all, and never through a link", () =>
        {
            string dir = NewApp();
            string comps = Path.Combine(dir, "ui", "components");
            Directory.CreateDirectory(comps);
            string Bundle(params object?[] files)
            {
                string f = Path.Combine(MakeTempDir("lyncs_b_"), "b.json");
                File.WriteAllText(f, LynJson.Stringify(Map("files", Map(files))));
                return f;
            }
            AssertThrows<ArgumentException>(() => UiKit.InstallBundle(dir, Bundle("Good.lyncs", "x", "../../Bad.lyncs", "x")));
            AssertFalse(File.Exists(Path.Combine(comps, "Good.lyncs")), "half a refused bundle was installed");
            AssertThrows<ArgumentException>(() => UiKit.InstallBundle(dir, Bundle("Big.lyncs", new string('x', 3_000_000))));
            if (!OperatingSystem.IsWindows())
            {
                string outside = MakeTempDir("lyncs_out_");
                Directory.CreateSymbolicLink(Path.Combine(comps, "shared"), outside);
                AssertThrows<ArgumentException>(() => UiKit.InstallBundle(dir, Bundle("shared/X.lyncs", "x"), force: true));
                AssertEqual(0, Directory.GetFiles(outside).Length);
            }
            AssertEqual(1, UiKit.InstallBundle(dir, Bundle("Fine.lyncs", "public LynNode Fine() => <b>1</b>;")).Count);
        });

        Test("H-45 Studio impersonation applies to the browser that started it, and to no other", () =>
        {
            LynAuth.RegisterUsers(new[] { Map("id", 1, "email", "ann@x.test", "name", "Ann") });
            var app = LynApp.FromDir(NewApp("public LynNode Home() => <p>user:{str(get(LynAuth.User(), \"name\"))}</p>;\n"));
            var start = new LynAppTester(app).StudioPost("/api/impersonation/start", Map("id", "1"));
            start.AssertOk();
            string? cookie = start.Raw.SetCookies.FirstOrDefault(c => c.StartsWith("lyn_studio_as=", StringComparison.Ordinal));
            AssertTrue(cookie is not null && cookie.Contains("HttpOnly") && cookie.Contains("SameSite=Strict"), "no impersonation cookie: " + cookie);
            string token = cookie!["lyn_studio_as=".Length..cookie!.IndexOf(';')];
            new LynAppTester(app).WithCookie("lyn_studio_as", token).Get("/").AssertSee("user:Ann");
            new LynAppTester(app).Get("/").AssertDontSee("user:Ann");
            new LynAppTester(app).FromIp("203.0.113.5").WithCookie("lyn_studio_as", token).Get("/").AssertDontSee("user:Ann");
            AssertEqual(false, new LynAppTester(app).StudioGet("/api/impersonation").Json()["isImpersonating"]);
        });
        LynReset.All();

        Test("H-42 Studio's read-only query mode can't be talked into writing", () =>
        {
            if (!HasSqlite()) { Console.WriteLine("    (sqlite3 not found: skipped)"); return; }
            LynDb.Connect(Path.Combine(MakeTempDir("lyncs_ro_"), "a.db"));
            LynDb.Connection().Execute("CREATE TABLE t (id INTEGER);");
            var t = new LynAppTester(LynApp.FromDir(NewApp()));
            foreach (string sql in new[]
            {
                "SELECT 1 /* ' */; DROP TABLE t; -- '",
                "SELECT 1 -- '\n; DROP TABLE t; -- '",
                "PRAGMA user_version(7)",
                "PRAGMA writable_schema=1",
                "SELECT 1 /* open"
            })
                AssertEqual(403, t.StudioPost("/api/db/query", Map("sql", sql)).Status, sql);
            AssertTrue(LynDb.HasTable("t"));
            foreach (string sql in new[] { "SELECT ';' AS a", "SELECT 1 -- it's fine\n", "PRAGMA table_info(t)", "SELECT * FROM t;" })
                t.StudioPost("/api/db/query", Map("sql", sql)).AssertOk();
        });

        Test("H-47 service signatures and rate limits count once for all processes when the cache store is shared", () =>
        {
            LynCache.Use(new LynCache.FileStore(MakeTempDir("lyncs_shared_")));
            try
            {
                string ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                const string body = "{\"fn\":\"pay\"}";
                LynRequest Signed() => new("POST", "/_lyn/rpc", "", H("X-Lyn-Service-Ts", ts,
                    "X-Lyn-Service-Sig-V3", LynService.SignV3(ts, "POST", "/_lyn/rpc", body, "s3cret")), Encoding.UTF8.GetBytes(body), "10.0.0.1");
                AssertTrue(LynService.VerifyRequest(Signed(), "s3cret"));
                LynService.Reset(); // what a second process knows: nothing but the store
                AssertFalse(LynService.VerifyRequest(Signed(), "s3cret"), "a captured call ran again in another process");

                int passed = 0;
                for (int i = 0; i < 12; i++)
                {
                    ServerRegistry.ClearRateLimits(); // each call reaches another process
                    try { ServerRegistry.CheckRateLimit("h47", "203.0.113.7", 3, 3600); passed++; }
                    catch (LynErrors.HttpError e) { AssertEqual(429, e.Status); }
                }
                AssertTrue(passed <= 6, passed + " of 12 calls passed a limit of 3"); // 6: the hour may turn meanwhile
            }
            finally { LynCache.Reset(); ServerRegistry.ClearRateLimits(); }
        });

        Test("H-36 the file cache removes expired entries nobody reads again", () =>
        {
            string dir = MakeTempDir("lyncs_fcx_");
            var first = new LynCache.FileStore(dir);
            for (int i = 0; i < 50; i++) first.Put("gone" + i, "x", -5);
            first.Put("kept", "x", 600);
            first.Put("forever", "\"exp\":1}");
            new LynCache.FileStore(dir).Put("new", 1);
            AssertEqual(3, Directory.GetFiles(dir, "*.cache").Length);
            AssertEqual("x", first.Get("kept"));
        });

        Test("H-47 another request's write doesn't join a transaction open on the shared ADO connection", () =>
        {
            var db = new FakeDb();
            var conn = LynDb.ConnectAdo(db);
            try
            {
                using var inside = new ManualResetEventSlim();
                var rollback = Task.Run(() =>
                {
                    try
                    {
                        conn.Transaction<int>(c =>
                        {
                            c.Execute("INSERT a");
                            inside.Set();
                            Thread.Sleep(300);
                            throw new InvalidOperationException("undo");
                        });
                    }
                    catch (InvalidOperationException) { /* rolled back */ }
                });
                inside.Wait(5000);
                conn.Execute("INSERT b");
                rollback.Wait(5000);
                AssertEqual("INSERT b", string.Join(",", db.Committed), "what the database holds after the other request rolled back");

                var ids = new System.Collections.Concurrent.ConcurrentBag<long>();
                Parallel.For(0, 40, new ParallelOptions { MaxDegreeOfParallelism = 8 }, _ => ids.Add(conn.InsertReturningId("INSERT c")));
                AssertEqual(40, ids.Distinct().Count(), "distinct ids returned for 40 inserts");
                AssertEqual(0, db.Overlaps, "statements that ran at the same time on one connection");
            }
            finally { LynDb.Reset(); }
        });

        Test("H-49 a JSON number too large for a double is a 400, not Infinity", () =>
        {
            foreach (string body in new[] { "{\"amount\":1e999}", "{\"a\":[{\"b\":-1e999}]}", "{\"a\":" + new string('9', 400) + "}" })
            {
                var req = new LynRequest("POST", "/x", "", H("Content-Type", "application/json"), Encoding.UTF8.GetBytes(body), "1.2.3.4");
                var e = AssertThrows<LynErrors.HttpError>(() => req.JsonMap());
                AssertEqual(400, e.Status);
            }
            var app = LynApp.FromDir(NewApp("public object echo(object a) => dict(\"got\", a);\npublic LynNode Home() => <button onClick={() => { echo(1); }}>hi</button>;\n",
                "[Route(\"/api/echo\", \"POST\")]\npublic object echoApi(object a) => dict(\"got\", a);\n"));
            LynResponse Send(string path, string body) => app.Handle(new LynRequest("POST", path, "",
                H("Content-Type", "application/json", "X-Lyn-Rpc", "1", "Host", "localhost"), Encoding.UTF8.GetBytes(body), "127.0.0.1"));
            AssertEqual(200, Send("/api/echo", "{\"a\":1e30}").Status);
            AssertEqual(400, Send("/api/echo", "{\"a\":1e999}").Status);
            AssertEqual(200, Send("/_lyn/rpc", "{\"fn\":\"echo\",\"args\":[1e30]}").Status);
            AssertEqual(400, Send("/_lyn/rpc", "{\"fn\":\"echo\",\"args\":[1e999]}").Status);
        });
        LynReset.All();

        const string Gate = "using Lyn.Http;\npublic sealed class GateMw : ILynMiddleware {\n"
            + "  public LynResponse Handle(LynRequest req, System.Func<LynRequest, LynResponse> next) {\n"
            + "    if (req.Header(\"x-pass\") != \"1\") return LynResponse.Json(new System.Collections.Generic.Dictionary<string, object?> { [\"error\"] = \"gate closed\" }, 403);\n"
            + "    var res = next(req); return res.WithHeader(\"X-Gate\", res.Status.ToString());\n  }\n}\n";

        Test("H-13 [Middleware] runs on pages, layouts, endpoints, server functions and in the Admin Console", () =>
        {
            string dir = NewApp("public LynNode Callers() => <button onClick={() => { hidden(); broken(); }}>x</button>;\n[Middleware(typeof(GateMw))]\npublic LynNode Home() => <p>secret page</p>;\n",
                "[Middleware(typeof(GateMw))]\npublic string hidden() => \"secret rpc\";\n"
                + "[Middleware(typeof(GateMw))]\npublic string broken() { throw new LynErrors.HttpError(\"full\", 409); }\n"
                + "[Route(\"/api/hidden\", \"GET\")]\n[Middleware(typeof(GateMw))]\n[Admin(Title = \"Hidden\")]\npublic Dict hiddenApi() => dict(\"v\", \"secret api\");\n");
            Directory.CreateDirectory(Path.Combine(dir, "src"));
            File.WriteAllText(Path.Combine(dir, "src", "GateMw.cs"), Gate);
            Directory.CreateDirectory(Path.Combine(dir, "ui", "pages", "staff"));
            File.WriteAllText(Path.Combine(dir, "ui", "pages", "staff", "layout.lyncs"), "[Middleware(typeof(GateMw))]\npublic LynNode StaffLayout(LynNode children) => <main>{children}</main>;\n");
            File.WriteAllText(Path.Combine(dir, "ui", "pages", "staff", "list.lyncs"), "public LynNode StaffList() => <p>secret list</p>;\n");
            var app = LynApp.FromDir(dir);
            app.Admin(new AdminPanel.Config { Guard = _ => true });
            LynResponse Send(string method, string path, string body, bool pass) => app.Handle(new LynRequest(method, path, "",
                H("Content-Type", "application/json", "X-Lyn-Rpc", "1", "X-Lyn-Admin", "1", "Host", "localhost", "X-Pass", pass ? "1" : "0"), Encoding.UTF8.GetBytes(body), "127.0.0.1"));
            foreach (var (method, path, body, secret) in new[]
            {
                ("GET", "/", "", "secret page"), ("GET", "/staff/list", "", "secret list"), ("GET", "/api/hidden", "", "secret api"),
                ("POST", "/_lyn/rpc", "{\"fn\":\"hidden\",\"args\":[]}", "secret rpc"),
                ("POST", "/_lyn/rpc", "{\"batch\":[{\"fn\":\"hidden\",\"args\":[]}]}", "secret rpc"),
                ("POST", "/_lyn/admin/api/invoke", "{\"id\":\"" + AdminId(app, "Hidden") + "\",\"args\":{}}", "secret api")
            })
            {
                var no = Send(method, path, body, false);
                AssertNotContains(no.Body(), secret, $"{method} {path} {body} skipped the middleware");
                if (!body.Contains("batch")) AssertEqual(403, no.Status, path);
                AssertContains(no.Body(), "gate closed", path);
                AssertContains(Send(method, path, body, true).Body(), secret, path);
            }
            AssertEqual("200", Send("GET", "/api/hidden", "", true).Headers.GetValueOrDefault("X-Gate"));
            var failed = Send("POST", "/_lyn/rpc", "{\"fn\":\"broken\",\"args\":[]}", true);
            AssertEqual(409, failed.Status);
            AssertContains(failed.Body(), "full");
        });
        LynReset.All();

        Test("H-13 [Auth] on a layout or on a component inside a page is checked", () =>
        {
            string dir = NewApp("[Auth(\"admin\")]\npublic LynNode Totals() => <b>secret totals</b>;\npublic LynNode Home() => <div>open<Totals /></div>;\n");
            Directory.CreateDirectory(Path.Combine(dir, "ui", "pages", "staff"));
            File.WriteAllText(Path.Combine(dir, "ui", "pages", "staff", "layout.lyncs"), "[Auth]\npublic LynNode StaffLayout(LynNode children) => <main>{children}</main>;\n");
            File.WriteAllText(Path.Combine(dir, "ui", "pages", "staff", "list.lyncs"), "public LynNode StaffList() => <p>secret list</p>;\n");
            LynAuth.DefineGate("admin", u => u is Dictionary<string, object?> m && Equals(m.GetValueOrDefault("role"), "boss"));
            var app = LynApp.FromDir(dir);
            var home = new LynAppTester(app).Get("/");
            home.AssertOk().AssertSee("open").AssertDontSee("secret totals");
            new LynAppTester(app).ActingAs(Map("id", 1, "role", "user")).Get("/").AssertDontSee("secret totals");
            new LynAppTester(app).ActingAs(Map("id", 1, "role", "boss")).Get("/").AssertSee("secret totals");
            AssertEqual(401, new LynAppTester(app).Get("/staff/list").Status);
            new LynAppTester(app).ActingAs(Map("id", 1, "role", "user")).Get("/staff/list").AssertSee("secret list");
        });
        LynReset.All();

        Test("H-13 guards that would be ignored are compile errors", () =>
        {
            const string fn = "public object wipe() => 1;\n";
            foreach (var (source, want) in new[]
            {
                ("[Route(\"/api/a\"), Auht(\"admin\")]\n" + fn, "Auht"),
                ("[Auth]\npublic int Count = 1;\n" + fn, "[Auth]"),
                ("[Permission(\"a.b\")]\n[Obsolete]\n" + fn, "[Permission]"),
                (fn + "[Auth]\n", "[Auth]"),
                ("[RateLimit(\"5/min\")]\n" + fn, "5/min"),
                ("[RateLimit(Maximum = 5)]\n" + fn, "Maximum"),
                ("[Permission(Label = \"See it\")]\n" + fn, "key"),
                ("[Permission(\"a.view\", \"b.view\")]\n" + fn, "b.view"),
                ("[Permission(\"a.view\", Enforced = true)]\n" + fn, "Enforced"),
                ("[Auth(\"staff\", \"admin\")]\n" + fn, "one ability"),
                ("[Middleware]\n" + fn, "class"),
                ("[Middleware(typeof(NoSuchMw))]\n" + fn, "NoSuchMw"),
                ("[Middleware(typeof(System.Text.StringBuilder))]\n" + fn, "ILynMiddleware"),
                ("[Admin(Title = \"Wipe\", Abilty = \"superuser\")]\n" + fn, "Abilty"),
                ("[RateLimit(Max = 5)]\npublic LynNode Box() => <i>x</i>;\npublic LynNode View() => <Box />;\n", "neither a page nor a layout")
            })
            {
                var e = AssertThrows<LynErrors.CompileError>(() => LynApp.FromDir(NewApp(apiSource: source)), source);
                AssertContains(e.Message, want, source);
            }
            // As documented, and as C# writes named arguments
            var app = LynApp.FromDir(NewApp(apiSource: "[Route(\"/api/a\", \"GET\"), RateLimit(max: 1, per: 600)]\npublic object a() => 1;\n"
                + "[Auth(\"admin\")]\n[Permission(\"a.b\", Label = \"A = B, c\", Group = \"G\", Enforce = false)]\n[RateLimit(Max = 30, Per = 60)]\n" + fn));
            AssertEqual(200, new LynAppTester(app).Get("/api/a").Status);
            AssertEqual(429, new LynAppTester(app).Get("/api/a").Status);
        });
        LynReset.All();

        Test("H-45 the guard for all server functions also holds in the Admin Console", () =>
        {
            var app = LynApp.FromDir(NewApp("public LynNode Home() => <p>x</p>;\n[Admin(Title = \"Wipe\")]\npublic string adminWipe() => \"wiped\";\n"));
            app.Admin(new AdminPanel.Config { Guard = _ => true });
            ServerRegistry.Configure((name, _) => name != "adminWipe");
            var res = app.Handle(new LynRequest("POST", "/_lyn/admin/api/invoke", "", H("Content-Type", "application/json", "X-Lyn-Admin", "1", "Host", "localhost"),
                Encoding.UTF8.GetBytes("{\"id\":\"" + AdminId(app, "Wipe") + "\",\"args\":{}}"), "127.0.0.1"));
            AssertEqual(403, res.Status, res.Body());
        });
        LynReset.All();

        Test("H-45 a user signed in while the program starts isn't every visitor's user", () =>
        {
            var app = LynApp.FromDir(NewApp("public LynNode Home() => <p>user:{str(get(LynAuth.User(), \"name\"))}</p>;\n"));
            LynAuth.Impersonate(Map("id", 1, "name", "Root"));
            var server = new DevServer(app, "127.0.0.1", 0);
            server.Start();
            try
            {
                string page = RawRequest(server.Port, "GET / HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n");
                AssertContains(page, "user:");
                AssertNotContains(page, "Root");
            }
            finally { server.Stop(); LynAuth.Logout(); }

            LynAuth.Impersonate(Map("id", 1, "name", "Root"));
            var b = WebApplication.CreateBuilder();
            b.Logging.ClearProviders();
            b.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
            var web = b.Build();
            var adapter = new AspNetCoreAdapter(app);
            web.Run(async ctx => await adapter.TryHandleHttpContextAsync(ctx));
            web.StartAsync().GetAwaiter().GetResult();
            try
            {
                using var http = new HttpClient();
                AssertNotContains(http.GetStringAsync(web.Urls.First()).GetAwaiter().GetResult(), "Root", "under Kestrel");
            }
            finally { web.StopAsync().GetAwaiter().GetResult(); LynAuth.Logout(); }
        });
        LynReset.All();

        Test("H-38 one mail recipient field is one recipient", () =>
        {
            var sent = LynMail.Fake();
            foreach (string to in new[] { "me@x.test, other@y.test", "me@x.test;other@y.test", "Me <me@x.test> <other@y.test>", "me@x.test other@y.test" })
            {
                AssertThrows<ArgumentException>(() => LynMail.Send(to, "Hi", text: "x"), to);
                AssertThrows<ArgumentException>(() => LynMail.Queue(to, "Hi", text: "x"), to);
            }
            foreach (string to in new[] { "me@x.test", "Me <me@x.test>", "\"Doe, \\\"J\\\" @home\" <me@x.test>" }) LynMail.Send(to, "Hi", text: "x");
            AssertEqual(3, sent.Sent().Count);
        });
        LynReset.All();
    }

    private static string AdminId(LynApp app, string title)
    {
        var res = app.Handle(new LynRequest("GET", "/_lyn/admin/api/schema", "", H("X-Lyn-Admin", "1", "Host", "localhost"), Array.Empty<byte>(), "127.0.0.1"));
        var m = Regex.Match(res.Body(), "\"id\":\"([^\"]+)\"[^{}]*\"title\":\"" + title + "\"");
        if (!m.Success) m = Regex.Match(res.Body(), "\"title\":\"" + title + "\"[^{}]*\"id\":\"([^\"]+)\"");
        return m.Success ? m.Groups[1].Value : throw new Exception("no admin item " + title + ": " + res.Body());
    }

    /// <summary>A DbConnection that keeps committed statements, and writes made during a transaction until it commits.</summary>
    private sealed class FakeDb : System.Data.Common.DbConnection
    {
        public readonly List<string> Committed = new();
        public int Overlaps;
        private readonly List<string> _pending = new();
        private bool _inTx;
        private long _lastId;
        private int _active;

        public object? Run(string sql)
        {
            if (Interlocked.Increment(ref _active) > 1) Interlocked.Increment(ref Overlaps);
            try
            {
                Thread.Sleep(1);
                lock (_pending)
                {
                    if (!sql.StartsWith("INSERT", StringComparison.Ordinal)) return _lastId;
                    _lastId++;
                    (_inTx ? _pending : Committed).Add(sql);
                    return 1;
                }
            }
            finally { Interlocked.Decrement(ref _active); }
        }

        private void End(bool commit)
        {
            lock (_pending)
            {
                if (commit) Committed.AddRange(_pending);
                _pending.Clear();
                _inTx = false;
            }
        }

        protected override System.Data.Common.DbTransaction BeginDbTransaction(System.Data.IsolationLevel level)
        {
            _inTx = true;
            return new Tx(this);
        }

        protected override System.Data.Common.DbCommand CreateDbCommand() => new Cmd(this);
        [System.Diagnostics.CodeAnalysis.AllowNull] public override string ConnectionString { get; set; } = "";
        public override string Database => "fake";
        public override string DataSource => "fake";
        public override string ServerVersion => "1";
        public override System.Data.ConnectionState State => System.Data.ConnectionState.Open;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() { }
        public override void Open() { }

        private sealed class Tx(FakeDb db) : System.Data.Common.DbTransaction
        {
            public override System.Data.IsolationLevel IsolationLevel => System.Data.IsolationLevel.Serializable;
            protected override System.Data.Common.DbConnection DbConnection => db;
            public override void Commit() => db.End(true);
            public override void Rollback() => db.End(false);
        }

        private sealed class Cmd(FakeDb db) : System.Data.Common.DbCommand
        {
            [System.Diagnostics.CodeAnalysis.AllowNull] public override string CommandText { get; set; } = "";
            public override int CommandTimeout { get; set; }
            public override System.Data.CommandType CommandType { get; set; }
            public override bool DesignTimeVisible { get; set; }
            public override System.Data.UpdateRowSource UpdatedRowSource { get; set; }
            protected override System.Data.Common.DbConnection? DbConnection { get; set; }
            protected override System.Data.Common.DbParameterCollection DbParameterCollection => throw new NotSupportedException();
            protected override System.Data.Common.DbTransaction? DbTransaction { get; set; }
            public override void Cancel() { }
            public override void Prepare() { }
            protected override System.Data.Common.DbParameter CreateDbParameter() => throw new NotSupportedException();
            public override int ExecuteNonQuery() { db.Run(CommandText); return 1; }
            public override object? ExecuteScalar() => db.Run(CommandText);
            protected override System.Data.Common.DbDataReader ExecuteDbDataReader(System.Data.CommandBehavior behavior)
            {
                var t = new System.Data.DataTable();
                t.Columns.Add("id", typeof(long));
                t.Rows.Add(db.Run(CommandText));
                return t.CreateDataReader();
            }
        }
    }
}
