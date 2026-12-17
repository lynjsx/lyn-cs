# Limits & Trade-offs

**What You'll Learn:** An honest, transparent guide to Lyn C#'s current boundaries, why each trade-off exists (zero external NuGet packages, zero Node.js bundler, instant Roslyn compilation), and the exact upgrade path for every subsystem when scaling a production app.

Read this page before starting a large production system so you never hit surprises halfway through a project.

---

## 1. Browser Code Subset Inside `.lyncs`

Code that runs **on the server** (lowercase server functions, `[Route]` endpoints, `src/*.cs` helpers, SSR initialization before `return`) has access to the **entire .NET BCL and any NuGet package** you add to your host project.

Code that compiles to **browser JavaScript** (reactive JSX expressions, derived locals, and `on*` event handlers) supports a focused, clean C# subset:
- `=>` lambdas, `$"..."` interpolated strings, `@"..."` verbatim strings, `??`, `?.`, `is null` / `is not null`, `==` / `!=`, `if / else`, `try / catch`, `Math.*`, string/collection member shortcuts (`.Count`, `.Length`, `.ToUpper()`, `.Trim()`, `.Contains()`, etc.), `dict(...)`, `list(...)`, `new List<T>()`, `new Dict()`, browser DOM constructors (`FormData`, `URL`, `Date`, `WebSocket`, etc.), and all ~55 tree-shaken `__pe.cs.*` helpers in [browser-stdlib.md](browser-stdlib.md).
- Arbitrary .NET server classes (`new SqlConnection()`, `new FileStream()`, `new HttpClient()`, custom C# domain classes) **cannot** run in the browser. Trying to instantiate them inside an event handler is caught immediately as a compile error by `./bin/lyncs check` — move that logic into a lowercase `public` server function and call it from the handler.
- Complex C# LINQ query expressions (`from x in list where ... select ...`) and `foreach` loops are not translated inside browser handlers; use `map(...)`, `filter(...)`, `find(...)`, `any(...)`, `all(...)`, `count(...)`, and `sortBy(...)` instead.

### Example: Moving Server-Only Code Out of an Event Handler

Instead of writing .NET file I/O directly inside `onClick`:

```csharp
// WRONG: FileStream cannot compile to browser JavaScript -> compile error!
// <button onClick={() => { using var fs = new FileStream("log.txt", FileMode.Append); }}>Log</button>

// RIGHT: Put server I/O in a lowercase public server function and call it via RPC!
[Auth]
public Dict appendAuditLog(string note) {
    var clean = validate(dict("note", trim(note)), stringMap("note", "required|max:200"));
    LynDb.Table("audit_logs").Insert(dict("note", clean["note"]));
    return dict("ok", true);
}

public LynNode LogButton() {
    string status = state("");
    return (
        <div>
            <button onClick={() => {
                appendAuditLog("User clicked export");
                status = "Logged!";
            }}>Record Audit Entry</button>
            {truthy(status) ? <span> {status}</span> : null}
        </div>
    );
}
```

---

## 2. JSON State Serialization Boundary

Values stored in `state(...)`, `context(...)`, `live(...)`, or island props read by browser code are serialized to JSON inside `<script type="application/json" data-pe-state="...">`.

- **Allowed**: `int`, `long`, `double`, `decimal`, `bool`, `string`, `null`, `List<T>`, and `Dict` (`Dictionary<string, object?>`).
- **Not allowed**: Database connections, `Stream`s, `CancellationToken`s, `Func<>` delegates, or cyclic object graphs.
- **Security reminder**: Any prop or local variable read by browser code is serialized in full — always strip secret fields (`LynAuth.StripPassword(...)`, `Model.Hidden(...)`, or `ContextStore.Define(..., allow: ...)`).

```csharp
// Project a rich server entity into a small, safe Dict before storing in state()
var safeProfile = dict(
    "id", get(userRow, "id"),
    "name", get(userRow, "name"),
    "role", get(userRow, "role")
);
var profile = state(safeProfile);
```

### Map key order

A `Dict` keeps its keys in the order they were added, in the browser too: `dict("b", 1, "10", 2, "2", 3)` loops, renders, and goes back to the server as `b`, `10`, `2`. (A plain JS object would list the integer-like keys `"2"` and `"10"` first; the runtime keeps the real order next to the object, and reads state, RPC results, and `live()` updates with a JSON parser that keeps the order the server wrote.) `keys(...)`, `values(...)`, `withKey(...)`, `new Dictionary<K, V>(other)`, `m[key] = value`, and lists rendered from a map all follow that order.

What the order is on the server is .NET's: a `Dictionary` lists its keys in the order they were added as long as nothing was removed, but .NET doesn't promise an order (after `Remove(...)`, the next key added can take the removed key's place). Whatever order the server writes, the browser keeps.

### C# values in the browser

Browser code is JavaScript, so a few C# details don't carry over. `tests/Lyn.Cs.Tests/ParityTests.cs` runs the same code on both sides and checks each of these:

| C# | Server | Browser | Instead |
| --- | --- | --- | --- |
| `7 / 2` (two ints) | `3` | `3.5` | `toInt(7 / 2)` or `Math.Truncate(...)` |
| A whole-number `double` (`1e17`, `-0.0`) | `"1E+17"`, `"-0"` | `"100000000000000000"`, `"0"` | JSON can't tell `2.0` from `2`: the browser writes whole numbers as ints |
| `decimal` (`1.10m`) | `"1.10"` | `"1.1"` | It is a `double` in the browser: format with `formatNumber(v, 2)` |
| `long` past 2^53 (`9007199254740993`) | exact | rounded | Send big IDs as strings |
| `"a" + null + true` | `"aTrue"` | `"anulltrue"` | `$"a{x}{flag}"` or `str(x)`: interpolation and `str()` write `null` as `""` and `true` as `True` on both sides |
| `Dictionary<int, V>` keys | `int` | `string` (`"10"`) | `keys(m)` gives strings on both sides; `m[10]` works on both |
| `SortedDictionary` / `SortedSet` | sorted | insertion order | Sort on the server, or `sort(...)` / `sortBy(...)` the list |
| `find(listOf(1, 2), x => x > 5)` | `0` (`default(int)`) | `null` | `find(list(...), ...)` (an `object?` list) is `null` on both |
| `upper("ß")` | `"ß"` | `"SS"` | |

`str()`, `num()`, `eq()`, `truthy()`, `round()`, `formatNumber()`, `sort()`, `min()`/`max()`, and `split()` match the server; see [browser-stdlib.md](browser-stdlib.md).

---

## 3. .NET SDK Roslyn Requirement for Dynamic `.lyncs` Compilation

To keep `Lyn.Cs.dll` at **zero external NuGet dependencies**, `RoslynCompiler` loads `Microsoft.CodeAnalysis.CSharp.dll` (falling back to `csc.dll`) directly from the installed .NET SDK (`DOTNET_ROOT/sdk/*/Roslyn/bincore/`).

- **Development & dynamic servers**: Make sure the **.NET 10 or .NET 11 SDK** is installed where `.lyncs` files are compiled at startup or during hot reload (for example use `mcr.microsoft.com/dotnet/sdk:10.0` rather than a runtime-only base image when compiling `.lyncs` files dynamically inside a container).
- **Which SDK is used**: when several SDKs are installed, Lyn prefers one whose major version matches the .NET runtime it is running on (an app on .NET 11 uses an `11.x` SDK), then the newest. Versions are compared as numbers, so `11.0.101` beats `9.0.300` (older builds compared them as text and could pick the wrong one).
- **Child processes have time limits**: every outside program Lyn starts (`sqlite3`, `dotnet --list-sdks`, `csc`, `node` for `BrowserSession`, `LynSchedule.Command`) runs with a deadline. If it hangs, Lyn kills it (and anything it started) and throws a `TimeoutException` naming the program, instead of hanging your app or test run. A missing program fails with an error naming its path.
- **Pre-checking in CI**: Run `./bin/lyncs check` and `./bin/lyncs cache` during CI builds so compile errors fail before deployment.

---

## 4. `DevServer` vs. ASP.NET Core / Kestrel in Production

- `Lyn.Http.DevServer` is a zero-dependency cross-platform HTTP/1.1 + SSE server built directly on .NET's `TcpListener` (no Windows `HttpListener` URLACL privilege issues). It is ideal for local development, internal admin tools, classroom projects, and lightweight standalone deployments.
- For high-concurrency, public internet-facing production workloads needing **HTTP/2, HTTP/3, native Kestrel TLS termination, or connection pooling**, host `LynApp` inside ASP.NET Core via [ASP.NET Core & Razor Integration](aspnetcore.md).
- `DevServer` protects itself against slow and unclear clients: at most 1,000 connections (then `503`), 15 seconds for the request headers, 15 seconds between parts of the body and 30 seconds for a client to take the next 64 KB of an answer (`MaxConnections`, `HeaderTimeout`, `BodyTimeout`, `WriteTimeout`). Requests with duplicate `Host`/`Content-Length` headers or malformed lines get `400`, more than 100 headers or 64 KB of them `431`, and `Transfer-Encoding: chunked` gets `501`. The connection limit is for all clients together, so put a proxy or Kestrel in front on the public internet.
- **Behind a reverse proxy or load balancer** (Nginx, Caddy, a cloud load balancer), either server only sees the proxy's IP address unless you tell Lyn which proxies to believe. List them in `lyn.json` `"trusted_proxies"` (or `LYN_TRUSTED_PROXIES`), as explained in [Auth & Middleware](auth-and-middleware.md#behind-a-proxy-trusted_proxies--the-real-client-ip).

---

## 5. Zero-Dependency SQLite3 CLI vs. ADO.NET Providers

- Out of the box (zero NuGet dependencies), `LynDb.Connect("storage/app.sqlite", wal: true)` invokes the system `sqlite3` CLI with `-bail` and `-safe` flags and full identifier/value escaping. It is great for local development, prototypes, and light-traffic apps.
- Outside a transaction, the CLI driver starts one `sqlite3` process per statement, so `":memory:"` does not persist across queries. If another process holds the database lock, a statement waits up to 5 seconds before failing.
- `Transaction(...)` is a **real transaction** on the CLI driver: one `sqlite3` process stays open from `BEGIN` to `COMMIT`/`ROLLBACK`, so a rolled-back insert really is gone, and nested `Transaction(...)` calls use savepoints. (Older builds ran each statement in its own process, so nothing rolled back.) While it is open, other writers wait, so keep transactions short.
- For high write concurrency, `SELECT ... FOR UPDATE`, or server databases (**PostgreSQL, SQL Server, MySQL**), pass any standard ADO.NET `DbConnection` (`Microsoft.Data.Sqlite`, `Npgsql`, `Microsoft.Data.SqlClient`, `MySqlConnector`) to `LynDb.ConnectAdo(...)`.

---

## 6. `BrowserSession` vs. Full Chromium E2E Testing

- `LynAppTester` executes 100% inside .NET with zero external binaries — ideal for testing SSR HTML, RPCs, validation, auth, uploads, Studio, and Admin APIs in milliseconds.
- `BrowserSession` loads Lyn's real minified JS runtime in Node.js (`node` on `PATH`) against `test/dom_shim.mjs` — fast and offline-friendly for verifying hydration, state updates, form inputs, and Drag-and-Drop events.
- Because `dom_shim.mjs` is a lightweight DOM shim rather than a full Chromium rendering engine, it does not compute CSS flexbox/grid geometry, screenshots, or media playback. Pair it with Playwright if you need visual regression testing in a real browser.

---

## 7. Scaling Up from Single-Node to Multi-Node Production

| Subsystem | Zero-Setup Default (1 Node) | Multi-Node Production Upgrade |
| --- | --- | --- |
| **HTTP Server** | `DevServer` (`TcpListener` HTTP/1.1) | Host `LynApp` inside ASP.NET Core / Kestrel (`AspNetCoreAdapter`) |
| **Database** | `LynDb.Connect("storage/app.sqlite", wal: true)` | `LynDb.ConnectAdo(...)` with PostgreSQL / SQL Server / MySQL |
| **Cache** | `LynCache.MemoryStore` | `LynCache.RedisStore` (pure-C# TCP RESP2) |
| **File Storage** | `LynStorage.LocalDisk` | `LynStorage.S3Disk` (pure-C# AWS SigV4 for S3 / R2 / MinIO) |
| **Realtime `live()`** | Single-node `LiveHub` (ETag `304` + SSE) | `LiveHub.UseRedis(...)` or `LiveHub.UseMercure(...)` |
| **Job Queue** | In-memory `LynQueue` | `LynQueue.Configure("storage/queue")` + dedicated worker process |
| **Token Revocations** | In-memory map | `LynAuth.SetTokenRevocations(new FileTokenRevocations(...))` or custom `ITokenRevocations` backed by DB/Redis |
| **Sessions & Secrets** | Ephemeral dev secret | Set 32+ byte `LYN_APP_SECRET` (and `LYN_SERVICE_SECRET` for `--split`) |

---

## 8. Pre-Production Deployment Checklist

Before deploying any Lyn C# app to public users, verify each item below:

1. **Secrets**: Export a random `LYN_APP_SECRET` of at least 32 bytes (and `LYN_SERVICE_SECRET` if using `--split`). In production a shorter one makes every sign-in and session check throw. Never commit `.env` to Git (`lyncs new` writes a `.gitignore` that keeps it out).
2. **Production environment**: Set `LYN_ENV=production` (or `APP_ENV`, `ASPNETCORE_ENVIRONMENT`, `DOTNET_ENVIRONMENT`) so `Dev` and `/_lyn/studio` are forcibly disabled, however your `LynConfig` was built.
3. **Admin guard**: Configure `Ability`, `Guard`, `Authenticate`, or `LYN_ADMIN_PASSWORD_HASH` on `app.Admin(...)` (or call `app.DisableAdmin()` if you do not use `/_lyn/admin`).
4. **CI verification**: Run `./bin/lyncs check --format github` and `dotnet test` in CI before building container images.
5. **Runtime base image**: Ensure the .NET SDK is available in your container if `.lyncs` files compile dynamically at startup.
6. **External state**: Move cache, live events, and uploads to `RedisStore`, `UseRedis`/`UseMercure`, and `S3Disk` if running more than one server instance.
7. **Proxy & HTTPS**: Behind a reverse proxy, set `"trusted_proxies"` so rate limits see real client IPs and Lyn knows the request came over HTTPS. Turn on `"hsts": true` once the site is HTTPS-only.

---

## 9. Upgrading to v0.1.0 (Security Hardening)

The `v0.1.0` release tightened many defaults. Most apps need no code changes, but some behaviour is different. Read this list before upgrading an app built on an older Lyn C# build.

**Things your users will notice**

- **Everyone signs in again.** Tokens are now tied to one purpose: app sessions (`session`), Bearer API tokens (`api`) and the Admin cookie (`admin`). Tokens signed by older builds don't carry a purpose, so they are refused: users sign in again, API tokens must be issued again, and Admin users sign in again. A session token also no longer works as a Bearer token or Admin cookie (or the other way round). See [Token Purposes](auth-and-middleware.md#token-purposes-sessions-api-tokens--admin-are-kept-apart).
- **Old temporary storage links stop working.** `LocalDisk.TemporaryUrl` links signed before the upgrade no longer verify (the signed message changed). Hand out fresh links.

**Things that can throw an error or change a response**

- **Short secrets are refused in production.** With a `LYN_APP_SECRET` under 32 bytes, signing or checking any session, token or signed link throws `InvalidOperationException` (it used to only warn).
- **Production always wins.** With `LYN_ENV`/`APP_ENV`/`ASPNETCORE_ENVIRONMENT`/`DOTNET_ENVIRONMENT=production`, `Dev` and `Studio` are off even for a config made with `new LynConfig(...)` or passed to `new LynApp(...)`, so no dev error pages or exception text.
- **Redirects stay on your site.** `Page.redirect("https://other.example/...")` now sends the user to `/` (and logs a line). Use `Page.redirectExternal(url)` when leaving on purpose, or list the host in `lyn.json` `"redirect_hosts": ["pay.example.com"]`. A backslash or control character in a redirect URL is a `400`. See [Pages](pages.md#redirecting-to-another-site-pageredirectexternal).
- **Smaller JSON bodies.** RPC calls and JSON bodies over **1 MiB** get `413` (raise `"max_json_bytes"` if you really send more). Multipart uploads still use `"max_body_bytes"` (10 MB), but more than 1,000 parts is a `413`.
- **Validation is stricter.** With `int`, `integer`, `numeric`, `number`, `float` or `double` in the rules, `min`/`max` compare the number: `"year": "required|int|min:1450"` now means "the year is at least 1450", not "at least 1450 characters long". A misspelt rule (`"requird"`) or a bad argument (`"min:abc"`) throws `ArgumentException` instead of silently passing.
- **RPC argument count is checked.** Calling a server function with more positional arguments than it takes is a `400`.
- **`[RateLimit]` on pages works.** It used to be ignored on page components; now it answers `429`.
- **Static files.** Dotfiles (`/.env`, `/.git/...`) and anything inside a symlinked folder under `public/` return `404`.
- **Uploads.** `SafeFilename()` picks the extension from the file's real content: a PNG named `avatar.html` is stored as `.png`, and an HTML page named `photo.png` as `.bin`.
- **Mass assignment.** `Fillable`/`Guarded` compare column names without caring about upper/lower case (`Guarded("is_admin")` also blocks `IS_ADMIN`).

**Database, scheduler and services**

- **SQLite CLI transactions are real** (see section 5), and live table notifications are sent **after COMMIT** (none after a rollback). On the CLI driver, a NUL character in a string value now throws instead of being cut off silently.
- **Scheduler time zone and DST.** Due tasks are worked out in `LynSchedule.TimeZone` (`LYN_SCHEDULE_TZ`, default: the machine's zone) with daylight-saving rules. A `LynSchedule.Command` that exits with a non-zero code is a failure, and `lyncs schedule:run` then exits with code `1`. See [Scheduled Tasks](schedule.md#time-zones--daylight-saving-time).
- **Service mesh signatures.** Calls are signed with `X-Lyn-Service-Sig-V3`. A service-only node accepts only V3, so **upgrade the callers before (or together with) service-only nodes**. See [Microservices](microservices.md#upgrading-a-fleet-from-v2-to-v3-upgrade-callers-first).

**Deployment**

- **Behind a proxy**, set `"trusted_proxies"` (or `LYN_TRUSTED_PROXIES`). Without it, rate limits key on the proxy's address and `X-Forwarded-Proto`/`X-Forwarded-Host` are ignored.
- **Security headers.** Every response now also gets `Cross-Origin-Opener-Policy: same-origin`. HSTS is opt-in (`"hsts": true`) and is sent only over HTTPS (also by `SecurityHeadersMiddleware`).
- **Private files.** New cache, queue and token-revocation folders are created readable by your app's user only (folders `0700`, files `0600`). Existing folders are left as they are: tighten them yourself if needed (`chmod 700 storage/queue`).
- **Outbound calls don't follow redirects.** The service client, mail API driver, `S3Disk` and Mercure no longer follow HTTP redirects, and SMTP/Redis/HTTP connections give up after 10 seconds. Point them at the final URL.
- **Browser runtime.** `srcset`/`imagesrcset` URLs are checked, `data:image/...` URLs are kept only on attributes that load an image (not on `href`), and `Page.redirect` refuses another origin in the browser too.
- **Tests.** Call `LynReset.All()` between tests that set Lyn up differently (see [Testing](studio-lsp-testing.md#resetting-lyn-between-tests-lynresetall)).

---

## 10. Upgrading: Hardening Round 2

Nothing here changes your `.lyncs` code for most apps. Check these points first:

- **Admin Console without `Ability`, `Guard` or `Authenticate`:** being signed in to the app no longer opens it. Accounts need an admin role, `*` or a passing `LynAuth.Can("admin", user)`. Set `Ability` to let others in.
- **Access Control tab:** needs an admin role, `*` or the new `admin.rbac` permission, which is limited to what its holder has.
- **Admin users sign in once more** if they use a database account. From now on a password change, role change or deletion ends or changes their session at once. After 20 failed sign-ins in 10 minutes an account is locked to new addresses.
- **`Permissions.Grant(...)` is per request.** It used to stay for every later visitor. If you call it at startup, use `Permissions.ResolveUsing(...)` or roles instead.

- **Guards that did nothing now work or don't compile.** `[Middleware(typeof(...))]` runs (it was ignored), `[Auth]` on a layout covers its pages and on a component inside a page hides it, and misspelled, misplaced or unreadable guards are compile errors. Run `lyncs check` and look at every function it names: until now it was not protected. See [Auth](auth-and-middleware.md#4-declarative-attributes-auth-permission-ratelimit-middleware).
- **A mail goes to one address.** `LynMail.Send("a@x.test, b@y.test", ...)` throws: call it once for each recipient.

**HTTP**

- Responses without `Cache-Control` get `private, no-cache`. Set the header yourself where a CDN should cache.
- In ASP.NET Core, Lyn's response headers (content type, cookies, redirects, security headers) now really reach the browser. Before, they were dropped. Check that your own middleware doesn't set the same ones.
- `DevServer` has connection and time limits and refuses unclear requests (section 4). Chunked request bodies get `501`.
- `/admin ` (with a space or line break at the end) is no longer the page `/admin`.
- Of two cookies with one name, the first counts. Forms may have 10,000 fields. `NaN`, `Infinity`, `1e999` and out-of-range numbers are a `400`.
- At most 1,000 live streams are open at once (`"max_live_streams"`).
- `LynAuth.Login(...)` or `Impersonate(...)` at startup no longer signs in every visitor of `DevServer`.
- Invalid response header names are dropped with a log line, and an invalid cookie name throws.
- IPv6 clients are rate-limited by `/64` network.

**In the browser**

- Elements with `html={...}` carry a `data-pe-html` attribute. `data-pe-*` attributes and comments in that HTML are ignored, so Lyn components rendered to a string and passed to `html={...}` stay static.
- SPA navigation leaves downloads and answers with `Content-Security-Policy: sandbox` to the browser. If the new page's own policy has script nonces, only its scripts with such a nonce run.
- A component now works in the browser when one of its values contains `<!--`. Before, its state couldn't be read and it stayed static.

**Data, jobs and services**

- With `FileStore` or `RedisStore`, rate limits, Admin login limits and service replay checks are shared between processes. If the store is down, signed service calls are refused.
- `LynDb.ConnectAdo`: statements run one at a time, and a transaction keeps the connection until it ends. Code that opens a transaction and then waits for another thread using the same connection gets a `TimeoutException` after 30 seconds.
- `LynQueue.Retry(id)` takes failed jobs only (`force: true` for one left running by a killed worker). In production, browsers see `"Job failed"` instead of the exception text. 1,000 completed jobs are kept.
- A damaged `FileTokenRevocations` file refuses tokens instead of accepting revoked ones.
- `LynAuth.StripPassword` removes more credential columns (see [Auth](auth-and-middleware.md#what-reaches-the-browser-security)).
- `Permissions.UpdateRole` / `UpdateUserGroup` throw for an id that doesn't exist.
- `[Service]` functions check `[Auth]`/`[Permission]` on the calling node too, before the call is sent.
- The `email` rule refuses addresses over 254 characters; a `regex` rule that runs over 250 ms counts as not matching.

**Tools**

- A guard set with `ServerRegistry.Configure(...)` also holds for server functions called from the Admin Console.
- Studio impersonation applies only to the browser that started it. Read-only queries refuse several statements and most `PRAGMA` writes.
- UI bundles install completely or not at all, with at most 500 files of 1 MiB each.
- In production, the browser runtime isn't looked up in the working directory or its parents; use the files built into the assembly or `BrowserRuntime.SetDistDir(...)`.

---

## Common Mistakes & Troubleshooting

**Every user was signed out after upgrading**
That is expected once: tokens from older builds have no purpose and are refused. Users sign in again; re-issue API tokens with `LynAuth.IssueToken(...)`.

**Deploying to production without `LYN_APP_SECRET` or Admin guard**
Both `LynAuth.Secret()` and `app.Admin()` intentionally **fail closed** when `LYN_ENV=production` / `--prod` is active. Set a `LYN_APP_SECRET` of at least 32 bytes (for example the output of `openssl rand -hex 32`) and configure `AdminPanel.Config` (`Ability`, `Guard`, `Authenticate`, or `LYN_ADMIN_PASSWORD_HASH`) in your deployment environment variables.

**Keeping `MemoryStore` when scaling to 2+ web servers**
Each server has its own RAM, so `MemoryStore` and in-memory `LynQueue` are not shared between replicas. Switch to `RedisStore`, `UseRedis`/`UseMercure`, and `S3Disk` before running multiple web nodes behind a load balancer.

---

## Next Steps

- [ASP.NET Core & Razor Integration](aspnetcore.md) — host your Lyn C# app on Kestrel.
- [Database, Migrations & ORM](database.md) — connect ADO.NET providers for production databases.
- [Documentation Index](README.md) — jump back to the full curriculum.
