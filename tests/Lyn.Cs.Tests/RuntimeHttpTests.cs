using System.Text;
using Lyn;
using Lyn.Auth;
using Lyn.Http;
using Lyn.Integration;
using Lyn.Runtime;
using Lyn.Testing;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

public static class RuntimeHttpTests
{
    public static void Run()
    {
        Suite("Runtime, HTTP, Routing, Security & ASP.NET Core Adapter", () =>
        {
            string dir = MakeTempDir("lyncs_http_");
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, "ui", "pages", "docs"));
                Directory.CreateDirectory(Path.Combine(dir, "ui", "api"));
                Directory.CreateDirectory(Path.Combine(dir, "public"));
                File.WriteAllText(Path.Combine(dir, "public", "logo.svg"), "<svg><script>alert(1)</script></svg>");
                File.WriteAllText(Path.Combine(dir, "public", "hello.txt"), "static ok");

                File.WriteAllText(Path.Combine(dir, "ui", "pages", "layout.lyncs"), """
public LynNode Layout(Dict props) {
    return (
        <html lang="en">
        <head><meta charset="utf-8" /></head>
        <body><div class="shell">{get(props, "children")}</div></body>
        </html>
    );
}
""");
                File.WriteAllText(Path.Combine(dir, "ui", "pages", "index.lyncs"), """
public int addNumbers(int a, int b) => a + b;

public Dict createItem(string title) {
    validate(dict("title", title), stringMap("title", "required|min:3"));
    return dict("ok", true, "title", title);
}

[Auth("editor")]
public string editorOnly() => "secret-editor";

[RateLimit(Max = 2, Per = 60)]
public string limitedFn() => "ok";

// Only what browser code calls is an RPC
public LynNode RpcCallers() {
    return <button onClick={() => { createItem("abc"); editorOnly(); limitedFn(); }}>Call</button>;
}

public LynNode Home() {
    int count = state(5);
    string theme = context("theme", "dark");
    Page.title($"Home ({count})");
    Page.meta("description", "Lyn C# home");
    return (
        <main>
            <h1>Home {count} {theme}</h1>
            <a href={"javascript:alert(1)"}>Bad</a>
            <button onClick={() => { count = addNumbers(count, 1); }}>Add</button>
        </main>
    );
}
""");
                File.WriteAllText(Path.Combine(dir, "ui", "pages", "docs", "[...slug].lyncs"), """
public LynNode DocPage(string slug = "") {
    return <article>Doc: {slug}</article>;
}
""");
                File.WriteAllText(Path.Combine(dir, "ui", "pages", "not_found.lyncs"), """
public LynNode NotFound(string path = "") {
    return <section>Custom 404 for {path}</section>;
}
""");
                File.WriteAllText(Path.Combine(dir, "ui", "api", "endpoints.lyncs"), """
[Route("/api/items/:id", "GET")]
public Dict getItem(int id, string q = "") {
    return dict("id", id, "q", q);
}

[Route("/api/upload", "POST")]
public Dict uploadFile(UploadedFile? file) {
    if (file is null) throw new LynErrors.HttpError("Missing file", 400);
    file.Validate(1024 * 1024, "image/*", "text/plain");
    return dict("name", file.SafeName(), "mime", file.DetectedType(), "size", file.Size);
}
""");

                using var project = LynProject.FromDir(dir);
                var app = new LynApp(project.Config, project);
                app.Use(new CorsMiddleware("https://example.com"));
                var tester = new LynAppTester(app);

                Test("SSR page rendering with layout, state scripts, Page.meta, and javascript: URL sanitization", () =>
                {
                    var res = tester.Get("/").AssertOk()
                        .AssertSee("<div class=\"shell\">")
                        .AssertSee("Home <!--pe:t:1-->5<!--/pe:t:1-->")
                        .AssertSee("name=\"description\" content=\"Lyn C# home\"")
                        .AssertSee("about:invalid#lyn-blocked")
                        .AssertDontSee("javascript:alert(1)")
                        .AssertHeader("X-Content-Type-Options", "nosniff")
                        .AssertHeader("X-Frame-Options", "SAMEORIGIN");
                    AssertContains(res.Body, "data-pe-comp=\"Home\"");
                });

                Test("Catch-all [...slug].lyncs and custom not_found.lyncs 404", () =>
                {
                    tester.Get("/docs/guides/getting-started").AssertOk().AssertSee("Doc: guides/getting-started");
                    tester.Get("/no-such-page").AssertStatus(404).AssertSee("Custom 404 for /no-such-page");
                });

                Test("Static file serving & SVG sandbox CSP header", () =>
                {
                    tester.Get("/hello.txt").AssertOk().AssertSee("static ok");
                    tester.Get("/logo.svg").AssertOk().AssertHeader("Content-Security-Policy", "sandbox");
                });

                Test("RPC single call, batch call, CSRF header check, strict coercion (400), and validation (422)", () =>
                {
                    // Missing X-Lyn-Rpc header -> 403
                    tester.PostJson("/_lyn/rpc", new Dictionary<string, object?> { ["fn"] = "addNumbers", ["args"] = new object[] { 2, 3 } })
                        .AssertStatus(403);

                    // Valid RPC
                    var ok = tester.Rpc("addNumbers", 10, 32).AssertOk().Json();
                    AssertEqual(true, ok["ok"]);
                    AssertEqual(42, Convert.ToInt32(ok["result"]));

                    // Strict coercion failure -> 400
                    tester.Rpc("addNumbers", "not-an-int", 5).AssertStatus(400);

                    // Validation failure -> 422 with field errors
                    var valErr = tester.Rpc("createItem", "x").AssertStatus(422).Json();
                    AssertEqual(false, valErr["ok"]);
                    var errs = valErr["errors"] as Dictionary<string, object?>;
                    AssertTrue(errs is not null && errs.ContainsKey("title"));

                    // Batch RPC
                    var batch = tester.PostJson("/_lyn/rpc", new Dictionary<string, object?>
                    {
                        ["batch"] = new object[]
                        {
                            new Dictionary<string, object?> { ["fn"] = "addNumbers", ["args"] = new object[] { 1, 2 } },
                            new Dictionary<string, object?> { ["fn"] = "addNumbers", ["args"] = new object[] { 5, 6 } }
                        }
                    }, new Dictionary<string, string> { ["X-Lyn-Rpc"] = "1" }).AssertOk().Json();
                    var results = batch["results"] as List<object?>;
                    AssertEqual(2, results!.Count);
                });

                Test("RPC [Auth] gate and [RateLimit] enforcement", () =>
                {
                    ServerRegistry.ClearRateLimits();
                    tester.ActingAs(null).Rpc("editorOnly").AssertStatus(401);
                    LynAuth.DefineGate("editor", u => u is Dictionary<string, object?> d && Equals(d.GetValueOrDefault("role"), "editor"));
                    tester.ActingAs(new Dictionary<string, object?> { ["id"] = 1, ["role"] = "guest" }).Rpc("editorOnly").AssertStatus(403);
                    tester.ActingAs(new Dictionary<string, object?> { ["id"] = 2, ["role"] = "editor" }).Rpc("editorOnly").AssertOk();
                    tester.ActingAs(null);

                    tester.Rpc("limitedFn").AssertOk();
                    tester.Rpc("limitedFn").AssertOk();
                    tester.Rpc("limitedFn").AssertStatus(429);
                });

                Test("JSON endpoint parameter binding, cross-site check, and multipart upload magic-byte MIME validation", () =>
                {
                    var r = tester.Get("/api/items/77?q=hello").AssertOk().Json();
                    AssertEqual(77, Convert.ToInt32(r["id"]));
                    AssertEqual("hello", r["q"]);

                    // Cross-site POST rejected
                    tester.PostJson("/api/upload", new Dictionary<string, object?>(), new Dictionary<string, string> { ["Sec-Fetch-Site"] = "cross-site" })
                        .AssertStatus(403);

                    // Valid PNG magic bytes upload
                    byte[] pngBytes = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };
                    var up = tester.PostMultipart("/api/upload", null, new() { ["file"] = ("pic.png", "image/png", pngBytes) }).AssertOk().Json();
                    AssertEqual("image/png", up["mime"]);

                    // Disguised HTML masquerading as image/png -> blocked 415!
                    byte[] fakePng = Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>");
                    tester.PostMultipart("/api/upload", null, new() { ["file"] = ("evil.png", "image/png", fakePng) }).AssertStatus(415);

                    // Disguised SVG under image/* -> blocked 415!
                    byte[] svgBytes = Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>");
                    tester.PostMultipart("/api/upload", null, new() { ["file"] = ("evil.svg", "image/svg+xml", svgBytes) }).AssertStatus(415);
                });

                Test("LiveHub channel allowlist, reserved 'jobs', ETag 304, and SSE stream", () =>
                {
                    LiveHub.ResetGlobal();
                    project.LiveHub.Notify("orders", new Dictionary<string, object?> { ["id"] = 10 });
                    // Reserved 'jobs' channel refused by default
                    tester.Get("/_lyn/live?channels=jobs").AssertStatus(403);

                    var r1 = tester.Get("/_lyn/live?channels=orders&cursor=0").AssertOk();
                    string etag = r1.Raw.Header("ETag")!;
                    AssertTrue(etag.Length > 0);
                    // ETag 304 Not Modified
                    tester.Get("/_lyn/live?channels=orders&cursor=0", new Dictionary<string, string> { ["If-None-Match"] = etag }).AssertStatus(304);
                    // SSE oneshot
                    tester.Get("/_lyn/live?channels=orders&stream=1&oneshot=1").AssertOk()
                        .AssertHeader("Content-Type", "text/event-stream")
                        .AssertSee("event: init");
                });

                Test("Page.RedirectLocal refuses open redirects, ZIndex & ContextStore policies work", () =>
                {
                    AssertEqual("/dashboard", Page.SanitizeLocalPath("/dashboard"));
                    AssertEqual("/", Page.SanitizeLocalPath("//evil.com/phish"));
                    AssertEqual("/", Page.SanitizeLocalPath("https://evil.com"));
                    AssertEqual("/", Page.SanitizeLocalPath("javascript:alert(1)"));

                    ZIndex.Reset();
                    AssertEqual(1300, ZIndex.Get("modal"));
                    int m1 = ZIndex.Next("modal");
                    int m2 = ZIndex.Next("modal");
                    AssertEqual(1301, m1);
                    AssertEqual(1302, m2);
                    ZIndex.Release("modal", m2);
                    AssertEqual(1302, ZIndex.Next("modal"));

                    ContextStore.ResetPolicies();
                    ContextStore.Define("secret", "top", serverOnly: true);
                    ContextStore.Define("user", null, allow: new[] { "name" });
                    var cs = new ContextStore();
                    cs.Set("secret", "hidden");
                    cs.Set("user", new Dictionary<string, object?> { ["name"] = "Ada", ["password"] = "123" });
                    var snap = cs.ClientSnapshot();
                    AssertFalse(snap.ContainsKey("secret"));
                    var uSnap = snap["user"] as Dictionary<string, object?>;
                    AssertEqual("Ada", uSnap!["name"]);
                    AssertFalse(uSnap.ContainsKey("password"));
                    ContextStore.ResetPolicies();
                });

                Test("AspNetCoreAdapter ViewHelper renders fragments and scripts cleanly", () =>
                {
                    var adapter = new AspNetCoreAdapter(app);
                    var vh = adapter.NewViewHelper();
                    string html = vh.RenderWithScripts("Home");
                    AssertContains(html, "data-pe-comp=\"Home\"");
                    AssertContains(html, "lyn.js");
                });

                Test("Lyn Studio loopback protection, header enforcement, and API endpoints", () =>
                {
                    tester.FromIp("203.0.113.9").Get("/_lyn/studio").AssertStatus(404);
                    tester.FromIp("127.0.0.1").Get("/_lyn/studio").AssertOk().AssertSee("Lyn Studio");
                    tester.StudioGet("/api/overview").AssertOk().AssertSee("\"lyn-cs\"");
                    tester.StudioGet("/api/routes").AssertOk().AssertSee("/api/items/:id");
                    // POST without X-Lyn-Studio rejected
                    tester.PostJson("/_lyn/studio/api/profiler/clear", new Dictionary<string, object?>()).AssertStatus(403);
                    tester.StudioPost("/api/profiler/clear", new Dictionary<string, object?>()).AssertOk();
                });

                Test("Studio .env view hides the middle of secrets; env/reveal gives the full .env value to Studio's page only", () =>
                {
                    AssertEqual("sk_l••••••••3f9a", Lyn.Env.LynEnv.MaskMiddle("sk_live_0123456789abcdef3f9a"), "long value keeps 4 at each end");
                    AssertEqual("ab••••••••yz", Lyn.Env.LynEnv.MaskMiddle("abcdefxyzyz"), "medium value keeps 2 at each end");
                    AssertEqual("••••••••", Lyn.Env.LynEnv.MaskMiddle("short"), "short value hidden whole");
                    AssertEqual("éé••••••••üü", Lyn.Env.LynEnv.MaskMiddle("ééabcdefüü"), "multibyte characters are not cut");
                    AssertEqual("😀😀••••••••😀😀", Lyn.Env.LynEnv.MaskMiddle("😀😀abcdef😀😀"), "a character outside the BMP counts once");

                    const string secret = "sk_live_0123456789abcdef3f9a";
                    string envFile = Path.Combine(dir, ".env.studio-test");
                    File.WriteAllText(envFile, $"STRIPE_SECRET={secret}\nAPP_NAME=Studio Test\nDB_URL=postgres://ada:pw-in-url@db/app\n");
                    try
                    {
                        Lyn.Env.LynEnv.Load(envFile, overrideExisting: true);
                        var ov = tester.StudioGet("/api/overview").AssertOk();
                        AssertNotContains(ov.Body, secret, "the overview never carries the full secret");
                        AssertNotContains(ov.Body, "pw-in-url", "the overview never carries a URL's password");
                        var rows = ((List<object?>)ov.Json()["env"]!).Cast<Dictionary<string, object?>>()
                            .ToDictionary(r => (string)r["key"]!, r => r);
                        AssertEqual(true, rows["STRIPE_SECRET"]["masked"], "STRIPE_SECRET marked masked");
                        AssertEqual("sk_l••••••••3f9a", rows["STRIPE_SECRET"]["value"], "STRIPE_SECRET has its middle hidden");
                        AssertEqual(false, rows["APP_NAME"]["masked"], "APP_NAME not masked");
                        AssertEqual("Studio Test", rows["APP_NAME"]["value"], "APP_NAME shown as is");
                        AssertEqual(true, rows["DB_URL"]["masked"], "a URL with credentials is marked masked");

                        var json = new Dictionary<string, string> { ["X-Lyn-Studio"] = "1" };
                        var shown = tester.PostJson("/_lyn/studio/api/env/reveal", new Dictionary<string, object?> { ["key"] = "STRIPE_SECRET" }, json).AssertOk();
                        AssertEqual(secret, shown.Json()["value"], "the revealed value is the full one");
                        AssertEqual("postgres://ada:pw-in-url@db/app",
                            tester.StudioPost("/api/env/reveal", new Dictionary<string, object?> { ["key"] = "DB_URL" }).AssertOk().Json()["value"]);
                        tester.Get("/_lyn/studio/api/env/reveal", json).AssertStatus(405);
                        tester.PostJson("/_lyn/studio/api/env/reveal", new Dictionary<string, object?> { ["key"] = "STRIPE_SECRET" }).AssertStatus(403);
                        // Another site never reaches Studio at all (H-01): LynApp answers as if it were not there
                        var crossSite = tester.PostJson("/_lyn/studio/api/env/reveal", new Dictionary<string, object?> { ["key"] = "STRIPE_SECRET" },
                            new Dictionary<string, string> { ["X-Lyn-Studio"] = "1", ["Sec-Fetch-Site"] = "cross-site" });
                        AssertTrue(crossSite.Status is 403 or 404, $"reveal from another site: {crossSite.Status}");
                        AssertNotContains(crossSite.Body, secret, "another site never gets the secret");
                        AssertTrue(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PATH")), "PATH is set in the process environment");
                        tester.StudioPost("/api/env/reveal", new Dictionary<string, object?> { ["key"] = "PATH" }).AssertStatus(404);
                        tester.StudioPost("/api/env/reveal", new Dictionary<string, object?>()).AssertStatus(404);
                    }
                    finally { Lyn.Env.LynEnv.Reset(); }
                });
            }
            finally
            {
                LynAuth.Reset();
                Directory.Delete(dir, true);
            }
        });
    }
}
