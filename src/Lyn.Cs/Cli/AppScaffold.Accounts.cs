using Lyn.Json;

namespace Lyn.Cli;

/// <summary>The accounts of the default starter and of --saas: sign-up, sign-in, sign-out, and pages that need them.</summary>
internal static partial class AppScaffold
{
    private static string Migration(string cls, string table, string up) => $$"""
        using Lyn.Db;

        /// <summary>Run with `lyncs migrate`, undone with `lyncs migrate:rollback`.</summary>
        public sealed class {{cls}} : LynDb.IMigration
        {
            public void Up(LynDb.Conn db){{up}}

            public void Down(LynDb.Conn db) =>
                LynDb.Schema.DropIfExists(db, "{{table}}");
        }

        """;

    private static IEnumerable<(string Name, string Text)> Accounts(string name, bool saas)
    {
        string Title(string page) => $"    Page.title({LynJson.Quote($"{page} — {name}")});";

        yield return ("app/Accounts.cs", $$""""
            using System;
            using System.Collections.Generic;
            using System.Text.RegularExpressions;
            using Lyn.Auth;
            using Lyn.Db;
            using Lyn.Http;
            using Lyn.Runtime;

            /// <summary>The accounts of the table "users": what the pages and ui/api/account.lyncs use.</summary>
            public static class Accounts
            {
                public const int LeastPassword = 8;

                /// <summary>What the forms say about a problem, by the word in the address (/login?problem=wrong).</summary>
                public static string Problem(string code) => code switch
                {
                    "wrong" => "The email address or the password is wrong.",
                    "name" => "Write your name, at most 120 letters.",
                    "email" => "Write an email address, such as ada@example.com.",
                    "password" => $"The password needs at least {LeastPassword} letters.",
                    "taken" => "This email address can't be used. If it is yours, sign in with it.",
                    "current" => "The current password is wrong.",
                    _ => ""
                };

                /// <summary>The id of who is signed in.</summary>
                public static object Id() => IdOf(LynAuth.User()) ?? throw new Lyn.LynErrors.HttpError("Unauthenticated", 401);

                private static object? IdOf(object? user) => (user as Dictionary<string, object?>)?.GetValueOrDefault("id");

                /// <summary>Asked of the table each time: a role that is taken away is gone at once.</summary>
                public static bool IsAdmin(object user) =>
                    IdOf(user) is { } id && LynDb.Table("users").Where("id", id).Where("role", "admin").Exists();

                /// <summary>A new account, or the word for what is wrong with it. Its password is kept as a hash only.</summary>
                public static string Create(string name, string email, string password)
                {
                    string who = name.Trim(), address = email.Trim().ToLowerInvariant();
                    if (who.Length is 0 or > 120) return "name";
                    if (address.Length > 254 || !Regex.IsMatch(address, @"\A[^@\s]+@[^@\s]+\.[^@\s]+\z")) return "email";
                    if (password.Length is < LeastPassword or > 1000) return "password";
                    // Before the look for the address: the answer takes as long for one that has an account as for one that has none
                    string hash = LynAuth.HashPassword(password);
                    if (LynDb.Table("users").Where("email", address).Exists()) return "taken";
                    try
                    {
                        LynDb.Table("users").Insert(new Dictionary<string, object?> { ["name"] = who, ["email"] = address, ["password"] = hash, ["created_at"] = DateTime.UtcNow.ToString("O") });
                    }
                    catch (Exception) when (LynDb.Table("users").Where("email", address).Exists())
                    {
                        return "taken"; // two at the same time
                    }
                    return "";
                }

                /// <summary>Signs the account in and goes on to <paramref name="next"/>, a path of this site, or to /dashboard. Null: a wrong password.</summary>
                public static LynResponse? SignIn(string email, string password, string next, LynRequest req) =>
                    LynAuth.Attempt(email.Trim().ToLowerInvariant(), password) is { } user
                        ? Session(LynResponse.Redirect(Page.SanitizeLocalPath(next, "/dashboard"), 303), user, req) : null;

                /// <summary>The cookie holds only what pages show.</summary>
                private static LynResponse Session(LynResponse res, Dictionary<string, object?> user, LynRequest req)
                {
                    var kept = new Dictionary<string, object?>();
                    foreach (string key in new[] { "id", "name", "email", "role" }) kept[key] = user.GetValueOrDefault(key);
                    return res.WithSessionCookie("lyn_session", LynAuth.EncodeSession(kept), req: req);
                }

                public static LynResponse SignOut(LynRequest req)
                {
                    LynAuth.RevokeToken(req.Cookie("lyn_session")); // a copy of the cookie stops working too
                    return LynResponse.Redirect("/", 303).WithSessionCookie("lyn_session", "", 0, req);
                }
            {{(saas ? """

                /// <summary>Another name for who is signed in: the word for what is wrong with it, or "".</summary>
                public static string Rename(string name)
                {
                    if (name.Trim().Length is 0 or > 120) return "name";
                    LynDb.Table("users").Where("id", Id()).Update(new Dictionary<string, object?> { ["name"] = name.Trim() });
                    return "";
                }

                /// <summary>Another password: every session of the account ends.</summary>
                public static string ChangePassword(string current, string password)
                {
                    var row = LynDb.Table("users").Where("id", Id()).First();
                    if (!LynAuth.VerifyPassword(current, row?.GetValueOrDefault("password")?.ToString())) return "current";
                    if (password.Length is < LeastPassword or > 1000) return "password";
                    LynDb.Table("users").Where("id", Id()).Update(new Dictionary<string, object?> { ["password"] = LynAuth.HashPassword(password) });
                    LynAuth.RevokeUserTokens(Id());
                    return "";
                }

                /// <summary>A new cookie with the account as it is now.</summary>
                public static LynResponse Renew(LynResponse res, LynRequest req) =>
                    LynDb.Table("users").Where("id", Id()).First() is { } user ? Session(res, user, req) : SignOut(req);

            """ : "")}}}

            """");

        yield return ("ui/api/account.lyncs", """"
            /// <summary>The forms of the pages login and register are sent here. A visitor has ten tries a minute.</summary>
            [RateLimit(10, 60)]
            [Route("/login", "POST")]
            public LynResponse signIn(LynRequest req, string email = "", string password = "", string next = "") {
                return Accounts.SignIn(email, password, next, req)
                    ?? LynResponse.Redirect("/login?problem=wrong" + (next == "" ? "" : "&next=" + encodeURIComponent(next)), 303);
            }

            [RateLimit(10, 60)]
            [Route("/register", "POST")]
            public LynResponse signUp(LynRequest req, string name = "", string email = "", string password = "") {
                string problem = Accounts.Create(name, email, password);
                if (problem != "") return LynResponse.Redirect("/register?problem=" + problem, 303);
                return Accounts.SignIn(email, password, "", req) ?? LynResponse.Redirect("/login", 303);
            }

            [Route("/logout", "POST")]
            public LynResponse signOut(LynRequest req) {
                return Accounts.SignOut(req);
            }

            """" + (saas ? """"

            [Auth]
            [RateLimit(20, 60)]
            [Route("/settings/name", "POST")]
            public LynResponse saveName(LynRequest req, string name = "") {
                string problem = Accounts.Rename(name);
                return problem == "" ? Accounts.Renew(LynResponse.Redirect("/settings?saved=1", 303), req) : LynResponse.Redirect("/settings?problem=" + problem, 303);
            }

            [Auth]
            [RateLimit(10, 60)]
            [Route("/settings/password", "POST")]
            public LynResponse savePassword(LynRequest req, string current = "", string password = "") {
                string problem = Accounts.ChangePassword(current, password);
                return problem == "" ? Accounts.Renew(LynResponse.Redirect("/settings?saved=1", 303), req) : LynResponse.Redirect("/settings?problem=" + problem, 303);
            }

            """" : ""));

        yield return ("ui/pages/login.lyncs", $$"""
            public LynNode Login() {
            {{Title("Sign in")}}
                if (LynAuth.Check()) Page.redirect("/dashboard");
                string problem = Accounts.Problem(Page.query("problem"));

                return (
                    <section>
                        <h1>Sign in</h1>
                        {problem != "" ? <p class="error" role="alert">{problem}</p> : null}
                        <form class="form" method="post" action="/login">
                            <input type="hidden" name="next" value={Page.query("next")} />
                            <label>Email<input type="email" name="email" autocomplete="email" required /></label>
                            <label>Password<input type="password" name="password" autocomplete="current-password" required /></label>
                            <button>Sign in</button>
                        </form>
                        <p>No account yet? <a href="/register">Create one</a></p>
                    </section>
                );
            }

            """);
        yield return ("ui/pages/register.lyncs", $$"""
            public LynNode Register() {
            {{Title("Create an account")}}
                if (LynAuth.Check()) Page.redirect("/dashboard");
                string problem = Accounts.Problem(Page.query("problem"));

                return (
                    <section>
                        <h1>Create an account</h1>
                        {problem != "" ? <p class="error" role="alert">{problem}</p> : null}
                        <form class="form" method="post" action="/register">
                            <label>Name<input name="name" autocomplete="name" maxlength="120" required /></label>
                            <label>Email<input type="email" name="email" autocomplete="email" required /></label>
                            <label>Password<input type="password" name="password" autocomplete="new-password" minlength="8" required /></label>
                            <button>Create account</button>
                        </form>
                        <p>Have an account? <a href="/login">Sign in</a></p>
                    </section>
                );
            }

            """);
        yield return ("ui/pages/dashboard.lyncs", $$"""
            /// <summary>For people who are signed in: [Auth] sends everybody else to /login.</summary>
            [Auth]
            public LynNode Dashboard() {
            {{Title("Dashboard")}}
                string who = str(get(LynAuth.User(), "name"));{{(saas ? "\n    long projects = LynDb.Table(\"projects\").Where(\"user_id\", Accounts.Id()).Count();" : "")}}

                return (
                    <section>
                        <h1>Hello, {who}</h1>
                        <p>You are signed in as {get(LynAuth.User(), "email")}.</p>
                        {{(saas ? "<p>You have {projects} {projects == 1 ? \"project\" : \"projects\"}. <a href=\"/projects\">See them</a></p>" : "<p>This page is <code>ui/pages/dashboard.lyncs</code>.</p>")}}
                    </section>
                );
            }

            """);
        yield return ("database/migrations/M2026_01_01_000001_create_users.cs", Migration("M2026_01_01_000001_create_users", "users", """
             =>
                    LynDb.Schema.Create(db, "users", t => t.Id()
                        .String("name", 120)
                        .String("email", 254)
                        .String("password")
                        .String("role", 40, defaultVal: "user") // "admin" opens the pages with [Auth("admin")]
                        .Timestamps()
                        .Unique("email"));
            """));
        if (!saas) yield break;

        yield return ("database/migrations/M2026_01_01_000002_create_projects.cs", Migration("M2026_01_01_000002_create_projects", "projects", """

                {
                    LynDb.Schema.Create(db, "projects", t => t.Id()
                        .BigInt("user_id") // whose it is
                        .String("name", 120)
                        .Timestamps());
                    db.Execute($"CREATE INDEX {db.Ident("projects_user_id")} ON {db.Ident("projects")} ({db.Ident("user_id")});");
                }
            """));
        yield return ("ui/pages/projects.lyncs", $$$"""
            /// <summary>Only one's own: every question to the table names the owner, who is the one signed in and never a value from the browser.</summary>
            [Auth]
            public List<Dict> myProjects() {
                return LynDb.Table("projects").Where("user_id", Accounts.Id()).Select("id", "name").OrderBy("id", "DESC").Get();
            }

            [Auth]
            [RateLimit(60, 60)]
            public List<Dict> addProject(string name) {
                var clean = validate(dict("name", trim(name)), stringMap("name", "required|max:120"));
                LynDb.Table("projects").Insert(dict("user_id", Accounts.Id(), "name", get(clean, "name")));
                return myProjects();
            }

            [Auth]
            [RateLimit(60, 60)]
            public List<Dict> deleteProject(long id) {
                int gone = LynDb.Table("projects").Where("id", id).Where("user_id", Accounts.Id()).Delete();
                if (gone == 0) throw new LynErrors.HttpError("This project is gone", 404);
                return myProjects();
            }

            [Auth]
            public LynNode Projects() {
            {{{Title("Projects")}}}
                var projects = state(myProjects());
                string name = state("");
                string error = state("");

                return (
                    <section>
                        <h1>Projects</h1>
                        {error != "" ? <p class="error" role="alert">{error}</p> : null}
                        <p>
                            <input value={name} placeholder="A new project" aria-label="A new project" onInput={e => { name = e.target.value; }} />
                            {" "}<button onClick={() => { try { projects = addProject(name); name = ""; error = ""; } catch (Exception ex) { error = ex.Message; } }}>Add</button>
                        </p>
                        {size(projects) == 0 ? <p>No projects yet.</p> : null}
                        <ul class="rows">
                            {map(projects, p => (
                                <li key={get(p, "id")}>
                                    <span>{get(p, "name")}</span>
                                    <button onClick={() => { try { projects = deleteProject(toInt(get(p, "id"))); error = ""; } catch (Exception ex) { error = ex.Message; } }}>Delete</button>
                                </li>
                            ))}
                        </ul>
                    </section>
                );
            }

            """);
        yield return ("ui/pages/settings.lyncs", $$"""
            [Auth]
            public LynNode Settings() {
            {{Title("Settings")}}
                string problem = Accounts.Problem(Page.query("problem"));

                return (
                    <section>
                        <h1>Settings</h1>
                        {problem != "" ? <p class="error" role="alert">{problem}</p> : null}
                        {Page.query("saved") != "" ? <p class="saved" role="status">Saved.</p> : null}
                        <form class="form" method="post" action="/settings/name">
                            <label>Name<input name="name" value={str(get(LynAuth.User(), "name"))} maxlength="120" required /></label>
                            <button>Save</button>
                        </form>
                        <h2>Password</h2>
                        <form class="form" method="post" action="/settings/password">
                            <label>Current password<input type="password" name="current" autocomplete="current-password" required /></label>
                            <label>New password<input type="password" name="password" autocomplete="new-password" minlength="8" required /></label>
                            <button>Change password</button>
                        </form>
                    </section>
                );
            }

            """);
    }
}
