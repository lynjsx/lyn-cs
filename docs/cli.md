# CLI & Scaffolding (`lyncs`)

**What You'll Learn:** Every command, alias, flag, and exit code supported by the `lyncs` CLI — from scaffolding new projects and type-checking `.lyncs` files in CI to running background queues, scheduled cron tasks, UI Kit installs, and the built-in LSP 3.17 server.

`lyncs` is the single command-line tool for creating, compiling, serving, inspecting, and operating Lyn C# applications. It has zero external NuGet dependencies and runs everywhere the .NET SDK runs (macOS, Linux, and Windows).

---

## Running `lyncs`

Build the Release CLI once from the repository root:

```bash
dotnet build src/Lyn.Cs.Cli/Lyn.Cs.Cli.csproj -c Release
```

Then invoke commands using the wrapper script or directly through `dotnet`:

```bash
# Fast wrapper (uses Release DLL automatically once built)
./bin/lyncs <command> [options]

# Or run directly via dotnet without building first
dotnet run --project src/Lyn.Cs.Cli -- <command> [options]
```

To inspect your installed version or print help:

```bash
./bin/lyncs version
# lyn-cs 0.9.0 (.NET 11.0.0)

./bin/lyncs help
```

---

## Quick Command Summary

| Command | Alias | Purpose |
| --- | --- | --- |
| `lyncs new <dir>` | — | Scaffold a new project (`default`, `--minimal`, `--api`, `--saas`), including a `.gitignore`. `--ext=lcs`: with `.lcs` source files |
| `lyncs serve [dir]` | `dev` | Start standalone HTTP server with hot reload, Studio, and optional Admin |
| `lyncs check [dir]` | — | Parse, analyze, and Roslyn-compile every `.lyncs` and `.lcs` file (`text`, `json`, `github`) |
| `lyncs list [dir]` | `routes` | List discovered pages, `[Route]` endpoints, and server RPCs (`--json`) |
| `lyncs compile <file>` | — | Print generated C# class (default) or tree-shaken ES2020 JS (`--js`) |
| `lyncs cache [dir]` | — | Pre-compile all `.lyncs` files into `.lyn-cache` |
| `lyncs clear [dir]` | — | Delete the cache folder (`.lyn-cache`) |
| `lyncs make:component <Name> [dir]` | `make` | Scaffold `ui/components/<Name>.lyncs` |
| `lyncs make:page <path> [dir]` | — | Scaffold a page: `about`, `users/[id]`, `blog/[...slug]` |
| `lyncs make:crud <name> [dir]` | — | A working page to search, sort, add, edit and delete rows, plus the table's migration when it needs one (`--fields=title:string,done:bool`, `--virtual`, `--auth`, `--force`) |
| `lyncs make:model <Name> [dir]` | — | `app/Models/<Name>.cs` with a fillable `LynDb.Model` (`--fields=...`, `--migration`) |
| `lyncs make:migration <name> [dir]` | — | `database/migrations/M<timestamp>_<name>.cs` (`create_notes_table` writes a `Schema.Create`, `add_due_to_tasks` an `ALTER TABLE`) |
| `lyncs make:job <Name> [dir]` | — | `app/Jobs/<Name>Job.cs` with a `LynQueue.Define` handler |
| `lyncs migrate [dir]` | — | Load the app and run pending migrations |
| `lyncs migrate:rollback [dir]` | — | Undo the last batch: everything the last `migrate` ran (`--step=N`: the last N migrations) |
| `lyncs migrate:status [dir]` | — | List migrations as `applied` or `pending` |
| `lyncs ui:list` | — | List built-in UI Kit components |
| `lyncs ui:add <Name> [dir]` | — | Copy a UI Kit component into `ui/components/` (`--force`) |
| `lyncs ui:add <owner/repo>:<path> [dir]` | — | Install a component from a GitHub repository, pinned to its commit in `lyn-ui.lock.json` (`--branch=main`, `--force`) |
| `lyncs ui:export <Component or file> [dir]` | — | Export one component as `dist/ui/<name>.lyn-ui.json` (`--out`, `--name`, `--version`, `--author`, `--description`, `--tags`) |
| `lyncs ui:export <bundle.json> [dir]` | — | Export all of `ui/components/*.lyncs` into one bundle |
| `lyncs ui:install <bundle.json> [dir]` | — | Install the components of either bundle into `ui/components/` (`--force`) |
| `lyncs queue:work [dir]` | — | Load the app and work its queue until Ctrl+C (`--stop-when-empty`, `--once`, `--sleep=ms`, `--max-jobs=N`, `--lease=s`) |
| `lyncs queue:status [dir]` | — | Print JSON queue statistics (`queued`, `running`, `completed`, `failed`) |
| `lyncs queue:failed [dir]` | — | Print JSON list of dead-letter failed jobs |
| `lyncs queue:retry <id or all> [dir]` | — | Re-queue one failed job or all failed jobs (`--force`: one left running) |
| `lyncs schedule:list [dir]` | — | Print the app's 5-field cron tasks |
| `lyncs schedule:run [dir]` | — | Execute the app's cron tasks due in the current minute (exits `1` if a task failed, or its cron expression can't be read) |
| `lyncs schedule:work [dir]` | — | Run due tasks every minute in the foreground (`--once`) |
| `lyncs split:plan [dir]` | — | Print JSON topology of `[Service("...")]` RPC groups |
| `lyncs lsp` | — | Start built-in LSP 3.17 server over stdio |
| `lyncs version` | `-v`, `--version` | Show `lyn-cs` and `.NET` runtime versions |
| `lyncs help` | `-h`, `--help` | Show CLI usage summary |

---

## Project Scaffolding & Code Generation

### `lyncs new <app-name> [preset] [--ext=lyncs|lcs]`

Creates a ready-to-run project in the [standard layout](project-structure.md): `lyn.json`, `.env` with a random `APP_KEY`, `app/LynStartup.cs`, `ui/pages/`, `ui/components/`, `database/migrations/`, `public/style.css`, and a `.gitignore` that keeps `.env` files, keys (`*.pem`, `*.key`), SQLite databases, `.lyn-cache/`, `storage/`, `bin/` and `obj/` out of Git. A folder that already has files (other than `.git`) is refused:

```bash
./bin/lyncs new my-app           # Full-stack starter (layout + interactive index)
./bin/lyncs new tiny-app --minimal
./bin/lyncs new my-api --api     # JSON API starter: GET /api/ping, and /api/items with its table
./bin/lyncs new my-saas --saas   # + a /projects CRUD page and its migration (run lyncs migrate)
```

### `lyncs make:component` and `lyncs make:page`

Generate a clean component or page boilerplate quickly. The files end in `.lyncs`, or in `.lcs` when lyn.json says
`"extension": "lcs"` ([both are source files](project-structure.md#file-extensions)):

```bash
# Creates ui/components/UserBadge.lyncs with public LynNode UserBadge()
./bin/lyncs make:component UserBadge

# Creates ui/pages/profile.lyncs with public LynNode Profile() -> GET /profile
./bin/lyncs make:page Profile

# Target a specific project folder as the second argument
./bin/lyncs make:page Settings ./my-app
```

### `lyncs make:crud`, `make:model`, `make:migration`, `make:job` and `migrate`

```bash
./bin/lyncs make:crud notes --fields=title:string,done:bool,qty:int   # page at /notes, and the migration of its table
./bin/lyncs make:model Task --fields=title:string,priority:int --migration
./bin/lyncs make:migration add_index_to_tasks
./bin/lyncs make:job SendDigest      # then add SendDigestJob.Define(); to LynStartup.Configure
./bin/lyncs migrate                  # Migrated: M20261218093000_create_notes, ...
./bin/lyncs migrate:status           # [applied] / [pending] per migration
./bin/lyncs migrate:rollback         # everything the last migrate ran; --step=1 for one
```

Migrations are classes implementing `LynDb.IMigration` in `database/migrations/` (`"migrations"` in `lyn.json`) or anywhere in `app/`, run in class-name order, each in a transaction. `migrate` loads the app, so it uses the connection `LynStartup.Configure` opens, or else `lyn.json`'s `"database"`.

The generators write into the folders `lyn.json` names and never over a file that is there; `--force` allows it. `make:crud` on a table that exists uses the table as it is, and writes no migration.

A page made from an existing table leaves out the columns that hold secrets by their names (`password_hash`, `api_key`, `remember_token`, `salt` ...) and those that decide who may do what (`role`, `is_admin`, `permissions` ...). A comment in the page names them, and says which ones a new row needs. Its functions ask the database only for the columns the page shows. To show such a column all the same, name the columns yourself with `--fields`.

Whole numbers past 9007199254740991, which a browser would round, are texts in the page: an id like that is still the row's own, and a form saves them as they were. When the database keeps a row or leaves one out, the page says so.

The functions of a `make:crud` page ask the database only for `id` and the fields you named, because everything they return can be read in the browser. When you add a column to the page, add it to the `.Select(...)` of its list function too. Whole numbers past 9007199254740991, which a browser would round, are texts in the page (`LynJson.Exact`), so that a row with such an id is found again. Pages made before v0.8.2 don't do this: make them again with `--force`.

---

## Development Server, Compilation & Inspection

### `lyncs serve [dir] [options]` *(alias: `dev`)*

Starts `Lyn.Http.DevServer` (zero-dependency HTTP/1.1 + SSE server built on `TcpListener`) with automatic Roslyn hot reload, static asset serving, `/_lyn/health`, and loopback-protected **Lyn Studio** (`/_lyn/studio`).

| Flag | Default | Description |
| --- | --- | --- |
| `[dir]` or `--dir <path>` | `.` | Project root containing `lyn.json` |
| `--host <ip>` | `127.0.0.1` | Bind IP address (use `0.0.0.0` inside containers). Others can then open the app; Studio, hot reload and the Admin Console without a sign-in stay [on this computer](studio-lsp-testing.md#who-counts-as-this-computer) |
| `--port <num>` | `"port"` in `lyn.json`, or `8080` | HTTP port number. A port that is taken is an error that names it |
| `--prod` | `false` | Marks environment production (disables hot reload and Studio; requires an `APP_KEY` or `LYN_APP_SECRET` of at least 32 bytes and fail-closed Admin) |
| `--admin` | `false` | Forces `/_lyn/admin` enabled (also enabled automatically in dev when `[Admin]` routes exist) |
| `--service` | `false` | Service-only microservice node; requires `LYN_SERVICE_SECRET` to verify signed calls |
| `--worker` | `false` | Also work the queue and run due scheduled tasks in this process |
| `--split=<name>=<url>,...` | *(none)* | Registers remote microservice targets (e.g. `--split=billing=http://127.0.0.1:8091`) |
| `--split` / `--split=<name>,...` | *(none)* | Starts each `[Service]` (all, or the ones named) as a child `lyncs serve --service` (`--replicas=N`, `--split-port=P`) |

Example:

```bash
./bin/lyncs serve --dir examples/taskboard --admin --port 8080
```

Expected output:

```text
Lyn C# 0.9.0 serving /path/to/lyn-cs/examples/taskboard (.NET 11.0.0)
  App:           http://127.0.0.1:8080/
  Studio:        http://127.0.0.1:8080/_lyn/studio (loopback clients only)
  Lyn Admin UI:  http://127.0.0.1:8080/_lyn/admin
  Health:        http://127.0.0.1:8080/_lyn/health
```

When the project's `app/` folder has a startup class (`LynStartup` with `public static void Configure(LynApp app)`, or the class `"bootstrap"` names in `lyn.json`), `serve` runs it before the first request and prints `Startup: Configure(app) ran`; see [Startup Setup](auth-and-middleware.md#startup-setup-programcs-or-startup-hook).

### `lyncs check [dir] [--format text|json|github]`

Runs the complete compiler pipeline across every `.lyncs` file (and the `.cs` files of `app/` and the migrations): JSX parser -> Analyzer -> security checks (`onclick`, `srcdoc`, private RPC calls) -> browser compilation (code that can't run in the browser, calls to server functions of other files) -> cross-file component verification -> in-process Roslyn compilation. Exits `0` on success and `1` on any diagnostic. Errors inside JSX name the line of the element or `{expression}` they are in.

```bash
# Human-readable terminal output (default)
./bin/lyncs check my-app
# OK: 4 source files compiled cleanly (4 components, 3 pages, 1 endpoints)

# Machine-readable JSON for editor plugins or scripts
./bin/lyncs check my-app --format json

# GitHub Actions inline PR annotations
./bin/lyncs check my-app --format github
# ::error file=ui/pages/index.lyncs,line=14,col=5::Unknown component <MissingCard>
```

#### Using `lyncs check` in GitHub Actions CI

```yaml
# .github/workflows/ci.yml
name: Lyn C# Check
on: [push, pull_request]
jobs:
  check:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: "11.0.x"
      - run: dotnet build src/Lyn.Cs.Cli/Lyn.Cs.Cli.csproj -c Release
      - run: ./bin/lyncs check ./my-app --format github
```

### `lyncs list [dir] [--json]` *(alias: `routes`)*

Prints every discovered page route, `[Route]` endpoint, and public server RPC method with its parameter signature:

```bash
./bin/lyncs list examples/taskboard
./bin/lyncs list examples/taskboard --json
```

### `lyncs compile <file.lyncs> [--js]`

Inspects exactly what the compiler generates for a single `.lyncs` file — great for learning how Lyn turns JSX and C# into SSR code and browser JS:

```bash
# View generated C# class (Lyn.Compiled.* : LynBase)
./bin/lyncs compile examples/taskboard/ui/pages/index.lyncs

# View emitted minimal ES2020 browser JS (__lyn.register(...))
./bin/lyncs compile examples/taskboard/ui/pages/index.lyncs --js
```

### `lyncs cache [dir]` and `lyncs clear [dir]`

- `cache` compiles every `.lyncs` file and writes generated `.cs` files into `Config.CacheDir` (`.lyn-cache` by default).
- `clear` deletes the cache folder. When it isn't named `.lyn-cache`, only Lyn's own files in it go. When it holds something of the app (`"cache": "."` or `"ui"`), nothing is deleted and the exit code is 1.

`check` and `cache` also fail when a key of `lyn.json` has a value of the wrong type, and name it.

---

## Pre-Built UI Kit Commands

See [Pre-Built UI Components](ui-components.md) for full prop references.

```bash
# List available built-in components
./bin/lyncs ui:list

# Copy DataTable into my-app/ui/components/DataTable.lyncs
./bin/lyncs ui:add DataTable my-app

# Overwrite an existing component file
./bin/lyncs ui:add DataTable my-app --force

# Install one from a GitHub repository; lyn-ui.lock.json records the commit
./bin/lyncs ui:add acme/ui:components/Card.lyncs my-app

# Package a component as Badge.lyn-ui.json to share it, or all of them as one bundle
./bin/lyncs ui:export Badge my-app --author="Ada" --version=1.0.0 --out=Badge.lyn-ui.json
./bin/lyncs ui:export team-kit.json my-app

# Install a bundle into another project
./bin/lyncs ui:install Badge.lyn-ui.json other-app
```

---

## Queue, Scheduler, Microservices & LSP

```bash
# Background jobs (LynQueue)
./bin/lyncs queue:work my-app --stop-when-empty
./bin/lyncs queue:status my-app
./bin/lyncs queue:failed my-app
./bin/lyncs queue:retry job_a1b2c3d4 my-app
./bin/lyncs queue:retry all my-app

# Cron scheduler (LynSchedule); schedule:run exits 1 when a task failed
./bin/lyncs schedule:list my-app
./bin/lyncs schedule:run my-app
./bin/lyncs schedule:work my-app

# Microservices topology ([Service("...")])
./bin/lyncs split:plan my-app

# Built-in LSP 3.17 server over stdio (used by VS Code, Neovim, Zed, Helix)
./bin/lyncs lsp
```

---

## Common Mistakes & Troubleshooting

**`./bin/lyncs ui:add DataTable --dir my-app` fails or writes into the current directory**
`ui:add`, `ui:export`, and `ui:install` take the project directory as a **positional argument**, not `--dir`. Run `./bin/lyncs ui:add DataTable my-app`.

**`A service node (--service / "service_only": true) needs LYN_SERVICE_SECRET`**
Service-only nodes refuse to start without a shared HMAC secret so nobody on your network can spoof internal service RPCs. Set `LYN_SERVICE_SECRET` in your environment or `.env` before running `lyncs serve --service`.

**`WARNING: neither APP_KEY nor LYN_APP_SECRET is set` when using `--prod`**
In production mode (`--prod`), `LynAuth` refuses to sign or verify session cookies with a temporary dev key, or with one shorter than 32 bytes. Generate one with `openssl rand -hex 32` and set `APP_KEY` in `.env` (or export `LYN_APP_SECRET`).

**`Unknown command` typo**
Notice that `queue:*`, `schedule:*`, `split:*`, `ui:*`, and `make:*` use a colon (`:`) separator. Run `./bin/lyncs help` anytime to see the full list.

---

## Practice Exercise (Try It Yourself)

1. Run `./bin/lyncs compile examples/site/ui/pages/about.lyncs --js` and notice that it prints **nothing** (0 bytes of JS because the About page is purely static!).
2. Now run `./bin/lyncs compile examples/taskboard/ui/pages/index.lyncs --js` and observe the compact `__lyn.register("TaskBoard", ...)` output.
3. Run `./bin/lyncs check examples/taskboard --format json` and inspect the structured JSON output.

---

## Next Steps

- [Getting Started, Config & `.env`](getting-started.md) — walkthrough of building your first app.
- [Editor Setup (`lyncs lsp`)](editors.md) — hook `lyncs lsp` into VS Code, Rider, Neovim, Zed, or Helix.
- [Lyn Studio, Hot Reload, LSP 3.17 & Testing](studio-lsp-testing.md) — developer dashboard and automated test runners.
