# Lyn C# Documentation

Live site & docs: [lynjsx.com/cs/docs](https://lynjsx.com/cs/docs) · LLM reference: [`llms.txt`](../llms.txt)

## Start Here

- [Getting Started](getting-started.md) — install .NET, scaffold a project, run your first `.lyncs` page, and explore the TaskBoard showcase.
- [Common Snippets & Cookbook](snippets.md) — copy-paste recipes for forms, validation, uploads, `live()`, ORM, queues, RBAC, Admin tabs, and ASP.NET Core.
- [Components, State & Server Functions](components.md) — `.lyncs` syntax, `state()`, derived locals, `call()`, `onMount`, HTML5 Drag-and-Drop, RPCs, and security rules.
- [Pre-Built UI Components](ui-components.md) — drop-in `DataTable`, `VirtualList`, `Pagination`, and `CrudPanel` with `lyncs ui:add`, DB persistence, customization, and `ui:export`/`ui:install`.
- [C# in the Browser (`__pe.cs.*`)](browser-stdlib.md) — every C# helper compiled to JavaScript, `new List<>`/`Dict` transpilation, and browser JS interop.

## Building Apps

- [Pages, Layouts & SPA Navigation](pages.md) — file-based routing, `[id]` & `[...slug]` params, nested `layout.lyncs`, `not_found.lyncs`, `[Route]`, `Page.*`, and SPA `navigate()`.
- [Shared Context & Z-Index](context.md) — server-scoped `ContextStore` policies, reactive cross-island `context()`, and `zIndex()` layer management.
- [JSON & Multipart Endpoints](endpoints.md) — `[Route]` on lowercase methods, parameter binding, `LynRequest`/`LynResponse`, and `UploadedFile`.
- [Database, Migrations & ORM](database.md) — `LynDb` (SQLite3 + ADO.NET), hardened `Query` builder, `Schema`, `Migrator`, and ActiveRecord `Model` with eager loading.
- [Caching](cache.md) — `MemoryStore`, `FileStore`, and pure-C# TCP RESP2 `RedisStore`.
- [Uploads & Cloud Storage](uploads-and-storage.md) — `UploadedFile` magic-byte validation, traversal-safe `LocalDisk` signed URLs, and pure-C# AWS SigV4 `S3Disk` (S3/R2/MinIO).
- [Mail & Notifications](mail.md) — `SmtpDriver` (STARTTLS/Implicit TLS/AUTH), `HttpApiDriver` (Resend/Postmark), `.lyncs` HTML emails, queued mail, and `Fake()`.
- [Durable Job Queue & Live Progress](queue.md) — `LynQueue`, `dispatch()`, retries, dead-letter recovery, `job.Progress()` -> `jobProgress(id)`, and CLI workers.
- [Scheduled Tasks & Cron](schedule.md) — `LynSchedule`, 5-field cron expressions, overlap locks, and `lyncs schedule:list|run`.
- [Realtime `live()` Subscriptions](live.md) — auto-tracked DB tables/rows, `LiveHub` channel auth, ETag `304`, native SSE, Redis & Mercure scale-out transports.
- [Microservices & `--split` Mode](microservices.md) — `[Service]`, `LynService` V2 HMAC signatures with replay protection, round-robin failover, `lyncs split:plan`, and `LynEvents`.
- [Auth, OAuth 2.0 PKCE, Validation & Middleware](auth-and-middleware.md) — PBKDF2 passwords, HMAC sessions, revocable Bearer tokens, CSRF, OAuth 2.0 PKCE `S256`, `Validator`, `[Auth]`, `[RateLimit]`, `[Middleware]`, `CorsMiddleware`, and `SecurityHeadersMiddleware`.
- [Admin Console (`/_lyn/admin`) & Granular RBAC](admin.md) — `[Admin]`, `[AdminField]`, 9 typed renderers (including CSV Import), Login + Localhost Picker, Permission Objects (`<div permission="...">`, `[Permission]`, `isAllowed`), Roles, User Groups, and Effective Access Inspector.

## Running, Integrating & Tooling

- [ASP.NET Core & Razor Integration](aspnetcore.md) — embed `.lyncs` islands in Razor views and Minimal APIs / MVC via `AspNetCoreAdapter`.
- [CLI & Scaffolding (`lyncs`)](cli.md) — complete reference for every `lyncs` command and flag.
- [Lyn Studio, LSP 3.17 & Testing](studio-lsp-testing.md) — `/_lyn/studio`, `DevErrorPage`, `LynAppTester`, and `BrowserSession` headless E2E testing.
- [Editor Setup (`lyncs lsp`)](editors.md) — configuring VS Code, Rider, Neovim, Zed, and Helix.
- [Limits & Trade-offs](limits.md) — current boundaries and design trade-offs.
