# Lyn Studio, Hot Reload, LSP 3.17 & Testing

**What You'll Learn:** How to inspect live routes, RPCs, database tables, queues, and requests in **Lyn Studio (`/_lyn/studio`)**, how collectible Roslyn **Hot Reloading (HMR)** updates open browser tabs while preserving state across saves, how the built-in **LSP 3.17** server powers editor diagnostics, and how to write fast automated backend and browser E2E tests using **`LynAppTester`** and **`BrowserSession`**.

---

## 1. Lyn Studio (`/_lyn/studio`) & `.lyncs`-Mapped Dev Error Page

Whenever `Config.Dev == true` and `Config.Studio == true` (the default with `./bin/lyncs serve`), **Lyn Studio** is served automatically at `http://127.0.0.1:8085/_lyn/studio`.

### Built-In Studio Workspaces

| Studio Tab | What You Can Inspect & Run |
| --- | --- |
| **Overview** | .NET version, `lyn-cs` version, root path, SPA/MPA mode, static vs. interactive component counts, `LiveHub` cursor, recent error count, and `.env` variables with secrets automatically redacted |
| **Routes & RPC Playground** | Every discovered page route, `[Route]` endpoint, and server RPC (with typed parameter signatures and attributes) — plus interactive RPC execution |
| **Auth & Middleware** | Global middleware list, route-by-route protection matrix (`[Auth]`, `[Permission]`, `[RateLimit]`, `[Admin]`), and one-click **Account Impersonation** (`start`/`stop`) for testing roles |
| **Database & Queue** | Connected table browser with paginated row previews, safe read-only SQL runner (explicitly requires enabling **"Allow write queries"** for mutations), migration status, and live `LynQueue` stats with **Work** and **Retry** buttons |
| **UI Kit & CRUD Generator** | Browse built-in UI Kit components, install them with one click, generate a ready-to-run `CrudPanel` page for any model, and export/import JSON component bundles |
| **Request Profiler** | Rolling log of the last 100 requests showing method, path, status, duration (ms), memory usage, query params, and redacted JSON headers/bodies |
| **Diagnostics** | Live compile diagnostics (`lyncs check` inside the browser) and `LiveHub` event history + test broadcast trigger |

### Studio Security Defaults

- **Strictly development-only**: `Config.StudioEnabled()` evaluates `Dev && Studio && !IsProductionEnv()`. Setting `LYN_ENV=production` or passing `--prod` removes `/_lyn/studio` completely.
- **Loopback-only by default**: Studio rejects non-loopback client IPs (`127.0.0.1` / `::1`) and refuses requests carrying proxy headers (`Forwarded`, `X-Forwarded-For`, `X-Forwarded-Host`, `X-Real-IP`) unless `"studio_remote": true` is explicitly configured. It checks the address that actually connected, not one reported by a proxy, even when `trusted_proxies` is set.
- **No requests from other sites**: Studio refuses any request (GETs included) marked `Sec-Fetch-Site: cross-site` or carrying an `Origin` that isn't a local host, so a web page you visit can't read or drive Studio. `Access-Control-*` headers added by your app's CORS middleware are removed from Studio responses.
- **Impersonation stays in your browser**: it is kept in a signed cookie for one hour and applies only to the browser that started it, not to everyone using the dev server.
- **CSRF header guard**: All `POST` Studio API calls require `X-Lyn-Studio: 1` from the same site.
- **Automatic secret redaction**: Environment keys and JSON body fields matching `SECRET`, `TOKEN`, `PASS`, `PWD`, `KEY`, `CREDENTIAL`, `AUTH`, `PRIVATE`, `DSN`, `DATABASE_URL`, `CONNECTION`, `SALT`, `SIGN`, `COOKIE`, `SESSION`, or `CERT` — plus credentials inside `scheme://user:pass@host` URLs — are masked with `••••••••`.

### `.lyncs`-Line-Mapped Dev Error Page (`DevErrorPage`)

Because Lyn compiles `.lyncs` files into C# with embedded PDB debug symbols and registers exact line maps in `LynSourceMap`, both Roslyn compile errors and runtime exceptions automatically map back to the original `.lyncs` filename, line number, column, and highlighted source code snippet — never leaving you guessing inside generated C#. Inside JSX, an error names the line of the element or `{expression}` it is in; its column counts from the start of that element's generated code, so trust the line first. An exception's stack shows the `.lyncs` line of each of your frames (a page, a component, a server function), and the `ref` line in the log names the first of them.

---

## 2. Hot Reloading (HMR) Walkthrough

Saving a `.lyncs` file during `./bin/lyncs serve` updates your running server and open pages without restarting `dotnet` or losing your place in the browser.

### What Happens Step-by-Step When You Save a `.lyncs` File

1. **Change detection**: `LynProject.ReloadIfChanged()` compares file modification timestamps across `ui/**/*.lyncs`.
2. **In-process Roslyn compilation**: `RoslynCompiler.Compile(...)` compiles all `.lyncs` files (plus `src/*.cs`) in memory using the .NET SDK's `Microsoft.CodeAnalysis.CSharp.dll` into a fresh `CollectibleContext` (`AssemblyLoadContext(isCollectible: true)`).
3. **Zero-leak unload**: The previous `AssemblyLoadContext` is unloaded cleanly (`prev.Unload()`), freeing old compiled types, and `Project.VersionHash` updates (exposed at `GET /_lyn/hmr` as `{ "version": "..." }`).
4. **In-place browser swap (`hmr.js`)**: In development (`Config.Dev == true`), `BrowserRuntime` automatically loads `nav.js` and `hmr.js`. When a change arrives:
   - **Island state is preserved**: Each interactive island's current state is captured by component name and page position. Any state variable whose key still exists and kept the same JSON shape (e.g. counter value, typed draft text, open tab) is restored automatically; brand-new state variables start at their new initial values.
   - **Shared `context()` and scroll position stay intact**: Your dark mode toggle, open drawer, and scroll offset (`scrollX`, `scrollY`) remain right where you left them.
   - **CSS-only edits reload styles in place**: Changing a stylesheet in `public/` refreshes `<link rel="stylesheet">` URLs without replacing the DOM.
   - **Compile error overlay**: If your edited `.lyncs` file has a syntax or type error, `hmr.js` displays a top-anchored red-bordered error banner showing the exact `.lyncs` file, line, column, and message while keeping your page visible underneath. The moment you save the fix, the overlay disappears automatically.

### Inspecting HMR Timing in Browser DevTools

Every hot swap dispatches a `lyn:hot` `CustomEvent` on `document` with timing metrics (`detect`, `fetch`, `compile`, `render`, `parse`, `swap`, `hydrate`, `total`):

```js
// Run in your browser DevTools Console
document.addEventListener('lyn:hot', (e) => console.table(e.detail.timing));
window.__lyn.hmrMode(); // 'push' or 'poll'
```

In production (`--prod` or `LYN_ENV=production`), `Config.Dev` is `false`, so `hmr.js` is never emitted and `ReloadIfChanged()` becomes a zero-cost no-op.

---

## 3. Built-In LSP 3.17 Server (`lyncs lsp`)

`Lyn.Lsp.LspServer` speaks standard JSON-RPC 2.0 over stdio (`Content-Length` framing) with zero external packages:

| LSP Capability | What It Provides While Typing |
| --- | --- |
| `textDocument/publishDiagnostics` | Live parse, JSX, security (`onclick`, `srcdoc`, private RPC calls), and compile diagnostics pinned to `.lyncs` lines on `didOpen`, `didChange`, and `didSave` |
| `textDocument/completion` | Built-in hooks (`state`, `context`, `live`, `call`, `validate`, `isAllowed`, `navigate`, `liveNotify`, `dispatch`, `jobProgress`, `zIndexNext`, `Page.*`) plus every component and server function in the current `.lyncs` file |
| `textDocument/hover` | Markdown signature and documentation cards on hover |
| `textDocument/documentSymbol` | Editor outline listing every component and server function |
| `textDocument/definition` | Jump straight to a component or server function declaration |

See [Editor Setup (`lyncs lsp`)](editors.md) to connect VS Code, Cursor, Rider, Neovim, Zed, or Helix.

---

## 4. In-Process Backend & HTTP Testing (`LynAppTester`)

`Lyn.Testing.LynAppTester` runs full requests directly through `LynApp.Handle(...)` in memory — **no listening TCP socket, no port conflicts, and millisecond execution**. It even maintains an automatic cookie jar across requests!

```csharp
using Lyn.Http;
using Lyn.Testing;

var app = LynApp.FromDir("examples/taskboard");
var t = new LynAppTester(app);

// 1. Test SSR HTML page output
t.Get("/")
 .AssertOk()
 .AssertSee("Sprint TaskBoard")
 .AssertHeader("X-Content-Type-Options", "nosniff");

// 2. Test a server RPC (automatically sends X-Lyn-Rpc: 1)
var rpcRes = t.Rpc("createTask", "Write automated tests").AssertOk();
var rpcJson = rpcRes.Json(); // { "ok": true, "result": { "id": ..., "title": "Write automated tests", ... } }

// 3. Test validation errors (HTTP 422)
t.Rpc("createTask", "")
 .AssertStatus(422)
 .AssertSee("title");

// 4. Test authenticated Admin & RBAC endpoints with ActingAs(...)
t.ActingAs(new Dictionary<string, object?> { ["id"] = 1, ["name"] = "Ada", ["role"] = "admin" })
 .AdminGet("/api/schema")
 .AssertOk()
 .AssertSee("Board KPIs");

// 5. Test multipart file uploads (magic-byte verified!)
byte[] pngBytes = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
t.PostMultipart(
    "/api/upload",
    fields: new Dictionary<string, string> { ["note"] = "avatar" },
    files: new Dictionary<string, (string, string, byte[])> {
        ["file"] = ("avatar.png", "image/png", pngBytes)
    }
)
 .AssertOk()
 .AssertSee("image/png");
```

### `LynAppTester` & `TestResponse` Reference

| Method | Purpose |
| --- | --- |
| `ActingAs(user)` / `FromIp(ip)` / `WithCookie(name, value)` | Configure user identity, client IP (great for testing `[RateLimit]`), and cookies |
| `Get(path, headers?)` / `PostJson(path, payload)` / `DeleteJson(path, payload?)` | Send standard HTTP requests |
| `Rpc(fn, params object?[] args)` | Call `POST /_lyn/rpc` with `X-Lyn-Rpc: 1` |
| `PostMultipart(path, fields?, files?, headers?)` | Build and send a real RFC 7578 `multipart/form-data` request |
| `StudioGet` / `StudioPost` | Call `/_lyn/studio/*` with `X-Lyn-Studio: 1` |
| `AdminGet` / `AdminPost` / `AdminDelete` | Call `/_lyn/admin/*` with `X-Lyn-Admin: 1` |
| `AssertOk()` / `AssertStatus(code)` / `AssertSee(text)` / `AssertDontSee(text)` / `AssertHeader(name, contains)` | Fluent assertions throwing descriptive failures |
| `res.Json()` / `res.JsonArray()` / `res.Body` / `res.Status` | Inspect parsed JSON or raw response body |

---

## 5. Offline Headless Browser Hydration E2E (`BrowserSession`)

`Lyn.Testing.BrowserSession` verifies that your compiled JavaScript actually hydrates and responds to real DOM events:
1. Renders real SSR HTML from `LynApp`.
2. Loads Lyn's real minified runtime (`runtime/dist/lyn.js` + modules + tree-shaken `cs.json`) in Node.js via `test/dom_shim.mjs`.
3. Replays clicks, typing, HTML5 Drag-and-Drop, and mocked RPC responses.
4. Fails the test if any `console.error` occurs during hydration or interaction!
5. Gives up after `TimeoutSeconds` (default `60`): a page that keeps Node.js busy (for example endless live polling) is killed with a `TimeoutException` instead of hanging your test run.

```csharp
using Lyn.Http;
using Lyn.Testing;

var app = LynApp.FromDir("examples/taskboard");

var snap = new BrowserSession(app, "/")
    .MockRpc("moveTask", new List<Dictionary<string, object?>> {
        new() { ["id"] = 1, ["title"] = "Design .lyncs compiler", ["col"] = "done" }
    })
    .AssertSee("Sprint TaskBoard")
    .Type("input[placeholder='New task title...']", "Verify hydration")
    .DragAndDrop("[data-task-id='3']", "[data-col='done']")
    .AssertTitle("TaskBoard")
    .AssertNoErrors()
    .Run();
```

### Resetting Lyn Between Tests (`LynReset.All()`)

Lyn keeps some settings in static, process-wide places: the database connection, cached permissions, rate-limit counters, the live hub, cache, queue, schedule, storage disks, mail driver, auth settings and revoked tokens, and more. If one test sets these up and the next one doesn't, the second test can pass or fail because of the first. Put everything back to a fresh start between tests:

```csharp
using Lyn.Testing;

LynReset.All();   // like starting a new process: no DB, no grants, empty rate limits, default drivers
```

The built-in test runner calls `LynReset.All()` between test files.

### Running the Full Built-In `Lyn.Cs` Test Suite

Verify the entire framework (compiler, security checks, all 10 backend batteries, Admin/RBAC, LSP 3.17, UI Kit hydration, all showcase apps, and Node.js E2E Drag-and-Drop) with one command:

```bash
dotnet run --project tests/Lyn.Cs.Tests/Lyn.Cs.Tests.csproj -c Release
```

---

## Debug in VS Code

`lyncs new` writes `.vscode/launch.json`, `tasks.json` and `settings.json`. Open the project folder in VS Code, click left of a line number in a `.lyncs` file to set a breakpoint, open **Run and Debug**, choose an option and press F5:

| Option | Stops in | Port | Starts |
| --- | --- | --- | --- |
| **Lyn: full stack (server + browser)** | both | 8090 | `lyncs serve` under the .NET debugger, then Chrome |
| **Lyn: server only** | C# code that runs on the server: a page's first render, server functions, `src/*.cs` | 8090 | `lyncs serve` under the .NET debugger; open the page yourself |
| **Lyn: browser only** | event handlers | 8085 | `lyncs serve --reuse` (or the one that already runs), then Chrome |

You need Microsoft's C# extension for server code, and Chrome for browser code. `lyncs` must be on your `PATH` for **browser only**; otherwise write its full path in `tasks.json`.

- **Server options start `lyncs.dll` by its path**: `lyncs new` writes the path on your computer into `launch.json`. Change `program` when you move Lyn, or when a teammate has it elsewhere.
- **Where a line runs**: set a browser breakpoint on a statement inside a handler, such as `count = count + 1;` in `onClick={() => { ... }}`. A component's body stops on the server only, when the page renders. Expressions in markup and `call(...)` callbacks don't stop in the browser.
- **One debugger at a time**: if Chrome's DevTools are open too, both VS Code and DevTools stop. Close one of them.
- **`lyncs serve` keeps running** after you stop **browser only**, so the next start is quick. Close its terminal to stop it.
- **Source maps are for you only**: the dev server sends them only to a browser on the same computer. They name the `.lyncs` file on disk and contain the code of the event handlers, which the browser has anyway. Pages of `--prod` have none.

For a project that has no `.vscode` folder, add these three files. `.vscode/launch.json` (`program` is `lyncs.dll` in the folder you built or installed Lyn in, such as `src/Lyn.Cs.Cli/bin/Release/net11.0/lyncs.dll`):

```json
{
  "version": "0.2.0",
  "configurations": [
    {
      "name": "Lyn: full stack (server + browser)",
      "type": "coreclr",
      "request": "launch",
      "program": "/path/to/lyncs.dll",
      "args": ["serve", "--port", "8090"],
      "cwd": "${workspaceFolder}",
      "console": "internalConsole",
      "serverReadyAction": {
        "pattern": "App: +(https?://\\S+)",
        "action": "startDebugging",
        "name": "Lyn: browser for full stack"
      }
    },
    {
      "name": "Lyn: server only",
      "type": "coreclr",
      "request": "launch",
      "program": "/path/to/lyncs.dll",
      "args": ["serve", "--port", "8090"],
      "cwd": "${workspaceFolder}",
      "console": "internalConsole"
    },
    {
      "name": "Lyn: browser only",
      "type": "chrome",
      "request": "launch",
      "url": "http://127.0.0.1:8085",
      "webRoot": "${workspaceFolder}",
      "preLaunchTask": "lyncs serve",
      "skipFiles": ["**/_lyn/**"]
    },
    {
      "name": "Lyn: browser for full stack",
      "type": "chrome",
      "request": "launch",
      "url": "http://127.0.0.1:8090",
      "webRoot": "${workspaceFolder}",
      "presentation": { "hidden": true },
      "skipFiles": ["**/_lyn/**"]
    }
  ]
}
```

`.vscode/tasks.json`:

```json
{
  "version": "2.0.0",
  "tasks": [
    {
      "label": "lyncs serve",
      "type": "shell",
      "command": "lyncs serve --reuse",
      "options": { "cwd": "${workspaceFolder}" },
      "isBackground": true,
      "problemMatcher": {
        "owner": "lyn",
        "pattern": { "regexp": "^(__lyn_none__)(\\d+)(.*)$", "file": 1, "line": 2, "message": 3 },
        "background": {
          "activeOnStart": true,
          "beginsPattern": "^__lyn_none__$",
          "endsPattern": "^Lyn C# (\\S+ serving|dev server already running at) "
        }
      }
    }
  ]
}
```

`.vscode/settings.json` (VS Code otherwise refuses breakpoints in `.lyncs` files):

```json
{
  "debug.allowBreakpointsEverywhere": true
}
```

---

## Common Mistakes & Troubleshooting

**`/_lyn/studio` returns `404` when running inside Docker or behind Nginx**
Studio blocks non-loopback IPs and requests containing `X-Forwarded-For` / `X-Real-IP` by default for security. Keep Studio for local development (`127.0.0.1`), or only set `"studio_remote": true` on an isolated private dev environment.

**`BrowserSession` throws `node executable not found in PATH`**
`LynAppTester` runs 100% in .NET with zero external tools, whereas `BrowserSession` executes Lyn's JS runtime inside Node.js 20+. Install Node.js 20+ when running `BrowserSession` E2E tests.

**My `StudioPost` / `AdminPost` test fails with HTTP `403`**
Always use `t.StudioPost(...)` / `t.AdminPost(...)` (or manually pass `X-Lyn-Studio: 1` / `X-Lyn-Admin: 1`) so CSRF header checks succeed.

**Rate-limit test leaks across test cases**
`ServerRegistry` and `AdminPanel` track rate limits in process-wide buckets. Call `LynReset.All()` in your test setup (it clears those and every other process-wide setting), or just `ServerRegistry.ClearRateLimits()` and `AdminPanel.ClearRateLimits()`.

**A test passes alone but fails when the whole suite runs**
Another test left Lyn configured differently (a database connection, a cached permission, a mail fake). Call `LynReset.All()` at the start of each test.

---

## Practice Exercise (Try It Yourself)

1. Write a test using `LynAppTester` against your starter app that:
   - Calls `t.Get("/").AssertOk()`
   - Calls `t.Rpc("greet", "Student").AssertOk().AssertSee("Hello from C#, Student!")`
   - Calls `t.PostJson("/_lyn/rpc", new { fn = "greet", args = new[] { "x" } })` *without* `X-Lyn-Rpc: 1` and asserts HTTP `403`!
2. Run a `BrowserSession` test clicking `"Increment"` twice on `/` and asserting `"Count: 2"` and zero browser runtime errors.

---

## Next Steps

- [Editor Setup (`lyncs lsp`)](editors.md) — hook `lyncs lsp` into your favorite code editor.
- [Admin Console (`/_lyn/admin`) & Granular RBAC](admin.md) — compare dev-only Studio with production-ready Admin.
- [Limits & Trade-offs](limits.md) — understand `BrowserSession` vs. full Chromium testing.
