# Getting Started with Lyn C#

Lyn C# (`lyn-cs`) lets you build reactive, full-stack web apps in **pure C# and .NET** with zero JavaScript frameworks, zero bundlers, and zero external NuGet packages.

## Prerequisites

- **.NET 10 or .NET 11 SDK** (`dotnet --version`)
  - macOS: `brew install dotnet`
  - Linux / Windows: [dotnet.microsoft.com/download](https://dotnet.microsoft.com/download)
- *(Optional)* `sqlite3` CLI (pre-installed on macOS and most Linux distributions) for SQLite databases, or any ADO.NET provider (`Npgsql`, `Microsoft.Data.SqlClient`, `MySqlConnector`) for server databases.
- *(Optional)* Node.js 20+ only if you want to run offline headless DOM tests (`BrowserSession`) or rebuild `runtime/dist/*`.

## 1. Build the `lyncs` CLI

Clone or download `lyn-cs` and build the Release CLI once:

```bash
git clone https://github.com/lynjsx/lyn-cs.git
cd lyn-cs
dotnet build src/Lyn.Cs.Cli/Lyn.Cs.Cli.csproj -c Release
./bin/lyncs version
```

## 2. Scaffold Your First Project

```bash
./bin/lyncs new hello-lyn
cd hello-lyn
```

Available presets:
- *(default)* — Full-stack app (`lyn.json`, `ui/pages/layout.lyncs`, `ui/pages/index.lyncs`, `ui/api/endpoints.lyncs`, `public/style.css`)
- `--minimal` — Single interactive page + `lyn.json`
- `--api` — JSON API + health endpoint
- `--saas` — SaaS starter with `[Auth]`, `[Permission]`, and `[Admin]` tabs

## 3. Write a Reactive `.lyncs` Page

Open `ui/pages/index.lyncs`:

```csharp
// ui/pages/index.lyncs

static readonly List<string> _notes = new() { "Ship Lyn C# app" };

public List<string> addNote(string text) {
    string clean = trim(text);
    if (size(clean) == 0) throw new LynErrors.ValidationError("note", "Cannot be empty");
    _notes.Add(clean);
    return new List<string>(_notes);
}

public LynNode Home() {
    Page.title("My Notes");
    var notes = state(new List<string>(_notes));
    string draft = state("");
    string err = state("");

    return (
        <main class="container">
            <h1>Notes ({size(notes)})</h1>
            <form onSubmit={e => {
                e.preventDefault();
                try {
                    notes = addNote(draft);
                    draft = "";
                    err = "";
                } catch (Exception ex) {
                    err = ex.Message;
                }
            }}>
                <input value={draft} placeholder="New note..." onInput={e => { draft = e.target.value; }} />
                <button type="submit">Add</button>
            </form>
            {truthy(err) ? <p style="color:#dc2626">{err}</p> : null}
            <ul>
                {map(notes, n => <li key={n}>{n}</li>)}
            </ul>
        </main>
    );
}
```

## 4. Check & Run the Dev Server

```bash
# Type-check and Roslyn-compile every .lyncs file before running
../bin/lyncs check

# Start DevServer with automatic hot reload and Lyn Studio
../bin/lyncs serve --port 8080
```

Visit:
- **App**: `http://127.0.0.1:8080`
- **Lyn Studio**: `http://127.0.0.1:8080/_lyn/studio`

Edit `ui/pages/index.lyncs` and save — Lyn C# recompiles the changed file via in-process Roslyn into a fresh collectible `AssemblyLoadContext` and hot-swaps the page without restarting the server.

## 5. Run the Standard Showcase Apps

Lyn C# ships with five complete, zero-JS showcase apps matching the LynJSX ecosystem (each includes **Lyn Studio** at `/_lyn/studio` and **Admin Console** at `/_lyn/admin`):

```bash
# Koto Tea & Craft — multi-page storefront, 0-byte-JS About page, cart drawer, checkout
./bin/lyncs serve --dir examples/site --admin --port 8080

# BayaniCoop — cooperative finance portal (Dashboard, Savings, Loans, Approvals, Switch Role)
./bin/lyncs serve --dir examples/coop --admin --port 8080

# ShiftGrid — hospital shift roster (Weekly Grid, Open Pool, >40h overtime alerts, Swaps)
./bin/lyncs serve --dir examples/roster --admin --port 8080

# SprintFlow — multi-page HTML5 Drag-and-Drop Kanban, WIP alerts, Sprints, Team Digest, Insights & Cron
./bin/lyncs serve --dir examples/kanban --admin --port 8080

# TaskBoard — compact Kanban + live() + call() multipart upload progress + CSV Import + Granular RBAC
./bin/lyncs serve --dir examples/taskboard --admin --port 8080
```

Visit `http://127.0.0.1:8080`, `http://127.0.0.1:8080/_lyn/studio`, and `http://127.0.0.1:8080/_lyn/admin`.

## 6. Embedding `Lyn.Cs` in Your Own `.NET` App

Add a project reference to `src/Lyn.Cs/Lyn.Cs.csproj` (or NuGet package `Lyn.Cs`) and start a standalone server in 4 lines of C#:

```csharp
using Lyn;
using Lyn.Http;

var app = LynApp.FromDir(Directory.GetCurrentDirectory());
app.Admin(opts => opts.Title = "My Admin"); // enable /_lyn/admin
using var server = new DevServer(app, port: 8080);
server.Start();
Console.ReadLine();
```

Or drop `.lyncs` components into an existing ASP.NET Core / Razor application — see [ASP.NET Core & Razor Integration](aspnetcore.md).
