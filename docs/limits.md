# Limits & Trade-offs

**What You'll Learn:** An honest, transparent guide to Lyn C#'s current boundaries, why each trade-off exists (zero external NuGet packages, zero Node.js bundler, instant Roslyn compilation), and the exact upgrade path for every subsystem when scaling a production app.

Read this page before starting a large production system so you never hit surprises halfway through a project.

---

## 1. Browser Code Subset Inside `.lyncs`

Code that runs **on the server** (lowercase server functions, `[Route]` endpoints, `app/*.cs` helpers, SSR initialization before `return`) has access to the **entire .NET BCL and any NuGet package** you add to your host project.

Code that compiles to **browser JavaScript** (reactive JSX expressions, derived locals, and `on*` event handlers) supports a focused C# subset, listed in [browser-stdlib.md](browser-stdlib.md#1-c-syntax-supported-in-browser-code):
- `=>` lambdas, `$"..."` (with `:N2`, `:F1`, `:D3` formats), `@"..."`, `??`, `?.`, `is null` / `is not null`, `==` / `!=`, statements (`if`, `while`, `do`, `for`, `foreach`, `switch`, `try / catch / finally`, `throw`, local functions), typed locals, casts, tuple swaps, `Math.*`, string/collection members (`.Count`, `.Length`, `.Add()`, `.Contains()`, `.Select()`, ...), `dict(...)`, `list(...)`, `new List<T> { ... }`, `new Dict { ... }`, browser DOM constructors (`FormData`, `URL`, `Date`, `WebSocket`, etc.), calls to public server functions of any `.lyncs` file (as RPCs), and the tree-shaken `__pe.cs.*` helpers.
- **Anything else is a compile error** with the file and line (`lyncs check`, `compile`, `serve` and the language server), never JavaScript that fails when clicked. That includes arbitrary .NET classes (`new SqlConnection()`, `new FileStream()`, `new HttpClient()`, your own C# classes): move that logic into a lowercase `public` server function and call it from the handler. LINQ query syntax (`from x in ...`) and LINQ methods other than `Select`, `Where`, `Any`, `All`, `Count`, `Sum`, `Min` and `Max` are compile errors too; use `map(...)`, `filter(...)`, `find(...)`, `sortBy(...)` instead.
- A local named like a JavaScript reserved word or the generated code's own names (`s`, `p`, `e`, `el`, `default`, ...) is renamed in the JavaScript, so it can't clash.
- `if`, `else` and `switch` in a component's body follow state, except for the cases in [Conditions: `if`](components.md#what-cant-be-followed), which are compile errors.
- In the body of a lambda in markup (`map(rows, r => { ... })`), two things are sent to the browser even when a server condition rules them out: a value put in a variable that is changed later (`string v = secret; if (!admin) v = "";`), and what depends on a flag that a loop, a `try` or a local function sets. Decide those in the component's body, where they are followed.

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
| `long` past 2^53 (`9007199254740993`) | exact | rounded | Send big IDs as strings: `LynJson.Exact(rows)` |
| `"a" + null + true` | `"aTrue"` | `"anulltrue"` | `$"a{x}{flag}"` or `str(x)`: interpolation and `str()` write `null` as `""` and `true` as `True` on both sides |
| `Dictionary<int, V>` keys | `int` | `string` (`"10"`) | `keys(m)` gives strings on both sides; `m[10]` works on both |
| `SortedDictionary` / `SortedSet` | sorted | insertion order | Sort on the server, or `sort(...)` / `sortBy(...)` the list |
| `find(listOf(1, 2), x => x > 5)` | `0` (`default(int)`) | `null` | `find(list(...), ...)` (an `object?` list) is `null` on both |
| `upper("ß")` | `"ß"` | `"SS"` | |
| `lower("İ")` | `"İ"` | `"i̇"` (`i` and a combining dot) | |
| `str(round(-0.4))` | `"-0"` | `"0"` | The whole-number `double` row above |
| `substring("a😀b", 1, 1)` (half an emoji) | a lone UTF-16 half; written to the page as `U+FFFD` | the same half in the string; the browser shows it as `U+FFFD` | Cut strings at whole characters |

`str()`, `num()`, `eq()`, `truthy()`, `round()`, `formatNumber()`, `sort()`, `min()`/`max()`, and `split()` match the server; see [browser-stdlib.md](browser-stdlib.md). A few more points that hold on both sides:

- **Doubles** are written as .NET writes them, the shortest digits that read back the same: `0.3333333333333333`, `4.8999999999999995`, `1E+21`, `1.5E-07`, in text, attributes and `str()`, on the server and after a browser update.
- **`str()` of a list or dict** is its JSON (`str(list(1, 2))` is `"[1,2]"`, `str(dict("a", 1))` is `{"a":1}`), never a .NET type name.
- **Hydration doesn't change the page.** Right after load, the browser keeps the text and attributes the server rendered (the server's `"1E+17"` stays, even though the browser would write `100000000000000000`); it renders them itself once state changes. The exception is an island whose `context()` values changed in the browser since the server rendered them (on another page of an SPA): it renders at once.
- **`NaN` and `±Infinity`** in JSON output (state, RPC results, `LynJson.Stringify`) are written as `null`. A request with `NaN`, `Infinity` or `1e999` in it is a `400`.
- **Integers past 2^53** (`long` IDs over 9,007,199,254,740,991) lose digits in the browser, which reads JSON numbers as doubles; the server keeps them as `long`. Send them as strings: `LynJson.Exact(rows)` gives rows with those numbers as texts, and a `long` parameter takes such a text.

### Request and rendering limits

| Limit | Value | What happens past it |
| --- | --- | --- |
| JSON nesting (request bodies, RPC arguments) | 64 levels of objects and arrays | `400` `{"ok": false, "error": "JSON body nested deeper than 64 levels"}` |
| A body sent as JSON that isn't valid JSON or isn't an object | | `400` `{"ok": false, "error": "Invalid JSON body (line 1, byte 9)"}` or `"JSON body must be an object"` |
| A lone UTF-16 surrogate in a JSON string (`"\ud800"`) | | Read as `U+FFFD`, as browsers and PHP do |
| Components nested in one render (a component rendering itself for each level of a tree counts one each) | 256 (`LynProject.MaxComponentDepth`) | That request gets a `500` and the error is logged; the server keeps running |
| Recursion in your own server code | .NET's stack (about 1 MB per request thread) | .NET can't recover from a stack overflow: the process ends. Bound recursion on user input yourself (a depth parameter), or use a loop |

Render deep trees (nested comments, org charts) with a depth check of your own, or flatten them into a list with an indent level.

---

## 3. .NET SDK Roslyn Requirement for Dynamic `.lyncs` Compilation

To keep `Lyn.Cs.dll` at **zero external NuGet dependencies**, `RoslynCompiler` loads `Microsoft.CodeAnalysis.CSharp.dll` (falling back to `csc.dll`) directly from the installed .NET SDK (`DOTNET_ROOT/sdk/*/Roslyn/bincore/`).

- **Development & dynamic servers**: Make sure the **.NET 11 SDK** is installed where `.lyncs` files are compiled at startup or during hot reload (for example use `mcr.microsoft.com/dotnet/sdk:11.0` rather than a runtime-only base image when compiling `.lyncs` files dynamically inside a container).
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

- Out of the box (zero NuGet dependencies), `LynDb.Connect("storage/app.sqlite", wal: true)` invokes the system `sqlite3` CLI with `-bail` and `-safe` flags, checked identifiers and bound values (`.parameter set`, hex-encoded). It is great for local development, prototypes, and light-traffic apps.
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
| **Realtime `live()`** | Single-node `LiveHub` (ETag `304` + SSE) | [Events stay in their server process](live.md#multi-node-scale-out-transports-zero-nuget-packages): sticky sessions, or a transport of your own that receives |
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
6. **External state**: Move the cache and uploads to `RedisStore` and `S3Disk` if running more than one server instance. [Live events](live.md#multi-node-scale-out-transports-zero-nuget-packages) stay in the process that sent them.
7. **Proxy & HTTPS**: Behind a reverse proxy, set `"trusted_proxies"` so rate limits see real client IPs and Lyn knows the request came over HTTPS. Turn on `"hsts": true` once the site is HTTPS-only.

---

## 9. Upgrading to v0.1.0 (Security Hardening)

The `v0.1.0` release tightened many defaults. Most apps need no code changes, but some behaviour is different. Read this list before upgrading an app built on an older Lyn C# build.

**Things your users will notice**

- **Everyone signs in again.** Tokens are now tied to one purpose: app sessions (`session`), Bearer API tokens (`api`) and the Admin cookie (`admin`). Tokens signed by older builds don't carry a purpose, so they are refused: users sign in again, API tokens must be issued again, and Admin users sign in again. A session token also no longer works as a Bearer token or Admin cookie (or the other way round). See [Token Purposes](auth-and-middleware.md#token-purposes-sessions-api-tokens--admin-are-kept-apart).
- **Old temporary storage links stop working.** `LocalDisk.TemporaryUrl` links signed before the upgrade no longer verify (the signed message changed). Hand out fresh links.

**Things that can throw an error or change a response**

- **Short secrets are refused in production.** With a `LYN_APP_SECRET` under 32 bytes, signing or checking any session, token or signed link throws `InvalidOperationException` (it used to only warn).
- **Production always wins.** With `LYN_ENV`/`APP_ENV`/`ASPNETCORE_ENVIRONMENT`/`DOTNET_ENVIRONMENT=production` (or any name that isn't one of development), `Dev` and `Studio` are off even for a config made with `new LynConfig(...)` or passed to `new LynApp(...)`, so no dev error pages or exception text.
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
- `LynQueue.Retry(id)` takes failed jobs only (`force: true` for one left running by a killed worker; after `LynQueue.LeaseSeconds` another worker takes it anyway). Browsers see `"The job failed"` instead of the exception text. 1,000 completed jobs are kept.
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

## 11. Upgrading: Docs Challenge Fixes (2026-12-17)

Most apps need no changes. Check these points:

- **Browser code that the compiler used to pass through is now a compile error.** A handler with code the compiler can't translate (a LINQ method like `.OrderBy`, `typeof`, an object initializer, a call to a function that is neither a helper nor a server function) used to compile to JavaScript that failed when clicked; now `lyncs check` names the line. Loops, typed locals, `switch`, `foreach` and multi-clause `try/catch` now work. Fix what `lyncs check` reports.
- **`(int)x` truncates in the browser** (it was dropped, so `(int)7.9` was `7.9`), and `Math.Round(2.5)` is `2` there too (it was `3`), as on the server.
- **A malformed, too deep or non-object JSON body is a `400`** on `[Route]` endpoints and in `req.JsonMap()`. It used to be read as an empty map, so the endpoint ran with defaults.
- **RPC and endpoint parameters are stricter.** A missing or `null` argument for a non-nullable parameter (`string text`) is a `400` (use `string? text` or a default to make it optional). `"args"` that isn't a list is a `400`. `null` elements in a `List<Dict>` or `List<int>` are a `400`. A `decimal` takes the JSON number as written (`1.10` is `1.10m`).
- **RPC `422` answers have no `data` member**: they are `{ "ok": false, "error": ..., "errors": {...} }` as documented. `fieldErrors(ex)` works as before.
- **A wrong method on a `[Route]` path is a JSON `405`** with an `Allow` header (it was an HTML `404`), and an RPC `[RateLimit]` `429` has `Retry-After`.
- **`str()` of a list or dict is JSON** on the server (it was the .NET type name), as in the browser.
- **`call()`'s `.status` is a string** on the server too: `"idle"` before the call runs (it was the `int` `0`).
- **A `LynRequest` parameter on a page** is the request being answered (it was `null`). It is not sent to the browser.
- **`lyncs serve` runs a startup class** if `app/**/*.cs` has a `LynStartup` with `public static void Configure(LynApp app)` (or the class `"bootstrap"` names in `lyn.json`). If you have such a class for another purpose, rename it.
- **Components nested deeper than 256 levels** get a `500` for that request instead of ending the process.
- **A component that reads `Page.path` only in its markup** (`{Page.path}`, `class={eq(Page.path, "/") ? "active" : ""}`) is now an island that re-renders on SPA navigation, as documented; it used to stay static. SPA navigation also brings the runtime modules the new page needs.

---

## 12. Upgrading: Shared Browser Runtime (2026-12-17)

The browser runtime files Lyn C# shares with Lyn PHP (`call.js`, `components.js`, `hmr.js`, `nav.js`) were brought up to date, and `lyn.js` and `blocks.js` gained the same fixes. Nothing needs changing; check these points:

- **`call()` has `code` and `errorData`.** `req.code` is the HTTP status of the last response (`0` before one), and `req.errorData` what a failed response said beyond its message (a `422`'s `{ "errors": {...} }`). `LynCall` has both members, so server-side rendering shows `0` and `null` before a call runs. A `call(() => fn())` callback's value is now `req.data` (it was always `null`).
- **Runtime modules are files of their own again** (`<script src="/_lyn/assets/blocks.js?v=...">`), which the browser caches, instead of coming inline with each page's components. SPA navigation loads the files a new page needs before its islands hydrate. They come from where `lyn.js` already does (`AssetBase`), so a Content-Security-Policy that allows that one allows them.
- **One broken island no longer stops the others**: each component's code runs in `__lyn.guard(...)`, and a component that throws while it registers, hydrates or updates, a block that fails to update, or a runtime module that fails to load is reported (`lyn:error`) and the rest of the page keeps working. After SPA navigation or a hot reload, each of the new page's component scripts runs on its own: one that throws is reported once (`navigating`, `hot reload`) and the scripts after it still run.
- **The browser never makes a `<script>` or `<base>`** (any case, SVG too) or an element for a name that isn't a tag name when an island renders: it renders nothing there and is reported once (`rendering <script>`). Markup that re-renders a `<script>` inside an island's `{cond ? ... : null}` or list should move it out of the island.
- **A keyed row keeps the focus when it moves**: an input inside a `key={...}` row keeps its focus and caret when the list is reordered.
- **Hot reload** works with servers that answer `/_lyn/hmr` with a `poll` event as well as with plain JSON.

---

## 13. Upgrading: Development Tools Only at This Computer (v0.8.1)

A security fix for development servers that others can reach (`--host 0.0.0.0`, a tunnel, a proxy). See [Who Counts as This Computer](studio-lsp-testing.md#who-counts-as-this-computer).

- **Studio, `/_lyn/hmr`, the Admin Console without a sign-in and the quick sign-in** look at every common header in which tunnels and proxies name their visitor, not only `Forwarded`, `X-Forwarded-For`, `X-Forwarded-Host` and `X-Real-IP`. A proxy on your own computer that names only local addresses is no longer refused.
- **`/_lyn/hmr` was open to everyone**, in production too. It now answers only you, in development.
- **Everyone signs in to the Admin Console once more**, in production too: older sessions don't say how they were made.
- **The quick sign-in** needs `localhost`, `*.localhost` or a loopback address in the address bar (a test must send a `Host`), and is off once a password, `Guard`, `Ability` or `Authenticate` is set. Its sessions work only at this computer and end when a password is set.
- **`LYN_ADMIN_PASSWORD` is asked for in development as well**, in the console that every app has there. `RequireLogin = false` with `AllowLoopbackDev = true` brings the old behaviour back.
- **In ASP.NET Core with `UseForwardedHeaders`**, a request whose address the middleware replaced isn't yours any more: open Kestrel's own port in development.
- **`new LynRequest(..., remoteAddr: null)`** (or `""`) has the address `"unknown"`, which isn't local; it was `127.0.0.1`. A server of your own that passes requests to `LynApp` must give the address that connected. `LynApp.IsLoopback` takes only addresses written in full: not `127.1`, nor a name such as `127.example.com` (`SmtpDriver` no longer sends a password in plain text to one).
- **Test harnesses with a fake DOM**: SPA navigation waits for each new `<script src>` to load. A fake DOM that never fires a script's `onload` must set `__lyn.loadScript = async (src) => ...` (as `test/js/fake-browser.cjs` and the tests do).

---

## 14. Upgrading: Standard Project Layout, Studio and Admin Console (v0.9.0)

Studio, the Admin Console, the project layout and `lyn.json` are now the same as in every other Lyn port. Existing projects keep working; [Project structure](project-structure.md#upgrading-an-existing-project) says how to move one to the standard layout. What behaves differently:

- **`lyncs serve`** listens on port 8080 (it was 8085) unless `--port` or `"port"` says another.
- **`lyncs migrate:rollback`** undoes the last batch: everything the last `migrate` ran. `--step=1` undoes one migration.
- **`lyncs migrate`** records a migration under its class's whole name (`M20260101_create_notes`), and renames what 0.8 recorded without the `M`. If you go back to 0.8, its `migrate` takes those for new ones and tries to run them again.
- **`lyn.json`**: a file that isn't a JSON object, or a wrong `"sources"` or `"bootstrap"`, stops the app. Another key with a wrong value is named and ignored.
- **`lyncs new`** refuses a folder that already has files.
- **The Admin Console in development** asks for a sign-in when the app has accounts (a `users` table or `LynAuth.RegisterUsers`); it offers the quick sign-in. Without accounts it opens as before.
- **The console's and Studio's APIs** no longer convert values: a field of the wrong type is a `422`, and `allowWrite` is on only for `true`.
- **Studio** answers visitors it refuses with `403` (it was `404`), and shows the variables of `.env` only, not the process environment's. Its **Activity** tab has the live hub, the scheduled tasks and the sent mail, which it [keeps in the cache folder](studio-lsp-testing.md#activity-live-events-scheduled-tasks-and-mail) for a day: keep `.lyn-cache/` out of git. `POST /_lyn/studio/api/live/notify` is now `live/send`.
- **Demos of online components** run only in the system's sandbox. On Linux, install `bubblewrap`; on Windows they don't run.
- **Hot reload** starts by itself in the browser, as these docs always said.
- **`APP_KEY`** signs sessions when `LYN_APP_SECRET` isn't set.
- **`Page.redirect`** and `Page.SanitizeLocalPath` refuse an address with a space or control character in front (`" /home"`); they used to trim it. Trim what comes from a form yourself.
- **A scheduled task with a cron expression that can't be read** stops no other task any more. It never runs, and `lyncs schedule:run` names it as failed and exits with `1`.
- **Roles and groups**: `Permissions` refuses the id of a role or group that doesn't exist, and changes everything of one call or nothing. Stored rows that name a role or group that isn't there give nobody anything, and are removed when a new one gets that id.
- **`<textarea value={...}>`**: the server writes the value as the text of the field, so it shows without JavaScript too (it was an attribute, which browsers ignore). The browser keeps that text, and what a visitor typed before the scripts ran.
- **Programs lyn-cs starts** (`sqlite3`, `dotnet`, `node`, scheduled commands) are looked for on `PATH` first. A file with such a name in the project's own folder used to be started instead; write `./name` to start that one. `sqlite3` is never taken from the project's folder.
- **Error details** (message, source code, paths, stack) go only to a visitor [at this computer](studio-lsp-testing.md#who-counts-as-this-computer) in development, on pages and in the JSON of server functions. Someone who opens your development server from elsewhere gets a plain error. Passwords and keys in a message are masked for you too.
- **Errors name the line of the statement or element** in the `.lyncs` file, also inside markup and in the terminal (`ui/pages/index.lyncs:12: ...`), and several broken files are reported together.
- **The Admin Console stays closed while its accounts can't be read**: pages answer `403` with the reason, the API `503`. `LYN_ADMIN_PASSWORD`, a `Guard` or `Authenticate` of your own and `RequireLogin = false` go on working.
- **`custom`, `form`, `action` and `import` panels** never load by themselves in the console, `AutoLoad = "true"` included: they have a button.
- **OAuth sign-in** refuses a profile without an id (missing, empty, or not a string or number).
- **An account whose `id` is empty** has no roles or permissions of its own; it could get those of another account.
- **An environment name Lyn doesn't know is production**: `APP_ENV=staging`, or a typo such as `producton`, used to run with the development tools open. Development is `local`, `development`, `dev`, `test` or `testing`; one line in the terminal names anything else. The same goes for `LYN_ENV`, `ASPNETCORE_ENVIRONMENT` and `DOTNET_ENVIRONMENT`.
- **A comment behind a quoted value of `.env`** (`APP_ENV="production" # live`) is no longer part of the value. With such a line the app ran in development.
- **A failed job** says `"The job failed"` to pages in development too (in production it was `"Job failed"`), unless it threw an `HttpError` or `ValidationError`, which are written for visitors.
- **Pages of `lyncs make:crud`** for an existing table leave out columns that hold secrets or decide who may do what (`password_hash`, `api_key`, `role`, `is_admin` ...), and their functions ask only for the columns the page shows. **Make pages that an older version generated again** (`--force`), or add `.Select("id", "name", ...)` to their queries: they send every column of a row to the browser, a password's hash included, though the page doesn't show it. The old pages also change or delete the wrong row when ids are larger than 9007199254740991, because a browser rounds them; new ones don't.
- **`<meta name="lyn-permissions">`** is only in pages whose browser code asks for a permission (`isAllowed()`, or `permission=""` on something that changes). It was in every page, which asked the database for it. A script of your own that reads it needs such markup on the page.
- **`Insert()`** returns `0` when a trigger left the row out; it was the id of another row.
- **A job whose end couldn't be written** (disk full, folder away for a moment) is written when the folder is there again; it used to run a second time.
- **Validation**: a line break at the end of a value no longer passes `email`, `url`, `int`, `numeric` or a `regex` that ends in `$`. Trim what comes from a form, or allow it in the expression.
- **`Execute`, `Update` and `Delete`** on the `sqlite3` driver return how many rows the statement changed, `0` included.
- **A failing migration's message** begins with the migration's name.
- **Scheduled tasks**: a time (`DailyAt("noon")`) or time zone that can't be read stops that task, not the app. The task shows its problem in Studio, `schedule:list` and the log.
- **Live events are numbered by the clock**, so a browser that was connected before a restart gets the ones after it. Don't expect the first event to be number 1.
- **`<select value={...}>`**: the server marks the option of that value, so the right one shows before the scripts run. `true` as the value of a `<select>` or `<textarea>` is `1`, as in the browser.
- **What a visitor types before the scripts have run** stays in inputs inside a block that the browser updates, as it did elsewhere.
- **Headers and cookies**: a character outside ASCII is sent percent-encoded (`/č` as `/%C4%8D`), in redirects and everywhere else. On Kestrel it used to become `?`.
- **Studio's profiler and error pages hide more**: passwords bound in more forms of SQL, numbers sent under a secret's name, and tokens in an address that is part of another address.
- **Source files may also end in `.lcs`** ([File extensions](project-structure.md#file-extensions)). A `.lcs` file under a source folder that was ignored before is compiled now.
- **Two layouts or two 404 pages in one folder, and two page files for one address** (`about.lyncs` and `about/index.lyncs`, or `[id].lyncs` and `[slug].lyncs` side by side) are an error that names both files. Until now one of them was never shown.
- **`ui:add` and `make:*`** work in an app that has an error in another file.
- **`lyn.json`**: a key that is almost a setting (`"compnents"`) is named, with the one it may stand for.

---

## 15. Upgrading: `lyncs clear` (v0.10.0)

`lyncs clear` deletes nothing when the `"cache"` folder of `lyn.json` holds something of the app, such as `"ui"`, and says so with exit code 1; it deleted that folder. In a folder that isn't named `.lyn-cache`, only Lyn's own files go: other files stay.

### Many visitors at once and the `sqlite3` program (v0.10.1)

An app that reads SQLite through the `sqlite3` program (no `Microsoft.Data.Sqlite` registered) nearly stood still when more visitors came at once than the computer has cores: every thread waited for a program whose input and output needed a thread as well. Nothing to change in the app.

---

## Common Mistakes & Troubleshooting

**Every user was signed out after upgrading**
That is expected once: tokens from older builds have no purpose and are refused. Users sign in again; re-issue API tokens with `LynAuth.IssueToken(...)`.

**Deploying to production without `LYN_APP_SECRET` or Admin guard**
Both `LynAuth.Secret()` and `app.Admin()` intentionally **fail closed** when `LYN_ENV=production` / `--prod` is active. Set a `LYN_APP_SECRET` of at least 32 bytes (for example the output of `openssl rand -hex 32`) and configure `AdminPanel.Config` (`Ability`, `Guard`, `Authenticate`, or `LYN_ADMIN_PASSWORD_HASH`) in your deployment environment variables.

**Keeping `MemoryStore` when scaling to 2+ web servers**
Each server has its own RAM, so `MemoryStore` and in-memory `LynQueue` are not shared between replicas. Switch to `RedisStore` and `S3Disk`, and keep each browser on one server if pages use `live()`, before running multiple web nodes behind a load balancer.

---

## Next Steps

- [ASP.NET Core & Razor Integration](aspnetcore.md) — host your Lyn C# app on Kestrel.
- [Database, Migrations & ORM](database.md) — connect ADO.NET providers for production databases.
- [Documentation Index](README.md) — jump back to the full curriculum.
