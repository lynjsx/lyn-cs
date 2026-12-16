# Common hardening baseline (H-01 to H-35) and CI port brief (B1 to B5)

Date: 2026-12-17 · Branch: `common-hardening` (from `main` at `cce5246`) · Checklists: the cross-port hardening baseline
(the union of the fixes that landed in at least one Lyn port) and the CI port brief (bug classes B1-B5 found while
putting Lyn PHP on CI).

Each item was checked against the code, not the docs, and each gap was confirmed with a probe before the fix.

**Result:** H-01..H-35: 8 Met, 26 Gap (all fixed), 1 N/A. B1-B5: all five were gaps (B3 partly) and are fixed.

**Tests:** new file `tests/Lyn.Cs.Tests/CommonHardeningTests.cs`, 5 suites and 40 tests, each named after its item.
The 22 tests that only use APIs the old code already had were run against `main` at `cce5246`: all 22 fail there.
The other 18 use APIs added here (`SignToken`, `IsDue`, `OrderSdkDirs`, `ObjectUrl`, `ChildProcess`...), so they
don't compile against the old code; the behaviour they cover was confirmed broken by probes before the fix.
Suite before: 39 tests, 225 assertions. After: 79 tests, 357 assertions, all passing (.NET SDK 11.0.101, macOS,
sqlite3 and Node installed). The runner now calls `LynReset.All()` between test files.

Run: `dotnet run --project tests/Lyn.Cs.Tests/Lyn.Cs.Tests.csproj -c Release`. CI: `.github/workflows/tests.yml`.

## Status

| ID | Before | What changed | Test |
|----|--------|--------------|------|
| H-01 Dev tooling | Gap | Studio already needed dev mode, a loopback peer, a local `Host` and no proxy headers. It now also refuses `Sec-Fetch-Site: cross-site` and any non-local `Origin`, GETs included (`LynApp.StudioAllowed`). `Access-Control-*` headers added by app-wide middleware (`CorsMiddleware`) are stripped from Studio and Admin responses. | H-01 |
| H-02 Production detection | Gap | `new LynConfig(dir)` and `new LynApp(config, ...)` now force `Dev` and `Studio` off under `LYN_ENV`/`APP_ENV`/`ASPNETCORE_ENVIRONMENT`/`DOTNET_ENVIRONMENT=production` (before, only `LynConfig.Load` did, and the dev error page and exception text leaked). Admin `api/invoke` shows exception text only in dev and logs it otherwise. | H-02 |
| H-03 Signing secret | Gap | `LynAuth.Secret()` throws in production when the secret is under 32 bytes (it only warned). Dev still uses a random per-process key. | H-03 |
| H-04 Health disclosure | Met | Version details only in dev (now also safe under H-02). | existing |
| H-05 Security headers | Gap | `Cross-Origin-Opener-Policy: same-origin` added to the defaults. Opt-in HSTS (`"hsts": true` or a max-age in `lyn.json`), sent only on HTTPS. `SecurityHeadersMiddleware` sent its HSTS on plain HTTP too; now only on HTTPS. A request is HTTPS when ASP.NET Core says so or a trusted proxy sends `X-Forwarded-Proto: https`. | H-05 (2 tests) |
| H-06 Request limits | Gap | RPC calls and JSON bodies get their own 1 MiB limit (`max_json_bytes`, `LynConfig.BodyLimitFor`). `DevServer` answers 413 from `Content-Length` without reading the body; `AspNetCoreAdapter` copies at most the limit plus one byte (it buffered everything). Multipart is capped at 1,000 parts (413). JSON depth 64 was already enforced. | H-06 (2 tests, one over TCP) |
| H-07 CSRF | Met | `X-Lyn-Rpc` + same-site for RPC, cross-site unsafe methods refused on endpoints, Admin header check. | existing |
| H-08 Header splitting | Met | CR/LF/NUL stripped from every header value and cookie after middleware. | existing |
| H-09 Open redirects | Gap | `Page.redirect` accepted any absolute URL and `/\evil.example`. Now a backslash or control character is refused (400), and an absolute URL to a host other than the request's own or one in `lyn.json` `"redirect_hosts"` is sent to `/` with a log line. New `Page.redirectExternal(url)` leaves on purpose (http/https only). Browser runtime: a compiled `Page.redirect` navigates with `sameOrigin: true` (ported from Lyn PHP's `lyn.js`/`nav.js`). | H-09, runtime check |
| H-10 Static files | Gap | `GET /.env.local` and files under a symlinked directory in `public/` were served. Any segment starting with `.` is now refused, and every directory between the file and `public/` is checked for links. | H-10 |
| H-11 Session cookies | Gap | Every token carries a random `_jti`; `LynAuth.RevokeToken` works for sessions, API tokens and the Admin cookie, and `DecodeSession` (used by `SessionMiddleware`) checks revocation. Admin logout revokes its cookie's token. New `LynResponse.WithSessionCookie(name, token, maxAge, req)` and `SecureCookieFor(req)`: `Secure` in production or on HTTPS, HttpOnly, SameSite=Lax. | H-11 |
| H-12 Client IP | Gap | New `trusted_proxies` (`lyn.json`) and `LYN_TRUSTED_PROXIES` (IPs and CIDR, IPv4/IPv6, no DNS). `LynRequest.ClientIp` reads `X-Forwarded-For` right to left past trusted hops (or `X-Real-IP`), and `IsHttps` reads `X-Forwarded-Proto`, only from a trusted peer (`Http/TrustedProxies.cs`). Rate limits and Admin login throttling key on `ClientIp`. `X-Forwarded-Host` counts in the cross-site check only from a trusted peer. Studio's loopback check still uses the socket peer. | H-12 (2 tests) |
| H-13 Guards fail closed | Gap | `[RateLimit]` on a page was parsed and dropped; it is now enforced (429, `CompEntry.RateLimit`, `LynApp.CheckPageAuth`). A `[Service]` call forwarded to another node now hits the local rate limit first. | H-13 |
| H-14 Rate limiting | Gap | RPC buckets were never removed (20,001 after 20,000 IPs). Buckets whose hits have all left the window are now swept every minute and whenever there are more than 10,000 keys. The Admin login-attempt map is pruned past 10,000 IPs. | H-14 |
| H-15 Passwords | Gap | `LynAuth.Attempt` returned at once for an unknown account (0.008 ms vs 71 ms). It now verifies against a dummy hash at the default cost. Admin's own 10k-iteration dummy hash is gone (it uses `Attempt`). A successful login re-hashes a weak stored hash (`NeedsRehash`) in the DB or in `RegisterUsers` memory. | H-15 |
| H-16 Constant time, CSPRNG | Met | `FixedTimeEquals` and `RandomNumberGenerator` throughout. | existing |
| H-17 Token purpose | Gap (High) | One format and key for sessions, Bearer tokens and the Admin cookie: a revoked API token passed as a session and as the Admin cookie. New `LynAuth.SignToken(purpose, claims, ttl)` / `VerifyToken(purpose, token)` with `_aud`; sessions use `session`, `IssueToken`/`VerifyToken(token)` use `api`, the Admin cookie uses `admin`. Tokens without the right `_aud` are refused; caller-supplied `_aud`/`_jti`/`_exp` are stripped. Storage URL signatures use a domain-separated message (`lyn-storage-url\n<key>\n<exp>`). | H-17 (2 tests) |
| H-18 Service mesh | Gap | V2 signed only `ts.body`, and the body-only V1 header (no timestamp, no replay check) was accepted. New `X-Lyn-Service-Sig-V3` over `ts.METHOD.path.body` (the lyn-java format). Service-only nodes accept V3 only; other nodes accept V3, or V2 from older callers. V1 is ignored. `LynService.Call` sends V3, V2 and V1 for mixed fleets. | H-18 |
| H-19 Live channels | Met | Empty channel list, reserved `jobs`, guards, 128-bit job ids. | existing |
| H-20 OAuth | N/A | Only `GeneratePkce` and `OAuthAuthorizeUrl` helpers; no callback or account linking. | - |
| H-21 Mass assignment | Gap | `Guarded("is_admin")` let `IS_ADMIN` through (SQLite column names are case-insensitive). `Fillable`/`Guarded` entries and input keys are now compared trimmed, unquoted and lower-cased. | H-21 |
| H-22 SQL | Gap (High) | On the default sqlite3-CLI driver `Transaction` ran each statement in its own process, so a rolled-back insert stayed. A transaction now holds one long-lived `sqlite3` process (`SqliteSession`) from BEGIN to COMMIT/ROLLBACK; nested calls use SAVEPOINTs on both drivers; raw `BEGIN`/`COMMIT`/`ROLLBACK` through `Execute` join the same tracking. A NUL in a string value is refused (it was silently cut). | H-22 (2 tests) |
| H-23 Validation | Gap | `"100"` passed `integer|max:10` (length compared). With `int`/`integer`/`numeric`/`number`/`float`/`double` among the rules, `min`/`max` compare the number. `NaN`/`Infinity` are not numbers. An unknown rule or an unparsable `min`/`max` argument throws `ArgumentException` (it passed silently). | H-23 |
| H-24 RPC arguments | Gap | Extra positional arguments were ignored; now 400. | H-24 |
| H-25 URL attributes | Gap | Server: `srcset`/`imagesrcset` weren't checked; each candidate URL is now checked and one bad URL blanks the value (`LynBase.SanitizeSrcset`). `data:image/` is kept only on attributes that load an image (`src`, `poster`, `srcset`...), not on `href`/`action`. Browser runtime: the same rules in `safeUrl(url, attr)` (ported from Lyn PHP), `pageUrl` treats URLs as `href`. | H-25, runtime check |
| H-26 Prototype pollution | Met (note fixed) | `cs.js` `withKey` copied with `Object.assign`, which turned an own `__proto__` key into the copy's prototype; it now copies key by key as own data properties. | H-26 (Node) |
| H-27 State JSON | Met | `</script`, `<!--`, U+2028/2029 escaped. | existing |
| H-28 SMTP | Gap | A body starting with `.` or using bare CR could end DATA early. Line breaks are normalised to CRLF first, then every line starting with `.` is stuffed, the first included. | H-28 |
| H-29 Uploads | Gap | A PNG named `avatar.html` was stored as `.html`. `SafeFilename()` now takes the extension from the detected content (`SafeExtension()`: `.png`, `.jpg`, `.pdf`...; HTML/SVG/XML become `.bin`; zip-based office files and plain-text names keep a matching client extension). `SaveInto(dir, customName)` cleans the custom name like `SafeName()`. | H-29 |
| H-30 Storage | Gap | `S3Disk` sent `Put("../tenant-b/x")` to another bucket. Keys with empty, `.` or `..` segments, backslashes or control characters are refused (`S3Disk.CheckKey`, `ObjectUrl`). Cache, queue and token-revocation files are created 0600 in new 0700 directories (`Util/PrivateFiles`). | H-30 |
| H-31 Outbound HTTP | Gap | The service mesh, mail API, S3 and Mercure clients followed redirects (carrying signed or authorised requests elsewhere) and had no connect timeout. They now use `OutboundHttp.Create` (no auto-redirect, 10 s connect timeout). SMTP and both Redis clients connect with a 10 s timeout (`OutboundHttp.ConnectTcp`). | H-31 |
| H-32 SECURITY.md | Gap | Added (GitHub private vulnerability reporting, supported versions, scope). | repo check |
| H-33 Dependabot | Gap | `.github/dependabot.yml`: nuget, npm, github-actions, weekly. | repo check |
| H-34 .gitignore | Gap | Added `.env`, `.env.*` (`!.env.example`), `*.pem`, `*.key`, `*.p12`, `*.pfx`, `*.db`, `*.db-*`, `/storage/`, `coverage/`. `lyncs new` writes an app `.gitignore` (it reads `.env` from the app root). | repo check |
| H-35 Dependency audit | Met | `npm audit`: 0. `dotnet list package --vulnerable`: no packages. | - |
| B1 Notify after COMMIT | Gap | Table notifications from `Query.Insert/Update/Delete` and `Model` went out inside the transaction (and after a rollback). They now go through `Conn.Notify`, which holds them while any transaction is open in the flow (framework helper, nested, or raw `BEGIN` through `Execute`), publishes them after the outermost COMMIT and drops them on ROLLBACK (or a failed savepoint). | B1 |
| B2 Cron and DST | Gap | The scheduler matched local wall-clock fields only: at fall back `30 1` ran twice, at spring forward `30 2` never. New `LynSchedule.IsDue(expr, instant, zone)` (used by `DueTasks`/`RunDue`): a fixed-time entry doesn't run again in the repeated hour, and an entry whose wall time was skipped runs in the first minute after the jump. Transitions are found by comparing UTC offsets (no transition-listing API). Zone: `LynSchedule.TimeZone` / `UseTimeZone(id)` / `LYN_SCHEDULE_TZ`, else local. `Matches` keeps its plain wall-clock meaning. | B2 (3 tests, the exact minute-by-minute cases) |
| B3 Child processes | Gap (partial) | A missing binary already gave a clear `Win32Exception`, but nothing had a timeout: `BrowserSession` (Node kept alive by live polling), the E2E step, `dotnet --list-sdks`, `csc` and `LynSchedule.Command` could hang, and `Command` ignored the exit code. New `Util/ChildProcess.Run` reads both streams asynchronously, kills the process tree at the deadline (`TimeoutException` naming the file) and wraps start failures with the path. `Command` throws on a non-zero exit; `RunDue` logs a failing task, runs the rest and lists it in `LastFailures`; `lyncs schedule:run` exits 1 then. | B3 (2 tests) |
| B4 Process-wide caches | Gap | The Permissions cache and "tables ensured" flag survived `LynDb.Connect`/`Register`/`Reset` (now cleared on every database change), and inline `permissions` on a user were cached by id (no longer cached). New `Lyn.Testing.LynReset.All()` resets every static: DB, permissions, rate buckets and RPC guard, Admin attempts and registry, live hub, services, cache, queue, schedule, events, storage, mail, auth, context policies, source maps, config store and production flag, Studio impersonation, loaded `.env` files. | B4 (2 tests) |
| B5 Versions | Gap | `RoslynCompiler` picked SDK folders by string order (9.0.300 before 11.0.101). `OrderSdkDirs` now compares versions (prerelease after its release) and prefers the SDK whose major matches the running runtime. The port targets `net11.0` only; the only SDK installed here is 11.0.101, so that is the only version run. | B5 |

## Upgrade notes (behaviour changes)

- **Tokens and sessions are re-issued.** Tokens signed before this change have no `_aud` and are refused: users sign in
  again, API tokens must be re-issued, Admin cookies re-created. Tokens are now purpose-bound: a session token no
  longer works as a Bearer token or Admin cookie, and the reverse. Use `SignToken(purpose, ...)` for your own purposes.
- **Temporary storage URLs** signed before the change no longer verify (new signing message).
- **Short secrets** (`LYN_APP_SECRET` under 32 bytes) stop the app in production.
- **Production** forces `Dev` and `Studio` off for every config, including ones built with `new LynConfig(...)`.
- **Redirects**: `Page.redirect("https://other.host/...")` now goes to `/` (logged). Use `Page.redirectExternal(url)`
  or list the host in `lyn.json` `"redirect_hosts": ["pay.example.com"]`. A backslash in a redirect is a 400.
- **Body limits**: RPC and JSON bodies over 1 MiB get 413 (`"max_json_bytes"` to change). Multipart over 1,000 parts
  gets 413.
- **Validation**: `min`/`max` next to `int`/`integer`/`numeric` compare numbers (`"year": "required|int|min:1450"`
  now means the year, not its length). A misspelt rule or a bad `min`/`max` argument throws `ArgumentException`.
- **RPC**: calling a function with more positional arguments than it takes is a 400.
- **Pages** with `[RateLimit]` are now limited (429).
- **Behind a proxy**: set `"trusted_proxies"` (or `LYN_TRUSTED_PROXIES`), or rate limits keep keying on the proxy and
  `X-Forwarded-Proto`/`X-Forwarded-Host` are ignored. HSTS is opt-in (`"hsts": true`) and only sent on HTTPS.
- **Static files**: dotfiles and anything under a symlinked directory in `public/` return 404.
- **Uploads**: `SafeFilename()` extensions follow the content (`photo.png` that is HTML is stored as `.bin`).
- **Mass assignment**: `Fillable`/`Guarded` match column names case-insensitively.
- **Database**: on the sqlite3-CLI driver `Transaction` is now a real transaction held by one `sqlite3` process, and
  live table notifications are sent after COMMIT (none after ROLLBACK). A NUL in a string value throws.
- **Service mesh**: nodes from before this change send V2 + V1. A service-only node now needs V3, so upgrade callers
  before (or with) service-only nodes. Mixed app nodes keep accepting V2. V1 alone is ignored.
- **Scheduler**: due tasks are computed in `LynSchedule.TimeZone` (`LYN_SCHEDULE_TZ`, default local) with DST rules.
  A `Command` exiting non-zero is a failure; `lyncs schedule:run` exits 1 when a task failed.
- **Private files**: new cache/queue/revocation directories are 0700 and files 0600 (existing directories are left).
- **Outbound**: service, mail API, S3 and Mercure clients don't follow redirects.
- **Browser runtime** (`runtime/dist` rebuilt): `srcset`/`imagesrcset` checked, `data:image/` only on image attributes,
  `Page.redirect` refuses another origin in the browser too.

## Left open

- **Docs** (not edited here: `docs/` was being rewritten at the same time). Pages that now describe old behaviour:
  `docs/microservices.md` (V2/V1 signatures; should describe V3), `docs/limits.md` (says CLI transactions don't hold
  a lock), `docs/database.md` (savepoints only on ADO.NET), `docs/schedule.md` (no zone/DST, `IsDue`,
  `LYN_SCHEDULE_TZ`), `docs/getting-started.md` config table (`max_json_bytes`, `trusted_proxies`, `redirect_hosts`,
  `hsts`), `docs/pages.md` (`Page.redirectExternal`), `docs/auth-and-middleware.md` (token purposes, `SignToken`,
  `WithSessionCookie`, `trusted_proxies`), `docs/uploads-and-storage.md` (`SafeExtension`), `llms.txt` and
  `README.md` (V2 mentions).
- **Multi-targeting** `net10.0` (LTS) was not added: the port targets `net11.0` only and no 10.0 SDK is installed
  here, so it couldn't be tested. CI runs .NET 11 only.
- **Live channels** stay open until the app calls `Allow`/`Channel`/`Authorize` (H-19 note, unchanged by design).
- **Header names** set through `Page.header` aren't validated (H-08 note; values are sanitised).
- **Windows**: private file modes and the symlink/child-process tests are Unix-only (skipped on Windows).
