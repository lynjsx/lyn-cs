# Project structure and lyn.json

Every Lyn port (PHP, Go, Python, Ruby, and the rest) uses the same project layout and the same `lyn.json`
keys, so a Lyn app looks the same whatever language runs it. This page is the same in every port; only the
code-entry file and the namespace syntax change. In Lyn C# the code entry is `app/LynStartup.cs`, and the
source folders need no namespace (a `.lyncs` file without one gets its own under `Lyn.Compiled`).

## The layout

`lyncs new my-app` creates:

```
my-app/
├── lyn.json              the project's settings (below)
├── .env                  APP_NAME, APP_ENV, APP_KEY (random), DB settings; never committed
├── .gitignore            .env, keys, the cache, database/*.sqlite, storage/, build/, dist/
├── ui/
│   ├── pages/            pages: ui/pages/index.lyncs is /, ui/pages/layout.lyncs wraps them
│   └── components/       components the pages use
├── public/               static files (images, CSS, favicon), served as they are
├── database/
│   ├── app.sqlite        the default SQLite database (created on first use, gitignored)
│   └── migrations/       migrations, run in class-name order
├── app/                  server code in C#, with the bootstrap (Lyn C#: app/LynStartup.cs)
└── tests/                optional
```

Lyn C# needs no `.csproj` for this: `lyncs serve` compiles `ui/`, `app/` and `database/migrations/` in the
process. An `app/` or `src/` folder that holds a `.csproj` is a .NET project of its own, which Lyn doesn't
compile as app code.

Other folders under `ui/` are yours: `ui/api/` for JSON endpoints, `ui/billing/` for a team's feature. Every
source file under a source folder belongs to the project.

## File extensions

A source file ends in `.lyncs` or in `.lcs`: `Card.lyncs` and `Card.lcs` are the same kind of file. Use the one you
like, or both in one project; components, pages, layouts and hot reloading work across them. To switch, rename the
files: nothing in them changes, and addresses stay the same (`ui/pages/about.lcs` is still `/about`). The extension
is written in small letters, as here.

`"extension"` in lyn.json says which one the generators write (`lyncs make:component`, `make:page`, `make:crud`,
`ui:add`, `ui:install`, Studio's UI kit). `lyncs new my-app --ext=lcs` starts an app with it. A component can't be in
two files, so having both `Card.lyncs` and `Card.lcs` is an error that names both files, and so are two layouts or two
404 pages in one folder and two page files for one address. The generators replace or refuse the file that is there, whichever extension it has.

Every Lyn port has two extensions: its own `.lyn…` one, and `l` with the language's (`.lphp`, `.lpy`, `.lrs`, `.lgo`).
These guides write `.lyncs`; all they say holds for `.lcs`.

## lyn.json

```json
{
  "name": "My App",
  "sources": { "ui": "" },
  "pages": "ui/pages",
  "components": "ui/components",
  "extension": "lyncs",
  "public": "public",
  "cache": ".lyn-cache",
  "navigation": "spa",
  "bootstrap": "app/LynStartup.cs",
  "database": "database/app.sqlite",
  "migrations": "database/migrations",
  "port": 8080
}
```

Every key may be left out; the default is used then. `lyncs new` writes them all so they are easy to find and
change. Paths are relative to the folder lyn.json is in (absolute paths work too).

A key with a value of the wrong type is named once on the command line and its default is used; the other keys
still count, and `lyncs check` and `lyncs cache` fail until it is right. Only a wrong `sources` or `bootstrap`,
or a file that is not a JSON object, stops the app: without its bootstrap it would run without its sign-in and
access rules. Keys Lyn doesn't know are ignored.

| Key | Meaning | Default |
| --- | --- | --- |
| `name` | The app's name: the Admin Console's title (`<name> Admin`) and the title of a page that sets none | `APP_NAME` of `.env`, else the folder's name |
| `sources` | The source folders. Lyn C# reads the `.lyncs` and `.lcs` files under each one; the value of a folder is unused, so `{"ui": ""}` and the list `["ui"]` mean the same. The `pages` and `components` folders are read too, wherever they are | `{"ui": ""}` |
| `pages` | The pages folder; `false` for none (`[Route]` endpoints still work) | `pages` in the first source folder |
| `components` | The components folder: where `lyncs make:component`, `lyncs ui:add`, Studio's UI kit and the generators put components | `components` in the first source folder |
| `extension` | What the generators name source files: `"lyncs"` or `"lcs"`. Files of both are always read | `"lyncs"` |
| `public` | Static files, served as they are (never dotfiles) | `public` |
| `cache` | The generated C# files `lyncs cache` writes, and what Lyn Studio keeps in development (`studio/`: [sent mail and the last runs of tasks](studio-lsp-testing.md#activity-live-events-scheduled-tasks-and-mail)). Keep it out of git, and give it a folder of its own: `lyncs clear` deletes nothing in one that holds something of the app (`.`, `ui`, `public`), and only Lyn's files in one that isn't named `.lyn-cache` | `.lyn-cache` |
| `navigation` | `"spa"`: links load the next page in the background and keep shared layouts alive; `"mpa"`: every link loads a whole page | `"spa"` |
| `bootstrap` | The code every entry point runs first: sessions, middleware, the database, auth. A `.cs` file of `app/`, or a class name (`"MyStartup"`) | the class `LynStartup`, when there is one |
| `database` | The default SQLite database: used when the bootstrap connects no database. Opened on the first query | none |
| `migrations` | The migrations folder: `lyncs migrate`, `lyncs make:migration`, Studio's Migrations tab | `database/migrations` |
| `port` | The port `lyncs serve` listens on unless `--port` is given | `8080` |

Lyn C# also has settings of its own (`dev`, `studio`, `csrf`, `login_path`, `max_body_bytes` and more): see
[Getting Started](getting-started.md#lynjson-reference).

### .env

The project's `.env` is read before `lyn.json`, wherever the app starts. A value the process environment
already has wins over the file's. `APP_KEY` signs sessions and tokens (`LYN_APP_SECRET`, when set, is used
instead); `APP_ENV=production` turns development mode and Studio off, and so does every name
other than `local`, `development`, `dev`, `test` and `testing`.

### The database in Lyn C#

`database` needs the `sqlite3` command-line tool on the `PATH`, and no NuGet package. To use PostgreSQL, MySQL
or SQL Server, connect it with its ADO.NET provider in the bootstrap (`LynDb.ConnectAdo(...)`); `database` is
then ignored. See [Database](database.md).

## The code entry: app/LynStartup.cs

```csharp
// app/LynStartup.cs
using Lyn.Http;

public static class LynStartup
{
    public static void Configure(LynApp app)
    {
        app.Use(LynApp.SessionMiddleware());
    }
}
```

The `lyncs` commands that load the app run `Configure` once, before anything else: `serve`, `queue:*`,
`schedule:*` and `migrate*`. In a program of your own (`LynApp.FromDir(...)`, ASP.NET Core, a test) call
`app.RunStartup()`. `serve` doesn't run it again when a file changes: restart it after changing the bootstrap.

Classes in other `.cs` files of `app/` are used from `.lyncs` files without a `using` unless they are in a
namespace of their own. `.cs` files have no implicit usings, so each one names what it needs (`using System;`).

## Folder names and case

The standard folders are lowercase: `ui/pages`, `ui/components`. A port may keep another case only where its
language has a hard rule that requires it.

**Lyn C# has no such rule.** C# doesn't tie a class to its file's name or folder. A page's URL comes from its
path (`ui/pages/about.lyncs` is `/about`, `ui/pages/users/[id].lyncs` is `/users/5`), so page files are
lowercase; component files keep their component's name (`ui/components/Counter.lyncs` has `Counter`), and so
do the classes in `app/` (`app/Models/Post.cs`).

## Compatibility

Projects made before this layout keep working unchanged. Lyn C# still reads these names and prints one line on
stderr that says the new ones, such as
`[lyn] lyn.json: "title" is now "name", "ui" is now "sources"; src/ is now app/ (migrations: database/migrations/) (the old names still work)`:

| Before | Now |
| --- | --- |
| `"title"` | `"name"` |
| `"ui": "ui"` | `"sources": {"ui": ""}` |
| `"navigation": "ssr"` | `"navigation": "mpa"` |
| `src/` | `app/` |
| `src/Migrations/` | `database/migrations/` |

When lyn.json has both an old key and the new one, the new one counts. Both `app/` and `src/` are compiled
when both exist. In a project that has only `src/`, the generators go on writing there.

`lyncs new` only writes the standard layout.

## What `lyncs new` writes

`lyn.json` with every key above, `.env` with a random `APP_KEY`, `.gitignore`, `app/LynStartup.cs`,
`public/style.css`, `ui/pages/` (layout, index, not_found, login, register, dashboard), `ui/components/Counter.lyncs`, and the
accounts: `app/Accounts.cs`, `ui/api/account.lyncs` (`login.lyncs` and `register.lyncs` send their forms there), and
`database/migrations/M2026_01_01_000001_create_users.cs`; `dashboard.lyncs` is for people who are signed in. The presets `--minimal`, `--api` and `--saas` have the same
folders with less or more in them: see the [CLI](cli.md#lyncs-new-app-name-preset). Add to an app with the
generators.

The app's name comes from its folder: `lyncs new my-shop` names it "My Shop" in `lyn.json` and `.env`. A folder
that already has files is refused, so nothing is overwritten.

## Upgrading an existing project

### From 0.9.0

- `lyncs` refuses an option or a command it doesn't know, where it ignored the option. Commands that work on an app end with exit
  code 1 in a folder without one; `lyncs check` said OK.
- `lyncs make:crud` makes a page for people who are signed in; it was open to everybody unless `--auth` was given. `--public`
  makes an open one. A page over the table `users` needs the ability `admin`. Pages that are there stay as they are.
- A type of `--fields` that isn't known is refused; so is anything but `:nullable` behind it.
- New migrations are called `M2026_12_24_153000_create_notes`. Those with the older names still run, and before the new ones.
- A page with `[Auth]` sends a guest to `/login` when the app has a page there and `login_path` isn't set; it was a 401. Set
  `"login_path": ""` to keep that. Endpoints and server functions still answer 401.
- A page without a title of its own is called as the app is: `name`, else `APP_NAME`, else the folder. It was "Lyn C# App".
- `lyncs serve` warns about a missing `APP_KEY` whenever it runs in production, not only with `--prod`.

### From the layout before 0.9.0

Nothing has to change. To use the standard layout:

1. `git mv src app`, and move the migrations: `mkdir -p database && git mv app/Migrations database/migrations`.
   The classes keep their names, so migrations that ran stay recorded as run.
2. In lyn.json, rename `"title"` to `"name"`, replace `"ui": "ui"` with `"sources": {"ui": ""}`, and add the
   keys you want: `pages`, `components`, `bootstrap`, `database`, `migrations`, `port`.
3. `lyncs serve` now listens on port 8080 instead of 8085 when neither `--port` nor `"port"` says another.
   Add `"port": 8085` to keep the old one.
4. `lyncs migrate:rollback` now undoes the last batch (everything the last `migrate` ran), as in the other
   ports. `--step=1` undoes one migration, as before.
5. Put `APP_KEY=<64 random hex characters>` in `.env` if sessions should survive a restart in development.
   Production needs it, or `LYN_APP_SECRET`, as before.
