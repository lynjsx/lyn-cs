# Hardening round 2 (H-36 to H-53)

Second security round, after [`hardening-baseline.md`](hardening-baseline.md) (H-01 to H-35). Date: 2026-12-17, branch
`hardening-round-2` from `main` at `e3d1fa6`.

Tests are in `tests/Lyn.Cs.Tests/HardeningRound2Tests.cs`, 62 tests named after their item. They reach new members by
reflection, so the file also compiles against the code before this round: all 62 fail there. Suite: 145 tests, 1203
assertions, all passing (.NET SDK 11.0.101, macOS, sqlite3 and Node installed).

| Item | Finding in the old code | Fix | Test |
| --- | --- | --- | --- |
| **H-45 Admin entry** (critical) | In `Authenticate` mode without `Ability`, any signed-in user of the app got the console, its actions and the RBAC editor. An unguarded console gave an Admin session to any app account. | Only an Admin session counts; accounts need an admin role, `*` or `Can("admin")` (`AdminPanel.cs`). | `H-45 an app login is not…`, `H-45 signing in to an unguarded…` |
| **H-13 Middleware** (high) | `[Middleware(typeof(X))]`, documented for pages, endpoints and server functions, was read but never run: a check in it protected nothing. | Runs everywhere, also in the Admin Console and in batches; can refuse the call (`ServerRegistry.Wrap`). | `H-13 [Middleware] runs…` |
| **H-13 Auth on components** (high) | `[Auth]` on a layout or on a component inside a page was ignored without a word (`[Permission]` was checked). | A layout's guards cover its pages; components are checked as they render (`LynApp.cs`, `LynProject.cs`). | `H-13 [Auth] on a layout…` |
| H-13 Ignored guards | `[Route("/x"), Auht("admin")]`, unknown options, `[RateLimit("5/min")]`, guards above nothing: dropped, target public. | Compile errors (`Analyzer.cs`). | `H-13 guards that would be ignored…` |
| H-45 Global guard | `ServerRegistry.Configure(guard)` didn't hold for server functions called from the Admin Console. | Checked there too. | `H-45 the guard for all…` |
| H-45 Startup login | `LynAuth.Login`/`Impersonate` at startup signed in every visitor of `DevServer`, in production too. Kestrel not affected. | The server starts without the caller's context. | `H-45 a user signed in while…` |
| H-38 Recipients | `"me@x, other@y"` in one recipient field went to mail APIs as it was, which may send to both. | One address for each mail (`LynMail.cs`). | `H-38 one mail recipient…` |
| **H-45 RBAC** (high) | Whoever could enter the console could write roles, so also give themselves `*`. | Admin role, `*`, or `admin.rbac` limited to what its holder has. | `H-45 console access alone…` |
| **H-53 Carry-over** (high) | `LynAuth.Login` and `Permissions.Grant` during one request stayed for later requests. | Each request runs in its own execution context; grants are per flow (`LynApp.cs`, `Permissions.cs`). | `H-45 who one request signs in…` |
| **H-45 Impersonation** (dev only) | Studio impersonation was process-wide: every visitor of the dev server became that user. | Signed HttpOnly cookie for the browser that started it, 1 hour (`LynStudio.cs`). | `H-45 Studio impersonation…` |
| H-45 Logins | No limit per account, and each address of an IPv6 `/64` counted apart. | 20 failures per account in 10 minutes, IPv6 by `/64` (also `[RateLimit]`). | `H-45 failed Admin sign-ins…`, `H-45 rate limits count…` |
| H-53 Sessions | Admin sessions outlived a password change, a lost role and a deleted account. No way to end all tokens of a user. Login answers held columns such as `remember_token`. | Account is read again on each request and its password fingerprint compared; `LynAuth.RevokeUserTokens`; more columns hidden (`LynAuth.cs`). | `H-53 an Admin session…`, `H-53 RevokeUserTokens…` |
| H-45 Roles | Updating a role that doesn't exist wrote permission rows for it. | Refused before anything is written. | `H-45 updating a role…` |
| **H-38 Adapter** (high) | Under ASP.NET Core every response header was silently dropped: content type, cookies, redirects, CSP. | Set through `IHeaderDictionary`; throws when it can't (`AspNetCoreAdapter.cs`). | `H-38 the ASP.NET Core adapter…` |
| H-38 Headers | Invalid header names were sent; a `;` in a cookie value added attributes. | Names checked, control characters removed, `;` encoded (`LynResponse.cs`). | `H-38 a response header name…` |
| H-38 Paths | `/admin%0A` and `/admin%20` reached `/admin`, past anything comparing paths. | Routes match the whole path, request paths aren't trimmed (`LynProject.cs`). | `H-38 a path with a line break…` |
| H-38 SMTP | An address could add parameters to the SMTP command. | Stricter mailbox check (`LynMail.cs`). | `H-38 a mail address…` |
| **H-37 Slow clients** (high) | One byte now and then kept a `DevServer` thread for ever; no connection limit. | Deadlines for head, body and writes, 1,000 connections (`DevServer.cs`). | `H-37 DevServer gives…`, `…drops a client…`, `…refuses connections…` |
| H-37 Framing | Duplicate `Content-Length`/`Host`, `Transfer-Encoding`, bare LF, folded lines were accepted; half a body was run. | 400, 431 or 501; truncated bodies are dropped. | `H-37 DevServer refuses requests…`, `…doesn't run…` |
| H-37 Client IP | Of two `X-Forwarded-For` headers only one was read, so the client IP was wrong. | Joined as one list. | `H-37 repeated X-Forwarded-For…` |
| H-37 Live streams | Unlimited open streams. | `max_live_streams`, 1,000. | `H-37 live event streams…` |
| **H-36 Cost** (high) | Multipart parsing was quadratic (9 MB: 3.6 s; 5 MB with a long boundary: 15.9 s), as was the `email` rule (160 KB: 7.6 s). An app's `regex` rule could run without end. 200,000 form fields were accepted. | Linear search, boundary limit, `NonBacktracking`, 250 ms timeout, 10,000 fields. | `H-36 multipart…`, `…urlencoded…`, `…email…`, `…regex…` |
| H-36 Memory and disk | Unknown asset names, expired cache entries (memory and file) were kept for good. | Not cached; swept. | `H-36 asking for unknown…`, `…memory cache…`, `…file cache…` |
| H-39 Caching | Pages of signed-in visitors had no `Cache-Control`. | `private, no-cache` unless the app sets its own. | `H-39 pages…` |
| H-46 CORS | No `Vary: Origin` for refused origins. | Always for a list of origins (`Middleware.cs`). | `H-46 CORS answers…` |
| H-40 Logs | Line breaks and escape sequences from requests reached the log; secrets in exception text too. | Escaped, marked, blanked. | `H-40 request data…` |
| H-40 Exposure | Job errors (paths, SQL) went to browsers in production. The request profiler collected data with Studio off. | "Job failed"; off. | `H-40 in production…`, `H-40 the request profiler…` |
| H-42 Read-only SQL | Studio's read-only mode ran `DROP TABLE` hidden behind comments, and writing `PRAGMA`s. | Comment-aware scan, `PRAGMA` allow-list. | `H-42 Studio's read-only…` |
| H-43 Bundles | A refused UI bundle was half installed; a link in `ui/components` was followed. | Checked first, all or nothing, links refused, sizes limited (`UiKit.cs`). | `H-43 a UI bundle…` |
| H-44 CSV | Exported cells could be formulas. | Leading `'`; numbers left alone (`admin.html`). | `H-44 the Admin CSV…` |
| **H-47 Queue** (high) | Two workers on one folder ran 30 jobs 60 times. `Retry` ran completed jobs again. | File lock, claim written before running, failed jobs only (`LynQueue.cs`). | `H-47 two workers…`, `H-47 retry…` |
| H-47 Shared state | 57 of 60 parallel revocations and 78 of 80 counts were lost. A damaged revocation file made revoked tokens valid. | Locked, atomic writes; fails closed. | `H-47 token revocations…`, `H-47 file cache counters…` |
| H-47 Across processes | Service signatures and rate limits counted per process even with a shared store: a captured call ran once at each replica. | Counted in `FileStore`/`RedisStore` too (`SharedCounters.cs`). | `H-47 service signatures…` |
| H-47 ADO connection | Requests used one `DbConnection` at the same time. A write joined another request's transaction and was lost on rollback; inserts returned each other's ids. | One at a time; a transaction keeps the connection (`LynDb.cs`). | `H-47 another request's write…` |
| H-48 Output | A style value could add declarations. `</SCRIPT>` wasn't escaped under a Turkish locale. | Escaped; culture-invariant patterns. | `H-48 a style value…`, `H-48 </SCRIPT>…` |
| **H-48 Markers in `html={...}`** (high) | The server never wrote `data-pe-html`, so the browser's check for it did nothing: `data-pe-id`, `data-pe-e` and `data-pe-h` in trusted HTML (sanitizers keep `data-*`) became components or got the handlers of real buttons. | Both emitters write the marker (`CSharpEmitter.cs`). | `H-48 the server marks…` |
| **H-48 SPA navigation** (high) | Links to a download or a sandboxed answer were swapped in, and its scripts ran as the site's. Scripts the new page's nonces block ran with this page's nonce. | Pages only; nonces of the new page are checked (`nav.js`, from lyn-php). | `H-48 navigation swaps…` |
| H-48 State JSON | `<!--` in a prop or state value was written as `<\!--`, which isn't JSON: the component stayed static, so a visitor's text could switch it off for others. | `<` is written as `\u003c` (`BrowserRuntime.cs`). | `H-48 an HTML comment…` |
| H-48 DOM clobbering | Form controls named `getAttribute` or `closest` stopped hydration of the whole page; an element with `id="__lynZ"` broke the z-index helpers. | Native getters, plain object only (`lyn.js`, from lyn-php; `cs.js`). | `H-48 a form in…`, `H-48 an element with id…` |
| H-48 Row handlers | `data-pe-re` in `html={...}` ran the row's handlers, and a clobbering form could hang the walk. Not reachable here: this port compiles lists without row templates. | Fixed in the shared runtime all the same (`blocks.js`, from lyn-php). | `H-48 html={...} content can't…` |
| H-49 RPC | `NaN`, `Infinity`, `1e999` and overflowing numbers reached functions. `[Auth]` of a `[Service]` function wasn't checked before the call was signed and sent. | 400; checked first (`ServerRegistry.cs`, `LynRequest.cs`). | `H-49 …` (3) |
| H-50 Build files | The `csc` fallback built in a shared temp folder and could overwrite the project's own source. In production, the browser runtime could come from the working directory or its parents. | Private folder, copied names; built-in files only. | `H-50 …` (2) |
| H-52 CI and package | Actions pinned to tags; the checkout kept its token; the dll held the build machine's path. | Commits, `persist-credentials: false`, `PathMap`. | `H-52 …` |

**Checked and found sound**

- H-41: JSON only, no object deserialization, depth 64; `"__proto__"` is an ordinary key. Very long numbers parse in
  linear time (9 million digits: 30 ms).
- H-42: child processes get argument lists, never a shell; sqlite3 runs `-safe`, with the SQL on stdin.
- H-40: sqlite3 errors show SQL with `?`, and their quoted parts are masked.
- H-48: private helpers, server functions and unused locals aren't compiled into the browser code (checked with keys in
  each). Attribute names, `on*` and `srcdoc` are static.
- H-37: `X_Forwarded_For` (underscores) isn't taken for `X-Forwarded-For`.
- H-45: the quick dev sign-in needs a local `Host`, so DNS rebinding doesn't reach it.
- H-53: live streams end after 25 s and the browser's next request is checked again, so they outlive a sign-out only briefly.
- H-40: there are no webhooks and no `traceparent` handling in this port.
- H-49: unknown and private RPC names get the same 404; batches of at most 50, guards and limits per call.
- H-50: compiled code is never loaded back from disk. H-51: no absolute URL is built from `Host`.
- H-48: `data` (as in `<object data>`) was already checked as a URL, on the server and in the browser.
- Static files, storage paths, SQL identifiers, token purposes and redirects (round 1) held.

## Upgrade notes

The full list is in [`docs/limits.md`](../docs/limits.md#10-upgrading-hardening-round-2). The ones most likely to be noticed:

- The Admin Console without `Ability`/`Guard`/`Authenticate` takes an admin account. Access Control takes an admin or
  `admin.rbac`. Admins with a database account sign in once more.
- `[Middleware]`, and `[Auth]` on layouts and inner components, now work; guards that can't are compile errors.
- `LynMail.Send` takes one address.
- `Permissions.Grant(...)` is per request. At startup, use `Permissions.ResolveUsing(...)`.
- Responses get `Cache-Control: private, no-cache` by default.
- In ASP.NET Core, Lyn's headers now reach the browser.
- `DevServer`: time and connection limits, 400 for unclear requests, 501 for chunked bodies.
- `LynQueue.Retry` takes failed jobs only; production shows "Job failed".
- `LynDb.ConnectAdo` runs one statement at a time, and a transaction keeps the connection.
- With a shared cache store that is down, signed service calls are refused.
- Lyn components inside an `html={...}` string stay static.

## Left open

- **Jobs of a killed worker** stay "running" until `Retry(id, force: true)`: running them again by itself could repeat
  work that was done.
- **`DevServer` limits connections in total, not per address**, so one client can use them all for a while. Use a proxy or
  Kestrel on the public internet.
- **Live channels are open by default** to whoever knows the name, as documented. Use the channel guard for private data.
- **The per-account login limit** lets someone keep an admin from signing in from a new address. Addresses that signed
  in before still can, until the server restarts.
- **An open raw `BEGIN`** on an ADO connection blocks other requests until it ends. Use `Transaction(...)`.
- **`rawHtml(...)` as a child, and HTML a Razor host writes itself,** have no element of their own to mark, so `data-pe-*` in
  them is still taken for Lyn's. Use `html={...}` for HTML from elsewhere.
- **SMTP and Redis replies** have timeouts but no size limit: the servers are the operator's own.
- **Not tested:** Windows, and a real ADO.NET driver (the tests use a small fake connection, as the suite has no
  packages) or Redis server.
