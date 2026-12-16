# Lyn Studio, LSP 3.17 & Automated Testing

---

## 1. Lyn Studio (`/_lyn/studio`) & Dev Error Page

Whenever `Config.Dev == true` (`lyncs serve`), **Lyn Studio** is served at `http://127.0.0.1:8080/_lyn/studio`:

- **Overview**: .NET runtime version, project paths, loaded components, islands, and redacted environment summary.
- **Routes & RPC Playground**: inspect every discovered page, `[Route]` endpoint, and server RPC — and execute RPC calls interactively with JSON arguments.
- **Auth & Impersonation**: switch active test accounts during development.
- **Permissions & RBAC**: live catalog of discovered Permission Objects (`<div permission="...">`, `[Permission]`, `isAllowed()`).
- **Queue & Diagnostics**: live `LynQueue` job counts and instant `lyncs check` compile diagnostics.

### Loopback & CSRF Protection
Studio refuses non-loopback client IPs (`127.0.0.1` / `::1`) and requires the `X-Lyn-Studio: 1` header for API actions, and is completely disabled when `Config.Dev == false` (`lyncs serve --prod`).

### `.lyncs`-Line-Mapped Dev Error Page (`DevErrorPage`)
Compile errors from Roslyn and runtime exceptions automatically map back through `LynSourceMap` to the exact `.lyncs` file, line, column, and highlighted source snippet.

---

## 2. Built-In LSP 3.17 Server (`lyncs lsp`)

`Lyn.Lsp.LspServer` speaks standard JSON-RPC 2.0 over stdio (`Content-Length` framing):

- **`textDocument/publishDiagnostics`** — live parse, security (`onclick`, `srcdoc`, private server calls), and Roslyn diagnostics mapped to exact `.lyncs` lines.
- **`textDocument/completion`** — C# attributes (`[Route]`, `[Auth]`, `[Permission]`, `[Admin]`, `[AdminField]`, `[RateLimit]`, `[Service]`), reactive hooks (`state`, `context`, `live`, `call`), and `__pe.cs.*` helpers.
- **`textDocument/hover`** — inline documentation on hover.
- **`textDocument/documentSymbol`** — outline of every component and server function in the file.
- **`textDocument/definition`** — jump to component or server function definitions.

See [Editor Setup](editors.md) for VS Code, Rider, Neovim, Zed, and Helix configs.

---

## 3. In-Process HTTP, RPC & Multipart Testing (`LynAppTester`)

Test pages, RPCs, auth gates, multipart uploads, Studio, and Admin APIs in milliseconds with zero listening sockets:

```csharp
using Lyn.Http;
using Lyn.Testing;

var app = LynApp.FromDir("examples/taskboard");
var t = new LynAppTester(app);

// SSR page test
t.Get("/")
 .AssertOk()
 .AssertSee("TaskBoard");

// Server RPC test
var res = t.Rpc("createTask", "Write unit tests").AssertOk();
var json = res.Json(); // { "ok": true, "result": { ... } }

// ActingAs authenticated user + Admin API
t.ActingAs(new Dictionary<string, object?> { ["id"] = 1, ["role"] = "admin" })
 .AdminGet("/api/schema")
 .AssertOk();

// Multipart file upload test
byte[] png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
t.PostMultipart("/api/upload",
    files: new() { ["file"] = ("demo.png", "image/png", png) })
 .AssertOk()
 .AssertSee("image/png");
```

---

## 4. Offline Headless Browser Hydration E2E (`BrowserSession`)

`Lyn.Testing.BrowserSession` renders real SSR HTML from `LynApp`, loads Lyn's actual minified browser runtime (`runtime/dist/lyn.js` + modules + tree-shaken `cs.json`) in Node.js via `test/dom_shim.mjs`, replays clicks, typing, HTML5 Drag-and-Drop, and RPC mocks, and verifies live DOM mutations and zero console errors:

```csharp
using Lyn.Testing;

var snap = new BrowserSession(app, "/")
    .AssertSee("Total: 0")
    .ClickText("Increment")
    .ClickText("Increment")
    .AssertSee("Total: 2")
    .AssertTitle("Clicks: 2")
    .AssertNoErrors()
    .Run();
```

Available fluent steps:
- `.MockRpc(fnContains, result, ok: true, error: null)`
- `.Click(cssSelector)` / `.ClickText(text, tag: "button")`
- `.Type(cssSelector, value)`
- `.DragAndDrop(sourceSelector, targetSelector)`
- `.AssertSee(text)` / `.AssertTitle(contains)` / `.AssertNoErrors(true)`
