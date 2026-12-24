using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Lyn;
using Lyn.Admin;
using Lyn.Auth;
using Lyn.Cache;
using Lyn.Cli;
using Lyn.Compiler;
using Lyn.Db;
using Lyn.Http;
using Lyn.Mail;
using Lyn.Runtime;
using Lyn.Schedule;
using Lyn.Service;
using Lyn.Storage;
using Lyn.Testing;
using Lyn.Util;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// Regression tests for the common hardening baseline (H-01..H-35) and the CI port brief (B1-B5).
/// Each test names its item; each fails on the code before feedback/hardening-baseline.md.
/// </summary>
public static class CommonHardeningTests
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

    public static void Run()
    {
        Suite("Common hardening: tokens, auth, validation, output (H-03, H-11, H-15, H-17, H-21..H-25, H-28..H-30)", () =>
        {
            Test("H-17 tokens are bound to their purpose and revocation applies to every reader", () =>
            {
                LynAuth.SetSecret(new string('k', 40));
                string session = LynAuth.EncodeSession(Map("id", 1));
                string api = LynAuth.IssueToken(Map("id", 2));
                string admin = LynAuth.SignToken(LynAuth.AdminPurpose, Map("id", 3), 600);

                AssertEqual(1, Convert.ToInt32(LynAuth.DecodeSession(session)!["id"]));
                AssertTrue(LynAuth.VerifyToken(session) is null, "a session token must not pass as an API token");
                AssertTrue(LynAuth.DecodeSession(api) is null, "an API token must not pass as a session");
                AssertTrue(LynAuth.VerifyToken(LynAuth.AdminPurpose, api) is null, "an API token must not pass as the Admin cookie");
                AssertTrue(LynAuth.DecodeSession(admin) is null);

                var claims = LynAuth.VerifyToken(LynAuth.AdminPurpose, admin)!;
                AssertFalse(claims.ContainsKey("_aud") || claims.ContainsKey("_jti") || claims.ContainsKey("_exp"), "reserved claims are stripped");

                // A caller can't choose the purpose through the claims
                string forged = LynAuth.IssueToken(Map("id", 9, "_aud", "admin"));
                AssertTrue(LynAuth.VerifyToken(LynAuth.AdminPurpose, forged) is null);

                LynAuth.RevokeToken(session);
                AssertTrue(LynAuth.DecodeSession(session) is null, "a revoked session is refused");
                LynAuth.RevokeToken(admin);
                AssertTrue(LynAuth.VerifyToken(LynAuth.AdminPurpose, admin) is null, "a revoked Admin cookie is refused");
                LynAuth.Reset();
            });

            Test("H-17 storage URL signatures are domain-separated from other HMACs under the app secret", () =>
            {
                LynAuth.SetSecret(new string('s', 40));
                var disk = new LynStorage.LocalDisk(MakeTempDir("lyncs_sto_"));
                string url = disk.TemporaryUrl("a/b.txt", 300);
                string query = url[(url.IndexOf('?') + 1)..];
                var q = query.Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
                long exp = long.Parse(q["exp"]);
                AssertTrue(disk.VerifyTemporaryUrl("a/b.txt", exp, q["sig"]));
                AssertFalse(disk.VerifyTemporaryUrl("a/b.txt", exp, LynAuth.HmacHex($"a/b.txt:{exp}", LynAuth.Secret())),
                    "the old undecorated HMAC must not verify");
                LynAuth.Reset();
            });

            Test("H-03 a signing secret under 32 bytes is refused in production", () =>
            {
                LynAuth.SetSecret("too-short");
                LynConfig.MarkProduction();
                try { AssertThrows<Exception>(() => LynAuth.Secret()); }
                finally { LynConfig.ResetProduction(); LynAuth.Reset(); }
            });

            Test("H-15 an unknown account costs a full password check; a weak stored hash is upgraded on login", () =>
            {
                LynAuth.Reset();
                string weak = LynAuth.HashPassword("pw-123456", 1_000);
                var user = Map("id", "7", "email", "u@x.test", "password", weak);
                LynAuth.RegisterUsers(new[] { user });
                LynAuth.DummyVerify("warm-up");

                var sw = Stopwatch.StartNew();
                AssertTrue(LynAuth.Attempt("nobody@x.test", "whatever") is null);
                double unknownMs = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                LynAuth.VerifyPassword("x", LynAuth.HashPassword("y"));
                AssertTrue(unknownMs >= 10, $"unknown user answered in {unknownMs:0.000} ms: no dummy hash check");

                AssertTrue(LynAuth.NeedsRehash(weak));
                AssertTrue(LynAuth.Attempt("u@x.test", "pw-123456") is not null);
                string? after = LynAuth.RegisteredUsersRaw().First()["password"]?.ToString();
                AssertFalse(LynAuth.NeedsRehash(after), "the stored hash is upgraded after a successful login");
                AssertTrue(LynAuth.VerifyPassword("pw-123456", after));
                LynAuth.Reset();
            });

            Test("H-23 numeric min/max compare the number; unknown rules and bad arguments fail loudly", () =>
            {
                AssertThrows<LynErrors.ValidationError>(() => Validator.Validate(Map("n", "100"), new() { ["n"] = "integer|max:10" }));
                Validator.Validate(Map("n", "5"), new() { ["n"] = "integer|min:2" });
                Validator.Validate(Map("n", "5"), new() { ["n"] = "min:2|numeric" });
                AssertThrows<LynErrors.ValidationError>(() => Validator.Validate(Map("n", "NaN"), new() { ["n"] = "numeric" }));
                Validator.Validate(Map("s", "abc"), new() { ["s"] = "string|min:3|max:3" });
                AssertThrows<ArgumentException>(() => Validator.Validate(Map("s", "x"), new() { ["s"] = "requird" }));
                AssertThrows<ArgumentException>(() => Validator.Validate(Map("s", "x"), new() { ["s"] = "max:ten" }));
            });

            Test("H-25 srcset/imagesrcset candidates are checked; data:image only where an image loads", () =>
            {
                AssertEqual(LynBase.BlockedUrl, LynBase.SanitizeUrl("/a.png 1x, javascript:alert(1) 2x", "srcset"));
                AssertEqual(LynBase.BlockedUrl, LynBase.SanitizeUrl("javascript:alert(1)", "imagesrcset"));
                AssertEqual("/a.png 1x, /b.png 2x", LynBase.SanitizeUrl("/a.png 1x, /b.png 2x", "srcset"));
                AssertEqual("data:image/png;base64,AA", LynBase.SanitizeUrl("data:image/png;base64,AA", "src"));
                AssertEqual(LynBase.BlockedUrl, LynBase.SanitizeUrl("data:image/png;base64,AA", "href"));
                AssertEqual(LynBase.BlockedUrl, LynBase.SanitizeUrl("java\tscript:alert(1)", "data"), "<object data>");
                AssertEqual("/files/a.pdf", LynBase.SanitizeUrl("/files/a.pdf", "data"));
            });

            Test("H-28 SMTP body: a leading dot and bare CR/LF can't end DATA early", () =>
            {
                AssertEqual("..\r\nMAIL FROM:<x>\r\n", LynMail.SmtpDriver.DotStuff(".\nMAIL FROM:<x>\n"));
                AssertEqual("a\r\n..\r\nb", LynMail.SmtpDriver.DotStuff("a\r.\rb"));
                AssertEqual("a\r\n..b", LynMail.SmtpDriver.DotStuff("a\r\n.b"));
            });

            Test("H-29 the stored extension comes from the detected content; SaveInto cleans a custom name", () =>
            {
                byte[] png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };
                AssertTrue(new UploadedFile("f", "avatar.html", "image/png", png).SafeFilename().EndsWith(".png"));
                AssertTrue(new UploadedFile("f", "photo.png", "image/png", Encoding.UTF8.GetBytes("<html><script>x</script>")).SafeFilename().EndsWith(".bin"));
                AssertTrue(new UploadedFile("f", "notes.md", "text/plain", Encoding.UTF8.GetBytes("# hi")).SafeFilename().EndsWith(".md"));
                string dir = MakeTempDir("lyncs_up_");
                string saved = new UploadedFile("f", "a.png", "image/png", png).SaveInto(dir, "..\\.ev\nil.png");
                AssertEqual(dir, Path.GetDirectoryName(saved));
                AssertFalse(Path.GetFileName(saved).StartsWith('.'), "no leading dot");
                AssertFalse(Path.GetFileName(saved).Contains('\n'), "no control characters");
            });

            Test("H-30 S3 keys can't leave the bucket; cache, queue and revocation files are private", () =>
            {
                var s3 = new LynStorage.S3Disk("tenant-a", "us-east-1", "https://s3.example.test", "AK", "SK");
                AssertThrows<ArgumentException>(() => s3.ObjectUrl("../tenant-b/x.txt"));
                AssertThrows<ArgumentException>(() => s3.ObjectUrl("a/./b"));
                AssertThrows<ArgumentException>(() => s3.ObjectUrl("a\\b"));
                AssertThrows<ArgumentException>(() => s3.SignHeaders("PUT", "a/../../tenant-b/x", Array.Empty<byte>()));
                AssertEqual("https://s3.example.test/tenant-a/dir/f%20g.txt", s3.ObjectUrl("dir/f g.txt"));

                if (OperatingSystem.IsWindows()) return;
                string root = MakeTempDir("lyncs_priv_");
                string cacheDir = Path.Combine(root, "cache");
                new LynCache.FileStore(cacheDir).Put("k", "secret");
                string file = Directory.GetFiles(cacheDir).Single();
                AssertEqual(PrivateFiles.FileMode, File.GetUnixFileMode(file) & (UnixFileMode)0x1FF, "cache file is 0600");
                AssertEqual(PrivateFiles.DirMode, File.GetUnixFileMode(cacheDir) & (UnixFileMode)0x1FF, "cache dir is 0700");

                string revFile = Path.Combine(root, "rev", "revoked.json");
                new FileTokenRevocations(revFile).Revoke("jti-1", DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 60);
                AssertEqual(PrivateFiles.FileMode, File.GetUnixFileMode(revFile) & (UnixFileMode)0x1FF, "revocations file is 0600");
            });

            Test("B4 / H-13 inline user permissions are not served from another user's cache entry", () =>
            {
                Permissions.Reset();
                var user = Map("id", "42", "permissions", new List<object?> { "posts.read" });
                AssertTrue(Permissions.EffectivePermissions(user).Contains("posts.read"));
                var user2 = Map("id", "42", "permissions", new List<object?> { "posts.delete" });
                var eff = Permissions.EffectivePermissions(user2);
                AssertTrue(eff.Contains("posts.delete") && !eff.Contains("posts.read"), "cached grants leaked: " + string.Join(",", eff));
                Permissions.Reset();
            });
        });

        Suite("Common hardening: database transactions and live notifications (H-21, H-22, B1)", () =>
        {
            if (!HasSqlite()) { Console.WriteLine("  [SKIP] sqlite3 CLI not installed"); return; }
            string dir = MakeTempDir("lyncs_tx_");
            LynDb.Reset();
            LynDb.Connect(Path.Combine(dir, "app.sqlite"));
            LynDb.Schema.Create("items", t => t.Id().String("title"));
            LiveHub.ResetGlobal();
            int Published() => LiveHub.Global.Since(0, new List<string> { "table:items" }).Count;

            Test("H-22 a rolled-back CLI transaction leaves no row; a nested failure rolls back only its savepoint", () =>
            {
                AssertThrows<InvalidOperationException>(() => LynDb.Transaction(c =>
                {
                    LynDb.Table("items").Insert(Map("title", "lost"));
                    AssertEqual(1L, LynDb.Table("items").Count(), "the open transaction sees its own row");
                    throw new InvalidOperationException("boom");
                }));
                AssertEqual(0L, LynDb.Table("items").Count(), "the row must not survive ROLLBACK");

                LynDb.Transaction(c =>
                {
                    LynDb.Table("items").Insert(Map("title", "outer"));
                    try
                    {
                        LynDb.Transaction(c2 =>
                        {
                            LynDb.Table("items").Insert(Map("title", "inner"));
                            throw new InvalidOperationException("inner");
                        });
                    }
                    catch (InvalidOperationException) { }
                });
                var titles = LynDb.Table("items").Get().Select(r => r["title"]?.ToString()).ToList();
                AssertEqual("outer", string.Join(",", titles));
            });

            Test("H-22 raw BEGIN/ROLLBACK through Execute is a real transaction; NUL in a value is refused", () =>
            {
                var conn = LynDb.Connection();
                conn.Execute("BEGIN");
                AssertTrue(LynDb.InTransaction());
                LynDb.Table("items").Insert(Map("title", "raw"));
                conn.Execute("ROLLBACK");
                AssertFalse(LynDb.InTransaction());
                AssertEqual(0L, LynDb.Table("items").Where("title", "raw").Count());
                AssertThrows<Exception>(() => LynDb.Table("items").Insert(Map("title", "nul\0byte")));
            });

            Test("B1 table notifications wait for COMMIT and are dropped on ROLLBACK", () =>
            {
                LiveHub.ResetGlobal();
                LynDb.Transaction(c =>
                {
                    LynDb.Table("items").Insert(Map("title", "a"));
                    AssertEqual(0, Published(), "nothing is published inside the transaction");
                });
                AssertEqual(1, Published(), "published once after COMMIT");

                try
                {
                    LynDb.Transaction(c =>
                    {
                        LynDb.Table("items").Insert(Map("title", "b"));
                        throw new InvalidOperationException("rollback");
                    });
                }
                catch (InvalidOperationException) { }
                AssertEqual(1, Published(), "nothing more after ROLLBACK");

                // Begun directly on the connection
                var conn = LynDb.Connection();
                conn.Execute("BEGIN IMMEDIATE");
                LynDb.Table("items").Insert(Map("title", "c"));
                AssertEqual(1, Published());
                conn.Execute("COMMIT");
                AssertEqual(2, Published());
            });

            Test("H-21 Guarded/Fillable compare trimmed, case-folded column names", () =>
            {
                LynDb.Schema.Create("accounts", t => t.Id().String("name").Integer("is_admin", defaultVal: 0));
                var m = new LynDb.Model("accounts").Guarded("is_admin");
                var row = m.Create(Map("name", "eve", "IS_ADMIN", 1));
                long admin = Convert.ToInt64(LynDb.Table("accounts").Where("name", "eve").First()!["is_admin"]);
                AssertEqual(0L, admin, "IS_ADMIN slipped past Guarded(\"is_admin\")");
                var f = new LynDb.Model("accounts").Fillable(" Name ");
                f.Create(Map("name", "fil", "is_admin", 1));
                AssertEqual(0L, Convert.ToInt64(LynDb.Table("accounts").Where("name", "fil").First()!["is_admin"]));
            });

            LynDb.Reset();
            LiveHub.ResetGlobal();
        });

        Suite("Common hardening: HTTP (H-01, H-02, H-05, H-06, H-09, H-10, H-12..H-14, H-18, H-24)", () =>
        {
            string dir = MakeTempDir("lyncs_hard_");
            Directory.CreateDirectory(Path.Combine(dir, "ui", "pages", "go"));
            Directory.CreateDirectory(Path.Combine(dir, "public", "assets"));
            File.WriteAllText(Path.Combine(dir, "lyn.json"), """{ "dev": true, "studio": true, "hsts": true, "trusted_proxies": ["10.0.0.0/8"] }""");
            File.WriteAllText(Path.Combine(dir, "public", ".env.local"), "SECRET=1");
            File.WriteAllText(Path.Combine(dir, "public", "assets", "ok.txt"), "ok");
            string outside = MakeTempDir("lyncs_outside_");
            File.WriteAllText(Path.Combine(outside, "secret.txt"), "outside");
            bool linked = false;
            if (!OperatingSystem.IsWindows())
            {
                try { Directory.CreateSymbolicLink(Path.Combine(dir, "public", "linked"), outside); linked = true; } catch (Exception) { }
            }
            File.WriteAllText(Path.Combine(dir, "ui", "pages", "index.lyncs"), """
public int add(int a, int b) => a + b;

[RateLimit(Max = 1, Per = 60)]
public string once() => "ok";

public LynNode Callers() => <button onClick={() => { add(1, 2); once(); }}>call</button>;

public LynNode Home() => <main>home</main>;
""");
            File.WriteAllText(Path.Combine(dir, "ui", "pages", "limited.lyncs"), """
[RateLimit(Max = 1, Per = 60)]
public LynNode Limited() => <main>limited</main>;
""");
            File.WriteAllText(Path.Combine(dir, "ui", "pages", "go", "away.lyncs"), """
public LynNode Away() { Page.redirect("https://evil.example/x"); return <main>away</main>; }
""");
            File.WriteAllText(Path.Combine(dir, "ui", "pages", "go", "slash.lyncs"), """
public LynNode Slash() { Page.redirect("/\\evil.example"); return <main>slash</main>; }
""");
            File.WriteAllText(Path.Combine(dir, "ui", "pages", "go", "ext.lyncs"), """
public LynNode Ext() { Page.redirectExternal("https://partner.example/ok"); return <main>ext</main>; }
""");

            using var project = LynProject.FromDir(dir);
            var app = new LynApp(project.Config, project);
            app.Use(new CorsMiddleware("*"));
            var tester = new LynAppTester(app);

            Test("H-05 COOP on every response; HSTS only on HTTPS (from a trusted proxy)", () =>
            {
                var plain = tester.Get("/").AssertOk().AssertHeader("Cross-Origin-Opener-Policy", "same-origin");
                AssertFalse(plain.Headers.ContainsKey("Strict-Transport-Security"), "no HSTS over plain HTTP");
                tester.FromIp("203.0.113.9");
                var spoofed = tester.Get("/", H("X-Forwarded-Proto", "https"));
                AssertFalse(spoofed.Headers.ContainsKey("Strict-Transport-Security"), "X-Forwarded-Proto from an untrusted peer is ignored");
                tester.FromIp("10.1.2.3");
                tester.Get("/", H("X-Forwarded-Proto", "https")).AssertHeader("Strict-Transport-Security", "max-age=31536000");
                tester.FromIp("127.0.0.1");
            });

            Test("H-05 SecurityHeadersMiddleware sends HSTS only on HTTPS", () =>
            {
                var mw = new SecurityHeadersMiddleware { StrictTransportSecurity = "max-age=600" };
                var plain = mw.Handle(new LynRequest("GET", "/"), _ => LynResponse.Text("ok"));
                AssertFalse(plain.Headers.ContainsKey("Strict-Transport-Security"));
                var https = mw.Handle(new LynRequest("GET", "/") { IsHttps = true }, _ => LynResponse.Text("ok"));
                AssertEqual("max-age=600", https.Headers["Strict-Transport-Security"]);
            });

            Test("H-06 RPC bodies over 1 MiB get 413; more than 1000 multipart parts get 413", () =>
            {
                var big = Map("fn", "add", "args", new List<object?> { 1, new string('x', 1_200_000) });
                tester.PostJson("/_lyn/rpc", big, H("X-Lyn-Rpc", "1")).AssertStatus(413);
                var mp = new StringBuilder();
                for (int i = 0; i < 1001; i++)
                    mp.Append($"--BOUND\r\nContent-Disposition: form-data; name=\"f{i}\"\r\n\r\nv\r\n");
                mp.Append("--BOUND--\r\n");
                var mreq = new LynRequest("POST", "/upload", null, H("Content-Type", "multipart/form-data; boundary=BOUND"), Encoding.UTF8.GetBytes(mp.ToString()));
                var tooMany = AssertThrows<LynErrors.HttpError>(() => _ = mreq.Files.Count);
                AssertEqual(413, tooMany.Status);
            });

            Test("H-24 extra positional RPC arguments are refused", () =>
            {
                tester.Rpc("add", 1, 2).AssertOk();
                tester.Rpc("add", 1, 2, 3).AssertStatus(400);
            });

            Test("H-13 [RateLimit] on a page is enforced (429)", () =>
            {
                ServerRegistry.ClearRateLimits();
                tester.Get("/limited").AssertOk();
                tester.Get("/limited").AssertStatus(429);
            });

            Test("H-12 behind a trusted proxy, limits key on the client from X-Forwarded-For", () =>
            {
                ServerRegistry.ClearRateLimits();
                tester.FromIp("10.0.0.5");
                tester.Send("POST", "/_lyn/rpc", Encoding.UTF8.GetBytes("""{"fn":"once","args":[]}"""),
                    H("X-Lyn-Rpc", "1", "Content-Type", "application/json", "X-Forwarded-For", "198.51.100.1")).AssertOk();
                tester.Send("POST", "/_lyn/rpc", Encoding.UTF8.GetBytes("""{"fn":"once","args":[]}"""),
                    H("X-Lyn-Rpc", "1", "Content-Type", "application/json", "X-Forwarded-For", "198.51.100.2")).AssertOk();
                tester.Send("POST", "/_lyn/rpc", Encoding.UTF8.GetBytes("""{"fn":"once","args":[]}"""),
                    H("X-Lyn-Rpc", "1", "Content-Type", "application/json", "X-Forwarded-For", "198.51.100.1")).AssertStatus(429);
                // From an untrusted peer the header is ignored: both calls count against the peer
                ServerRegistry.ClearRateLimits();
                tester.FromIp("203.0.113.7");
                tester.Send("POST", "/_lyn/rpc", Encoding.UTF8.GetBytes("""{"fn":"once","args":[]}"""),
                    H("X-Lyn-Rpc", "1", "Content-Type", "application/json", "X-Forwarded-For", "198.51.100.3")).AssertOk();
                tester.Send("POST", "/_lyn/rpc", Encoding.UTF8.GetBytes("""{"fn":"once","args":[]}"""),
                    H("X-Lyn-Rpc", "1", "Content-Type", "application/json", "X-Forwarded-For", "198.51.100.4")).AssertStatus(429);
                tester.FromIp("127.0.0.1");
                AssertTrue(TrustedProxies.IsTrusted("::ffff:10.9.9.9", new[] { "10.0.0.0/8" }));
                AssertFalse(TrustedProxies.IsTrusted("11.0.0.1", new[] { "10.0.0.0/8" }));
            });

            Test("H-12 X-Forwarded-Host from an untrusted peer can't make a cross-site call look same-site", () =>
            {
                tester.Send("POST", "/_lyn/rpc", Encoding.UTF8.GetBytes("""{"fn":"add","args":[1,2]}"""),
                    H("X-Lyn-Rpc", "1", "Content-Type", "application/json", "Host", "app.test",
                      "Origin", "https://evil.example", "X-Forwarded-Host", "evil.example")).AssertStatus(403);
            });

            Test("H-09 Page.redirect stays on this site; redirectExternal leaves on purpose", () =>
            {
                var away = tester.Get("/go/away", H("Host", "app.test"));
                AssertEqual(302, away.Status);
                AssertEqual("/", away.Headers["Location"]);
                var slash = tester.Get("/go/slash", H("Host", "app.test"));
                AssertFalse(slash.Headers.TryGetValue("Location", out var loc) && loc.Contains("evil"), "/\\evil.example is refused");
                var ext = tester.Get("/go/ext", H("Host", "app.test"));
                AssertEqual("https://partner.example/ok", ext.Headers["Location"]);
            });

            Test("H-10 dotfiles and anything under a symlinked directory are not served", () =>
            {
                tester.Get("/assets/ok.txt").AssertOk();
                AssertTrue(tester.Get("/.env.local").Status == 404, ".env.local was served");
                if (linked) AssertTrue(tester.Get("/linked/secret.txt").Status == 404, "a file under a symlinked directory was served");
            });

            Test("H-01 Studio refuses cross-site requests (GETs too) and never gets CORS headers", () =>
            {
                var ok = tester.StudioGet("/api/overview");
                AssertTrue(ok.Status == 200, $"Studio from the local machine: {ok.Status}");
                AssertFalse(ok.Headers.Keys.Any(k => k.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase)),
                    "app-wide CORS headers reached Studio");
                AssertTrue(tester.Get("/_lyn/studio/api/overview", H("X-Lyn-Studio", "1", "Origin", "https://evil.example")).Status is 403 or 404);
                AssertTrue(tester.Get("/_lyn/studio/api/overview", H("X-Lyn-Studio", "1", "Sec-Fetch-Site", "cross-site")).Status is 403 or 404);
            });

            Test("H-02 production turns dev mode, Studio and error details off however the config was built", () =>
            {
                LynConfig.MarkProduction();
                try
                {
                    var cfg = new LynConfig(dir);
                    AssertFalse(cfg.Dev, "new LynConfig under production kept Dev=true");
                    AssertFalse(cfg.Studio);
                    var c2 = new LynConfig(dir) { Dev = true, Studio = true };
                    var prodApp = new LynApp(c2, project);
                    AssertFalse(prodApp.Config.Dev);
                    AssertFalse(prodApp.Config.StudioEnabled());
                }
                finally { LynConfig.ResetProduction(); }
            });

            Test("H-14 idle rate-limit buckets are swept instead of kept forever", () =>
            {
                ServerRegistry.ClearRateLimits();
                for (int i = 0; i < ServerRegistry.MaxRateKeys + 5; i++)
                    ServerRegistry.CheckRateLimit("sweep", "ip" + i, 5, 1);
                Thread.Sleep(1100);
                ServerRegistry.CheckRateLimit("sweep", "late", 5, 1);
                AssertTrue(ServerRegistry.RateBucketCount < 100, $"{ServerRegistry.RateBucketCount} buckets kept");
                ServerRegistry.ClearRateLimits();
            });

            Test("H-18 V3 service signatures cover method and path; the body-only header is ignored", () =>
            {
                Environment.SetEnvironmentVariable("LYN_SERVICE_SECRET", "mesh-secret-0123456789-abcdefghij");
                try
                {
                    string body = """{"fn":"add","args":[2,3]}""";
                    string ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
                    string sig = LynService.SignV3(ts, "POST", "/_lyn/rpc", body, "mesh-secret-0123456789-abcdefghij");
                    var good = new LynRequest("POST", "/_lyn/rpc", null, H("X-Lyn-Service-Ts", ts, LynService.HeaderV3, sig), Encoding.UTF8.GetBytes(body));
                    AssertTrue(LynService.VerifyRequest(good, "mesh-secret-0123456789-abcdefghij", 300, allowV2: false));
                    var replay = new LynRequest("POST", "/_lyn/rpc", null, H("X-Lyn-Service-Ts", ts, LynService.HeaderV3, sig), Encoding.UTF8.GetBytes(body));
                    AssertFalse(LynService.VerifyRequest(replay, "mesh-secret-0123456789-abcdefghij"), "a replayed signature is refused");
                    string ts2 = (long.Parse(ts) - 1).ToString();
                    string sig2 = LynService.SignV3(ts2, "POST", "/_lyn/rpc", body, "mesh-secret-0123456789-abcdefghij");
                    var otherPath = new LynRequest("POST", "/api/other", null, H("X-Lyn-Service-Ts", ts2, LynService.HeaderV3, sig2), Encoding.UTF8.GetBytes(body));
                    AssertFalse(LynService.VerifyRequest(otherPath, "mesh-secret-0123456789-abcdefghij"), "a signature for another path is refused");

                    // A legacy body-only signature on a service-only node: refused (401), not accepted
                    project.Config.ServiceOnly = true;
                    var v1 = tester.Send("POST", "/_lyn/rpc", Encoding.UTF8.GetBytes(body),
                        H("X-Lyn-Rpc", "1", "Content-Type", "application/json", "X-Lyn-Service-Sig", LynService.Sign(body, "mesh-secret-0123456789-abcdefghij")));
                    AssertEqual(401, v1.Status);
                }
                finally
                {
                    project.Config.ServiceOnly = false;
                    Environment.SetEnvironmentVariable("LYN_SERVICE_SECRET", null);
                    LynService.Reset();
                }
            });

            Test("H-11 Admin logout revokes the cookie's token on the server; session cookies are Secure in production", () =>
            {
                LynAuth.SetSecret(new string('a', 40));
                LynAuth.RegisterUsers(new[] { Map("id", 1, "email", "a@x.test", "role", "admin", "password", LynAuth.HashPassword("right", 1000)) });
                string token = HardeningRound2Tests.AdminCookie(new LynAppTester(app).AdminPost("/api/login", Map("email", "a@x.test", "password", "right")).AssertOk());
                var withCookie = new LynRequest("GET", "/_lyn/admin", null, H("Cookie", $"{AdminPanel.SessionCookie}={token}"));
                AssertTrue(app.AdminPanel!.ResolveAdminSessionUser(withCookie) is not null);
                tester.WithCookie(AdminPanel.SessionCookie, token).AdminPost("/api/logout", Map()).AssertOk();
                AssertTrue(app.AdminPanel.ResolveAdminSessionUser(withCookie) is null, "a copy of the logged-out cookie still signs in");
                LynConfig.MarkProduction();
                try { AssertTrue(LynResponse.SecureCookieFor(new LynRequest("GET", "/"))); }
                finally { LynConfig.ResetProduction(); }
                AssertFalse(LynResponse.SecureCookieFor(new LynRequest("GET", "/")));
                LynAuth.Reset();
            });

            Test("H-06 DevServer answers 413 for a large declared body without waiting for it", () =>
            {
                using var server = new DevServer(app, "127.0.0.1", 0);
                server.Start();
                using var client = new TcpClient();
                client.Connect(IPAddress.Loopback, server.Port);
                client.ReceiveTimeout = 10_000;
                var s = client.GetStream();
                byte[] head = Encoding.ASCII.GetBytes("POST /_lyn/rpc HTTP/1.1\r\nHost: 127.0.0.1\r\nX-Lyn-Rpc: 1\r\nContent-Type: application/json\r\nContent-Length: 50000000\r\n\r\n");
                s.Write(head);
                byte[] chunk = new byte[1000];
                Array.Fill(chunk, (byte)' ');
                s.Write(chunk);
                var sw = Stopwatch.StartNew();
                var buf = new byte[512];
                int n = s.Read(buf, 0, buf.Length);
                string resp = Encoding.ASCII.GetString(buf, 0, n);
                AssertContains(resp, " 413 ");
                AssertTrue(sw.ElapsedMilliseconds < 8000);
            });
        });

        Suite("Common hardening: outbound connections, child processes, scheduler (H-31, B2, B3, B5)", () =>
        {
            Test("H-31 service calls don't follow redirects (signed headers never go elsewhere)", () =>
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                int followed = 0;
                var serverTask = Task.Run(async () =>
                {
                    for (int i = 0; i < 2; i++)
                    {
                        using var c = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
                        var st = c.GetStream();
                        var b = new byte[65536];
                        int n = await st.ReadAsync(b);
                        string req = Encoding.ASCII.GetString(b, 0, n);
                        string resp;
                        if (req.StartsWith("POST /_lyn/rpc", StringComparison.Ordinal))
                            resp = "HTTP/1.1 307 Temporary Redirect\r\nLocation: /elsewhere\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                        else
                        {
                            Interlocked.Increment(ref followed);
                            string body = """{"ok":true,"result":"followed"}""";
                            resp = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
                        }
                        await st.WriteAsync(Encoding.ASCII.GetBytes(resp));
                    }
                });
                try
                {
                    LynService.RegisterService("redir", $"http://127.0.0.1:{port}", "svc-secret");
                    object? result = null;
                    try { result = LynService.Call("redir", "x"); } catch (Exception) { }
                    AssertFalse(Equals(result, "followed"), "the redirect was followed");
                    AssertEqual(0, followed);
                }
                finally
                {
                    LynService.Reset();
                    listener.Stop();
                }
            });

            Test("B3 child processes: a missing binary names its path; a hung child is killed at the timeout", () =>
            {
                var missing = AssertThrows<InvalidOperationException>(() => ChildProcess.Run(new ProcessStartInfo("/nonexistent/lyn-hmr-xyz"), null, TimeSpan.FromSeconds(5)));
                AssertContains(missing.Message, "/nonexistent/lyn-hmr-xyz");
                if (OperatingSystem.IsWindows()) return;
                var sw = Stopwatch.StartNew();
                AssertThrows<TimeoutException>(() => ChildProcess.Run(new ProcessStartInfo("sleep", "30"), null, TimeSpan.FromSeconds(1)));
                AssertTrue(sw.Elapsed < TimeSpan.FromSeconds(10), $"timeout took {sw.Elapsed}");
                var echo = ChildProcess.Run(new ProcessStartInfo("sh", new[] { "-c", "cat; echo err >&2; exit 3" }), "in", TimeSpan.FromSeconds(10));
                AssertEqual(3, echo.ExitCode);
                AssertEqual("in", echo.Stdout.Trim());
                AssertEqual("err", echo.Stderr.Trim());
            });

            Test("B3 a scheduled command with a non-zero exit is a failure, not a success", () =>
            {
                LynSchedule.Reset();
                if (OperatingSystem.IsWindows()) return;
                LynSchedule.Command("fails", "* * * * *", "sh", "-c \"exit 7\"");
                LynSchedule.Command("missing", "* * * * *", "/nonexistent/lyn-task-bin");
                LynSchedule.Command("works", "* * * * *", "true");
                var ran = LynSchedule.RunDue();
                AssertEqual("works", string.Join(",", ran));
                AssertEqual("fails,missing", string.Join(",", LynSchedule.LastFailures));
                LynSchedule.Reset();
            });

            Test("B2 DST fall back 2026-11-01 (America/New_York): '30 1' once, '0 *' every real hour", () =>
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
                var start = new DateTimeOffset(2026, 11, 1, 4, 0, 0, TimeSpan.Zero);
                var end = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
                var fixedRuns = new List<string>();
                var hourlyRuns = new List<string>();
                for (var t = start; t < end; t = t.AddMinutes(1))
                {
                    if (LynSchedule.IsDue("30 1 * * *", t, tz)) fixedRuns.Add(t.ToString("HH:mm"));
                    if (LynSchedule.IsDue("0 * * * *", t, tz)) hourlyRuns.Add(t.ToString("HH:mm"));
                }
                AssertEqual("05:30", string.Join(",", fixedRuns), "30 1 runs at 01:30 EDT only");
                AssertEqual("04:00,05:00,06:00,07:00", string.Join(",", hourlyRuns));
            });

            Test("B2 DST spring forward 2026-03-08 (America/New_York): '30 2' runs once, at 03:00 EDT", () =>
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
                var start = new DateTimeOffset(2026, 3, 8, 5, 0, 0, TimeSpan.Zero);
                var end = new DateTimeOffset(2026, 3, 8, 9, 0, 0, TimeSpan.Zero);
                var runs = new List<string>();
                for (var t = start; t < end; t = t.AddMinutes(1))
                    if (LynSchedule.IsDue("30 2 * * *", t, tz)) runs.Add(t.ToString("HH:mm"));
                AssertEqual("07:00", string.Join(",", runs), "03:00 EDT is 07:00 UTC");
                AssertEqual(3, TimeZoneInfo.ConvertTime(new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero), tz).Hour);
            });

            Test("B2 LYN_SCHEDULE_TZ sets the schedule zone", () =>
            {
                LynSchedule.Reset();
                Environment.SetEnvironmentVariable("LYN_SCHEDULE_TZ", "America/New_York");
                try { AssertEqual(TimeZoneInfo.FindSystemTimeZoneById("America/New_York").Id, LynSchedule.TimeZone.Id); }
                finally { Environment.SetEnvironmentVariable("LYN_SCHEDULE_TZ", null); }
            });

            Test("B5 SDKs are ordered as versions, the running runtime's major first", () =>
            {
                // Compared as versions (string order put 9.0.300 first); a prerelease sorts after its own release
                var dirs = new[] { "/s/9.0.300", "/s/11.0.100-rc.2.25502.107", "/s/10.0.100", "/s/11.0.101", "/s/11.0.99", "/s/11.0.100" };
                var ordered = RoslynCompiler.OrderSdkDirs(dirs, 11).Select(Path.GetFileName).ToList();
                AssertEqual("11.0.101,11.0.100,11.0.100-rc.2.25502.107,11.0.99,10.0.100,9.0.300", string.Join(",", ordered));
                AssertEqual("10.0.100", Path.GetFileName(RoslynCompiler.OrderSdkDirs(dirs, 10)[0]));
            });

            Test("B4 LynReset.All() clears process-wide state", () =>
            {
                LynConfig.MarkProduction();
                ServerRegistry.CheckRateLimit("reset-test", "1.2.3.4", 5, 60);
                LynSchedule.Cron("x", "* * * * *", () => { });
                LynReset.All();
                AssertFalse(LynConfig.IsProductionEnv() && Environment.GetEnvironmentVariable("LYN_ENV") is null);
                AssertEqual(0, ServerRegistry.RateBucketCount);
                AssertEqual(0, LynSchedule.Tasks().Count);
            });
        });

        Suite("Common hardening: repository and browser runtime (H-25, H-26, H-32..H-34)", () =>
        {
            string? root = RepoRoot();
            if (root is null) { Console.WriteLine("  [SKIP] repository root not found"); return; }

            Test("H-32..H-34 SECURITY.md, Dependabot, .gitignore, and lyncs new writes an app .gitignore", () =>
            {
                AssertContains(File.ReadAllText(Path.Combine(root, "SECURITY.md")), "Report a vulnerability");
                string dep = File.ReadAllText(Path.Combine(root, ".github", "dependabot.yml"));
                foreach (string eco in new[] { "nuget", "npm", "github-actions" }) AssertContains(dep, eco);
                string gi = File.ReadAllText(Path.Combine(root, ".gitignore"));
                foreach (string pat in new[] { ".env", "*.pem", "*.key", "/storage/" }) AssertContains(gi, pat);

                string appDir = Path.Combine(MakeTempDir("lyncs_new_"), "app");
                var sw = new StringWriter();
                AssertEqual(0, LynCli.Run(new[] { "new", appDir }, sw, sw));
                AssertContains(File.ReadAllText(Path.Combine(appDir, ".gitignore")), ".env");
            });

            Test("H-25/H-09 browser runtime: srcset checked, data:image only on image attributes, Page.redirect same-origin", () =>
            {
                string lyn = File.ReadAllText(Path.Combine(root, "runtime", "lyn.js"));
                AssertContains(lyn, "'imagesrcset'");
                AssertContains(lyn, "IMAGE_ATTRS.has(attr)");
                AssertContains(lyn, "replace: true, sameOrigin: true");
                AssertContains(File.ReadAllText(Path.Combine(root, "runtime", "nav.js")), "pageUrl(href, opts.sameOrigin)");
                string dist = File.ReadAllText(Path.Combine(root, "runtime", "dist", "lyn.js"));
                AssertContains(dist, "imagesrcset", "runtime/dist/lyn.js was not rebuilt");
                AssertContains(dist, "sameOrigin");
            });

            Test("H-26 cs.js withKey copies own keys as data (an own __proto__ key stays a key)", () =>
            {
                string script = Path.Combine(MakeTempDir("lyncs_js_"), "withkey.mjs");
                File.WriteAllText(script, """
import { readFileSync } from 'node:fs';
globalThis.window = globalThis;
globalThis.document = { readyState: 'complete', querySelectorAll: () => [], querySelector: () => null, addEventListener() {} };
(0, eval)(readFileSync(process.argv[3], 'utf8'));
const f = (0, eval)(readFileSync(process.argv[2], 'utf8'));
const cs = f({ php: globalThis.__pe.php, global: globalThis });
const out = cs.withKey(JSON.parse('{"__proto__": {"polluted": 1}, "a": 1}'), 'b', 2);
console.log(Object.getPrototypeOf(out) === Object.prototype && Object.prototype.hasOwnProperty.call(out, '__proto__') && out.polluted === undefined && out.b === 2 ? 'SAFE' : 'POLLUTED');
""");
                ChildProcess.Result r;
                try { r = ChildProcess.Run(new ProcessStartInfo("node", new[] { script, Path.Combine(root, "runtime", "cs.js"), Path.Combine(root, "runtime", "lyn.js") }), null, TimeSpan.FromSeconds(30)); }
                catch (InvalidOperationException) { Console.WriteLine("    (node not installed: skipped)"); return; }
                AssertEqual("SAFE", r.Stdout.Trim(), r.Stderr);
            });
        });
    }
}
