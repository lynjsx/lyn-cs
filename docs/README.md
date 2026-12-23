# Lyn C# Documentation

Build full-stack, reactive web applications in **pure C# and .NET** — no JavaScript framework, no Node.js bundler, and zero external NuGet dependencies.

Live site and documentation: [lynjsx.com/cs/docs](https://lynjsx.com/cs/docs) · LLM quick reference: [`llms.txt`](../llms.txt)

---

## What You'll Learn Across These Guides

If you know basic C# (variables, methods, `if`/`else`, lists, dictionaries) and basic HTML, you already know 90% of Lyn C#. You do **not** need prior experience with React, TypeScript, webpack, Vite, or SPA frameworks.

Every guide in this curriculum follows the same student-friendly format:

1. **Plain-English mental model** explaining web concepts (SSR, hydration, islands, RPC, CSRF, ORM, RBAC, queues, cron) before showing syntax.
2. **Complete, copy-paste-ready examples** verified directly against the `Lyn.Cs` compiler and runtime.
3. **"Where Does Each Line Run?" and security callouts** so you always know what stays on your .NET server and what reaches the browser.
4. **Common Mistakes & Troubleshooting** showing the real compiler and runtime errors beginners encounter and how to fix them fast.

---

## The 60-Second Mental Model

| Concept | Plain-English Explanation | In a `.lyncs` File |
| --- | --- | --- |
| **Component** | A capitalized C# method returning `LynNode` markup. Rendered like an HTML tag. | `public LynNode Badge(string label)` used as `<Badge label="New" />` |
| **Server Function (RPC)** | A lowercase `public` C# method. When called from a browser click handler, Lyn posts to `/_lyn/rpc` and awaits the answer automatically. | `public Dict saveNote(string text)` called inside `onClick={() => { ... }}` |
| **Static vs. Interactive** | Components with no state or events ship **0 bytes of JavaScript**. Components with `state()`, `context()`, `live()`, `call()`, or `on*` handlers become small interactive islands. | `int count = state(0);` |
| **SSR + Hydration** | The server renders complete HTML first (fast first paint, SEO-ready), then the browser attaches event handlers to interactive islands only. | Automatic on every page request |
| **In-Process Roslyn** | Lyn compiles `.lyncs` files into collectible .NET assemblies in memory using your installed .NET SDK — no external NuGet packages required. | `./bin/lyncs check` and `./bin/lyncs serve` |

---

## Recommended Learning Path

New to full-stack web development or new to Lyn C#? Read the guides in this order:

| Stage | Guides to Read | What You Can Build Afterward |
| --- | --- | --- |
| **1. First Hour** | [Getting Started](getting-started.md) -> [Components, State & Server Functions](components.md) -> [Common Snippets](snippets.md) | Interactive pages, forms with validation, server RPC calls, and click counters |
| **2. Multi-Page Apps** | [Pages, Layouts & SPA Navigation](pages.md) -> [C# in the Browser](browser-stdlib.md) -> [Pre-Built UI Components](ui-components.md) | Multi-page sites with shared layouts, dynamic URLs, sortable data tables, and virtualized lists |
| **3. Data & Security** | [Database, Migrations & ORM](database.md) -> [JSON & Multipart Endpoints](endpoints.md) -> [Auth, OAuth 2.0 PKCE, Validation & Middleware](auth-and-middleware.md) | Persistent SQLite/SQL/Postgres apps, user login, role-based guards, and REST APIs |
| **4. Production Polish** | [Admin Console & Granular RBAC](admin.md) -> [Realtime `live()` Subscriptions](live.md) -> [Uploads & Cloud Storage](uploads-and-storage.md) -> [Durable Job Queue](queue.md) | Live collaborative dashboards, file uploads with progress bars, background jobs, and built-in admin tools |
| **5. Scaling & Integration** | [Caching](cache.md) -> [Mail](mail.md) -> [Scheduled Tasks](schedule.md) -> [Microservices](microservices.md) -> [ASP.NET Core Integration](aspnetcore.md) | A Redis cache for several servers, email notifications, cron jobs, split services, or embedding inside ASP.NET Core |

---

## Documentation Index

### Getting Started

- [Getting Started, Config & `.env`](getting-started.md) — install the .NET SDK, build `./bin/lyncs`, scaffold a project, build your first static and interactive `.lyncs` pages, configure `lyn.json` and `.env`, and run the 5 included showcase apps.
- [Common Snippets & Cookbook](snippets.md) — 12 copy-paste recipes for validated forms, live search, modals with `zIndexNext`, upload progress bars, `live()` feeds, cross-island `context()`, HTML5 Drag-and-Drop, background jobs, RBAC, transactions, and `DataTable`.
- [CLI & Scaffolding (`lyncs`)](cli.md) — complete reference for every `./bin/lyncs` command, flag, preset, CI check format (`text`, `json`, `github`), queue/schedule runner, and UI Kit command.

### Frontend & UI

- [Components, State & Server Functions](components.md) — JSX rules in `.lyncs`, static vs. interactive components, `state()`, derived locals, event handlers, `onMount` cleanup, HTML5 Drag-and-Drop, server RPCs, reactive `call()`, and compile-time XSS guards.
- [Pages, Layouts & SPA Navigation](pages.md) — file-based routing under `ui/pages/`, dynamic `[id]` and catch-all `[...slug]` routes, `[Route]` overrides, nested `layout.lyncs`, custom `not_found.lyncs`, reactive `Page.*` metadata, open-redirect-safe `Page.RedirectLocal`, and SPA `navigate()`.
- [Shared Context & Z-Index](context.md) — synchronizing reactive state across separate islands with `context()`, server-side `ContextStore` security policies (`serverOnly`, `guard`, `allow`, `Strict`), and stacking layers with `zIndex()` / `zIndexNext()` / `zIndexRelease()`.
- [C# in the Browser (`__pe.cs.*` Stdlib)](browser-stdlib.md) — complete reference for C# syntax supported in browser code, all ~55 tree-shaken `__pe.cs.*` helpers (`dict`, `list`, `get`, `size`, `eq`, `map`, `filter`, `sortBy`, `withKey`, `fieldErrors`, `isAllowed`), and browser DOM interop.
- [Pre-Built UI Components (`lyncs ui:add`)](ui-components.md) — drop-in, zero-JS-framework `DataTable`, `VirtualList`, `Pagination`, and `CrudPanel` components copied straight into `ui/components/`, wiring them to `LynDb`, and sharing team kits with `ui:export` and `ui:install`.

### Backend & Data

- [JSON & Multipart Endpoints](endpoints.md) — building REST and file upload endpoints with `[Route]`, automatic parameter binding and strict type coercion, `LynRequest` / `LynResponse`, structured `400`/`422` errors, and built-in cross-site request checks.
- [Database, Migrations & ActiveRecord ORM](database.md) — connecting SQLite3 or any ADO.NET `DbConnection` (PostgreSQL, SQL Server, MySQL), SQL-injection-hardened `Query` builder, `Schema`, `Migrator`, transactions, fail-closed `LynDb.Model` mass assignment, and N+1-free eager loading.
- [Caching (`LynCache`)](cache.md) — speeding up pages and queries with `MemoryStore`, persistent `FileStore`, and pure-C# TCP RESP2 `RedisStore` (`Get`, `Put`, `Remember`, `Increment`, `Forget`, `Flush`).
- [Uploads & Cloud Storage](uploads-and-storage.md) — handling `multipart/form-data` with `UploadedFile` magic-byte MIME sniffing, traversal-safe `LocalDisk` with HMAC-signed `TemporaryUrl`, and pure-C# AWS SigV4 `S3Disk` for S3, Cloudflare R2, and MinIO.
- [Mail & Notifications](mail.md) — sending transactional emails via pure-C# TCP `SmtpDriver` (STARTTLS and Implicit TLS), `HttpApiDriver` (Resend and Postmark), `.lyncs` component HTML emails, background queued mail, and testing with `LynMail.Fake()`.
- [Auth, OAuth 2.0 PKCE, Validation & Middleware](auth-and-middleware.md) — PBKDF2-HMAC-SHA256 (600,000 iterations), HMAC sessions, revocable Bearer tokens, OAuth 2.0 PKCE (`S256`) for GitHub/Google/Discord/Microsoft, `Validator.Validate`, `[Auth]`, `[Permission]`, `[RateLimit]`, `[Middleware]`, `CorsMiddleware`, and `SecurityHeadersMiddleware`.
- [Admin Console (`/_lyn/admin`) & Granular RBAC](admin.md) — fail-closed production admin console, `[Admin]` and `[AdminField]` auto-discovery, all 9 typed renderers (including interactive CSV Import/Export), built-in login + localhost Quick Sign-In, and Granular RBAC Permission Objects (`permission="..."`, `[Permission]`, `isAllowed` / `is_allowed`, Roles, and User Groups).

### Realtime & Scale

- [Realtime `live()` Subscriptions](live.md) — live server-pushed UI updates with 1-argument auto-tracked DB queries (`live(listTasks())`) or explicit channels (`live("tasks", listTasks())`), `LiveHub` allowlists and per-user guards, ETag `304`, native SSE, and passing events on through Redis or Mercure.
- [Durable Job Queue & Live Progress](queue.md) — offloading slow work to `LynQueue`, disk persistence, priority, delays, `uniqueKey` deduplication, exponential retries, dead-letter recovery, and streaming live progress bars (`job.Progress()` -> `jobProgress()`).
- [Scheduled Tasks & Cron](schedule.md) — running recurring background work with `LynSchedule`, 5-field cron expressions, overlap prevention locks (`PreventOverlap()`), and `lyncs schedule:list` / `schedule:run`.
- [Microservices, `--split` Mode & Events](microservices.md) — peeling domains into isolated worker processes with `[Service("billing")]`, `lyncs split:plan`, `X-Lyn-Service-Sig-V3` HMAC signing with replay protection (and the upgrade order for fleets still on V2), round-robin failover, and `LynEvents`.
- [ASP.NET Core & Razor Integration](aspnetcore.md) — embedding `.lyncs` islands inside existing ASP.NET Core Minimal APIs, MVC, or Razor Pages with `AspNetCoreAdapter` (`@Html.Raw(lynView.Render(...))`) without adding external NuGet dependencies.

### Developer Experience

- [Lyn Studio, Hot Reload, LSP 3.17 & Testing](studio-lsp-testing.md) — inspecting live apps in `/_lyn/studio`, how collectible Roslyn hot reloading (HMR) keeps island state across saves, `.lyncs`-line-mapped error overlays, built-in LSP 3.17, in-process `LynAppTester`, and headless DOM `BrowserSession` tests.
- [Editor Setup (`lyncs lsp`)](editors.md) — configuring syntax highlighting, snippets, and live diagnostics in VS Code, Cursor, JetBrains Rider, Neovim, Zed, and Helix.
- [Limits & Trade-offs](limits.md) — clear, honest guide to browser-subset boundaries, JSON state serialization, .NET SDK Roslyn discovery, `DevServer` vs. Kestrel, SQLite CLI vs. ADO.NET choices, a pre-production checklist, and [what changed in v0.1.0 (upgrade notes)](limits.md#9-upgrading-to-v010-security-hardening).

---

## Try the Included Showcase Apps

Every showcase app ships inside `examples/` with full source code, **Lyn Studio** (`/_lyn/studio`), and **Lyn Admin** (`/_lyn/admin`):

| App | Command | What It Demonstrates |
| --- | --- | --- |
| **Koto Tea & Craft** | `./bin/lyncs serve --dir examples/site --admin --port 8080` | Multi-page storefront, 0-byte-JS About page, dynamic `[sku]` pages, shared cart `context()`, custom 404 |
| **BayaniCoop** | `./bin/lyncs serve --dir examples/coop --admin --port 8080` | Cooperative finance portal with Dashboard, Savings, Loans, Approvals queue, and persona switcher |
| **ShiftGrid** | `./bin/lyncs serve --dir examples/roster --admin --port 8080` | Hospital weekly shift roster, open shift claim pool, 40-hour overtime compliance alerts, swaps |
| **SprintFlow** | `./bin/lyncs serve --dir examples/kanban --admin --port 8080` | Multi-page HTML5 Drag-and-Drop Kanban board, WIP limits, task drawer, sprints, team insights |
| **TaskBoard** | `./bin/lyncs serve --dir examples/taskboard --admin --port 8080` | Compact Kanban with `live()` updates, `call()` upload progress, CSV Import, and Granular RBAC |

---

## Anatomy of a Lyn C# Project

Every Lyn C# application follows the same compact folder layout as in the other Lyn ports ([Project structure and lyn.json](project-structure.md)) — no `webpack.config.js`, no `package.json`, and no generated `node_modules`:

```text
my-app/
├── .env                    # Local secrets and config (never committed to Git)
├── lyn.json                # Framework settings (name, sources, navigation, database, port)
├── app/                    # Plain C# classes compiled alongside ui/, with LynStartup.cs
├── database/migrations/    # Migration classes
├── public/                 # Static assets served directly (/style.css, /logo.png)
└── ui/
    ├── api/                # [Route("/api/...")] JSON and multipart endpoints
    ├── components/         # Shared UI components + lyncs ui:add widgets
    └── pages/              # File-based pages (layout.lyncs, index.lyncs, [id].lyncs)
```

---

## Security Built In by Default

Students and small teams get production-grade guardrails automatically without extra plugins:

| Layer | Built-In Protection | Where to Learn More |
| --- | --- | --- |
| **Templates & JSX** | Auto HTML-escaping, `javascript:` URL blocking, compile-time `onclick` and `srcdoc` rejection | [Components, State & Server Functions](components.md) |
| **RPCs & Endpoints** | `X-Lyn-Rpc: 1` CSRF header, same-site `Origin` check, strict type coercion and argument count (`400`), `validate()` (`422`), 1 MiB JSON limit (`413`) | [JSON & Multipart Endpoints](endpoints.md) |
| **Pages** | `Page.redirect` stays on your site (`Page.redirectExternal` to leave on purpose), `[RateLimit]` on pages, dotfiles and symlinks in `public/` never served | [Pages, Layouts & SPA Navigation](pages.md) |
| **Database & ORM** | `QuoteIdent` SQL-injection defense, parameterized values, fail-closed and case-insensitive `Model.Fillable`, real transactions on every driver | [Database, Migrations & ORM](database.md) |
| **Files & Storage** | Magic-byte MIME sniffing, SVG/HTML upload blocking, extensions taken from the content, traversal- and symlink-proof `LocalDisk`, safe `S3Disk` keys | [Uploads & Cloud Storage](uploads-and-storage.md) |
| **Auth & Admin** | PBKDF2 (600k iterations), HMAC tokens bound to one purpose (session, API, Admin), 32-byte secret in production, fail-closed production `Admin`, Granular RBAC Permission Objects | [Auth & Middleware](auth-and-middleware.md), [Admin Console & Granular RBAC](admin.md) |
| **Deployment** | Production mode always disables dev tools, `trusted_proxies` for real client IPs, opt-in HSTS | [Limits & Trade-offs](limits.md#8-pre-production-deployment-checklist) |

> **Upgrading an existing app?** Read [Upgrading to v0.1.0](limits.md#9-upgrading-to-v010-security-hardening) first: among other things, every user signs in again once, and `Page.redirect` no longer leaves your site.

---

## Next Steps

Ready to build your first app? Start with [Getting Started, Config & `.env`](getting-started.md).
