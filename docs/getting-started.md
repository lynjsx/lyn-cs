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

The **.NET 11 SDK** (the SDK, not only the runtime: Lyn compiles your pages with its Roslyn compiler), and the `sqlite3` program
for the SQLite database of a new app. With another database you need its ADO.NET driver instead.

```bash
# Ubuntu 24.04 and newer: .NET 11 is in Ubuntu's backports archive, not in the usual packages
sudo add-apt-repository ppa:dotnet/backports && sudo apt install dotnet-sdk-11.0 sqlite3 git

# macOS, which has git and sqlite3
brew install dotnet
```

For Debian, other systems and Windows: [dotnet.microsoft.com/download](https://dotnet.microsoft.com/download).

Nothing else: no npm, Node.js, Docker or database server. (Node.js 20+ is only for offline browser tests with `BrowserSession`,
and to rebuild `runtime/dist/*`.)

---

## Step 1: Install the `lyncs` Command

```bash
git clone --branch v0.10.1 https://github.com/lynjsx/lyn-cs.git ~/lyn-cs
mkdir -p ~/.local/bin && ln -s ~/lyn-cs/bin/lyncs ~/.local/bin/lyncs
export PATH="$HOME/.local/bin:$PATH"          # and the same line in ~/.profile or ~/.zshrc
lyncs version
```

The first `lyncs` builds Lyn itself, which takes some seconds. No NuGet package is downloaded.

```text
lyn-cs 0.10.1 (.NET 11.0.1)
```

To update, run `git fetch --tags && git checkout v<new version>` in `~/lyn-cs`, then
`dotnet build src/Lyn.Cs.Cli/Lyn.Cs.Cli.csproj -c Release` there, and restart your servers. The
[releases](https://github.com/lynjsx/lyn-cs/releases) say what changed.

---

## Step 2: Scaffold & Run Your First App

```bash
lyncs new my-app
cd my-app
lyncs migrate
lyncs serve
```

`lyncs new` prints the steps after it too, written for your machine:

```text
Created Lyn C# (default) app in /home/you/my-app

Next:
  cd my-app
  lyncs migrate
  lyncs serve

App:    http://127.0.0.1:8080/
Studio: http://127.0.0.1:8080/_lyn/studio
```

`lyncs migrate` makes the table with the accounts. In a folder without an app, `lyncs` says so and makes nothing.

Available scaffolding presets:

- *(default)* — A home page with a `Counter` component, accounts (`/register`, `/login`, sign-out), a `/dashboard` for people who are signed in, a 404 page and `app/LynStartup.cs`.
- `--minimal` — One page and its layout, without a table: there is nothing to migrate.
- `--api` — JSON API starter without pages: `ui/api/health.lyncs` (`GET /api/ping`) and `ui/api/items.lyncs` with its table's migration.
- `--saas` — The default starter plus `/projects`, where everybody has their own, and `/settings` for the name and the password.

All of them use the [standard project layout](project-structure.md).

Here is the exact folder structure created by `lyncs new my-app`:

```text
my-app/
├── .env                    # APP_NAME, APP_ENV and a random APP_KEY that signs sessions (never commit it); only you can read it
├── .gitignore              # Keeps .env, keys, *.sqlite, .lyn-cache/, storage/, build/ and dist/ out of Git
├── lyn.json                # App configuration (name, folders, navigation, database, port)
├── app/
│   ├── LynStartup.cs       # Runs once when the app starts: sessions, middleware, who is an admin
│   └── Accounts.cs         # Sign-up and sign-in
├── database/
│   └── migrations/         # Migration classes: the table users is there; app.sqlite appears on the first query
├── public/
│   └── style.css           # Static assets served directly at /style.css
└── ui/
    ├── api/
    │   └── account.lyncs   # [Route] endpoints: here, where the forms are sent
    ├── components/
    │   └── Counter.lyncs   # A component the home page uses
    └── pages/
        ├── layout.lyncs    # The menu and frame of every page
        ├── index.lyncs     # Home page answering GET /
        ├── login.lyncs     # /login, and register.lyncs is /register
        ├── dashboard.lyncs # /dashboard, only for people who are signed in
        └── not_found.lyncs # The 404 page
```

`lyncs serve` says where everything is:

```text
Lyn C# 0.10.1 serving /home/you/my-app (.NET 11.0.1)
  App:           http://127.0.0.1:8080/
  Studio:        http://127.0.0.1:8080/_lyn/studio (loopback clients only)
  Lyn Admin UI:  http://127.0.0.1:8080/_lyn/admin
  Health:        http://127.0.0.1:8080/_lyn/health
  Startup:       Configure(app) ran
```

Open `http://127.0.0.1:8080/` in your browser:

- Click **+1**: the counter changes in the browser, with no network request.
- Write a name and click **Greet**: the browser calls the C# method `greet` on your server and shows its answer.
- Click **Create an account**: you are signed in and on `/dashboard`.
- Open `http://127.0.0.1:8080/_lyn/studio` to inspect your routes, components, RPC playground, and request profiler.

Keep this server running while you work through Steps 3 to 6. Press `Ctrl+C` whenever you want to stop it.

---

## Step 3: Write Your First Static Page (0 Bytes of JS)

Create a brand-new file at `ui/pages/hello.lyncs`:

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

Now create `ui/pages/notes.lyncs` — a complete notes app combining browser reactivity, server storage, and input validation:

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

Put square brackets around a filename segment to capture URL parameters. Create `ui/pages/users/[id].lyncs`:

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

`ui/pages/not_found.lyncs` is the page for addresses that don't exist. Replace what the starter put there with your own:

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

Before committing or deploying, run `lyncs check` in the app's folder to parse, analyze, and Roslyn-compile every `.lyncs` file:

```bash
lyncs check
```

Expected output:

```text
OK: 11 source files compiled cleanly (10 components, 7 pages, 3 endpoints)
```

List every discovered page route, REST endpoint, and server RPC:

```bash
lyncs list
```

Expected output:

```text
Pages (7):
  /                        -> <Home />  (ui/pages/index.lyncs)
  /dashboard               -> <Dashboard />  (ui/pages/dashboard.lyncs)
  /hello                   -> <Hello />  (ui/pages/hello.lyncs)
  /login                   -> <Login />  (ui/pages/login.lyncs)
  /notes                   -> <NotesPage />  (ui/pages/notes.lyncs)
  /register                -> <Register />  (ui/pages/register.lyncs)
  /users/:id               -> <UserProfile />  (ui/pages/users/[id].lyncs)
Endpoints (3):
  POST     /login                 -> signIn()
  POST     /register              -> signUp()
  POST     /logout                -> signOut()
Server RPCs, called from the browser (2):
  greet(string name)
  addNote(string text)
```

---

## Step 7: A Page with a Table Behind It

```bash
lyncs make:crud Book --fields=title:string,price:float
lyncs migrate
```

`http://127.0.0.1:8080/books` lists, adds, changes and deletes the rows, for people who are signed in. The command says who may
open the page and how; `--public` makes one for everybody. See
[the CLI](cli.md#lyncs-makecrud-makemodel-makemigration-makejob-and-migrate).

---

## Run It in Production

Copy the app's folder to the server, without `.env` and `.lyn-cache/`. The server needs the same things as your computer: the
.NET 11 SDK, because the app is compiled when it starts, and `sqlite3` when it uses SQLite. In the app's folder there:

```bash
(umask 077; printf 'APP_ENV=production\nAPP_KEY=%s\n' "$(openssl rand -hex 32)" > .env)
lyncs build                 # compiles everything, and names what is wrong
lyncs migrate
lyncs serve --prod          # 127.0.0.1:8080: put nginx or Caddy, with HTTPS, in front of it
```

`lyncs serve` alone is for development. With `APP_ENV=production` in `.env` it runs in production too, as `--prod` says it does,
and warns when there is no `APP_KEY`. Tell Lyn about the proxy with [`trusted_proxies`](#lynjson-reference). As a service of
systemd, with Lyn C# in `/srv/lyn-cs`:

```ini
[Unit]
After=network.target

[Service]
User=app
WorkingDirectory=/srv/my-app
ExecStart=/srv/lyn-cs/bin/lyncs serve --prod
Restart=always

[Install]
WantedBy=multi-user.target
```

The user `app` needs to write to `database/`, `storage/` and `.lyn-cache/`. Run `lyncs version` once as somebody who may write to
`/srv/lyn-cs`, which builds Lyn there.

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
| `login_path` | `string?` | `"/login"` when the app has a page there | Redirect target when an unauthenticated user visits an `[Auth]` page (appends `?next=...`). `""`: no redirect, a `401` |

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
| `APP_NAME` | The app's name when `lyn.json` has no `"name"`; also yours to use (`env("APP_NAME")`) |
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
lyncs serve --dir ~/lyn-cs/examples/site --admin --port 8080

# 2. BayaniCoop — cooperative finance portal (Dashboard, Savings, Loans, Approvals)
lyncs serve --dir ~/lyn-cs/examples/coop --admin --port 8080

# 3. ShiftGrid — hospital shift roster (Weekly Grid, Open Pool, >40h overtime alerts)
lyncs serve --dir ~/lyn-cs/examples/roster --admin --port 8080

# 4. SprintFlow — multi-page Drag-and-Drop Kanban, WIP alerts, Sprints, Insights
lyncs serve --dir ~/lyn-cs/examples/kanban --admin --port 8080

# 5. TaskBoard — compact Kanban + live() + call() upload progress + CSV Import + RBAC
lyncs serve --dir ~/lyn-cs/examples/taskboard --admin --port 8080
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
Check two things: (1) the file must be inside `ui/pages/` (or the `pages` folder `lyn.json` names) and end in `.lyncs`, and (2) the component method name must start with a **Capital letter** (`public LynNode About()`, not `about()`). Run `lyncs list` to confirm what routes Lyn discovered.

**Compile error when using JavaScript backticks `` `Hello ${name}` ``**
Inside `.lyncs` files, write valid C# interpolated strings `$"Hello {name}"`. The compiler translates `$"..."` into JavaScript template literals automatically for browser code.

**Compile error on `validate(dict(...), dict(...))`**
`validate` expects `Dictionary<string, object?>` for data and `Dictionary<string, string>` for rules. Use `stringMap(...)` for the second argument: `validate(dict("email", email), stringMap("email", "required|email"))`.

**Form submission reloads the entire page**
Add `e.preventDefault();` at the start of your `onSubmit={e => { e.preventDefault(); ... }}` handler.

**Compile error: `onclick={...} would put data into an inline script`**
HTML event handlers in `.lyncs` must be **camelCase**: write `onClick={...}`, `onInput={...}`, `onSubmit={...}` — never lowercase `onclick={...}`.

**`Port 8080 is already in use` when starting `lyncs serve`**
Another server is already listening there. Pass a different port with `lyncs serve --port 8090`, or set `"port"` in `lyn.json`.

**A change to `app/LynStartup.cs` has no effect**
`.lyncs` files and the C# files in `app/` recompile on the next request in dev mode, but `Configure` runs only once, when the app starts. Restart `lyncs serve`.

---

## Practice Exercise (Try It Yourself)

1. In `ui/pages/notes.lyncs`, add a `public List<string> clearNotes()` server function that clears `_notes` and returns an empty `List<string>`.
2. Add a `<button onClick={() => { notes = clearNotes(); }}>Clear All</button>` button next to the form (only shown when `total > 0`).
3. Run `lyncs check` to verify zero compile errors, then test it in the browser and inspect the `clearNotes` RPC call in `/_lyn/studio`.

---

## Next Steps

- [Components, State & Server Functions](components.md) — deep dive into JSX syntax, `state()`, derived locals, `call()`, `onMount`, and Drag-and-Drop.
- [Common Snippets & Cookbook](snippets.md) — 12 complete copy-paste recipes.
- [Pages, Layouts & SPA Navigation](pages.md) — nested layouts, dynamic routes, `Page.*`, and `navigate()`.
- [CLI & Scaffolding (`lyncs`)](cli.md) — every `lyncs` command and option.
