using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Lyn;
using Lyn.Admin;
using Lyn.Auth;
using Lyn.Env;
using Lyn.Http;
using Lyn.Integration;
using Lyn.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Logging;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// Who counts as the developer at this computer. A tunnel (ngrok, cloudflared) or proxy here connects from 127.0.0.1 for
/// visitors anywhere: they must not get Studio, hot reload, the Admin Console without a sign-in, or its quick sign-in.
/// </summary>
public static class LocalVisitorTests
{
    private const string Name = "abc.example-tunnel.dev";
    private const string Studio = "/_lyn/studio/api/overview", StudioPage = "/_lyn/studio", Hmr = "/_lyn/hmr";
    private const string Schema = "/_lyn/admin/api/schema", ConsolePage = "/_lyn/admin", DevLogin = "/_lyn/admin/api/dev-login", Login = "/_lyn/admin/api/login";

    // What a tunnel's visitors send: under its own name, or with the Host rewritten to localhost, with each kind of header
    private static readonly string[][] Tunnels =
    {
        new[] { "Host", Name, "X-Forwarded-For", "203.0.113.9", "Origin", "https://" + Name },
        new[] { "Host", "localhost:8085", "X-Forwarded-For", "203.0.113.9" },
        new[] { "Host", "localhost", "X-Forwarded-For", "127.0.0.1, 203.0.113.9" },
        new[] { "Host", "localhost", "X-Forwarded-For", "203.0.113.9:4000, 127.0.0.1" },
        new[] { "Host", "localhost", "X-Forwarded-For", "2001:db8::7" },
        new[] { "Host", "localhost", "X-Real-IP", "203.0.113.9" },
        new[] { "Host", "127.0.0.1:8085", "CF-Connecting-IP", "203.0.113.9" },
        new[] { "Host", "localhost", "CF-Connecting-IPv6", "2001:db8::7" },
        new[] { "Host", "localhost", "True-Client-IP", "203.0.113.9" },
        new[] { "Host", "localhost", "X-Client-IP", "203.0.113.9" },
        new[] { "Host", "localhost", "X-Cluster-Client-IP", "203.0.113.9" },
        new[] { "Host", "localhost", "Fly-Client-IP", "203.0.113.9" },
        new[] { "Host", "localhost", "X-Forwarded-For", "127.0.0.1", "CF-Connecting-IP", "203.0.113.9" },
        new[] { "Host", "localhost", "X-Original-Forwarded-For", "203.0.113.9", "X-Forwarded-For", "127.0.0.1" },
        new[] { "Host", "localhost", "X_Forwarded_For", "203.0.113.9", "X-Forwarded-For", "127.0.0.1" },
        new[] { "Host", "localhost", "X.Real.IP", "203.0.113.9" },
        new[] { "Host", "localhost", "X-Forwarded-For", "unknown" },
        new[] { "Host", "localhost", "X-Forwarded-For", "127.0.0.1:80 203.0.113.9" },
        new[] { "Host", "localhost", "X-Forwarded-For", "127.evil.example" },
        new[] { "Host", "localhost", "X-Forwarded-For", "127.1" },
        new[] { "Host", "localhost", "X-Forwarded-For", "\"127.0.0.1" },
        new[] { "Host", "localhost", "X-Forwarded-For", "[::1" },
        new[] { "Host", "localhost", "Forwarded", "for=127.0.0.1, for=\"[2001:db8::7]:4711\";proto=https" },
        new[] { "Host", "localhost", "Forwarded", "For=203.0.113.9;Proto=https" },
        new[] { "Host", "localhost", "Forwarded", "for=_hidden" },
        new[] { "Host", "localhost", "Forwarded", "for=127.0.0.1;host=" + Name },
        new[] { "Host", "localhost", "Forwarded", "for=127.0.0.1;Host = \"" + Name + ":443\";proto=https" },
        new[] { "Host", "localhost", "Forwarded", "for=127.0.0.1;host=localhost, for=127.0.0.1;host=localhost@" + Name },
        new[] { "Host", "localhost", "Forwarded", "for=\"127.0.0.1:, for=\"203.0.113.9:4711\";host=\"localhost:8085\"" },
        new[] { "Host", "localhost", "Forwarded", "for=\"127.0.0.1:, for=203.0.113.9" },
        new[] { "Host", "localhost", "Forwarded", "for=127.0.0.1 for=203.0.113.9;proto=https" },
        new[] { "Host", "localhost", "Forwarded", "for=\"127.0.0.1\"203.0.113.9" },
        new[] { "Host", "localhost", "Forwarded", "proto=https" },
        // The proxy's own part, behind something of the visitor's that isn't a pair
        new[] { "Host", "localhost", "Forwarded", "for=127.0.0.1;proto=https for=203.0.113.9" },
        new[] { "Host", "localhost", "Forwarded", "for=127.0.0.1;proto=\"https, for=203.0.113.9" },
        new[] { "Host", "localhost", "Forwarded", "for=127.0.0.1;x, for=127.0.0.1" },
        new[] { "Host", "localhost", "Forwarded", "for=127.0.0.1;by=\"a\\\", for=203.0.113.9;proto=\"" },
        new[] { "Host", "localhost", "Forwarded", "for=127.0.0.1;for=" },
        new[] { "Host", "localhost", "Forwarded", "for=127.0.0.1;for=\"\"" },
        new[] { "Host", "localhost", "Forwarded", "for=127.0.0.1;host=\"[::1].evil.example\"" },
        new[] { "Host", "localhost", "X-Forwarded-Host", Name },
        new[] { "Host", "localhost", "X-Forwarded-Host", "localhost, " + Name },
        // Left by ASP.NET Core's forwarded-headers middleware, which has replaced the address and the Host
        new[] { "Host", "localhost", "X-Original-Host", Name },
        new[] { "Host", "localhost", "X-Original-For", "127.0.0.1:50924" },
    };

    private static readonly string[][] Here =
    {
        new[] { "Host", "localhost:8085", "Origin", "http://localhost:8085", "Sec-Fetch-Site", "same-origin" },
        new[] { "Host", "127.0.0.1:8085" },
        new[] { "Host", "[::1]:8085" },
        new[] { "Host", "app.localhost" },
        // Behind a proxy on this computer that says so
        new[] { "Host", "localhost:8085", "X-Forwarded-For", "127.0.0.1", "X-Forwarded-Host", "localhost:8085", "X-Forwarded-Proto", "http" },
        new[] { "Host", "localhost:8085", "Forwarded", "for=127.0.0.1;host=\"localhost:8085\";proto=http" },
        new[] { "Host", "localhost", "Forwarded", "for=\"[::1]:4711\";proto=http", "X-Real-IP", "::1", "Via", "1.1 Caddy" },
        new[] { "Host", "localhost", "Forwarded", "proto=http ; for = \"127.0.0.1\" , For=127.0.0.1 ;by=\"203.0.113.1\"" },
        new[] { "Host", "localhost", "X-Forwarded-For", "127.0.0.1, , ::1, ::ffff:127.0.0.1", "X-Forwarded-Host", " , localhost" },
        new[] { "Host", "localhost", "X-Forwarded-For", "", "X-Real-IP", " ", "Forwarded", "" },
        // Headers that tell nobody's address
        new[] { "Host", "localhost", "Referer", "http://203.0.113.9/", "X-Requested-With", "203.0.113.9" },
    };

    private static string Said(string[] headers) => string.Join(" ", headers);

    private static LynRequest Request(string path, string? body, string? peer, params string[] headers)
    {
        var h = new Dictionary<string, string> { ["X-Lyn-Studio"] = "1", ["X-Lyn-Admin"] = "1", ["Content-Type"] = "application/json" };
        for (int i = 0; i + 1 < headers.Length; i += 2) h[headers[i]] = headers[i + 1];
        return new LynRequest(body is null ? "GET" : "POST", path, null, h, body is null ? null : Encoding.UTF8.GetBytes(body), peer!);
    }

    private static int Status(LynApp app, string path, params string[] headers) => app.Handle(Request(path, null, "127.0.0.1", headers)).Status;

    private static LynApp NewApp(Action<LynConfig>? configure = null)
    {
        var cfg = new LynConfig(HardeningRound2Tests.NewApp());
        configure?.Invoke(cfg);
        return new LynApp(cfg);
    }

    private static void Accounts(string role = "admin") => LynAuth.RegisterUsers(new[]
    {
        new Dictionary<string, object?> { ["id"] = 1, ["name"] = "Maya", ["email"] = "maya@example.com", ["role"] = role, ["password"] = LynAuth.HashPassword("right", 1000) }
    });

    private static LynResponse Quick(LynApp app, params string[] headers) => app.Handle(Request(DevLogin, "{\"id\":\"1\"}", "127.0.0.1", headers));

    private static bool Offered(LynApp app, string[] headers)
    {
        string page = app.Handle(Request("/_lyn/admin/login", null, "127.0.0.1", headers)).Body();
        return page.Contains("maya@example.com");
    }

    private static void Refused(LynApp app, string[] headers, string why)
    {
        var res = Quick(app, headers);
        AssertFalse(Offered(app, headers), $"offered {why}: {Said(headers)}");
        AssertEqual(403, res.Status, $"{res.Status} {why}: {Said(headers)}");
        AssertEqual(0, res.SetCookies.Count);
    }

    private static string CookieOf(LynResponse res)
    {
        AssertEqual(200, res.Status, res.Body());
        return res.SetCookies.Single().Split(';')[0];
    }

    // Each test from a fresh state
    private static void Case(string name, Action body) => Test(name, () =>
    {
        LynReset.All();
        LynAuth.SetSecret(new string('s', 40));
        try { body(); } finally { LynReset.All(); }
    });

    public static void Run()
    {
        Suite("Development tools answer only visitors at this computer: the rule", Rule);
        Suite("Development tools answer only visitors at this computer: Studio, hot reload, Admin Console", Tools);
        Suite("Development tools answer only visitors at this computer: real servers", Servers);
    }

    private static void Rule()
    {
        Case("an address is this computer's only when it is a loopback address written in full", () =>
        {
            foreach (string ip in new[] { "127.0.0.1", "127.8.9.10", "::1", "0:0:0:0:0:0:0:1", "[::1]", "::ffff:127.0.0.1", "::FFFF:7f00:1", " 127.0.0.1 ", "localhost" })
                AssertTrue(LynApp.IsLoopback(ip), ip + " is this computer");
            foreach (string? ip in new[] { null, "", "128.0.0.1", "10.0.0.1", "0.0.0.0", "::", "::2", "::ffff:10.0.0.1", "::127.0.0.1", "2001:db8::1",
                "127.0.0.1.evil.test", "127.evil.example", "::ffff:127.evil.example", "127.1", "2130706433", "0177.0.0.1", "127.0.0.01", "0x7f.0.0.1", "0x7f000001",
                "127.0.0.256", "127.0.0.1/8", "127.0.0.1%lo", "::1%lo0", "::ffff:127.0.0.01", "::ffff:127.1", ":", "1:2", "unknown", "１27.0.0.1", "[::1]:80" })
                AssertFalse(LynApp.IsLoopback(ip), $"'{ip}' isn't");
        });

        Case("a Host names this computer only as localhost, *.localhost or a loopback address", () =>
        {
            foreach (string host in new[] { "localhost", "LOCALHOST:8085", "localhost.", "a.localhost", "127.0.0.1:80", "[::1]", "[::1]:80", "::1" })
                AssertTrue(LynApp.IsLocalHostHeader(host), host + " names this computer");
            foreach (string host in new[] { "", ":80", "[]", "[::1", "[::1]evil.test", "evil.test", "localhost.evil.test", "evillocalhost", "localhost@evil.test",
                "127.0.0.1:80@evil.test", "evil.test, a.localhost", "192.168.1.5", "0.0.0.0", "[2001:db8::1]", "127.0.0.1.evil.test", "127.evil.example", "127.1", "127.0.0.999", "0177.0.0.1", "?.localhost" })
                AssertFalse(LynApp.IsLocalHostHeader(host), $"'{host}' doesn't");
            AssertTrue(LynApp.IsLocalHostHeader("DevBox:8085", new List<string> { "devbox" }), "a name in studio_hosts, with a port");
        });

        Case("every header that names a visitor elsewhere makes the visitor remote, whatever its spelling", () =>
        {
            foreach (var headers in Tunnels) AssertFalse(LocalVisitor.IsLocal(Request("/", null, "127.0.0.1", headers)), Said(headers));
            foreach (var headers in Here)
            {
                AssertTrue(LocalVisitor.IsLocal(Request("/", null, "::1", headers)), Said(headers));
                foreach (string? peer in new[] { "192.168.1.20", "2001:db8::1", null, "", " ", "unknown" })
                    AssertFalse(LocalVisitor.IsLocal(Request("/", null, peer, headers)), $"a header made '{peer}' local: {Said(headers)}");
            }
            foreach (string host in new[] { "myapp.test:443", "MYAPP.test", "localhost:8085" })
                AssertTrue(LocalVisitor.IsLocal(Request("/", null, "127.0.0.1", "Host", "myapp.test", "X-Forwarded-Host", host)), "the app's own name, passed on by a local proxy: " + host);
            AssertFalse(LocalVisitor.IsLocal(Request("/", null, "127.0.0.1", "X-Forwarded-Host", Name)), "a name without a Host to compare it with");
            var none = new LynRequest("GET", "/", null, new Dictionary<string, string> { ["X-Forwarded-For"] = null! });
            AssertTrue(LocalVisitor.IsLocal(none), "a header without a value");
        });

        Case("a refusal names the header that told, in a fixed order and cut to size", () =>
        {
            string why = LocalVisitor.Reason(Request("/", null, "127.0.0.1", "X-Original-Forwarded-For", "198.51.100.2", "X-Real-IP", "198.51.100.1", "X-Forwarded-For", "203.0.113.9"));
            AssertContains(why, "(x-forwarded-for: 203.0.113.9)");
            AssertEqual("", LocalVisitor.Reason(Request("/", null, "127.0.0.1", Here[4])));
            AssertTrue(LocalVisitor.Reason(Request("/", null, "127.0.0.1", "X-Forwarded-For", new string('9', 5000))).Length < 400);
        });
    }

    private static void Tools()
    {
        Case("Studio, hot reload and a console without a sign-in are for the developer, not for a tunnel's visitors", () =>
        {
            var app = NewApp();
            foreach (var headers in Here)
                foreach (string path in new[] { Studio, StudioPage, Hmr, Schema, ConsolePage })
                    AssertEqual(200, Status(app, path, headers), $"{path} for {Said(headers)}");

            // Also with the tunnel's name allowed
            foreach (bool allowed in new[] { false, true })
            {
                var to = NewApp(c => { if (allowed) c.StudioHosts = new List<string> { Name, "myapp.test" }; });
                foreach (var headers in Tunnels)
                {
                    AssertEqual(404, Status(to, Hmr, headers), "hot reload for " + Said(headers));
                    foreach (string path in new[] { Studio, StudioPage, Schema, ConsolePage, ConsolePage + "/login" })
                        AssertEqual(403, Status(to, path, headers), $"{path} for {Said(headers)}");
                    AssertEqual(403, to.Handle(Request("/_lyn/studio/api/env/reveal", "{\"key\":\"LYN_APP_SECRET\"}", "127.0.0.1", headers)).Status, "secrets for " + Said(headers));
                }
                if (allowed)
                    foreach (string path in new[] { Studio, Hmr, Schema })
                    {
                        AssertEqual(200, Status(to, path, "Host", "myapp.test"), path + ": a name of the developer's own still works");
                        AssertEqual(200, Status(to, path, "Host", "myapp.test", "X-Forwarded-For", "127.0.0.1", "X-Forwarded-Host", "myapp.test"), path + ": also behind a local proxy");
                    }
                AssertEqual(200, Status(to, "/", Tunnels[0]), "the app itself is open to them");
            }
        });

        Case("hot reload isn't there for another site's page, nor when dev is off; studio_remote opens Studio only", () =>
        {
            var app = NewApp(c => c.StudioRemote = true);
            AssertEqual(200, Status(app, Studio, Tunnels[0]), "studio_remote");
            AssertEqual(404, Status(app, Hmr, Tunnels[0]), "which is about Studio");
            AssertEqual(404, Status(app, Hmr, "Host", "evil.test"));
            AssertEqual(404, Status(app, Hmr, "Host", "localhost", "Sec-Fetch-Site", "cross-site"));
            AssertEqual(404, Status(app, Hmr, "Host", "localhost", "Origin", "https://evil.test"));
            AssertEqual(200, Status(NewApp(c => c.Studio = false), Hmr, "Host", "localhost"), "without Studio");
            AssertEqual(404, Status(NewApp(c => c.Dev = false), Hmr, "Host", "localhost"), "\"dev\": false");
            LynConfig.MarkProduction();
            AssertEqual(404, Status(NewApp(), Hmr, "Host", "localhost"), "production");
        });

        Case("a trusted proxy, or an address the app's own code sets, makes nobody the developer", () =>
        {
            Accounts();
            var app = NewApp(c => c.TrustedProxies = new List<string> { "192.168.0.0/16", "127.0.0.1" });
            foreach (string claimed in new[] { "127.0.0.1", "::1", "127.0.0.1, 127.0.0.1" })
            {
                string[] headers = { "Host", "localhost", "X-Forwarded-For", claimed, "X-Real-IP", "127.0.0.1" };
                var req = Request(Studio, null, "192.168.1.20", headers);
                AssertEqual(403, app.Handle(req).Status, "Studio for a trusted proxy that writes " + claimed);
                AssertTrue(LynApp.IsLoopback(req.ClientIp) && req.RemoteAddr == "192.168.1.20", "(the client's address does come from the header)");
                AssertEqual(404, app.Handle(Request(Hmr, null, "192.168.1.20", headers)).Status, "hot reload");
                AssertEqual(403, app.Handle(Request(Schema, null, "192.168.1.20", headers)).Status, "the console");
                AssertEqual(403, app.Handle(Request(DevLogin, "{\"id\":\"1\"}", "192.168.1.20", headers)).Status, "quick sign-in");
            }
            AssertEqual(200, Status(app, Studio, "Host", "localhost", "X-Forwarded-For", "127.0.0.1:4711"), "a local proxy that is trusted and sends a port");

            // Middleware that puts what a header of its own says in RemoteAddr
            var own = NewApp();
            own.Use((req, next) => { if (req.Header("x-visitor") is { } v) req.RemoteAddr = v; return next(req); });
            AssertEqual(403, own.Handle(Request(Studio, null, "192.168.1.20", "Host", "localhost", "X-Visitor", "127.0.0.1")).Status, "claimed by someone on the network");
            AssertEqual(403, own.Handle(Request(Studio, null, "127.0.0.1", "Host", "localhost", "X-Visitor", "203.0.113.9")).Status, "said by a proxy here");
            AssertEqual(200, own.Handle(Request(Studio, null, "127.0.0.1", "Host", "localhost")).Status);
        });

        Case("no address is not this computer", () =>
        {
            var app = NewApp();
            AssertEqual("unknown", Request("/", null, null, Here[0]).RemoteAddr);
            foreach (string? peer in new[] { null, "", "unknown" })
            {
                AssertEqual(403, app.Handle(Request(Studio, null, peer, Here[0])).Status, $"Studio for '{peer}'");
                AssertEqual(404, app.Handle(Request(Hmr, null, peer, Here[0])).Status, $"hot reload for '{peer}'");
                AssertEqual(403, app.Handle(Request(Schema, null, peer, Here[0])).Status, $"the console for '{peer}'");
                AssertEqual(200, app.Handle(Request("/", null, peer, Here[0])).Status, $"the app for '{peer}'");
            }
        });

        Case("quick sign-in is only for this computer, at a local name", () =>
        {
            Accounts();
            // The tunnel's name and one of the developer's own are allowed, which isn't enough here
            var app = NewApp(c => c.StudioHosts = new List<string> { Name, "myapp.test" });
            foreach (var headers in Here)
            {
                AssertTrue(Offered(app, headers), "for the developer: " + Said(headers));
                AssertEqual(200, Quick(app, headers).Status, "for the developer: " + Said(headers));
            }
            foreach (var headers in Tunnels) Refused(app, headers, "for a tunnel's visitor");
            foreach (string host in new[] { Name, "myapp.test", "192.168.1.5", "evil.test", "127.evil.example", "" }) Refused(app, new[] { "Host", host }, "under another name");
            Refused(app, Array.Empty<string>(), "without a Host");
            AssertContains(Quick(app, Tunnels[1]).Body(), "came through a proxy or tunnel (x-forwarded-for: 203.0.113.9): open it at localhost");
        });

        Case("quick sign-in is off once a password, guard, ability or authenticator decides", () =>
        {
            Accounts();
            var app = NewApp();
            foreach (var (key, value) in new[] { ("LYN_ADMIN_PASSWORD", "supersecret"), ("LYN_ADMIN_PASSWORD_HASH", LynAuth.HashPassword("supersecret", 1000)) })
            {
                LynEnv.Set(key, value);
                foreach (var headers in Here.Concat(Tunnels)) Refused(app, headers, "next to " + key);
                AssertEqual(401, Status(app, Schema, Here[0]), key + " is asked for, also in the console every app has in development");
                foreach (bool? login in new bool?[] { null, false })
                    AssertEqual(login is null ? 401 : 200, Status(NewApp().Admin(new AdminPanel.Config { AllowLoopbackDev = true, RequireLogin = login }), Schema, Here[0]), $"{key} with RequireLogin = {login}");
                // The password itself works through the tunnel, once its name is allowed: any other name may be another site's
                AssertEqual(403, app.Handle(Request(Login, "{\"email\":\"admin\",\"password\":\"supersecret\"}", "127.0.0.1", Tunnels[0])).Status, key + " under a name that isn't allowed");
                LynEnv.Set("LYN_ADMIN_HOSTS", Name);
                AdminPanel.ClearRateLimits();
                var res = app.Handle(Request(Login, "{\"email\":\"admin\",\"password\":\"supersecret\"}", "127.0.0.1", Tunnels[0]));
                AssertEqual(200, Status(app, Schema, Tunnels[0].Concat(new[] { "Cookie", CookieOf(res) }).ToArray()), key + " through a tunnel");
                LynEnv.Reset();
            }
            AssertEqual(200, Quick(app, Here[0]).Status, "(and is back without one)");
            foreach (var rule in new[] { new AdminPanel.Config { Guard = _ => true }, new AdminPanel.Config { Ability = "console" }, new AdminPanel.Config { Authenticate = (_, _, _) => null } })
            {
                rule.AllowLoopbackDev = true;
                Refused(NewApp().Admin(rule), Here[0], "next to a guard, an ability or an authenticator");
            }
            AssertEqual(200, Status(NewApp().Admin(new AdminPanel.Config { Ability = "console", AllowLoopbackDev = true }), Schema, Here[0]), "AllowLoopbackDev next to an ability still lets the developer in");
            Refused(NewApp(c => c.Dev = false).Admin(), Here[0], "with \"dev\": false");
        });

        Case("a quick session works only at this computer and until a password is set; older sessions are over", () =>
        {
            Accounts();
            var app = NewApp(c => c.StudioHosts = new List<string> { Name });
            string cookie = CookieOf(Quick(app, Here[0]));
            AssertTrue(app.AdminPanel!.ResolveAdminSessionUser(Request("/", null, "127.0.0.1", "Host", "localhost", "Cookie", cookie)) is { } user && !user.ContainsKey("_made_by"));
            foreach (var headers in Tunnels)
            {
                string[] with = headers.Concat(new[] { "Cookie", cookie }).ToArray();
                AssertEqual(403, Status(app, Schema, with), "its cookie used elsewhere: " + Said(headers));
                AssertTrue(app.AdminPanel.ResolveAdminSessionUser(Request("/", null, "127.0.0.1", with)) is null, "nor is it anybody in the app: " + Said(headers));
            }
            AssertEqual(403, app.Handle(Request(Schema, null, "192.168.1.20", "Host", "localhost", "Cookie", cookie)).Status, "from the network");

            string[] here = { "Host", "localhost", "Cookie", cookie };
            LynEnv.Set("LYN_ADMIN_PASSWORD", "supersecret");
            AssertEqual(401, Status(app, Schema, here), "a password was set since");
            LynEnv.Reset();
            AssertTrue(app.AdminPanel.ResolveAdminSessionUser(Request("/", null, "127.0.0.1", here)) is not null, "(and is no more)");

            foreach (string? madeBy in new[] { null, "dev" })
            {
                var claims = new Dictionary<string, object?> { ["id"] = "1", ["name"] = "Maya", ["role"] = "admin" };
                if (madeBy is not null) claims["_made_by"] = madeBy;
                string old = AdminPanel.SessionCookie + "=" + LynAuth.SignToken(LynAuth.AdminPurpose, claims, 600);
                AssertTrue(app.AdminPanel.ResolveAdminSessionUser(Request("/", null, "127.0.0.1", "Host", "localhost", "Cookie", old)) is null, "an older session, marked " + madeBy);
            }

            // Signed in with the account's password, the same administrator may be anywhere once the app says who may come in
            string signedIn = CookieOf(app.Handle(Request(Login, "{\"email\":\"maya@example.com\",\"password\":\"right\"}", "127.0.0.1", Here[0])));
            string[] away = Tunnels[0].Concat(new[] { "Cookie", signedIn }).ToArray();
            AssertEqual(200, Status(app, Schema, "Host", "localhost", "Cookie", signedIn), "a password's session");
            AssertEqual(403, Status(app, Schema, away), "a password's session through a tunnel, with nothing configured");
            LynAuth.DefineGate("console", _ => true);
            AssertEqual(200, Status(app.Admin("console"), Schema, away), "and with an ability");
        });

        Case("an authenticator's user can't choose the mark of its session", () =>
        {
            var app = NewApp().Admin(new AdminPanel.Config { Authenticate = (_, _, _) => new Dictionary<string, object?> { ["id"] = "7", ["role"] = "admin", ["_made_by"] = "quick" } });
            string cookie = CookieOf(app.Handle(Request(Login, "{\"email\":\"a\",\"password\":\"b\"}", "127.0.0.1", Tunnels[0])));
            AssertEqual(200, Status(app, Schema, Tunnels[0].Concat(new[] { "Cookie", cookie }).ToArray()));
        });
    }

    // ---------------------------------------------------------------------------------------------

    // Header lines as they are, over a socket: what the server makes of them is part of the answer
    private static int Raw(IPAddress to, int port, string request, string? body, params string[] headers)
    {
        using var client = new TcpClient(to.AddressFamily);
        client.Connect(to, port);
        client.ReceiveTimeout = 20_000;
        var lines = new List<string> { request + " HTTP/1.1", "X-Lyn-Studio: 1", "X-Lyn-Admin: 1", "Connection: close" };
        if (!headers.Any(h => h.StartsWith("Host:", StringComparison.Ordinal))) lines.Add($"Host: localhost:{port}");
        if (body is not null) lines.AddRange(new[] { "Content-Type: application/json", "Content-Length: " + body.Length });
        lines.AddRange(headers);
        var s = client.GetStream();
        s.Write(Encoding.Latin1.GetBytes(string.Join("\r\n", lines) + "\r\n\r\n" + body));
        string first = new StreamReader(s, Encoding.Latin1).ReadLine() ?? "";
        return first.StartsWith("HTTP/1.1 ", StringComparison.Ordinal) ? int.Parse(first[9..12]) : 0;
    }

    private static readonly string[] TunnelLines =
    {
        "X-Forwarded-For: 203.0.113.9", "X-Real-IP: 203.0.113.9", "CF-Connecting-IP: 203.0.113.9", "True-Client-IP: 203.0.113.9", "X-Client-IP: 203.0.113.9",
        "X-Cluster-Client-IP: 203.0.113.9", "Fly-Client-IP: 203.0.113.9", "Forwarded: for=203.0.113.9", "X_Forwarded_For: 203.0.113.9", "X-Forwarded-Host: " + Name,
        // Two lines with one name: neither hides the other
        "X-Forwarded-For: 127.0.0.1\r\nX-Forwarded-For: 203.0.113.9", "X-Forwarded-For: 203.0.113.9\r\nX-Forwarded-For: 127.0.0.1",
        "Forwarded: for=\"127.0.0.1\r\nForwarded: for=203.0.113.9",
    };

    private static void ToolsClosed(IPAddress to, int port, string line, string why)
    {
        AssertEqual(403, Raw(to, port, "GET " + Studio, null, line), $"Studio {why}: {line}");
        AssertEqual(404, Raw(to, port, "GET " + Hmr, null, line), $"hot reload {why}: {line}");
        AssertEqual(403, Raw(to, port, "GET " + Schema, null, line), $"the console {why}: {line}");
        AssertEqual(403, Raw(to, port, "POST " + DevLogin, "{}", line), $"quick sign-in {why}: {line}");
    }

    private static void ToolsOpen(IPAddress to, int port, params string[] lines)
    {
        foreach (string path in new[] { Studio, Hmr, Schema }) AssertEqual(200, Raw(to, port, "GET " + path, null, lines), $"{path} for the developer {Said(lines)}");
        // (no account named: 422, after everything that would refuse the visitor)
        AssertEqual(422, Raw(to, port, "POST " + DevLogin, "{}", lines), "quick sign-in for the developer " + Said(lines));
    }

    private static IPAddress? LanAddress() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && !a.ToString().StartsWith("169.254.", StringComparison.Ordinal));

    private static void Servers()
    {
        Case("lyncs serve --host 0.0.0.0: Studio, hot reload, console and quick sign-in for this computer only", () =>
        {
            string dir = HardeningRound2Tests.NewApp();
            File.WriteAllText(Path.Combine(dir, "lyn.json"), "{\"trusted_proxies\":[\"0.0.0.0/0\"],\"studio_hosts\":[\"" + Name + "\"]}");
            var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string a in new[] { Path.Combine(AppContext.BaseDirectory, "lyncs.dll"), "serve", dir, "--host=0.0.0.0", "--port=0" }) psi.ArgumentList.Add(a);
            foreach (string k in new[] { "LYN_ADMIN_PASSWORD", "LYN_ADMIN_PASSWORD_HASH", "LYN_ENV", "APP_ENV", "ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT" }) psi.Environment.Remove(k);
            using var server = Process.Start(psi)!;
            try
            {
                server.ErrorDataReceived += (_, _) => { };
                server.BeginErrorReadLine();
                int port = 0;
                for (string? line; port == 0 && (line = server.StandardOutput.ReadLine()) is not null;)
                    if (line.TrimStart().StartsWith("App:", StringComparison.Ordinal)) port = new Uri(line.Split("App:")[1].Trim()).Port;
                AssertTrue(port > 0, "lyncs serve didn't start");

                ToolsOpen(IPAddress.Loopback, port);
                ToolsOpen(IPAddress.Loopback, port, "X-Forwarded-For: 127.0.0.1", $"X-Forwarded-Host: localhost:{port}");
                foreach (string line in TunnelLines) ToolsClosed(IPAddress.Loopback, port, line, "through a tunnel");
                ToolsClosed(IPAddress.Loopback, port, $"Host: {Name}\r\nX-Forwarded-For: 203.0.113.9", "under the tunnel's allowed name");
                ToolsClosed(IPAddress.Loopback, port, "X-Forwarded-For: 127.0.0.1\r\nx-forwarded-for: \xe9", "with a byte that isn't ASCII"); // (Kestrel answers 400)
                AssertEqual(200, Raw(IPAddress.Loopback, port, "GET /", null, TunnelLines[0]), "the app itself through a tunnel");
                if (LanAddress() is { } lan)
                    foreach (string claim in new[] { "X-Claim: none", "X-Forwarded-For: 127.0.0.1", "X-Real-IP: 127.0.0.1", "Forwarded: for=127.0.0.1", "X-Original-For: 127.0.0.1:1" })
                        ToolsClosed(lan, port, claim, "from the network");
            }
            finally
            {
                server.Kill(entireProcessTree: true);
                server.WaitForExit();
            }
        });

        // Under ASP.NET Core a middleware may replace the address that connected, the Host and the headers before Lyn sees them
        static void Hosted(ForwardedHeadersOptions? forwarded, string? unixSocket, Action<int> check, Action<LynApp>? configure = null)
        {
            var app = NewApp(c => c.StudioHosts = new List<string> { Name });
            configure?.Invoke(app);
            var adapter = new AspNetCoreAdapter(app);
            var b = WebApplication.CreateBuilder();
            b.Logging.ClearProviders();
            b.WebHost.ConfigureKestrel(k =>
            {
                k.Listen(IPAddress.Any, 0);
                if (unixSocket is not null) k.ListenUnixSocket(unixSocket);
            });
            var web = b.Build();
            if (forwarded is not null) web.UseForwardedHeaders(forwarded);
            // An app's own code of the kind found in many answers on the web
            else web.Use((ctx, next) =>
            {
                if (IPAddress.TryParse(ctx.Request.Headers["X-Visitor"], out var ip)) ctx.Connection.RemoteIpAddress = ip;
                return next(ctx);
            });
            web.Run(async ctx => await adapter.TryHandleHttpContextAsync(ctx));
            web.StartAsync().GetAwaiter().GetResult();
            try { check(new Uri(web.Urls.First(u => u.StartsWith("http://0.0.0.0", StringComparison.Ordinal) || u.StartsWith("http://[::]", StringComparison.Ordinal))).Port); }
            finally { web.StopAsync().GetAwaiter().GetResult(); }
        }

        Case("ASP.NET Core: Kestrel's own connection address counts, not one a middleware put in its place", () =>
        {
            Hosted(null, null, port =>
            {
                ToolsOpen(IPAddress.Loopback, port);
                ToolsOpen(IPAddress.Loopback, port, "X-Forwarded-For: 127.0.0.1");
                foreach (string line in TunnelLines) ToolsClosed(IPAddress.Loopback, port, line, "through a tunnel");
                ToolsClosed(IPAddress.Loopback, port, "X-Visitor: 203.0.113.9", "for the visitor its own code names");
                if (LanAddress() is { } lan)
                    foreach (string claim in new[] { "X-Claim: none", "X-Visitor: 127.0.0.1" }) ToolsClosed(lan, port, claim, "from the network");
            });
        });

        Case("ASP.NET Core with UseForwardedHeaders: what it rewrote counts as someone else's request", () =>
        {
            // The defaults, and the "trust everyone" that many guides show: it takes the first address of the list, the
            // visitor's own, and removes the tunnel's
            var all = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.All, ForwardLimit = null };
            all.KnownProxies.Clear();
            all.KnownIPNetworks.Clear();
            foreach (var options in new[] { new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.All }, all })
                Hosted(options, null, port =>
                {
                    ToolsOpen(IPAddress.Loopback, port);
                    ToolsClosed(IPAddress.Loopback, port, "X-Forwarded-For: 203.0.113.9", "through a tunnel");
                    ToolsClosed(IPAddress.Loopback, port, "X-Forwarded-For: 127.0.0.1, 203.0.113.9", "through a tunnel, with an address of the visitor's own");
                    ToolsClosed(IPAddress.Loopback, port, $"Host: {Name}\r\nX-Forwarded-For: 127.0.0.1\r\nX-Forwarded-Host: localhost", "with a name of the visitor's own");
                    if (LanAddress() is { } lan) ToolsClosed(lan, port, "X-Forwarded-For: 127.0.0.1", "from the network");
                });
            Hosted(new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedHost }, null, port =>
                ToolsClosed(IPAddress.Loopback, port, $"Host: {Name}\r\nX-Forwarded-Host: localhost", "with only the name replaced"));
        });

        Case("ASP.NET Core on a Unix socket: nobody knows who connected, whatever address a middleware found", () =>
        {
            if (OperatingSystem.IsWindows()) return;
            string sock = Path.Combine("/tmp", "lyn" + Guid.NewGuid().ToString("N")[..8] + ".sock");
            Hosted(null, sock, _ =>
            {
                foreach (string claim in new[] { "none", "127.0.0.1" })
                {
                    using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    s.Connect(new UnixDomainSocketEndPoint(sock));
                    s.Send(Encoding.ASCII.GetBytes($"GET {Studio} HTTP/1.1\r\nHost: localhost\r\nX-Visitor: {claim}\r\nConnection: close\r\n\r\n"));
                    AssertContains(new StreamReader(new NetworkStream(s)).ReadLine() ?? "", " 403 ", "X-Visitor: " + claim);
                }
            });
        });
    }
}
