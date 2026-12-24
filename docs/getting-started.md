# Getting Started, Config & `.env`

**What You'll Learn:** How to install the .NET SDK, build the `lyncs` CLI, scaffold a new project, write your first static and interactive `.lyncs` pages, call C# methods on the server from button clicks, handle URL parameters and 404s, configure `lyn.json` and `.env`, and run the 5 included showcase apps.

Lyn C# (`lyn-cs`) lets you write web pages as C# methods that return HTML-like markup directly inside `.lyncs` files:

```csharp
// ui/pages/hello.lyncs
public LynNode Hello() {
    return <h1>Hello from C# on .NET {Environment.Version}!</h1>;
}
```

Lyn compiles `.lyncs` files in-process using the **Roslyn C# compiler** already bundled inside your .NET SDK. It needs **0 external NuGet packages**, **no webpack or Vite bundler**, and **no Node.js** to run your application.

---

## Key Web Terms (Plain-English Glossary)

If you are newer to full-stack web development, keep these 6 terms in mind as you read:

| Term | Plain-English Meaning |
| --- | --- |
| **SSR (Server-Side Rendering)** | Your C# server runs the component and sends finished HTML to the browser right away. Search engines and slow devices see real content immediately. |
| **Island** | An interactive component on an otherwise static HTML page. Pages without interactive islands download **0 bytes** of component JavaScript. |
| **Hydration** | The moment the browser reads an island's initial JSON state from the HTML and attaches event listeners (`onClick`, `onInput`) so buttons work without full page reloads. |
| **RPC (Remote Procedure Call)** | Calling a C# method on the server directly from a browser button click. Lyn automatically posts the arguments to `POST /_lyn/rpc` and returns the result. |
| **Hot Reload (HMR)** | Saving a `.lyncs` file causes Lyn to recompile it into a fresh collectible .NET `AssemblyLoadContext` and update open browser tabs while keeping your input values and counters intact. |
| **Collectible `AssemblyLoadContext`** | A .NET feature that lets Lyn unload old compiled versions of your `.lyncs` files in development so memory does not grow forever while you edit code. |

---

## Requirements

- **.NET 11 SDK** (check with `dotnet --version`).
  - macOS: `brew install dotnet`
  - Linux or Windows: download from [dotnet.microsoft.com/download](https://dotnet.microsoft.com/download)
  - Make sure you install the **SDK** (which includes Roslyn), not just the bare ASP.NET runtime.
- *(Optional)* `sqlite3` CLI (already pre-installed on macOS and most Linux distributions) if you use SQLite without extra NuGet packages, or any ADO.NET driver (`Npgsql`, `Microsoft.Data.SqlClient`, `MySqlConnector`, `Microsoft.Data.Sqlite`).
- *(Optional)* Node.js 20+ only if you want to run offline headless browser E2E tests (`BrowserSession`) or rebuild `runtime/dist/*`.

You do **not** need npm, Node.js, Docker, or a database server to follow this entire guide.

---

## Step 1: Build the `lyncs` CLI Once

Clone `lyn-cs` and build the Release CLI once (zero NuGet downloads required):

```bash
git clone https://github.com/lynjsx/lyn-cs.git
cd lyn-cs
dotnet build src/Lyn.Cs.Cli/Lyn.Cs.Cli.csproj -c Release
./bin/lyncs version
```

Expected output:

```text
lyn-cs 0.9.0 (.NET 11.0.0)
```

If you prefer not to use `./bin/lyncs`, you can also run any command directly with `dotnet run --project src/Lyn.Cs.Cli -- <command>`.

---

## Step 2: Scaffold & Run Your First App

Create a new project folder called `hello-lyn`:

```bash
./bin/lyncs new hello-lyn
```

Expected output:

```text
Created Lyn C# (default) app in /path/to/lyn-cs/hello-lyn
Run: lyncs serve hello-lyn   (then open http://127.0.0.1:8080/)
```

Available scaffolding presets:

- *(default)* — Full-stack starter: a layout, an interactive home page with a `Counter` component, a 404 page and `app/LynStartup.cs`.
- `--minimal` — One page and its layout.
- `--api` — JSON API starter without pages: `ui/api/health.lyncs` (`GET /api/ping`) and `ui/api/items.lyncs` with its table's migration.
- `--saas` — The default starter plus a `/projects` CRUD page and its migration (`lyncs migrate` creates the table).

All of them use the [standard project layout](project-structure.md).

Here is the exact folder structure created by `./bin/lyncs new hello-lyn`:

```text
hello-lyn/
├── .env                    # APP_NAME, APP_ENV and a random APP_KEY that signs sessions (never commit it)
├── .gitignore              # Keeps .env, keys, *.sqlite, .lyn-cache/ and storage/ out of Git
├── lyn.json                # App configuration (name, folders, navigation, database, port)
├── app/
│   └── LynStartup.cs       # Runs once when the app starts: sessions, middleware, the database
├── database/
│   └── migrations/         # Migration classes (lyncs make:migration); app.sqlite appears on the first query
├── public/
│   └── style.css           # Static assets served directly at /style.css
└── ui/
    ├── components/
    │   └── Counter.lyncs   # A component the home page uses
    └── pages/
        ├── layout.lyncs    # Shared HTML document wrapper around every page
        ├── index.lyncs     # Home page answering GET /
        └── not_found.lyncs # The 404 page
```

Start the development server:

```bash
./bin/lyncs serve hello-lyn
```

Expected terminal output:

```text
Lyn C# 0.9.0 serving /path/to/lyn-cs/hello-lyn (.NET 11.0.0)
  App:           http://127.0.0.1:8080/
  Studio:        http://127.0.0.1:8080/_lyn/studio (loopback clients only)
  Lyn Admin UI:  http://127.0.0.1:8080/_lyn/admin
  Health:        http://127.0.0.1:8080/_lyn/health
  Startup:       Configure(app) ran
```

Open `http://127.0.0.1:8080/` in your browser:

- Click **Increment**: the counter updates instantaneously in the browser with zero network requests.
- Click **Call Server**: the browser calls the lowercase C# `greet("Lyn C#")` method on your server and updates the status text.
- Open `http://127.0.0.1:8080/_lyn/studio` to inspect your routes, components, RPC playground, and request profiler.

Keep this server running while you work through Steps 3 to 6. Press `Ctrl+C` whenever you want to stop it.

---

## Step 3: Write Your First Static Page (0 Bytes of JS)

Create a brand-new file at `hello-lyn/ui/pages/hello.lyncs`:

```csharp
// ui/pages/hello.lyncs

public LynNode Hello() {
    Page.title("Hello from Lyn C#");
    string dayName = DateTime.Now.DayOfWeek.ToString();

    return (
        <section class="card">
            <h1>Hello, Lyn C#!</h1>
            <p>Today is {dayName}, rendered cleanly on the server.</p>
            <p><a href="/">Back home</a></p>
        </section>
    );
}
```

Open `http://127.0.0.1:8080/hello` without restarting the server. Lyn detects the new file, compiles it via Roslyn, wraps it inside `ui/pages/layout.lyncs`, and serves finished HTML:

```html
<section class="card">
  <h1>Hello, Lyn C#!</h1>
  <p>Today is Wednesday, rendered cleanly on the server.</p>
  <p><a href="/">Back home</a></p>
</section>
```

Notice what makes this work:

- **No `class` boilerplate** (a [`namespace` line](components.md#a-namespace-for-each-file) is optional): Lyn automatically wraps each `.lyncs` file inside a generated `Lyn.Compiled.* : LynBase` class with `using Dict = Dictionary<string, object?>;` and all `Lyn.*` namespaces imported.
- **File path = URL**: `ui/pages/hello.lyncs` automatically becomes `GET /hello`.
- **Capitalized method = Component**: `public LynNode Hello()` returns a `LynNode` tree.
- **Automatic HTML escaping**: `{dayName}` is escaped automatically so user data containing `<script>` renders harmlessly as visible text.
- **Zero component JS**: Because `Hello()` uses no `state()` and no `on*` event handlers, Lyn emits **0 bytes** of component JavaScript for it.

---

## Step 4: Make It Interactive with `state()` and Server RPCs

Now create `hello-lyn/ui/pages/notes.lyncs` — a complete notes app combining browser reactivity, server storage, and input validation:

```csharp
// ui/pages/notes.lyncs

private static readonly List<string> _notes = new() { "Build my first Lyn C# app" };

public List<string> addNote(string text) {
    string clean = trim(text);
    validate(dict("note", clean), stringMap("note", "required|min:2|max:120"));
    lock (_notes) {
        _notes.Add(clean);
        return new List<string>(_notes);
    }
}

public LynNode NotesPage() {
    Page.title("My Notes");
    var notes = state(new List<string>(_notes));
    string draft = state("");
    string err = state("");
    int total = size(notes);

    return (
        <section class="card">
            <h1>Notes ({total})</h1>
            <form onSubmit={e => {
                e.preventDefault();
                try {
                    notes = addNote(draft);
                    draft = "";
                    err = "";
                } catch (Exception ex) {
                    var fe = fieldErrors(ex);
                    err = truthy(get(fe, "note")) ? str(get(fe, "note")) : ex.Message;
                }
            }}>
                <input
                    value={draft}
                    placeholder="Write a note..."
                    onInput={e => { draft = e.target.value; err = ""; }}
                />
                <button type="submit">Add Note</button>
            </form>
            {truthy(err) ? <p style="color:#dc2626">{err}</p> : null}
            <ul>
                {map(notes, n => <li key={n}>{n}</li>)}
            </ul>
        </section>
    );
}
```

Open `http://127.0.0.1:8080/notes`. Try submitting an empty note (you will see `"The note field is required."`), then type `"Learn Roslyn"` and submit.

### Where Does Each Line Run?

Understanding the server/browser boundary is the single most important skill in Lyn C#. Here is exactly where each line in `notes.lyncs` executes:

| Code in `notes.lyncs` | Runs On | Why |
| --- | --- | --- |
| `private static readonly List<string> _notes = ...` | **Server only** | Class field inside the compiled .NET assembly; never sent to the browser |
| `public List<string> addNote(string text)` | **Server RPC** | Lowercase `public` method called from `onSubmit`; browser posts to `POST /_lyn/rpc` |
| `var notes = state(new List<string>(_notes));` | **Server SSR -> Browser** | Initial value computed on server, serialized as JSON, then tracked reactively in the browser |
| `int total = size(notes);` | **Server SSR + Browser** | Derived local reading `notes`; computed during SSR and re-computed in JS when `notes` changes |
| `onInput={e => { draft = e.target.value; }}` | **Browser JS** | Compiled to minimal ES2020 JavaScript; updates `draft` locally with no server round-trip |
| `notes = addNote(draft);` inside `onSubmit` | **Browser -> Server RPC** | Compiled to `await __lyn.callServer("addNote", [s.draft])`; no `async`/`await` needed |

> **What Reaches the Browser (Security):**
> Only the initial values of `state(...)`, `context(...)`, `live(...)`, and any props/locals actually read by browser code are serialized into `<script type="application/json" data-pe-state="...">`. Server-only fields like `_notes`, database connections, and `private` methods never leave your .NET server. Always treat arguments passed to public lowercase RPC functions (`addNote`) as untrusted user input and validate them with `validate(...)`.

---

## Step 5: Dynamic URL Parameters & Custom 404 Page

### Pages with URL Parameters (`[id].lyncs`)

Put square brackets around a filename segment to capture URL parameters. Create `hello-lyn/ui/pages/users/[id].lyncs`:

```csharp
// ui/pages/users/[id].lyncs

public LynNode UserProfile(int id) {
    Page.title($"User #{id}");

    return (
        <section class="card">
            <h1>User Profile #{id}</h1>
            <p>Loaded dynamically from URL parameter <code>id = {id}</code>.</p>
            <p><a href="/">Back home</a></p>
        </section>
    );
}
```

Open `http://127.0.0.1:8080/users/42`. Lyn automatically matches `/users/42`, converts `"42"` into `int id`, and renders the page.

### Custom 404 Page (`not_found.lyncs`)

`hello-lyn/ui/pages/not_found.lyncs` is the page for addresses that don't exist. Replace what the starter put there with your own:

```csharp
// ui/pages/not_found.lyncs

public LynNode NotFound(string path = "") {
    Page.title("404 — Page Not Found");

    return (
        <section class="card">
            <h1>Page not found</h1>
            <p>No route matches <code>{path}</code>.</p>
            <p><a href="/">Return home</a></p>
        </section>
    );
}
```

Visit `http://127.0.0.1:8080/does-not-exist` — Lyn renders `NotFound` inside `layout.lyncs` with HTTP status `404`.

---

## Step 6: Check & Inspect Your App from the CLI

Before committing or deploying, run `./bin/lyncs check` to parse, analyze, and Roslyn-compile every `.lyncs` file:

```bash
./bin/lyncs check hello-lyn
```

Expected output:

```text
OK: 7 source files compiled cleanly (7 components, 4 pages, 0 endpoints)
```

List every discovered page route, REST endpoint, and server RPC:

```bash
./bin/lyncs list hello-lyn
```

Expected output:

```text
Pages (4):
  /                        -> <Home />  (ui/pages/index.lyncs)
  /hello                   -> <Hello />  (ui/pages/hello.lyncs)
  /notes                   -> <NotesPage />  (ui/pages/notes.lyncs)
  /users/:id               -> <UserProfile />  (ui/pages/users/[id].lyncs)
Endpoints (0):
Server RPCs, called from the browser (2):
  greet(string name)
  addNote(string text)
```

---

## Project Structure & Sharing Plain C# Code

As your app grows, organize files like this:

```text
my-app/
├── .env                    # Local secrets and config (NEVER commit to Git)
├── .gitignore              # Written by lyncs new: .env, keys, *.sqlite, .lyn-cache/, storage/
├── lyn.json                # Framework settings
├── app/                    # Plain C# classes compiled alongside ui/
│   ├── LynStartup.cs       # Runs once when the app starts
│   └── AppStore.cs         # Shared data stores, repositories, models
├── database/
│   └── migrations/         # Migration classes
├── public/                 # Static assets served as-is (/style.css, /logo.png)
└── ui/
    ├── api/
    │   └── endpoints.lyncs # [Route("/api/...")] JSON and file upload endpoints
    ├── components/
    │   └── Badge.lyncs     # Reusable UI components shared across pages
    └── pages/
        ├── layout.lyncs    # Root HTML layout wrapping pages
        ├── index.lyncs     # GET /
        ├── not_found.lyncs # Custom 404 page
        └── users/
            └── [id].lyncs  # GET /users/:id
```

- **Cross-file components**: Any capitalized component in `ui/` (including `ui/components/`) can be used as `<Badge />` from any other `.lyncs` file without extra `using` lines.
- **Plain C# helper classes**: Any `.cs` file placed under `app/` is compiled automatically by Roslyn alongside your `.lyncs` files — ideal for shared stores, domain models, and services (see `examples/site/app/SiteStore.cs` or `examples/kanban/app/KanbanStore.cs`).
- **The layout is the same in every Lyn port**: [Project structure and lyn.json](project-structure.md) describes each folder, and how to move a project from `src/`.
- **Static files**: Files in `public/` are served at matching paths (`public/style.css` -> `/style.css`). Path traversal (`..`), dotfiles and dot-folders (`/.env`, `/.git/config`), and anything reached through a symlink (the file itself or any folder between it and `public/`) return `404`, and `.svg` files receive `Content-Security-Policy: sandbox`.

---

## `lyn.json` Reference

Every setting below is loaded by `LynConfig.Load(dir)` (all paths are relative to the folder containing `lyn.json`):

| Key | Type | Default | What It Does |
| --- | --- | --- | --- |
| `name`, `sources`, `pages`, `components`, `public`, `cache`, `navigation`, `bootstrap`, `database`, `migrations`, `port` | | | The keys every Lyn port has: see [Project structure and lyn.json](project-structure.md#lynjson) |
| `rpc_path` | `string` | `"/_lyn/rpc"` | HTTP endpoint path for server RPC calls |
| `live_path` | `string` | `"/_lyn/live"` | HTTP/SSE endpoint path for `live()` subscriptions |
| `asset_base` | `string` | `"/_lyn/assets"` | URL prefix serving Lyn's browser runtime modules |
| `dev` | `bool` | `true` | Enables hot reload and detailed error overlays; forced `false` in production env |
| `studio` | `bool` | `true` | Enables `/_lyn/studio` in dev mode; forced `false` in production env |
| `studio_remote` | `bool` | `false` | Opens Studio in dev to everyone who can reach the server, not only [this computer](studio-lsp-testing.md#who-counts-as-this-computer) (keep `false` unless nobody else can) |
| `studio_hosts` | `string[]` | `[]` | Extra allowed `Host` header names for Studio and local dev admin (not for the quick admin sign-in) |
| `csrf` | `bool` | `true` | Enforces same-site `Sec-Fetch-Site`/`Origin` and `X-Lyn-Rpc` CSRF checks |
| `service_only` | `bool` | `false` | Restricts node to signed microservice RPCs (`LYN_SERVICE_SECRET` required) |
| `max_body_bytes` | `long` | `10485760` | Maximum HTTP request body size in bytes (default 10 MB; oversized returns HTTP `413`). Applies to uploads and forms |
| `max_json_bytes` | `long` | `1048576` | Smaller limit for RPC calls and JSON bodies (default 1 MiB; oversized returns HTTP `413`) |
| `max_live_streams` | `int` | `1000` | Most live event streams open at once; more get HTTP `503`. `0` means no limit |
| `trusted_proxies` | `string[]` | `[]` | IPs or CIDR ranges of your reverse proxies (`["10.0.0.0/8", "::1"]`). Only these may set the client IP (`X-Forwarded-For`), HTTPS (`X-Forwarded-Proto`) and host (`X-Forwarded-Host`). Also `LYN_TRUSTED_PROXIES` (comma-separated) |
| `redirect_hosts` | `string[]` | `[]` | Other hosts `Page.redirect(...)` may send users to (`["pay.example.com"]`); any other host goes to `/` |
| `hsts` | `bool` or `long` | off | `true` sends `Strict-Transport-Security: max-age=31536000; includeSubDomains` on HTTPS responses; a number sets the max-age in seconds |
| `login_path` | `string?` | `null` | Redirect target when an unauthenticated user visits an `[Auth]` page (appends `?next=...`) |

> **Production Safety:** Whenever `LYN_ENV`, `APP_ENV`, `ASPNETCORE_ENVIRONMENT`, or `DOTNET_ENVIRONMENT` names anything but `local`, `development`, `dev`, `test` or `testing` (so `production`, but also `staging` or a typo, which the terminal names once) — or when started with `lyncs serve --prod` — `Dev` and `Studio` are forcibly disabled regardless of `lyn.json`. This holds however the config is made: `LynConfig.Load(dir)`, `new LynConfig(dir)`, or a config you pass to `new LynApp(...)`.

A `lyn.json` for an app running behind Nginx on HTTPS that sends users to a payment page might look like this:

```json
{
  "name": "Koto Tea",
  "trusted_proxies": ["127.0.0.1"],
  "redirect_hosts": ["pay.example.com"],
  "hsts": true,
  "max_json_bytes": 2097152
}
```

---

## Environment Variables & `.env` (`LynEnv`)

`LynConfig.Load(dir)` automatically loads `<project>/.env` into `Lyn.Env.LynEnv` if present — no external `dotenv` package required. Real OS environment variables always take precedence over `.env` unless `overrideExisting: true` is passed.

Example `.env`:

```dotenv
APP_ENV=local
APP_KEY=replace-with-at-least-32-random-bytes-of-hex
REDIS_HOST=127.0.0.1
REDIS_PORT=6379
```

Variables Lyn itself reads:

| Variable | What It Does |
| --- | --- |
| `LYN_APP_SECRET`, or `APP_KEY` when it isn't set | Key that signs sessions, API tokens, the Admin cookie and temporary file URLs. Must be **at least 32 bytes** in production: with a shorter (or missing) one, every sign-in, session check and signed link throws `InvalidOperationException`. Generate one with `openssl rand -hex 32` |
| `LYN_ENV` / `APP_ENV` / `ASPNETCORE_ENVIRONMENT` / `DOTNET_ENVIRONMENT` | `local`, `development`, `dev`, `test` and `testing` are development; `production`, and every name Lyn doesn't know, turns off dev mode and Studio |
| `APP_NAME` | Yours to use (`env("APP_NAME")`); Lyn takes the app's name from `lyn.json` |
| `LYN_TRUSTED_PROXIES` | Same as `lyn.json` `"trusted_proxies"`, comma-separated (`10.0.0.0/8,127.0.0.1`) |
| `LYN_SCHEDULE_TZ` | Time zone cron entries are read in (`America/New_York`, `UTC`); see [Scheduled Tasks](schedule.md#time-zones--daylight-saving-time) |
| `LYN_SERVICE` / `LYN_SERVICE_SECRET` | Microservice name and shared signing key; see [Microservices](microservices.md) |

### `LynEnv` API Reference

| Method | Return Type | Behavior |
| --- | --- | --- |
| `LynEnv.Load(path, overrideExisting: false)` | `void` | Parses `KEY=value` lines (supports `#` comments, `export `, single/double quotes, inline ` #` comments, also behind a quoted value) |
| `LynEnv.Get(key, fallback: null)` | `string?` | Reads OS env first, then loaded `.env`, then `fallback` |
| `LynEnv.GetInt(key, fallback: 0)` | `int` | Parses integer value or returns `fallback` |
| `LynEnv.GetBool(key, fallback: false)` | `bool` | `true` for `1`, `true`, `yes`, `on`; `false` for `0`, `false`, `no`, `off` |
| `LynEnv.Require(key)` | `string` | Returns value or throws `InvalidOperationException` if missing/empty |
| `env("KEY", "fallback")` | `string?` | Shortcut available inside every `.lyncs` file (`LynBase`) |

Inside `.lyncs` files you can also read dot-path runtime configuration via `config("app.name", "Lyn")` backed by `LynConfig.Set(...)` and `LynConfig.LoadDict(...)`.

> **Security:** Never commit `.env` to Git (the `.gitignore` written by `lyncs new` already excludes it), and never place `.env` inside `public/` (dotfiles there return `404` anyway). Keys containing `SECRET`, `TOKEN`, `PASS`, `KEY`, `CREDENTIAL`, `AUTH`, `PRIVATE`, `DSN`, or `DATABASE_URL` are automatically redacted in **Lyn Studio -> Overview -> Environment**.

---

## Run the 5 Included Showcase Apps

Explore full working apps right away — each runs with zero external dependencies and includes Studio (`/_lyn/studio`) and Admin (`/_lyn/admin`):

```bash
# 1. Koto Tea & Craft — multi-page storefront, 0-byte-JS About page, cart drawer, checkout
./bin/lyncs serve --dir examples/site --admin --port 8080

# 2. BayaniCoop — cooperative finance portal (Dashboard, Savings, Loans, Approvals)
./bin/lyncs serve --dir examples/coop --admin --port 8080

# 3. ShiftGrid — hospital shift roster (Weekly Grid, Open Pool, >40h overtime alerts)
./bin/lyncs serve --dir examples/roster --admin --port 8080

# 4. SprintFlow — multi-page Drag-and-Drop Kanban, WIP alerts, Sprints, Insights
./bin/lyncs serve --dir examples/kanban --admin --port 8080

# 5. TaskBoard — compact Kanban + live() + call() upload progress + CSV Import + RBAC
./bin/lyncs serve --dir examples/taskboard --admin --port 8080
```

---

## Embedding `Lyn.Cs` in Your Own `.NET` Console App

Add a project reference to `src/Lyn.Cs/Lyn.Cs.csproj` and launch a standalone server in 6 lines of C#:

```csharp
using Lyn.Admin;
using Lyn.Http;

var app = LynApp.FromDir(Directory.GetCurrentDirectory());
app.Admin(new AdminPanel.Config { Title = "My App Admin" });

using var server = new DevServer(app, host: "127.0.0.1", port: 8080);
server.Start();
Console.WriteLine($"Serving {server.BaseUrl}");
Console.ReadLine();
```

To embed `.lyncs` islands inside an existing ASP.NET Core / Razor application, see [ASP.NET Core & Razor Integration](aspnetcore.md).

---

## Common Mistakes & Troubleshooting

**`Unable to locate .NET SDK Roslyn compiler`**
Install the full **.NET 11 SDK** (not just the runtime) and ensure `dotnet` is on your `PATH` (or set `DOTNET_ROOT` to your SDK installation directory). Run `dotnet --list-sdks` to verify.

**My new `.lyncs` page returns `404 Not Found`**
Check two things: (1) the file must be inside `ui/pages/` (or the `pages` folder `lyn.json` names) and end in `.lyncs`, and (2) the component method name must start with a **Capital letter** (`public LynNode About()`, not `about()`). Run `./bin/lyncs list` to confirm what routes Lyn discovered.

**Compile error when using JavaScript backticks `` `Hello ${name}` ``**
Inside `.lyncs` files, write valid C# interpolated strings `$"Hello {name}"`. The compiler translates `$"..."` into JavaScript template literals automatically for browser code.

**Compile error on `validate(dict(...), dict(...))`**
`validate` expects `Dictionary<string, object?>` for data and `Dictionary<string, string>` for rules. Use `stringMap(...)` for the second argument: `validate(dict("email", email), stringMap("email", "required|email"))`.

**Form submission reloads the entire page**
Add `e.preventDefault();` at the start of your `onSubmit={e => { e.preventDefault(); ... }}` handler.

**Compile error: `onclick={...} would put data into an inline script`**
HTML event handlers in `.lyncs` must be **camelCase**: write `onClick={...}`, `onInput={...}`, `onSubmit={...}` — never lowercase `onclick={...}`.

**`Port 8080 is already in use` when starting `lyncs serve`**
Another server is already listening there. Pass a different port with `./bin/lyncs serve --port 8090`, or set `"port"` in `lyn.json`.

**A change to `app/LynStartup.cs` has no effect**
`.lyncs` files and the C# files in `app/` recompile on the next request in dev mode, but `Configure` runs only once, when the app starts. Restart `lyncs serve`.

---

## Practice Exercise (Try It Yourself)

1. In `hello-lyn/ui/pages/notes.lyncs`, add a `public List<string> clearNotes()` server function that clears `_notes` and returns an empty `List<string>`.
2. Add a `<button onClick={() => { notes = clearNotes(); }}>Clear All</button>` button next to the form (only shown when `total > 0`).
3. Run `./bin/lyncs check hello-lyn` to verify zero compile errors, then test it in the browser and inspect the `clearNotes` RPC call in `/_lyn/studio`.

---

## Next Steps

- [Components, State & Server Functions](components.md) — deep dive into JSX syntax, `state()`, derived locals, `call()`, `onMount`, and Drag-and-Drop.
- [Common Snippets & Cookbook](snippets.md) — 12 complete copy-paste recipes.
- [Pages, Layouts & SPA Navigation](pages.md) — nested layouts, dynamic routes, `Page.*`, and `navigate()`.
- [CLI & Scaffolding (`lyncs`)](cli.md) — every `lyncs` command and option.
