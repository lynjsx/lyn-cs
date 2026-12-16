# The `lyncs` CLI

`lyncs` is the single command-line tool for scaffolding, compiling, serving, inspecting, and managing Lyn C# projects.

```bash
# Run via the repo wrapper
./bin/lyncs <command> [options]

# Or directly via dotnet
dotnet run --project src/Lyn.Cs.Cli -- <command> [options]
```

## Project Scaffolding & Code Generation

### `lyncs new <app-name> [--minimal|--api|--saas]`
Creates a new Lyn C# project directory with `lyn.json`, `ui/pages/`, `ui/api/`, and `public/`:
- **default** — Full-stack layout + interactive home page + sample API endpoint + CSS.
- `--minimal` — Single interactive `ui/pages/index.lyncs` + `lyn.json`.
- `--api` — JSON API starter with health check endpoint.
- `--saas` — SaaS starter with `[Auth]`, `[Permission]`, and `[Admin]` endpoints.

### `lyncs make <Name>` / `lyncs make:component <Name>` / `lyncs make:page <path>`
Scaffolds a new `.lyncs` component or page file:
```bash
./bin/lyncs make:component UserBadge
./bin/lyncs make:page settings/profile
```

## Development Server & Compilation

### `lyncs serve [options]` *(alias: `dev`)*
Starts the built-in HTTP `DevServer` with automatic Roslyn hot reloading, static file serving, SSE live hub, and **Lyn Studio** (`/_lyn/studio`).

| Flag | Default | Description |
|------|---------|-------------|
| `--dir <path>` | `.` | Project root containing `lyn.json` |
| `--host <ip>` | `127.0.0.1` | Bind address |
| `--port <num>` | `8080` | HTTP port |
| `--prod` | `false` | Production mode (disables Studio & hot reload) |
| `--service <name>` | *(none)* | Run only `[Service("<name>")]` functions (microservice worker mode) |
| `--admin` | `false` | Enable `/_lyn/admin` console |

### `lyncs check [dir] [--format json]`
Parses, analyzes, and Roslyn-compiles every `.lyncs` file in the project, verifying cross-file component references and security rules. Prints diagnostics with original `.lyncs` `file:line:column` coordinates (or structured JSON for CI with `--format json`). Exits non-zero on any error.

### `lyncs list [dir] [--json]` *(alias: `routes`)*
Lists every discovered page route, JSON/multipart `[Route]` endpoint, and public server RPC method.

### `lyncs compile <file.lyncs> [--js|--cs]`
Inspects the compiled output of a single `.lyncs` file:
- `--cs` *(default)* — prints the generated C# SSR class (`Lyn.Compiled.*`).
- `--js` — prints the emitted minimal browser JS bundle (`__lyn.register(...)`) and tree-shaken module/helper list.

### `lyncs cache [dir]` / `lyncs clear [dir]`
- `cache` — pre-compiles every `.lyncs` file and writes generated `.cs`/`.js` metadata into `.lyn-cache`.
- `clear` — deletes `.lyn-cache`.

## Pre-Built UI Kit

| Command | Description |
|---------|-------------|
| `lyncs ui:list` | Lists built-in UI components (`DataTable`, `VirtualList`, `Pagination`, `CrudPanel`). |
| `lyncs ui:add <Name> [--dir <dir>] [--force]` | Copies the component `.lyncs` source into `ui/components/<Name>.lyncs` so you own and can edit it. |
| `lyncs ui:export <out.json> [--dir <dir>]` | Packages `ui/components/*.lyncs` into a portable JSON component bundle. |
| `lyncs ui:install <bundle.json> [--dir <dir>] [--force]` | Installs components from a local JSON bundle into `ui/components/`. |

## Queue, Scheduler & Microservices

| Command | Description |
|---------|-------------|
| `lyncs queue:work [--queue default] [--once] [--max 100]` | Runs durable background queue worker(s). |
| `lyncs queue:status` | Prints queued, running, completed, and failed counts. |
| `lyncs queue:failed` | Lists dead-letter failed jobs with IDs and last errors. |
| `lyncs queue:retry <job-id\|all>` | Re-queues one failed job or all failed jobs. |
| `lyncs schedule:list` | Lists registered cron tasks and expressions. |
| `lyncs schedule:run` | Evaluates and executes all tasks due for the current minute. |
| `lyncs split:plan [dir]` | Inspects `[Service("...")]` annotations and prints a production deployment / routing plan (`LYN_SERVICE` + `LYN_SPLIT_SERVICES`). |

## Editor Tooling & Version

| Command | Description |
|---------|-------------|
| `lyncs lsp` | Starts the built-in LSP 3.17 JSON-RPC 2.0 server over stdio. |
| `lyncs version` | Prints `lyn-cs` and `.NET` runtime versions. |
| `lyncs help` | Prints CLI usage summary. |
