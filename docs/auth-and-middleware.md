# Auth, OAuth 2.0 PKCE, Validation & Middleware

**What You'll Learn:** How web authentication (`401`) and authorization (`403`) work, how to hash passwords securely with PBKDF2-HMAC-SHA256 (600,000 iterations), how to issue signed HttpOnly session cookies and revocable Bearer API tokens, how to wire OAuth 2.0 PKCE (`S256`) for GitHub/Google/Discord/Microsoft, how to validate untrusted inputs with `validate(...)`, and how to protect pages, RPCs, and endpoints with attributes and global HTTP middleware.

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

// 1. Configure a strong 32+ byte secret (or set LYN_APP_SECRET in .env)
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

// 4. Revocable Bearer API tokens (adds random 12-byte jti claim; default TTL: 24 hours)
LynAuth.SetTokenRevocations(new FileTokenRevocations("storage/revoked-tokens.json"));
string apiToken = LynAuth.IssueToken(
    new Dictionary<string, object?> { ["sub"] = "42", ["role"] = "member" },
    ttlSeconds: 24 * 3600
);
var tokenClaims = LynAuth.VerifyToken(apiToken); // valid dictionary
LynAuth.RevokeToken(apiToken);                   // persists jti to storage/revoked-tokens.json
var afterRevoke = LynAuth.VerifyToken(apiToken); // null immediately!

// 5. Constant-time CSRF tokens
string csrf = LynAuth.GenerateCsrfToken();
bool csrfOk = LynAuth.VerifyCsrfToken(csrf, providedToken);
```

> **Production Secret Guard:**
> In development, if `LYN_APP_SECRET` is unset, `LynAuth` generates a temporary random key per process (with a warning to stderr). In **production** (`LYN_ENV=production` or `lyncs serve --prod`), calling `LynAuth.Secret()` without `LYN_APP_SECRET` throws `InvalidOperationException` rather than ever signing cookies with a weak or default key.

---

## 2. Complete Login Flow: Users, Session Cookie & Gates

### Startup Setup (`Program.cs` or Startup Hook)

Register session and Bearer token middleware on `LynApp` so every incoming request automatically populates `req.User`:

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
public LynResponse apiLogin(string email, string password) {
    validate(
        dict("email", trim(email), "password", password),
        stringMap("email", "required|email", "password", "required|min:6")
    );

    var user = LynAuth.Attempt(lower(trim(email)), password, identifierCol: "email");
    if (user is null) throw new LynErrors.HttpError("Invalid email or password", 401);

    string cookieVal = LynAuth.EncodeSession(user, ttlSeconds: 8 * 3600);
    return LynResponse.Json(dict("ok", true, "user", user))
        .WithCookie(
            "lyn_session",
            cookieVal,
            maxAgeSeconds: 8 * 3600,
            path: "/",
            httpOnly: true,
            secure: LynConfig.IsProductionEnv(),
            sameSite: "Lax"
        );
}

[Route("/api/logout", "POST")]
public LynResponse apiLogout() {
    LynAuth.Logout();
    return LynResponse.Json(dict("ok", true))
        .WithCookie("lyn_session", "", maxAgeSeconds: 0, path: "/", httpOnly: true, sameSite: "Lax");
}
```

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

Set `"login_path": "/login"` in `lyn.json` so unauthenticated guests visiting any `[Auth]` page are automatically redirected to `/login?next=<encoded-url>`.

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

When the provider redirects back to `/auth/github/callback?code=...&state=...`, verify `state` with `LynAuth.VerifyCsrfToken(...)`, then exchange `code` + `pkce.Verifier` at `provider.TokenUrl` using .NET's built-in `HttpClient`.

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
| `[Auth]` | Requires any authenticated user (`req.User != null`) | `401 Unauthorized` (or `302` to `login_path` on pages) |
| `[Auth("ability")]` | Requires authenticated user AND `LynAuth.Can("ability", user)` | `401` if guest; `403 Forbidden` if denied |
| `[Permission("key", ...)]` | Enforces `Permissions.Allowed("key", user)` AND registers the key in `/_lyn/admin` RBAC catalog | `401` if guest; `403` if denied (or renders `Fallback` on components) |
| `[RateLimit(Max = 60, Per = 60)]` | Sliding per-IP window (`Max` requests per `Per` seconds; positional `[RateLimit(60, 60)]` also works) | `429 Too Many Requests` |
| `[Middleware(typeof(MyMw))]` | Attaches a custom `ILynMiddleware` class | Whatever the middleware returns |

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

Combine multiple rules in a single string separated by pipe characters (for example `"required|string|min:2|max:80"`):

| Rule | Validates |
| --- | --- |
| `required` | Value is not `null` and not empty/whitespace |
| `nullable` | Allows `null` or whitespace to skip remaining rules for that field |
| `string` | Value is a `string` |
| `int` or `integer` | Whole integer value or integer string |
| `numeric`, `number`, `float`, or `double` | Any finite numeric value or numeric string |
| `bool` or `boolean` | Boolean or `"true"`, `"false"`, `"1"`, `"0"` |
| `array` or `list` | Value implements `IList` |
| `email` | Standard email syntax (`local@domain.tld`) |
| `url` | Valid absolute `http://` or `https://` URL |
| `min:N` | Minimum string length, collection count, or numeric value `>= N` |
| `max:N` | Maximum string length, collection count, or numeric value `<= N` |
| `in:a,b,c` | Value matches one of the comma-separated options |
| `not_in:a,b` | Value does **not** match any listed option |
| `regex:PATTERN` | Matches regular expression `PATTERN` |
| `confirmed` | Matches sibling field `<fieldName>_confirmation` |

---

## 6. Global HTTP Middleware (`app.Use(...)`)

Middleware wraps the entire `LynApp.Handle(req)` pipeline in registration order (first added runs outermost):

```csharp
using Lyn.Http;

// 1. Security headers (X-Content-Type-Options, X-Frame-Options, Referrer-Policy, Permissions-Policy, optional CSP & HSTS)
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

---

## What Reaches the Browser (Security)

- Password hashes (`password`, `password_hash`, `LynAuth.PasswordColumn`) are stripped automatically by `LynAuth.Attempt(...)` and `LynAuth.StripPassword(...)` before encoding sessions or returning account lists.
- Session cookies use `HttpOnly` (inaccessible to browser `document.cookie` JS) and `SameSite=Lax` (blocks cross-site cookie posts).
- Never trust client-hidden UI alone: hiding a button with `permission="invoices.refund"` improves UX, while `[Auth]` / `[Permission]` on the server function guarantees security even against direct `curl` calls.

---

## Common Mistakes & Troubleshooting

**`[RateLimit(Max = 30, WindowSeconds = 60)]` does not set a 60-second window**
The property name on `RateLimitAttribute` is `Per` (in seconds): write `[RateLimit(Max = 30, Per = 60)]` or `[RateLimit(30, 60)]`.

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
