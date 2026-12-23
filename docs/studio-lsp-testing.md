# Lyn Studio, Hot Reload, LSP 3.17 & Testing

**What You'll Learn:** How to inspect live routes, RPCs, database tables, queues, live events, scheduled tasks, sent mail, and requests in **Lyn Studio (`/_lyn/studio`)**, how collectible Roslyn **Hot Reloading (HMR)** updates open browser tabs while preserving state across saves, how the built-in **LSP 3.17** server powers editor diagnostics, and how to write fast automated backend and browser E2E tests using **`LynAppTester`** and **`BrowserSession`**.

---

## 1. Lyn Studio (`/_lyn/studio`) & `.lyncs`-Mapped Dev Error Page

Whenever `Config.Dev == true` and `Config.Studio == true` (the default with `./bin/lyncs serve`), **Lyn Studio** is served automatically at `http://127.0.0.1:8080/_lyn/studio`.

The page and its JSON API are [the same in every Lyn port](https://github.com/lynjsx/lyn-php/blob/main/docs/studio-api.md).

### What Is in It

| Tab | What you can see and run |
| --- | --- |
| **Overview** | Health & Summary: .NET and `lyn-cs` versions, counts of pages, endpoints, server functions and components, build time. Environment: the variables loaded from `.env`, with the middle of secrets hidden (below). Cache: the entries of the `LynCache` store, delete one or all |
| **Routes & RPC** | Every page, `[Route]` endpoint and server function with its parameters and guards, `[Service]` functions and where they run, and the RPC Playground that calls a function |
| **Components** | The component graph: every component with its props, what it renders, the pages and their layouts, and who reads or writes each context (see below) |
| **Auth & Middleware** | Sign in as another user, the protection of each route (`[Auth]`, `[Permission]`, `[RateLimit]`, `[Middleware]`), and the `app.Use(...)` stack |
| **Database** | Tables with their columns and rows, the SQL Runner, migrations (run, roll back the last batch), and Queue & Jobs (work, retry, remove). With a second connection you choose one above the tables, the SQL and the migrations (below) |
| **Activity** | Live events, scheduled tasks with **Run now**, and the mail the app sent ([below](#activity-live-events-scheduled-tasks-and-mail)) |
| **UI & Generator** | The built-in components, components from GitHub, the CRUD generator, and exporting and installing one component |
| **Profiler** | The last 80 requests: status, time, SQL queries with their times, session and `live()` details; page loads, server functions and errors apart |
| **Diagnostics** | Every error with its file and line, and each file that was checked with the size of its browser code |

### Environment, SQL Runner and Profiler

- **Environment** lists what was read from `.env`. A sensitive value arrives with its middle hidden (`sk_l••••••••3f9a`; values under 8 characters are hidden whole). **Unmask** and **Copy** fetch it from `POST /_lyn/studio/api/env/reveal`, which only Studio's own page can call and which gives only values that came from `.env`.
- **SQL Runner** runs one read-only statement (`SELECT`, `WITH`, `VALUES`, `EXPLAIN`, read-only `PRAGMA`s) and shows its first 200 rows. Anything that could change data isn't run until you tick **Allow write queries**. A transaction you `BEGIN` and don't end in the same statement is rolled back, so it can't stay open in the app's connection.
- **Several connections** (`LynDb.Connect("storage/reports.sqlite", name: "reports")`, `LynDb.Register(...)`, `LynDb.ConnectAdo(..., name: "reports")`): choose one above the tables, the SQL and the migrations. One that isn't the default shows no row counts, because it may be a very large database, and its migrations are only listed: `lyncs migrate` and Studio run them on the default connection. A name that isn't connected is an error; the default never stands in for it.
- **Profiler** keeps its entries in memory. A bound value that goes to a sensitive column (`password`, `token`, ...) or is compared with one is hidden, and so is one whose column the statement doesn't name (`INSERT INTO users VALUES (?, ?)`); so are such fields in bodies, headers and addresses. A statement of more than 100,000 characters is cut, and says so.
- **Error messages** in Studio and the Admin Console don't show the password of an address (`redis://••••••••@cache:6379`, also without the `redis://`), a `password=...`, or the value of a secret in `.env`.

### Activity: live events, scheduled tasks and mail

- **Live Hub** lists the channels named in `Allow(...)` and `Channel(...)`, those a page listens to, and those that had an event, with the latest 50 events (each payload up to 8 KB). The form sends one as `liveNotify` does, so open pages react. You see the events and open streams of this server process only, also with Redis or Mercure, and the page says so.
- **Schedules** lists the tasks of `LynSchedule` with their next and last run. An expression that can't be read is shown as an error: that task never runs. `lyncs serve` starts tasks when they are due only with `--worker`; otherwise `lyncs schedule:work` does.
- **Run now** runs one task, once, away from the request, so nobody is signed in there. Under `lyncs serve` it gets a process of its own that loads the app: a task that crashes, calls `Environment.Exit` or takes long doesn't take the server with it. The task must be registered in `app/LynStartup.cs`. An app that your own program hosts (ASP.NET Core, a `Program.cs`) runs it on a thread of that program, and there a crash takes the server along; with `LYN_CLI` set to the path of `lyncs`, and the tasks in `app/LynStartup.cs`, it gets a process of its own too. Studio waits up to 30 seconds and then says that it is still running. What the task prints goes to the server's log.
- **Sent Mail** shows each message given to the mail driver, what became of it, its text and headers, and its HTML in a frame that runs no scripts and loads nothing.

**Mails and last runs are kept in files**, so that you also see what `lyncs queue:work`, `lyncs schedule:work` and `lyncs schedule:run` did. They are in the cache folder's `studio/` (`.lyn-cache/studio/`), which only you can open: the last 50 mails (at most 8 MB; of each, up to 256 KB of text and of HTML) for 24 hours. A mail can hold a link that signs somebody in: **Clear** deletes them. Nothing is kept in production, in a test run (`dotnet test`, or a program whose name ends in `.Tests`), with `"studio": false`, on another computer than the one where Studio was opened, or when Studio hasn't been used for a day. On Windows the folder has the rights of the project's folder.

Lyn C# has no durable workflows and no traces, so Studio has no pages for them.

### Components from GitHub

- **UI & Generator** lists the components of [lynjsx/cs-components](https://github.com/lynjsx/cs-components) or of another public repository: from its `registry.json`, or else from its files (`components/<Category>/<Name>/component/<Name>.lyncs`, with `demo/`, `docs/` and `faq/` beside it).
- **Install** writes the version you looked at, not what the branch has become since, and records its commit and SHA-256 in `lyn-ui.lock.json`. A download that doesn't match that record is refused. `lyncs ui:add owner/repo:path` does the same.
- **A demo is somebody else's code, and showing it runs it.** Studio asks first when the repository isn't the default one. The demo runs in a .NET process of its own, in the operating system's sandbox:

  | | macOS | Linux | Windows and others |
  | --- | --- | --- | --- |
  | How | `/usr/bin/sandbox-exec`, always there | bubblewrap: `apt-get install bubblewrap` or `dnf install bubblewrap` (`/usr/bin/bwrap`) | the demo isn't run, and Studio says so (WSL is Linux) |
  | Files whose content it can read | .NET's, Lyn's, the demo's and the system's own; with Homebrew's .NET, all that Homebrew installed | `/usr`, the libraries, .NET, Lyn and the demo | |
  | Files it can write | none | none | |
  | Connections, also to this computer | none | none | |
  | Other programs | none | those in `/usr` and `/bin`, inside the same sandbox | |

  Where Linux doesn't let bubblewrap start (Ubuntu 24.04 restricts it by default, and so do many containers), the demo isn't run either, and Studio shows what bubblewrap said.

  Before any of it is loaded, Lyn also checks everything the compiled code names against a list of what computes: files, connections, processes, threads, reflection, native code, the environment, `LynEnv`, `LynDb` and the request aren't on it, and Studio names the first one it finds. The process gets no value of `.env` and only the few environment variables .NET needs (`PATH`, the language, the time zone); it has 10 seconds for the demo's code (30 with .NET's start and the compiler), 400 MB for its objects and 4 MB of output, read from a pipe. Studio shows the page in a sandboxed frame that can't reach Studio or your cookies.

  **What the sandbox doesn't keep from it:** on macOS, whether a file exists, its size and its dates, and general facts about the computer (its name, its processors); on Linux, the programs and libraries under `/usr` and the kernel's version. The processor time of those 30 seconds is the demo's. And a sandbox can have holes nobody knows of yet. Look at the source (the preview shows it) of a repository you don't know, above all before you **install** a component: then it is code of your app, with no sandbox.

### Components: the component graph

- Every component of the project as a box: pages (with their route), layouts and components, in columns from the pages to what they render.
- **Renders**: an arrow from a component to each component it uses, labelled with the props it passes (`title, count, children`). Tags inside `{...}` count too (`{map(rows, r => <Row item={r} />)}`). A layout's dashed arrow points to the pages it wraps.
- **Contexts**: shared browser state (`List<Dict> cart = context("cart", new List<Dict>())`) and values that stay on the server as round boxes. An orange arrow goes from each component that writes a context (a handler assigns to the variable: `cart = concat(cart, item)`), a dotted one to each component that only reads it.
- A key is server context when `ContextStore.Define("key", ..., serverOnly: true)` keeps it out of the browser, or when code only uses it through the store (`ComponentContext.Current.ContextStore.Get("key")` reads, `.Set(...)` writes). `ContextStore.Define` in your startup class (`app/LynStartup.cs`) counts as a writer, with its default value.
- Click a box for its details: the props with their types and defaults, what it renders and with which props, who renders it (and a required prop they leave out), the layouts around it, and its contexts. Clicking a context lists who writes and who reads it.
- The list on the left filters by name, route or file; scroll to zoom and drag to move. Components that nothing renders, and files that don't compile, are listed when nothing is selected (the rest of the graph is still drawn).
- `GET /_lyn/studio/api/graph` answers the same data as JSON: `{components: [{id, name, file, line, kind, route, layouts, props: [{name, type, required, default}], renders: [{component, tag, props, line}], contexts: [{id, key, kind, access, variable}]}], contexts: [{id, key, kind, default, readers, writers}], problems: [{file, line, message}]}`. A component's `id` is its name (component names are unique in a Lyn C# app). Every Lyn port answers it in this shape and draws it with the same view.

### Studio Security Defaults

- **Strictly development-only**: `Config.StudioEnabled()` evaluates `Dev && Studio && !IsProductionEnv()`. Setting `LYN_ENV=production` or passing `--prod` removes `/_lyn/studio` completely, unless the app opens it with a guard (below).
- **Only for you, at this computer**: Studio answers only a visitor [at this computer](#who-counts-as-this-computer) who opens it at `localhost`, `*.localhost`, a loopback address or a name in `"studio_hosts"`, unless `"studio_remote": true` is explicitly configured. Anyone else gets a `403` that says why. `LYN_STUDIO_HOSTS` in `.env` (comma-separated) adds names too.
- **For others, or in production, only with a guard of yours**: `app.UseStudio(req => LynAuth.Can("studio"), "admin.example.com");` in the startup class. The host names are optional. Studio runs SQL, signs in as other users and writes files into the project, so ask for more than a signed-in user.
- **No requests from other sites**: Studio refuses any request (GETs included) marked `Sec-Fetch-Site: cross-site` or carrying an `Origin` that isn't a local host, so a web page you visit can't read or drive Studio. `Access-Control-*` headers added by your app's CORS middleware are removed from Studio responses.
- **Impersonation stays in your browser**: it is kept in a signed cookie for one hour and applies only to the browser that started it, not to everyone using the dev server. It ends when the account is deleted.
- **CSRF header guard**: Everything that changes something takes only `POST` with `X-Lyn-Studio: 1` from the same site. A body that isn't a JSON object is a `400`, and a field of the wrong type a `422` that names it; `allowWrite` and `force` are on only for `true`.
- **Automatic secret redaction**: Environment keys and JSON body fields matching `SECRET`, `TOKEN`, `PASS`, `PWD`, `KEY`, `CREDENTIAL`, `AUTH`, `PRIVATE`, `DSN`, `DATABASE_URL`, `CONNECTION`, `SALT`, `SIGN`, `COOKIE`, `SESSION`, or `CERT` — plus credentials inside `scheme://user:pass@host` URLs — are masked with `••••••••` (in the Environment view, only the middle of a secret is hidden). `PWD`, `OLDPWD` and `SSH_AUTH_SOCK` hold paths, not secrets.

### Who Counts as This Computer

Studio, hot reload (`/_lyn/hmr`), the Admin Console without a sign-in and its quick sign-in answer only a visitor at this computer:

- the connection comes from `127.x.x.x` or `::1`, **and**
- every address in the headers that tunnels and proxies send is this computer's too: `X-Forwarded-For`, `X-Real-IP`, `CF-Connecting-IP`, `True-Client-IP`, `X-Client-IP`, `X-Cluster-Client-IP`, `Fly-Client-IP`, `Forwarded`, and other names that end like these. A value that isn't an address counts as someone else. `X-Forwarded-Host` and the `host=` of `Forwarded`, if sent, must be a local name or the same as `Host`.

A tunnel such as ngrok or cloudflared connects from `127.0.0.1` for visitors anywhere, and these headers tell. A header never makes a visitor local, and `trusted_proxies` plays no part in this.

**What Lyn can't detect:** something that passes on no address looks just like your own browser, and opens these tools to its visitors. Don't put one of these in front of a development server that others can reach:

- raw TCP forwards: `ssh -R`, `ngrok tcp`, or a router's port forward that ends at such a relay on this computer;
- a proxy that isn't set to pass the address on, such as nginx with only `proxy_pass`.

**A proxy of your own on this computer** has to send the visitor's address and keep the `Host`. In nginx:

```nginx
proxy_set_header Host $host;
proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
```

Apache sends the address by itself, and needs `ProxyPreserveHost On`. Add a name other than `localhost` to `"studio_hosts"`.

**In an ASP.NET Core app**, leave `app.UseForwardedHeaders(...)` off in development: see [ASP.NET Core](aspnetcore.md#common-mistakes--troubleshooting).

### `.lyncs`-Line-Mapped Dev Error Page (`DevErrorPage`)

Because Lyn compiles `.lyncs` files into C# with embedded PDB debug symbols and registers exact line maps in `LynSourceMap`, both Roslyn compile errors and runtime exceptions automatically map back to the original `.lyncs` filename, line number, column, and highlighted source code snippet — never leaving you guessing inside generated C#. Inside JSX, an error names the line of the element or `{expression}` it is in; its column counts from the start of that element's generated code, so trust the line first. An exception's stack shows the `.lyncs` line of each of your frames (a page, a component, a server function), and the `ref` line in the log names the first of them.

The page is for you alone: only a visitor [at this computer](#who-counts-as-this-computer) gets the message, the source code, the paths and the stack, and passwords and keys in them are masked. Everybody else gets a plain error page with the `ref`, and so does everybody in production.

---

## 2. Hot Reloading (HMR) Walkthrough

Saving a `.lyncs` or `.lcs` file during `./bin/lyncs serve` updates your running server and open pages without restarting `dotnet` or losing your place in the browser.

### What Happens Step-by-Step When You Save a `.lyncs` File

1. **Change detection**: `LynProject.ReloadIfChanged()` compares file modification timestamps across the source folders, `app/` and the migrations. (`lyn.json` is read once: restart `serve` after changing it.)
2. **In-process Roslyn compilation**: `RoslynCompiler.Compile(...)` compiles all `.lyncs` files (plus the C# files of `app/`) in memory using the .NET SDK's `Microsoft.CodeAnalysis.CSharp.dll` into a fresh `CollectibleContext` (`AssemblyLoadContext(isCollectible: true)`).
3. **Zero-leak unload**: The previous `AssemblyLoadContext` is unloaded cleanly (`prev.Unload()`), freeing old compiled types, and the fingerprint at `GET /_lyn/hmr` changes (`{ "code": "...", "css": "..." }`; in development and [at this computer](#who-counts-as-this-computer) only).
4. **In-place browser swap (`hmr.js`)**: A page rendered for you in development carries `<meta name="lyn-hmr" content="/_lyn/hmr">` and `hmr.js`, which asks for the fingerprint twice a second while the tab is visible. When it changes:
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

## Common Mistakes & Troubleshooting

**`/_lyn/studio` returns `404` when running inside Docker or behind Nginx**
Studio answers only a visitor [at this computer](#who-counts-as-this-computer): a container sees your browser's address on Docker's network, and a proxy may say that the visitor is elsewhere. Keep Studio for local development (`127.0.0.1`), or only set `"studio_remote": true` on an isolated private dev environment.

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
