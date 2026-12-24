using System.Security.Cryptography;
using System.Text;
using Lyn.Json;
using Lyn.Util;

namespace Lyn.Cli;

/// <summary>The files of <c>lyncs new</c>: the standard layout every Lyn port shares (docs/project-structure.md).</summary>
internal static partial class AppScaffold
{
    /// <summary>Whether the app has accounts: the default one and --saas.</summary>
    private static bool HasAccounts(string preset) => preset is "default" or "saas";

    /// <summary>Writes a new app into <paramref name="dir"/>, which must be new or empty (a .git folder may be there).</summary>
    internal static void Create(string dir, string preset, string extension)
    {
        if (File.Exists(dir)) throw new IOException($"'{dir}' is a file, not a directory");
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).FirstOrDefault(e => e != ".git") is { } there)
            throw new IOException($"There are files in {dir} already ({there}): lyncs new needs an empty folder. Nothing was written.");

        foreach (var (name, text) in Files(LynConfig.TitleOf(dir), preset))
        {
            string Named(string s) => s.Replace(".lyncs", "." + extension, StringComparison.Ordinal).Replace("\"extension\": \"lyncs\"", $"\"extension\": \"{extension}\"", StringComparison.Ordinal);
            string file = Path.Combine(dir, Named(name));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string written = Named(text).ReplaceLineEndings("\n");
            if (name == ".env") PrivateFiles.WriteAllText(file, written); // it holds APP_KEY
            else File.WriteAllText(file, written, new UTF8Encoding(false));
        }
    }

    private static IEnumerable<(string Name, string Text)> Files(string name, string preset)
    {
        string quoted = LynJson.Quote(name);
        yield return ("lyn.json", $$"""
            {
              "name": {{quoted}},
              "sources": {
                "ui": ""
              },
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

            """);
        yield return (".env", $"""
            APP_NAME={quoted}
            APP_ENV=local
            # Signs sessions and tokens. Every environment has its own; anyone who knows it can sign in as anyone.
            APP_KEY={Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))}
            # The database is lyn.json's "database" (database/app.sqlite), unless app/LynStartup.cs connects another one:
            # DATABASE_URL="Host=127.0.0.1;Database=app;Username=app;Password=..."

            """);
        yield return (".gitignore", """
            .env
            .env.*
            !.env.example
            *.pem
            *.key
            *.p12
            .lyn-cache/
            database/*.sqlite
            database/*.sqlite-*
            /storage/
            bin/
            obj/
            build/
            dist/
            node_modules/

            """);
        bool accounts = HasAccounts(preset);
        string setup = !accounts ? "" : """

                    // Sessions that ended (sign-out, another password) stay so when the app starts again
                    LynAuth.SetTokenRevocations(new FileTokenRevocations(Path.Combine(app.Config.Root, "storage", "revocations.json")));
                    // [Auth("admin")]: the accounts whose role in the table users is admin
                    LynAuth.DefineGate("admin", Accounts.IsAdmin);

            """;
        yield return ("app/LynStartup.cs", $$"""
            {{(accounts ? "using System.IO;\nusing Lyn.Auth;\n" : "")}}using Lyn.Http;

            /// <summary>Runs once when the app starts (lyn.json's "bootstrap"): sessions, middleware, the database, jobs.</summary>
            public static class LynStartup
            {
                public static void Configure(LynApp app)
                {
                    // The user of the session cookie LynAuth.EncodeSession makes; APP_KEY from .env signs it
                    app.Use(LynApp.SessionMiddleware());
            {{setup}}
                    // Another database than lyn.json's "database", with its ADO.NET provider:
                    // LynDb.ConnectAdo(new Npgsql.NpgsqlConnection(LynEnv.Get("DATABASE_URL")));

                    // In production the Admin Console opens for the people you choose:
                    // app.Admin(new AdminPanel.Config { Ability = "admin" });
                }
            }

            """);
        yield return ("public/style.css", """
            body { margin: 0; font: 16px/1.6 system-ui, -apple-system, sans-serif; color: #1f2937; background: #fff; }
            .site { max-width: 780px; margin: 0 auto; padding: 24px; }
            nav { display: flex; gap: 16px; align-items: center; padding-bottom: 16px; border-bottom: 1px solid #e5e7eb; margin-bottom: 28px; }
            nav a { color: #2563eb; text-decoration: none; font-weight: 500; }
            nav form { margin-left: auto; }
            button { font: inherit; padding: 6px 12px; border: 1px solid #d1d5db; border-radius: 6px; background: #f9fafb; cursor: pointer; }
            input { font: inherit; padding: 6px 10px; border: 1px solid #d1d5db; border-radius: 6px; }
            .form { display: grid; gap: 14px; max-width: 360px; }
            .form label { display: grid; gap: 4px; }
            .error { color: #b91c1c; }
            .saved { color: #15803d; }
            .rows { list-style: none; padding: 0; }
            .rows li { display: flex; gap: 12px; align-items: center; justify-content: space-between; padding: 8px 0; border-bottom: 1px solid #e5e7eb; }

            """);
        yield return ("database/migrations/.gitkeep", "");

        if (preset == "api")
        {
            yield return ("ui/pages/.gitkeep", "");
            yield return ("ui/components/.gitkeep", "");
            yield return ("ui/api/health.lyncs", """
                [Route("/api/ping")]
                public Dict ping() {
                    return dict("ok", true, "runtime", "lyn-cs");
                }

                """);
            yield return ("ui/api/items.lyncs", """
                [Route("/api/items")]
                public Dict itemsList() {
                    return dict("items", LynDb.Table("items").OrderBy("id", "DESC").Limit(100).Get());
                }

                [RateLimit(60, 60)]
                [Route("/api/items", Methods = new[] { "POST" })]
                public Dict itemsCreate(LynRequest req) {
                    var data = validate(req.JsonMap(), stringMap("name", "required|max:120"));
                    long id = LynDb.Table("items").Insert(dict("name", get(data, "name")));
                    return dict("id", id, "name", get(data, "name"));
                }

                """);
            yield return ("database/migrations/M2026_01_01_000001_create_items.cs", """
                using Lyn.Db;

                /// <summary>Run with `lyncs migrate`, undone with `lyncs migrate:rollback`.</summary>
                public sealed class M2026_01_01_000001_create_items : LynDb.IMigration
                {
                    public void Up(LynDb.Conn db) =>
                        LynDb.Schema.Create(db, "items", t => t.Id().String("name"));

                    public void Down(LynDb.Conn db) =>
                        LynDb.Schema.DropIfExists(db, "items");
                }

                """);
            yield break;
        }

        string links = !accounts ? """
            <a href="/_lyn/studio" data-reload>Studio</a>
                            <a href="/_lyn/admin" data-reload>Admin</a>
            """ : $$"""
            {LynAuth.Check() ? <a href="/dashboard">Dashboard</a> : null}{{(preset == "saas" ? "\n                {LynAuth.Check() ? <a href=\"/projects\">Projects</a> : null}\n                {LynAuth.Check() ? <a href=\"/settings\">Settings</a> : null}" : "")}}
                            {LynAuth.Check() ? null : <a href="/login">Sign in</a>}
                            {LynAuth.Check() ? null : <a href="/register">Create an account</a>}
                            {LynAuth.Check() ? <form method="post" action="/logout"><button>Sign out</button></form> : null}
            """;
        yield return ("ui/pages/layout.lyncs", $$"""
            public LynNode Layout(LynNode children) {
                Page.head("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" />");
                Page.head("<link rel=\"stylesheet\" href=\"/style.css\" />");

                return (
                    <div class="site">
                        <nav>
                            <a href="/">Home</a>
                            {{links}}
                        </nav>
                        <main>{children}</main>
                    </div>
                );
            }

            """);
        string shown = LynProject.EscHtml(name).Replace("{", "&#123;").Replace("}", "&#125;");
        if (preset == "minimal")
        {
            yield return ("ui/pages/index.lyncs", $$$"""
                public LynNode Home() {
                    int count = state(0);
                    Page.title({{{quoted}}});

                    return (
                        <section>
                            <h1>Welcome to {{{shown}}}</h1>
                            <button onClick={() => { count = count + 1; }}>Clicked {count} times</button>
                        </section>
                    );
                }

                """);
            yield return ("ui/components/.gitkeep", "");
            yield break;
        }
        yield return ("ui/pages/index.lyncs", $$$"""
            /// <summary>A server function: the button below calls it over /_lyn/rpc.</summary>
            public string greet(string name) {
                return "Hello from C#, " + trim(name) + "!";
            }

            public LynNode Home() {
                string name = state("");
                string answer = state("");
                Page.title({{{LynJson.Quote("Home — " + name)}}});

                return (
                    <section>
                        <h1>Welcome to {{{shown}}}</h1>
                        <p>Edit <code>ui/pages/index.lyncs</code> and save to see hot reloading.</p>
                        <p>
                            <input value={name} placeholder="Your name" aria-label="Your name" onInput={e => { name = e.target.value; }} />
                            {" "}<button onClick={() => { answer = greet(name); }}>Greet</button>
                        </p>
                        {answer != "" ? <p>{answer}</p> : null}
                        <Counter label="Clicks" />
                    </section>
                );
            }

            """);
        yield return ("ui/pages/not_found.lyncs", $$"""
            public LynNode NotFound() {
                Page.status(404);
                Page.title({{LynJson.Quote("Not found — " + name)}});

                return (
                    <section>
                        <h1>Nothing here</h1>
                        <p>There is no page at <code>{Page.path}</code>. <a href="/">Go home</a></p>
                    </section>
                );
            }

            """);
        yield return ("ui/components/Counter.lyncs", """
            /// <summary>Runs in the browser: clicking changes its state without a request to the server.</summary>
            public LynNode Counter(string label) {
                int count = state(0);

                return (
                    <p>
                        {label}: <strong>{count}</strong>
                        {" "}<button onClick={() => { count = count + 1; }}>+1</button>
                    </p>
                );
            }

            """);
        if (accounts)
            foreach (var file in Accounts(name, preset == "saas")) yield return file;
    }
}
