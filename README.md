# Lyn C# (`lyn-cs`)

**Full-stack reactive web apps in pure C# & .NET — zero JavaScript framework, zero bundler, zero external NuGet dependencies, and no Node.js required.**

Write reactive UI components as typed C# methods with JSX-style markup (`.lyncs`), compiled in-process by the .NET SDK's Roslyn compiler into collectible `AssemblyLoadContext`s with sub-second hot reload. Server RPCs auto-await with no `async`/`await` boilerplate, `call()` tracks external requests & multipart file uploads (`progress`), `live()` pushes real-time database updates over ETag `304`, SSE, Redis, or Mercure, and every full-stack battery ships in-box: SQLite3 + ADO.NET Query Builder, Migrations & ActiveRecord ORM, Cache (Memory/File/Redis), Local & pure-C# AWS SigV4 S3 Storage, Mailer (SMTP STARTTLS/SSL + Resend/Postmark + `.lyncs` HTML emails), Durable Job Queue with live progress, Cron Scheduler, OAuth 2.0 PKCE, `--split` Microservices, Pre-built UI Kit (`DataTable`, `VirtualList`, `Pagination`, `CrudPanel`), LSP 3.17 (`lyncs lsp`), headless E2E testing (`LynAppTester` & `BrowserSession`), an auto-discovered Application Admin Console (`/_lyn/admin`) with CSV Import & Granular RBAC Permission Objects, **Lyn Studio** (`/_lyn/studio`), and a zero-dependency **ASP.NET Core & Razor** adapter.

- **LynJSX Ecosystem Umbrella**: https://lynjsx.com (Lyn PHP, Lyn Ruby, Lyn Go, Lyn Perl, Lyn Python, Lyn Java, **Lyn C#**)
- **Website & Docs**: https://lynjsx.com/cs · https://lynjsx.com/cs/docs · https://lynjsx.com/cs/docs/snippets · [llms.txt](llms.txt) (https://lynjsx.com/cs/llms.txt)
- **Repository**: https://github.com/lynjsx/lyn-cs
- **Library / CLI**: `Lyn.Cs` & `Lyn.Cs.Cli` (`lyncs`), from this repository; not on NuGet

```csharp
// ui/pages/index.lyncs

static readonly Dictionary<string, int> _cart = new();

public int addToCart(string sku, int qty) {
    _cart[sku] = _cart.GetValueOrDefault(sku) + qty;
    return _cart.Values.Sum();
}

public LynNode ProductCard(string sku = "PRO-1", string name = "Lyn C# Pro", double price = 49.0) {
    int qty = state(1);
    int inCart = state(0);
    double total = qty * price;

    return (
        <article class="card">
            <h2>{name}</h2>
            <p>{qty} × ${formatNumber(price, 2)} = <b>${formatNumber(total, 2)}</b></p>
            <button onClick={() => { qty = Math.Max(1, qty - 1); }}>−</button>
            <button onClick={() => { qty = qty + 1; }}>+</button>
            <button onClick={() => { inCart = addToCart(sku, qty); }}>Add to cart</button>
            {inCart > 0 ? <p>{inCart} in your cart</p> : null}
        </article>
    );
}
```

That's the whole model:

- **Finished HTML on first paint.** `ProductCard` compiles via in-process Roslyn and renders on the server immediately.
- **Zero JS on static pages.** Static `.lyncs` components emit `0 bytes` of JavaScript. Interactive components tree-shake only the exact `__pe.cs.*` helpers and runtime modules (`blocks`, `server`, `call`, `live`, `context`, `nav`) they actually use.
- **Direct Server Functions (RPC).** Calling a lowercase C# method from an event handler compiles to an awaited RPC call with strict type coercion (HTTP `400`), structured validation (HTTP `422`), CSRF header enforcement, and `[Auth]`, `[Permission]`, `[RateLimit]`, and `[Middleware]` guards.

---

## Quickstart

### What it needs

The **.NET 11 SDK** (the SDK, not only the runtime: Lyn compiles your pages with its Roslyn compiler), and the `sqlite3` program
for the SQLite database of a new app. With another database you need its ADO.NET driver instead.

```bash
# Ubuntu 24.04 and newer: .NET 11 is in Ubuntu's backports archive, not in the usual packages
sudo add-apt-repository ppa:dotnet/backports && sudo apt install dotnet-sdk-11.0 sqlite3 git

# macOS, which has git and sqlite3
brew install dotnet
```

For Debian, other systems and Windows: [dotnet.microsoft.com/download](https://dotnet.microsoft.com/download).

### Install

```bash
git clone --branch v0.10.0 https://github.com/lynjsx/lyn-cs.git ~/lyn-cs
mkdir -p ~/.local/bin && ln -s ~/lyn-cs/bin/lyncs ~/.local/bin/lyncs
export PATH="$HOME/.local/bin:$PATH"          # and the same line in ~/.profile or ~/.zshrc
lyncs version
```

The first `lyncs` builds Lyn itself, which takes some seconds. No NuGet package is downloaded.

### A new app

```bash
lyncs new my-app
cd my-app
lyncs migrate
lyncs serve
```

`lyncs new` prints these steps too, written for your machine. Open http://127.0.0.1:8080/ for the app and
http://127.0.0.1:8080/_lyn/studio for **Lyn Studio**. The app has a sign-up, a sign-in and a page for people who are signed in;
`lyncs new my-app --minimal` has one page only, `--api` endpoints only, and `--saas` has projects and settings too. The
[Getting Started](docs/getting-started.md) guide goes on from here.

Try any of the included standard showcase apps right now, in `~/lyn-cs` (each ships with **Lyn Studio** at `/_lyn/studio` and **Admin Console** at `/_lyn/admin`):

| Demo App | Command | Highlights |
| --- | --- | --- |
| **Koto Tea & Craft** (`examples/site`) | `lyncs serve --dir examples/site --admin --port 8080` | Multi-page storefront, 0-byte-JS About page, Cart drawer, Express Checkout, Custom 404 |
| **BayaniCoop** (`examples/coop`) | `lyncs serve --dir examples/coop --admin --port 8080` | Cooperative Finance portal: Dashboard, Savings & CBU, Loans & Co-Makers, Approvals Queue, Persona Switcher |
| **ShiftGrid** (`examples/roster`) | `lyncs serve --dir examples/roster --admin --port 8080` | Hospital Shift Roster: Weekly Schedule Grid, Open Shift Pool claim, `>40h` Overtime Compliance, Swaps & Time Off |
| **SprintFlow** (`examples/kanban`) | `lyncs serve --dir examples/kanban --admin --port 8080` | Multi-page HTML5 Drag-and-Drop Kanban, WIP alerts, Task Drawer (checklists/comments/attachments), Sprints, Team Digest, Insights & Cron |
| **TaskBoard** (`examples/taskboard`) | `lyncs serve --dir examples/taskboard --admin --port 8080` | Compact Kanban + `live()` + `call()` multipart upload progress + CSV Import + Granular RBAC |

---

## Key Features

### Frontend, Reactivity & Pre-Built UI Kit
- **Reactive `.lyncs` Components & C# Idioms**: `state()`, `context()`, `live()`, `call()`, derived locals, `=>` lambdas, `$"..."` interpolated strings (with `:N2`/`:F1`/`:D3`), `??`, `?.`, `is null`/`is not null`, loops, `switch`, `try/catch` and typed locals in handlers (code the browser compiler can't translate is a compile error with its line, never broken JavaScript), HTML5 Drag-and-Drop (`onDragStart`/`onDragOver`/`onDrop`/`onDragEnd`), `onMount` with automatic cleanup, and ~55 tree-shaken `__pe.cs.*` helpers.
- **Reactive `call()` Wrapper**: `var upload = call("/api/upload", dict("method", "POST", "lazy", true));` exposes `upload.data`, `upload.status` (`"idle"`/`"loading"`/`"success"`/`"error"`), `upload.code` (the HTTP status), `upload.error`, `upload.errorData` (a failed response's data, such as a `422`'s field errors), `upload.loading`, `upload.progress` (0–100%), and `upload.run(body)` with automatic race protection and abort on unmount.
- **Pre-built Zero-JS UI Kit (`lyncs ui:add`)**: drop-in `DataTable` (live search, sort, selection, per-page & pagination), `VirtualList` (10,000+ rows windowed at 60fps), `Pagination`, and `CrudPanel` (search, create, inline edit, delete) plus `ui:export` / `ui:install` portable JSON component bundles.
- **File-Based Pages & SPA Navigation**: `ui/pages/products/[id].lyncs` → `/products/{id}`, catch-all `[...slug].lyncs`, nested `layout.lyncs`, `not_found.lyncs`, `[Route("/...")]`, reactive `Page.title()` / `Page.meta()` / `Page.head()` / `Page.path`, `Page.RedirectLocal()` open-redirect protection, and `navigate(url, dict("shallow", true))` SPA routing.
- **Z-Index Layer Manager**: semantic stacking layers (`zIndex()`, `zIndexNext()`, `zIndexRelease()`) with SSR + browser parity.
- **Collectible Hot Reload & LSP 3.17 (`lyncs lsp`)**: `.lyncs` edits recompile via Roslyn into a fresh collectible `AssemblyLoadContext` and hot-swap in open browsers while preserving state; `lyncs lsp` provides diagnostics, completions, hover, symbols, and go-to-definition for VS Code, Rider, Neovim, Zed, and Helix.

### Realtime, Queues, Scheduler & Microservices
- **Realtime `live()` Subscriptions**: write `var tasks = live(listTasks());` or `var tasks = live("tasks", listTasks());` — Lyn auto-tracks queried DB tables & row IDs during SSR, enforces deny-by-default `LiveHub.Allow()` / `LiveHub.Channel()` authorization, serves ETag `304` + native SSE (`/_lyn/live?stream=1`), and passes events on to other programs through **Redis** (`RedisLiveTransport`) or **Mercure** (`MercureLiveTransport`). Browsers get the events of the server process they are connected to.
- **Durable Job Queue & Live Progress**: disk-durable `LynQueue` (`dispatch()`, `Register()`, `Work()`, priority, delayed jobs, `uniqueKey` dedupe, exponential retries, dead-letter `Failed()`/`Retry()`, live progress via `job.Progress()` + `jobProgress(id)` over `LiveHub`, and `lyncs queue:work|status|failed|retry`).
- **Scheduled Cron Runner**: `LynSchedule` with 5-field cron expressions (`*`, `*/n`, `a-b`, `a,b`), atomic overlap locks, and `lyncs schedule:list|run|work`.
- **Microservices `--split` Mode**: annotate functions with `[Service("billing")]`, inspect split topologies via `lyncs split:plan`, run isolated workers (`LYN_SERVICE=billing lyncs serve --service`), or route cross-service RPCs over `LynService` with `X-Lyn-Service-Sig-V3` HMAC signing (method, path, timestamp and body) + replay protection and round-robin failover.

### Full-Stack Backend, Security, Admin Console & ASP.NET Core (Zero Dependencies)
- **Database, Migrations & ActiveRecord ORM**: `LynDb` (SQLite3 + pluggable ADO.NET `DbConnection` for SQL Server, PostgreSQL, MySQL), SQL-injection-guarded `Query` builder, `Schema`, `Migrator`, and ActiveRecord `Model` with fail-closed `Fillable`/`Guarded`, `Hidden`, `Casts`, `SoftDeletes`, and N+1-free `HasOne`/`HasMany`/`BelongsTo` eager loading.
- **Caching, Uploads, Storage & Mail**: `LynCache` (`MemoryStore`, `FileStore`, pure-C# TCP RESP2 `RedisStore`), `UploadedFile` with magic-byte MIME sniffing, traversal-safe `LocalDisk` + HMAC signed `TemporaryUrl`, pure-C# AWS SigV4 `S3Disk` (S3/R2/MinIO), and `LynMail` (pure-C# TCP `SmtpDriver` with STARTTLS/SSL + `HttpApiDriver` for Resend/Postmark + `.lyncs` component HTML emails + `Fake()`).
- **Auth, OAuth 2.0 PKCE, Validation & Middleware**: `LynAuth` (PBKDF2-HMAC-SHA256 600k iterations + `NeedsRehash`, HMAC sessions with expiry, revocable Bearer tokens + `FileTokenRevocations`, tokens bound to one purpose (`SignToken`/`VerifyToken`), CSRF, Gates, OAuth 2.0 PKCE `S256` for GitHub/Google/Discord/Microsoft), `Validator.Validate()` (HTTP `422`), `[Auth]`, `[RateLimit]`, `[Middleware]`, `CorsMiddleware`, and `SecurityHeadersMiddleware`.
- **Application Admin Console (`/_lyn/admin`) & Granular RBAC**: enable `app.Admin(...)` (fail-closed in production without an auth guard) to auto-discover `[Admin]` endpoints/RPCs and `AdminGroups`/`AdminRegistry` handlers into grouped tabbed workspaces with 9 renderers (`table`, `stats`, `chart`, `log`, `detail`, `form`, `import` CSV, `action`, `custom`), built-in Login + Localhost Quick Sign-In, interactive CSV Import/Export, and **Granular RBAC Permission Objects** auto-discovered from `<div permission="key">`, `[Permission("key")]`, `isAllowed("key")`, and `Permissions.Define(...)` — with Roles, User Groups, wildcards (`*`, `tasks.*`, `a|b`), SSR stripping (never leaks `permission=` to HTML), and `<meta name="lyn-permissions">` hydration.
- **Lyn Studio (`/_lyn/studio`) & Dev Error Page**: dev dashboard only for you, at this computer, with Overview, Routes, RPC Playground, a component graph (props, what renders what, and who reads or writes each context), impersonation, a database browser with SQL runner and migrations, queue and cache, live events, scheduled tasks with Run now, the mail the app sent, a request profiler, a UI kit with components from GitHub (their demos run only in the system's sandbox), a CRUD generator, and `.lyncs`-line-mapped error overlays.
- **Testing & ASP.NET Core / Razor Integration**: `LynAppTester` (`ActingAs`, `Rpc`, `PostMultipart`, fluent assertions), `BrowserSession` (offline headless Node.js DOM hydration + DnD + zero-error assertions), and `AspNetCoreAdapter` (embed `.lyncs` islands into existing ASP.NET Core Minimal APIs, MVC, or Razor Pages with `@Html.Raw(lyn.Render("TaskBoard"))`).

---

## Test Suite Verification

Run the whole suite (`bin/coverage` also measures and checks its line coverage) — including the security hardening suite, in-process Roslyn compilation, security checks, all 10 backend batteries, Admin/RBAC, LSP 3.17, UI Kit browser hydration, all 4 standard demo apps (`site`, `coop`, `roster`, `kanban`), and live `DevServer` + Node.js E2E Drag-and-Drop:

```bash
dotnet run --project tests/Lyn.Cs.Tests/Lyn.Cs.Tests.csproj -c Release
```

---

## Documentation

Read the full guides in [`docs/`](docs/README.md):

- [Getting Started](docs/getting-started.md)
- [Project Structure & `lyn.json`](docs/project-structure.md)
- [Common Snippets & Cookbook](docs/snippets.md)
- [CLI & Scaffolding (`lyncs`)](docs/cli.md)
- [Components, State & Server Functions](docs/components.md)
- [Pre-Built UI Components (`DataTable`, `VirtualList`, `Pagination`, `CrudPanel`)](docs/ui-components.md)
- [C# in the Browser (`__pe.cs.*` Stdlib)](docs/browser-stdlib.md)
- [Pages, Layouts & SPA Navigation](docs/pages.md)
- [Shared Context & Z-Index](docs/context.md)
- [JSON & Multipart Endpoints](docs/endpoints.md)
- [Database, Migrations & ORM](docs/database.md)
- [Caching (Memory, File & Redis)](docs/cache.md)
- [Uploads & Storage (Local & AWS SigV4 S3)](docs/uploads-and-storage.md)
- [Mail & Notifications](docs/mail.md)
- [Durable Job Queue & Live Progress](docs/queue.md)
- [Scheduled Tasks & Cron](docs/schedule.md)
- [Realtime `live()` Subscriptions](docs/live.md)
- [Microservices & `--split` Mode](docs/microservices.md)
- [Auth, OAuth 2.0 PKCE, Validation & Middleware](docs/auth-and-middleware.md)
- [Admin Console (`/_lyn/admin`) & Granular RBAC](docs/admin.md)
- [ASP.NET Core & Razor Integration](docs/aspnetcore.md)
- [Lyn Studio, LSP 3.17 & Testing](docs/studio-lsp-testing.md)
- [Editor Setup (`lyncs lsp`)](docs/editors.md)
- [Limits & Trade-offs](docs/limits.md)

**Upgrading from 0.8?** Projects keep working; [Project structure](docs/project-structure.md#upgrading-an-existing-project) says how to move to the standard layout, and what `lyncs serve` and `migrate:rollback` do differently.

**Upgrading from before 0.1.0?** Read [Upgrading to v0.1.0](docs/limits.md#9-upgrading-to-v010-security-hardening): every user signs in again once, `Page.redirect` stays on your site, JSON bodies are capped at 1 MiB, and service-only nodes need V3 signatures (upgrade callers first). To report a vulnerability, see [SECURITY.md](SECURITY.md).

Lyn C# is MIT licensed.
