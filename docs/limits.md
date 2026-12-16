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

---

## 3. .NET SDK Roslyn Requirement for Dynamic `.lyncs` Compilation

To keep `Lyn.Cs.dll` at **zero external NuGet dependencies**, `RoslynCompiler` loads `Microsoft.CodeAnalysis.CSharp.dll` (falling back to `csc.dll`) directly from the installed .NET SDK (`DOTNET_ROOT/sdk/*/Roslyn/bincore/`).

- **Development & dynamic servers**: Make sure the **.NET 10 or .NET 11 SDK** is installed where `.lyncs` files are compiled at startup or during hot reload (for example use `mcr.microsoft.com/dotnet/sdk:10.0` rather than a runtime-only base image when compiling `.lyncs` files dynamically inside a container).
- **Pre-checking in CI**: Run `./bin/lyncs check` and `./bin/lyncs cache` during CI builds so compile errors fail before deployment.

---

## 4. `DevServer` vs. ASP.NET Core / Kestrel in Production

- `Lyn.Http.DevServer` is a zero-dependency cross-platform HTTP/1.1 + SSE server built directly on .NET's `TcpListener` (no Windows `HttpListener` URLACL privilege issues). It is ideal for local development, internal admin tools, classroom projects, and lightweight standalone deployments.
- For high-concurrency, public internet-facing production workloads needing **HTTP/2, HTTP/3, native Kestrel TLS termination, reverse-proxy forwarded headers, or connection pooling**, host `LynApp` inside ASP.NET Core via [ASP.NET Core & Razor Integration](aspnetcore.md).

---

## 5. Zero-Dependency SQLite3 CLI vs. ADO.NET Providers

- Out of the box (zero NuGet dependencies), `LynDb.Connect("storage/app.sqlite", wal: true)` invokes the system `sqlite3` CLI with `-bail` and `-safe` flags and full identifier/value escaping. It is great for local development, prototypes, and light-traffic apps, and supports atomic single-statement writes cleanly.
- Because the CLI driver spawns `sqlite3` per statement, `":memory:"` does not persist across queries and multi-statement `Transaction(...)` calls do not hold a single persistent DB lock.
- For production concurrency, true multi-statement SQL transactions/savepoints, `SELECT ... FOR UPDATE`, or server databases (**PostgreSQL, SQL Server, MySQL**), pass any standard ADO.NET `DbConnection` (`Microsoft.Data.Sqlite`, `Npgsql`, `Microsoft.Data.SqlClient`, `MySqlConnector`) to `LynDb.ConnectAdo(...)`.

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

1. **Secrets**: Export a random 32+ byte `LYN_APP_SECRET` (and `LYN_SERVICE_SECRET` if using `--split`). Never commit `.env` to Git.
2. **Production environment**: Set `LYN_ENV=production` (or `ASPNETCORE_ENVIRONMENT=Production`) so `Dev` and `/_lyn/studio` are forcibly disabled.
3. **Admin guard**: Configure `Ability`, `Guard`, `Authenticate`, or `LYN_ADMIN_PASSWORD_HASH` on `app.Admin(...)` (or call `app.DisableAdmin()` if you do not use `/_lyn/admin`).
4. **CI verification**: Run `./bin/lyncs check --format github` and `dotnet test` in CI before building container images.
5. **Runtime base image**: Ensure the .NET SDK is available in your container if `.lyncs` files compile dynamically at startup.
6. **External state**: Move cache, live events, and uploads to `RedisStore`, `UseRedis`/`UseMercure`, and `S3Disk` if running more than one server instance.

---

## Common Mistakes & Troubleshooting

**Deploying to production without `LYN_APP_SECRET` or Admin guard**
Both `LynAuth.Secret()` and `app.Admin()` intentionally **fail closed** when `LYN_ENV=production` / `--prod` is active. Set `LYN_APP_SECRET` and configure `AdminPanel.Config` (`Ability`, `Guard`, `Authenticate`, or `LYN_ADMIN_PASSWORD_HASH`) in your deployment environment variables.

**Keeping `MemoryStore` when scaling to 2+ web servers**
Each server has its own RAM, so `MemoryStore` and in-memory `LynQueue` are not shared between replicas. Switch to `RedisStore`, `UseRedis`/`UseMercure`, and `S3Disk` before running multiple web nodes behind a load balancer.

---

## Next Steps

- [ASP.NET Core & Razor Integration](aspnetcore.md) — host your Lyn C# app on Kestrel.
- [Database, Migrations & ORM](database.md) — connect ADO.NET providers for production databases.
- [Documentation Index](README.md) — jump back to the full curriculum.
