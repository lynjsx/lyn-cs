# Auth, OAuth 2.0 PKCE, Validation & Middleware

Lyn C# ships complete authentication, authorization, validation, rate limiting, and HTTP middleware with zero external NuGet dependencies.

---

## 1. Password Hashing, Sessions & Revocable Bearer Tokens (`LynAuth`)

```csharp
using Lyn.Auth;

// Set a strong 32+ byte secret (or set LYN_APP_SECRET in .env)
LynAuth.SetSecret(LynEnv.Get("LYN_APP_SECRET"));

// PBKDF2-HMAC-SHA256 (600,000 iterations by default, constant-time verification)
string hash = LynAuth.HashPassword("correct-horse-battery-staple");
bool ok = LynAuth.VerifyPassword("correct-horse-battery-staple", hash);
bool upgrade = LynAuth.NeedsRehash(hash); // true if stored iterations < current target

// HMAC-signed expiring session cookies (includes _exp claim)
string cookieVal = LynAuth.EncodeSession(new Dictionary<string, object?> { ["id"] = 1, ["role"] = "admin" }, ttlSeconds: 28800);
var session = LynAuth.DecodeSession(cookieVal);

// Revocable Bearer API tokens with persistent FileTokenRevocations
LynAuth.SetTokenRevocations(new FileTokenRevocations("storage/revoked-tokens.json"));
string token = LynAuth.IssueToken(new Dictionary<string, object?> { ["sub"] = "42", ["role"] = "member" }, ttlSeconds: 86400);
var claims = LynAuth.VerifyToken(token);
LynAuth.RevokeToken(token); // VerifyToken(token) now returns null immediately!

// CSRF tokens
string csrf = LynAuth.GenerateCsrfToken();
bool validCsrf = LynAuth.VerifyCsrfToken(csrf, provided);
```

### Credentials Login & Gates

```csharp
LynAuth.RegisterUsers(new[]
{
    new Dictionary<string, object?>
    {
        ["id"] = 1,
        ["email"] = "alice@example.com",
        ["password_hash"] = LynAuth.HashPassword("secret123"),
        ["role"] = "admin"
    }
});

var user = LynAuth.Attempt("alice@example.com", "secret123"); // verifies password & logs in
LynAuth.DefineGate("billing.refund", u => ((Dictionary<string, object?>)u)["role"]?.ToString() == "admin");
bool canRefund = LynAuth.Can("billing.refund"); // checks Gates AND delegates to Granular RBAC Permissions!
```

---

## 2. OAuth 2.0 with PKCE (`S256`)

Built-in provider factories for **GitHub**, **Google**, **Discord**, and **Microsoft** (plus any custom OIDC `OAuthProvider`):

```csharp
var github = LynAuth.GitHub(
    clientId: LynEnv.Get("GITHUB_CLIENT_ID", ""),
    clientSecret: LynEnv.Get("GITHUB_CLIENT_SECRET", ""),
    redirectUri: "https://app.example.com/auth/github/callback"
);

var pkce = LynAuth.GeneratePkce(); // 32-byte verifier + SHA-256 base64url challenge (S256)
string state = LynAuth.GenerateCsrfToken();
string authorizeUrl = LynAuth.OAuthAuthorizeUrl(github, state, pkce);
```

---

## 3. Declarative Attributes: `[Auth]`, `[Permission]`, `[RateLimit]`, `[Middleware]`

Apply directly to any page component, RPC function, or `[Route]` endpoint in `.lyncs`:

```csharp
[Auth]                                         // requires authenticated user (401)
[Auth("admin")]                                // requires LynAuth.Can("admin") (403)
[Permission("invoices.export", Label = "Export invoices", Group = "Billing")]
[RateLimit(Max = 30, WindowSeconds = 60)]      // 429 Too Many Requests when exceeded
[Middleware(typeof(AuditMiddleware))]          // custom per-endpoint middleware
public Dict exportInvoices() {
    return dict("ok", true);
}
```

---

## 4. Structured Validation (`Validator.Validate`)

`Validator.Validate(data, rules)` returns **only validated keys** and throws `LynErrors.ValidationError` (HTTP `422`) with per-field messages:

```csharp
var clean = Validator.Validate(
    dict("email", email, "age", age, "role", role, "url", website),
    dict(
        "email", "required|email",
        "age", "required|int|min:18|max:120",
        "role", "in:member,editor,admin",
        "url", "url"
    )
);
```

Supported rules: `required`, `string`, `int`/`integer`, `numeric`/`number`, `bool`/`boolean`, `email`, `url`, `min:<n>`, `max:<n>`, `in:a,b,c`, `regex:<pattern>`.

---

## 5. Global HTTP Middleware (`LynApp.Use`)

```csharp
using Lyn.Http;

app.Use(new SecurityHeadersMiddleware()); // X-Content-Type-Options, X-Frame-Options, Referrer-Policy, Permissions-Policy
app.Use(new CorsMiddleware(
    allowedOrigins: new[] { "https://app.example.com" },
    allowCredentials: true
));

// Custom middleware
app.Use(async (req, next) =>
{
    var res = next(req);
    res.Header("X-Request-Id", Guid.NewGuid().ToString("N")[..12]);
    return res;
});
```
