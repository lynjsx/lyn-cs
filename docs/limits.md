# Limits & Trade-offs

Read this page before starting a large production build so you know every boundary up front.

## 1. Browser Code Subset Inside `.lyncs`
- Code that runs in the browser (reactive JSX expressions, derived locals, event handlers) must stick to C# syntax supported by `CSharpToJs` (`=>` lambdas, `$"..."`, `??`, `?.`, `is null`, `list(...)`, `dict(...)`, `new List<>()`, `new Dict()`, `Math.*`, standard string/collection members, browser DOM APIs) and the ~55 `__pe.cs.*` helpers in [browser-stdlib.md](browser-stdlib.md).
- Arbitrary .NET server classes (`SqlConnection`, `FileStream`, `HttpClient`, custom domain classes) cannot run in the browser — keep them inside server functions (`lowercase` methods), where the full .NET BCL and NuGet ecosystem runs natively.
- Calling `new ServerOnlyClass()` or a `private` server function from a browser handler is rejected at compile time by `lyncs check`.

## 2. State Serialization Boundary
- Values passed to `state(...)`, `context(...)`, `live(...)`, or island props must be JSON-serializable (`int`, `long`, `double`, `bool`, `string`, `null`, `List<object?>`, `Dict` / `Dictionary<string, object?>`). Do not store database connections, streams, or delegates in reactive state.

## 3. Roslyn SDK Requirement for Dynamic `.lyncs` Compilation
- In-process `.lyncs` compilation loads `Microsoft.CodeAnalysis.CSharp.dll` from the installed .NET SDK (`DOTNET_ROOT/sdk/*/Roslyn/bincore/`), keeping `Lyn.Cs.dll` at **zero external NuGet dependencies**.
- Ensure the .NET SDK (not only the bare ASP.NET runtime) is present where `.lyncs` files are compiled, or run `lyncs cache` during CI builds.

## 4. `DevServer` vs. ASP.NET Core / Kestrel in Production
- `DevServer` uses .NET's `HttpListener` and is ideal for local development, internal tools, and lightweight standalone deployments.
- For high-throughput internet-facing production workloads (HTTP/2, HTTP/3, Kestrel TLS termination, reverse-proxy forwarding), host `LynApp` inside ASP.NET Core via [AspNetCoreAdapter](aspnetcore.md).

## 5. SQLite3 CLI Driver vs. ADO.NET Providers
- Out of the box (zero NuGet dependencies), `LynDb.Connect("app.sqlite")` invokes the system `sqlite3` CLI cleanly with parameterized escaping and `BEGIN IMMEDIATE` transactions.
- For high-concurrency production databases, pass any standard ADO.NET `DbConnection` (`Microsoft.Data.Sqlite`, `Npgsql`, `Microsoft.Data.SqlClient`, `MySqlConnector`) to `LynDb.ConnectAdo(...)`.

## 6. `BrowserSession` Offline Testing
- `LynAppTester` runs 100% in .NET with zero external tools.
- `BrowserSession` executes Lyn's real minified JS runtime in Node.js (`node` in `PATH`) against `test/dom_shim.mjs` — lightweight and instant for CI, though not a full Chromium layout/CSS engine.
