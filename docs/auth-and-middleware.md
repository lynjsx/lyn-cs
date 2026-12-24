# Auth, OAuth 2.0 PKCE, Validation & Middleware

**What You'll Learn:** How web authentication (`401`) and authorization (`403`) work, how to hash passwords securely with PBKDF2-HMAC-SHA256 (600,000 iterations), how to issue signed HttpOnly session cookies and revocable Bearer API tokens (and why each kind of token only works for its own purpose), how to wire OAuth 2.0 PKCE (`S256`) for GitHub/Google/Discord/Microsoft, how to validate untrusted inputs with `validate(...)`, how to protect pages, RPCs, and endpoints with attributes and global HTTP middleware, and how to run behind a reverse proxy with `trusted_proxies`.

---

## Plain-English Security Glossary

| Concept | Plain-English Meaning |
| --- | --- |
| **Authentication (HTTP `401`)** | Proving **who** the user is (email + password, session cookie, Bearer token, or OAuth login). |
| **Authorization (HTTP `403`)** | Checking **what** that signed-in user is allowed to do (a Gate or Granular RBAC Permission). |
| **Password Hashing (PBKDF2)** | One-way mathematical scrambling with a random salt and 600,000 iterations so even if a database leaks, raw passwords cannot be recovered. |
| **HMAC-Signed Session** | A JSON cookie signed with your secret key (`LYN_APP_SECRET`). Users can't edit `role: "admin"` without invalidating the signature. |
| **CSRF (Cross-Site Request Forgery)** | An attack where another website tricks a logged-in user's browser into posting to your app. Stopped by `SameSite=Lax` cookies, `Sec-Fetch-Site`/`Origin` checks, and custom headers (`X-Lyn-Rpc: 1`). |
| **OAuth 2.0 PKCE (`S256`)** | Modern "Sign in with GitHub / Google" flow that binds the redirect code to a cryptographic random verifier so stolen redirect codes cannot be redeemed. |
| **Rate Limiting (HTTP `429`)** | Capping how many requests one IP can make in a time window to stop brute-force password guessing and API abuse. |

---

## 1. Passwords, Sessions & Revocable Bearer Tokens (`LynAuth`)

Every cryptographic primitive in `Lyn.Auth.LynAuth` uses .NET's built-in `System.Security.Cryptography` with zero external NuGet dependencies:

```csharp
using Lyn.Auth;
using Lyn.Env;

// 1. Configure a strong secret of at least 32 bytes (or set LYN_APP_SECRET in .env)
LynAuth.SetSecret(LynEnv.Get("LYN_APP_SECRET"));

// 2. Password hashing: PBKDF2-HMAC-SHA256 (600,000 iterations by default, constant-time verify)
string hash = LynAuth.HashPassword("correct-horse-battery-staple");
bool valid = LynAuth.VerifyPassword("correct-horse-battery-staple", hash);
bool shouldUpgrade = LynAuth.NeedsRehash(hash); // true if stored iterations < 600,000

// 3. Expiring HMAC-SHA256 session cookies (default TTL: 8 hours = 28,800s)
string sessionToken = LynAuth.EncodeSession(
    new Dictionary<string, object?> { ["id"] = 1, ["email"] = "ada@example.com", ["role"] = "admin" },
    ttlSeconds: 8 * 3600
);
Dictionary<string, object?>? claims = LynAuth.DecodeSession(sessionToken); // null if tampered or expired

// 4. Revocable Bearer API tokens (default TTL: 24 hours)
LynAuth.SetTokenRevocations(new FileTokenRevocations("storage/revoked-tokens.json"));
string apiToken = LynAuth.IssueToken(
    new Dictionary<string, object?> { ["sub"] = "42", ["role"] = "member" },
    ttlSeconds: 24 * 3600
);
var tokenClaims = LynAuth.VerifyToken(apiToken); // valid dictionary
LynAuth.RevokeToken(apiToken);                   // saves the token's random id to storage/revoked-tokens.json
var afterRevoke = LynAuth.VerifyToken(apiToken); // null immediately!

// Tokens only work for the purpose they were made for:
LynAuth.DecodeSession(apiToken);      // null: an API token is not a session
LynAuth.VerifyToken(sessionToken);    // null: a session is not an API token

// 5. Constant-time CSRF tokens
string csrf = LynAuth.GenerateCsrfToken();
bool csrfOk = LynAuth.VerifyCsrfToken(csrf, providedToken);
```

> **Production Secret Guard:**
> In development, if `LYN_APP_SECRET` is unset, `LynAuth` generates a temporary random key per process (with a warning to stderr). In **production** (`LYN_ENV=production` or `lyncs serve --prod`), calling `LynAuth.Secret()` without `LYN_APP_SECRET`, **or with one shorter than 32 bytes**, throws `InvalidOperationException` rather than ever signing cookies with a weak or default key. (A short key can be guessed offline from any token you hand out.) Generate one with `openssl rand -hex 32`.

### Token Purposes: Sessions, API Tokens & Admin Are Kept Apart

Every token Lyn signs records **what it is for** (its *purpose*), when it expires, and a random id used for revocation. A token made for one purpose is refused everywhere else:

| Purpose | Made by | Checked by |
| --- | --- | --- |
| `session` | `LynAuth.EncodeSession(...)` | `LynAuth.DecodeSession(...)`, `LynApp.SessionMiddleware(...)` |
| `api` | `LynAuth.IssueToken(...)` | `LynAuth.VerifyToken(token)`, `LynApp.BearerTokenMiddleware()` |
| `admin` | Lyn Admin's login | The `lyn_admin_session` cookie check |
| anything you choose | `LynAuth.SignToken(purpose, claims, ttlSeconds)` | `LynAuth.VerifyToken(purpose, token)` |

Why it matters: without purposes, a revoked API token could still be pasted into the session cookie, or a normal user's session into the Admin cookie. Now each one only opens its own door.

Use your own purpose for one-off links such as password resets or email confirmation:

```csharp
// Make a 30-minute password-reset token
string resetToken = LynAuth.SignToken("password-reset",
    new Dictionary<string, object?> { ["user_id"] = 42 }, ttlSeconds: 30 * 60);

// Later, on the reset page
var claims = LynAuth.VerifyToken("password-reset", resetToken); // null if expired, revoked, tampered, or another purpose
if (claims is not null) {
    LynAuth.RevokeToken(resetToken); // single use
    // ... let user claims["user_id"] choose a new password
}
```

```csharp
string t = LynAuth.SignToken("invite", claims, 600, audience: "billing");      // for one app or service
var c = LynAuth.VerifyToken("invite", t, audience: "billing",
                            leewaySeconds: LynAuth.ClockLeeway);              // 30 s for servers whose clocks differ
```

A token with an audience is accepted only when you ask for that audience (and one without, only when you ask for none); `IssueToken(claims, ttl, audience: "mobile")` does the same for API tokens.

- `LynAuth.RevokeToken(token)` works for every kind (session, API, Admin, your own) until the token would have expired anyway.
- `LynAuth.RevokeUserTokens(userId)` ends every token issued to a user so far, on every device. Call it after a password change or when an account is disabled. With a custom `ITokenRevocations` store, implement `IUserTokenRevocations` too: otherwise only the current process knows about it.
- Several processes can share one `FileTokenRevocations` file. If it can't be read or is damaged, tokens are refused, not accepted.
- `FileTokenRevocations` creates its folder and file readable by your app's user only (`0700` / `0600` on Linux/macOS).
- The returned claims never contain Lyn's own bookkeeping keys (`_aud`, `_jti`, `_exp`), and if you pass those keys in yourself they are dropped, so nobody can choose their own purpose or expiry.

> **Upgrading from an older build:** tokens signed before `v0.1.0` have no purpose and are refused, so **every user signs in again** once, API tokens must be re-issued, and Admin users sign in again. See [Upgrading to v0.1.0](limits.md#9-upgrading-to-v010-security-hardening).

---

## 2. Complete Login Flow: Users, Session Cookie & Gates

### Startup Setup (`Program.cs` or Startup Hook)

Startup code (session middleware, users, gates, `LiveHub.Allow`, storage disks, `LynDb.Connect`) runs in one of two places:

- **Under `lyncs serve`**: put it in a class `LynStartup` in your project's `app/` folder, with a `public static void Configure(LynApp app)`. `lyncs serve` compiles `app/**/*.cs` with your `.lyncs` files and calls `Configure` once, before the first request (it prints `Startup: Configure(app) ran`). To use another class, name it in `lyn.json`: `"bootstrap": "app/MyStartup.cs"`. Hot reload keeps what it set up: restart `serve` after changing it. Studio and hot reload keep working.
- **In your own host** (`Program.cs` with `LynApp.FromDir(...)` and `DevServer`, or [ASP.NET Core](aspnetcore.md)): write the same lines after creating the app, or call `app.RunStartup()` to run the `LynStartup` class.

```csharp
// app/LynStartup.cs: run by `lyncs serve` (tested in tests/Lyn.Cs.Tests/DocChallengeTests.cs)
using System.Collections.Generic;
using Lyn.Auth;
using Lyn.Http;

public static class LynStartup
{
    public static void Configure(LynApp app)
    {
        app.Use(LynApp.SessionMiddleware("lyn_session"));
        app.Use(LynApp.BearerTokenMiddleware());
        LynAuth.RegisterUsers(new[] {
            new Dictionary<string, object?> {
                ["id"] = 1, ["name"] = "Ada Lovelace", ["email"] = "ada@example.com",
                ["password_hash"] = LynAuth.HashPassword("secret123"), ["role"] = "admin"
            }
        });
    }
}
```

Register session and Bearer token middleware on `LynApp` so every incoming request automatically populates `req.User`. In a `Program.cs` of your own:

```csharp
using Lyn.Auth;
using Lyn.Http;

var app = LynApp.FromDir(Directory.GetCurrentDirectory());

// Decode signed session cookie ("lyn_session") and Authorization: Bearer <token> automatically
app.Use(LynApp.SessionMiddleware("lyn_session"));
app.Use(LynApp.BearerTokenMiddleware());

// Configure users table lookup (defaults: table "users", id "id", password "password")
LynAuth.Configure(table: "users", idCol: "id", pwCol: "password_hash", loginRedirect: "/login");

// Or register in-memory accounts for quick prototypes and demos:
LynAuth.RegisterUsers(new[] {
    new Dictionary<string, object?> {
        ["id"] = 1,
        ["name"] = "Ada Lovelace",
        ["email"] = "ada@example.com",
        ["password_hash"] = LynAuth.HashPassword("secret123"),
        ["role"] = "admin"
    }
});

// Define custom authorization gates (LynAuth.Can checks Gates first, then falls back to Granular RBAC Permissions)
LynAuth.DefineGate("admin", u =>
    u is Dictionary<string, object?> d && d.GetValueOrDefault("role")?.ToString() == "admin");

LynAuth.DefineGate("billing.refund", u =>
    u is Dictionary<string, object?> d && d.GetValueOrDefault("role")?.ToString() is "admin" or "finance");
```

### Login & Logout Endpoints + Interactive Login Page

```csharp
// ui/api/auth.lyncs

[Route("/api/login", "POST")]
[RateLimit(Max = 10, Per = 60)]
public LynResponse apiLogin(string email, string password, LynRequest req) {
    validate(
        dict("email", trim(email), "password", password),
        stringMap("email", "required|email", "password", "required|min:6")
    );

    var user = LynAuth.Attempt(lower(trim(email)), password, identifierCol: "email");
    if (user is null) throw new LynErrors.HttpError("Invalid email or password", 401);

    string cookieVal = LynAuth.EncodeSession(user, ttlSeconds: 8 * 3600);
    // HttpOnly + SameSite=Lax, and Secure in production or when the request came over HTTPS
    return LynResponse.Json(dict("ok", true, "user", user))
        .WithSessionCookie("lyn_session", cookieVal, 8 * 3600, req);
}

[Route("/api/logout", "POST")]
public LynResponse apiLogout(LynRequest req) {
    LynAuth.RevokeToken(req.Cookie("lyn_session")); // a copied cookie stops working too
    LynAuth.Logout();
    return LynResponse.Json(dict("ok", true))
        .WithSessionCookie("lyn_session", "", 0, req);
}
```

Adding a `LynRequest req` parameter gives an endpoint the current request; it is filled in by Lyn, not by the client. `LynAuth.Attempt(...)` takes the same time whether or not the email exists (so attackers can't use timing to find accounts), and when a user signs in with a password hashed at an older, weaker cost it quietly stores a fresh hash.

```csharp
// ui/pages/login.lyncs

public LynNode LoginPage(string next = "/") {
    Page.title("Sign In");
    string safeNext = Page.SanitizeLocalPath(next, "/");
    var loginCall = call("/api/login", dict("method", "POST", "lazy", true));
    string email = state("");
    string password = state("");

    return (
        <section class="card" style="max-width:420px;margin:2rem auto">
            <h1>Sign In</h1>
            <form onSubmit={e => {
                e.preventDefault();
                loginCall.run(dict("email", email, "password", password));
            }}>
                <input
                    type="email"
                    value={email}
                    placeholder="ada@example.com"
                    onInput={e => { email = e.target.value; }}
                />
                <input
                    type="password"
                    value={password}
                    placeholder="Password"
                    onInput={e => { password = e.target.value; }}
                />
                <button type="submit" disabled={loginCall.loading}>
                    {loginCall.loading ? "Signing in..." : "Sign In"}
                </button>
            </form>
            {loginCall.error != null ? <p style="color:#dc2626">{loginCall.error}</p> : null}
            {loginCall.data != null ? (
                <p>Signed in! <a href={safeNext} data-lyn-no-spa>Continue</a></p>
            ) : null}
        </section>
    );
}
```

Guests who visit an `[Auth]` page are redirected to `/login?next=<encoded-url>` when the app has a page `/login`. `"login_path"` in `lyn.json` names another address; `""` answers `401` instead.

---

## 3. OAuth 2.0 with PKCE (`S256`)

`LynAuth` includes zero-dependency PKCE (`S256`) generation and pre-configured OAuth 2.0 providers for **GitHub**, **Google**, **Discord**, and **Microsoft** (plus custom `new LynAuth.OAuthProvider(...)`):

```csharp
using Lyn.Auth;
using Lyn.Env;

var github = LynAuth.GitHub(
    clientId: LynEnv.Require("GITHUB_CLIENT_ID"),
    clientSecret: LynEnv.Require("GITHUB_CLIENT_SECRET"),
    redirectUri: "https://app.example.com/auth/github/callback"
);

// Also built-in:
// var google    = LynAuth.Google(clientId, clientSecret, redirectUri);
// var discord   = LynAuth.Discord(clientId, clientSecret, redirectUri);
// var microsoft = LynAuth.Microsoft(clientId, clientSecret, redirectUri, tenant: "common");

var pkce = LynAuth.GeneratePkce();      // 32-byte random Verifier + SHA-256 base64url Challenge ("S256")
string state = LynAuth.GenerateCsrfToken();

// Save state + pkce.Verifier in an HttpOnly cookie (or LynCache) before redirecting:
string authorizeUrl = LynAuth.OAuthAuthorizeUrl(github, state, pkce);
```

Or let Lyn keep the state and verifier in a signed cookie and finish the login:

```csharp
private static readonly LynAuth.OAuthProvider github = LynAuth.GitHub(
    LynEnv.Require("GITHUB_CLIENT_ID"), LynEnv.Require("GITHUB_CLIENT_SECRET"), "https://app.example.com/auth/github/callback");

[Route("/auth/github")]
public LynResponse githubLogin(LynRequest req) => LynAuth.OAuthRedirect(github);

[Route("/auth/github/callback")]
public LynResponse githubCallback(LynRequest req) {
    LynAuth.OAuthUser u = LynAuth.OAuthCallback(github, req);   // state checked, code + PKCE exchanged, profile fetched
    // u.Provider, u.Id, u.Email (verified or null), u.UnverifiedEmail, u.Name, u.Avatar, u.AccessToken, u.RefreshToken
    return LynResponse.Redirect("/")
        .WithSessionCookie("lyn_session", LynAuth.EncodeSession(dict("sub", u.Provider + ":" + u.Id)), 8 * 3600, req);
}
```

The state cookie works once; a wrong state, a provider error or a failed request throws `InvalidOperationException`. Find accounts by `(Provider, Id)`, never by `UnverifiedEmail`.

---

## 4. Declarative Attributes (`[Auth]`, `[Permission]`, `[RateLimit]`, `[Middleware]`)

Place C# attributes directly above any page component, server RPC, or `[Route]` endpoint in `.lyncs`:

```csharp
// ui/api/billing.lyncs

[Route("/api/invoices/export", "POST")]
[Auth("billing.export")]
[Permission("invoices.export", Label = "Export Invoices", Group = "Billing")]
[RateLimit(Max = 30, Per = 60)]
[Middleware(typeof(AuditMiddleware))]
public Dict exportInvoices(string month = "2026-12") {
    return dict("ok", true, "month", month);
}
```

| Attribute | Enforcement | Failure HTTP Status |
| --- | --- | --- |
| `[Auth]` | Requires any authenticated user (`req.User != null`) | `401 Unauthorized` (or `302` to `/login` or `login_path` on pages) |
| `[Auth("ability")]` | Requires authenticated user AND `LynAuth.Can("ability", user)` | `401` if guest; `403 Forbidden` if denied |
| `[Permission("key", ...)]` | Enforces `Permissions.Allowed("key", user)` AND registers the key in `/_lyn/admin` RBAC catalog | `401` if guest; `403` if denied (or renders `Fallback` on components) |
| `[RateLimit(Max = 60, Per = 60)]` | Sliding per-client-IP window (`Max` requests per `Per` seconds; positional `[RateLimit(60, 60)]` also works). Works on pages, RPCs and endpoints. Behind a proxy, set [`trusted_proxies`](#behind-a-proxy-trusted_proxies--the-real-client-ip) or every user shares the proxy's IP. IPv6 clients are counted by `/64` network. With a `FileStore` or `RedisStore` in `LynCache`, calls also count together across processes | `429 Too Many Requests` |
| `[Middleware(typeof(MyMw))]` | Runs the target inside a custom `ILynMiddleware` class (with a public constructor without parameters), after the checks above. Also when the Admin Console calls it | Whatever the middleware returns |

Where guards apply:

- On a **layout**, `[Auth]`, `[Permission]`, `[RateLimit]` and `[Middleware]` cover every page inside it. Keep the login page outside a layout with `[Auth]`.
- On a **component inside a page**, `[Auth]` and `[Permission]` are checked when it renders: a visitor without access gets nothing in its place. `[RateLimit]` and `[Middleware]` would do nothing there, so they are a compile error.
- Guards check **calls from outside** (browser, HTTP, Admin Console). When your own C# calls a guarded function, for example a page while it renders, the guard doesn't run: guard the page too.
- A guard that can't work is a **compile error**: a misspelled name next to another Lyn attribute, an unknown option, an unreadable limit, or no function below it.

---

## 5. Structured Input Validation (`Validator.Validate` / `validate()`)

`validate(data, rules)` (shortcut for `Validator.Validate`) validates every declared field, **returns only the validated keys**, and throws `LynErrors.ValidationError` (HTTP `422`) containing a field-to-message dictionary on any failure.

```csharp
var clean = validate(
    dict(
        "email", trim(email),
        "age", age,
        "role", role,
        "website", website,
        "password", password,
        "password_confirmation", confirmPassword
    ),
    stringMap(
        "email", "required|email",
        "age", "required|int|min:18|max:120",
        "role", "required|in:member,editor,admin",
        "website", "nullable|url",
        "password", "required|string|min:10|confirmed"
    )
);
```

### All 15 Built-In Validation Rules

Combine multiple rules in a single string separated by pipe characters (for example `"required|string|min:2|max:80"`). A misspelt rule name (`"requird"`), `min`/`max` without a number (`"min:abc"`), or `regex` without a pattern throws `ArgumentException` the first time it runs: that is a bug in your code, not bad user input, so Lyn fails loudly instead of letting the value through.

| Rule | Validates |
| --- | --- |
| `required` | Value is not `null` and not empty/whitespace |
| `nullable` | Allows `null` or whitespace to skip remaining rules for that field |
| `string` | Value is a `string` |
| `int` or `integer` | Whole integer value or integer string |
| `numeric`, `number`, `float`, or `double` | Any finite numeric value or numeric string (`"NaN"` and `"Infinity"` are not numbers) |
| `bool` or `boolean` | Boolean or `"true"`, `"false"`, `"1"`, `"0"` |
| `array` or `list` | Value implements `IList` |
| `email` | Standard email syntax (`local@domain.tld`) |
| `url` | Valid absolute `http://` or `https://` URL |
| `min:N` | With a number rule (`int`, `integer`, `numeric`, `number`, `float`, `double`) in the same field: the number is `>= N`. Otherwise: string length, collection count, or a plain number `>= N` |
| `max:N` | With a number rule in the same field: the number is `<= N`. Otherwise: string length, collection count, or a plain number `<= N` |
| `in:a,b,c` | Value matches one of the comma-separated options |
| `not_in:a,b` | Value does **not** match any listed option |
| `regex:PATTERN` | Matches regular expression `PATTERN` |
| `confirmed` | Matches sibling field `<fieldName>_confirmation` |

**Numbers vs. text length.** Form fields usually arrive as strings, so the number rule decides what `min`/`max` mean:

```csharp
validate(dict("year", "2026"), stringMap("year", "required|int|min:1450|max:2100")); // OK: 1450 <= 2026 <= 2100
validate(dict("year", "1200"), stringMap("year", "required|int|min:1450"));          // 422: "The year must be at least 1450."
validate(dict("code", "2026"), stringMap("code", "required|string|min:4|max:4"));    // OK: exactly 4 characters
```

---

## 6. Global HTTP Middleware (`app.Use(...)`)

Middleware wraps the entire `LynApp.Handle(req)` pipeline in registration order (first added runs outermost):

```csharp
using Lyn.Http;

// 1. Security headers (X-Content-Type-Options, X-Frame-Options, Referrer-Policy, Permissions-Policy, optional CSP & HSTS;
//    HSTS is only sent on HTTPS requests)
app.Use(new SecurityHeadersMiddleware {
    FrameOptions = "DENY",
    ContentSecurityPolicy = "default-src 'self'",
    StrictTransportSecurity = "max-age=31536000; includeSubDomains"
});

// 2. CORS for cross-origin mobile or external SPA clients (handles OPTIONS 204 preflight automatically)
app.Use(new CorsMiddleware("https://app.example.com", "https://staging.example.com") {
    AllowCredentials = true,
    MaxAgeSeconds = 600
});

// 3. Built-in session & Bearer token resolvers
app.Use(LynApp.SessionMiddleware("lyn_session"));
app.Use(LynApp.BearerTokenMiddleware());

// 4. Custom inline synchronous middleware (`delegate LynResponse LynMiddleware(LynRequest req, Func<LynRequest, LynResponse> next)`)
app.Use((req, next) => {
    var res = next(req);
    return res.WithHeader("X-Request-Id", Guid.NewGuid().ToString("N")[..12]);
});
```

Or implement `ILynMiddleware` as a reusable class:

```csharp
public sealed class TimingMiddleware : ILynMiddleware {
    public LynResponse Handle(LynRequest req, Func<LynRequest, LynResponse> next) {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var res = next(req);
        sw.Stop();
        return res.WithHeader("X-Elapsed-Ms", sw.ElapsedMilliseconds.ToString());
    }
}
// Register: app.Use(new TimingMiddleware());
```

Even without any middleware, every `LynApp` response gets `X-Content-Type-Options: nosniff`, `X-Frame-Options: SAMEORIGIN`, `Referrer-Policy: strict-origin-when-cross-origin` and `Cross-Origin-Opener-Policy: same-origin`. To also send HSTS (tell browsers to always use HTTPS for your site), set `"hsts": true` in `lyn.json` (one year) or a number of seconds. It is only sent on HTTPS requests, so it never gets in the way of plain-HTTP local development.

> **CORS and dev tools:** `Access-Control-*` headers added by `CorsMiddleware` are removed from `/_lyn/studio` and `/_lyn/admin` responses, so opening up your API to another site never opens up Studio or Admin.

---

## Behind a Proxy: `trusted_proxies` & the Real Client IP

In production your app often sits behind Nginx, Caddy or a cloud load balancer. Then every request *looks* like it comes from the proxy, and the proxy passes the real details in headers:

- `X-Forwarded-For: 203.0.113.7` — the visitor's IP address
- `X-Forwarded-Proto: https` — the visitor used HTTPS
- `X-Forwarded-Host: shop.example.com` — the host name the visitor typed

Anyone can send those headers, so Lyn **ignores them unless the request comes from a proxy you listed**:

```json
{
  "trusted_proxies": ["127.0.0.1", "10.0.0.0/8", "fd00::/8"]
}
```

(or `LYN_TRUSTED_PROXIES=127.0.0.1,10.0.0.0/8` in the environment). Entries are IP addresses or CIDR ranges, IPv4 or IPv6; host names are not looked up.

With a trusted proxy in front:

| Property | Meaning |
| --- | --- |
| `req.ClientIp` | The visitor's IP, read from `X-Forwarded-For` right to left, skipping your own trusted proxies (or `X-Real-IP` if there is no `X-Forwarded-For`). `[RateLimit]` and the Admin login limit use this |
| `req.IsHttps` | `true` when the proxy says `X-Forwarded-Proto: https` (or ASP.NET Core saw HTTPS directly). Decides `Secure` cookies and HSTS |
| `req.RemoteAddr` | Always the machine that actually connected (the proxy). `trusted_proxies` doesn't decide [who may open Studio](studio-lsp-testing.md#who-counts-as-this-computer) |

> **If you skip this step** behind a proxy: all visitors share the proxy's IP, so one busy user can use up everyone's `[RateLimit]`, and Lyn doesn't know the site is on HTTPS. Never list a range that ordinary visitors can connect from.

---

## What Reaches the Browser (Security)

- Responses without a `Cache-Control` of their own get `private, no-cache`, so a CDN or proxy doesn't keep one visitor's page for the next. Set the header yourself on answers that may be shared.
- Who is signed in, and permissions given with `Permissions.Grant(...)`, belong to the request that set them and don't reach the next one. For permissions that always apply, use `Permissions.ResolveUsing(...)` or roles.
- Password hashes (`password`, `password_hash`, `LynAuth.PasswordColumn`, any `*_hash` or `*_secret` column) and other credentials (`remember_token`, `reset_token`, `password_reset_token`, `api_token`, `api_key`, `password_salt`, recovery codes) are stripped automatically by `LynAuth.Attempt(...)` and `LynAuth.StripPassword(...)` before encoding sessions or returning account lists.
- Session cookies set with `WithSessionCookie(...)` use `HttpOnly` (inaccessible to browser `document.cookie` JS), `SameSite=Lax` (blocks cross-site cookie posts), and `Secure` in production or on HTTPS (`LynResponse.SecureCookieFor(req)` tells you which).
- Never trust client-hidden UI alone: hiding a button with `permission="invoices.refund"` improves UX, while `[Auth]` / `[Permission]` on the server function guarantees security even against direct `curl` calls.

---

## Common Mistakes & Troubleshooting

**All my users were signed out after upgrading Lyn**
Expected once after moving to `v0.1.0`: tokens from older builds carry no purpose and are refused. Users sign in again; re-issue Bearer tokens with `LynAuth.IssueToken(...)`.

**A Bearer token works with `VerifyToken` but not as the `lyn_session` cookie (or the other way round)**
That's the purpose check doing its job. Make session cookies with `EncodeSession`, API tokens with `IssueToken`, and your own tokens with `SignToken(purpose, ...)` / `VerifyToken(purpose, ...)` using the same purpose string.

**`ArgumentException: Unknown validation rule: 'requird'`**
Fix the typo in your rule string. Every rule name and `min`/`max` argument is checked, so a mistake can't silently let bad input through.

**`[RateLimit]` blocks everyone at once in production**
Your app is behind a proxy and every request seems to come from the proxy's IP. Add the proxy to `"trusted_proxies"` (see [Behind a Proxy](#behind-a-proxy-trusted_proxies--the-real-client-ip)).

**`[RateLimit] has no option '...'`**
The options are `Max` and `Per` (in seconds): write `[RateLimit(Max = 30, Per = 60)]` or `[RateLimit(30, 60)]`.

**`app.Use(async (req, next) => ...)` fails to compile**
`LynMiddleware` is synchronous (`LynResponse Handle(LynRequest req, Func<LynRequest, LynResponse> next)`). Remove `async`/`await` and call `var res = next(req);`.

**`new CorsMiddleware(allowedOrigins: ..., allowCredentials: true)` fails to compile**
`CorsMiddleware` takes `params string[] origins` in the constructor and configures `AllowCredentials` via object initializer: `new CorsMiddleware("https://app.example.com") { AllowCredentials = true }`.

**`validate(dict(...), dict(...))` gives a C# type error**
Pass `stringMap(...)` (which returns `Dictionary<string, string>`) as the second argument instead of `dict(...)`.

**`AllowCredentials = true` with wildcard `"*"` emits no `Access-Control-Allow-Origin` header**
By browser security specification, credentialed CORS requests cannot use `*`. Pass explicit origin URLs (`"https://app.example.com"`) whenever `AllowCredentials = true`.

---

## Practice Exercise (Try It Yourself)

1. Add a `POST /api/register` endpoint validating `name` (`required|min:2`), `email` (`required|email`), and `password` (`required|min:8|confirmed`), hashing the password with `LynAuth.HashPassword(...)`, and storing the user in SQLite.
2. Add `[RateLimit(Max = 5, Per = 60)]` to `/api/register` and write a `LynAppTester` test proving the 6th call returns HTTP `429`.

---

## Next Steps

- [Admin Console (`/_lyn/admin`) & Granular RBAC](admin.md) — manage Roles, User Groups, and Permission Objects visually.
- [JSON & Multipart Endpoints](endpoints.md) — combine `[Auth]` and `validate()` with custom REST endpoints.
- [Lyn Studio, Hot Reload, LSP 3.17 & Testing](studio-lsp-testing.md) — test auth flows with `LynAppTester.ActingAs(...)`.
