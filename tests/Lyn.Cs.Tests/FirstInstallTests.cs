using System.Diagnostics;
using System.Text.RegularExpressions;
using Lyn;
using Lyn.Auth;
using Lyn.Cli;
using Lyn.Db;
using Lyn.Http;
using Lyn.Json;
using Lyn.Queue;
using Lyn.Testing;
using Lyn.Ui;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.ProjectLayoutTests;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// The first minutes with Lyn: what the commands print can be typed as it is, every starter is usable, and a mistake is one line.
/// </summary>
public static class FirstInstallTests
{
    private static readonly string Launcher = Path.Combine(RepoRoot, "bin", "lyncs");

    public static void Run() => Suite("The first install: printed steps, starters, make:crud and mistakes", () =>
    {
        ATest("What lyncs new prints runs in a shell as it is, by a link and by the whole path", PrintedSteps);
        ATest("bin/lyncs works by links, and says in one sentence that the SDK is missing", TheLauncher);
        ATest("How a command is printed: the plain name only when it is this program", PrintedNames);
        ATest("Every starter: its pages, .env for its owner only, .gitignore", Starters);
        ATest("The starters' accounts: sign up, sign in, sign out, and what is refused", AccountsOfTheStarter);
        ATest("--saas: everybody has only their own projects", OwnProjectsOnly);
        ATest("--saas: name and password", Settings);
        ATest("make:crud says who may open the page, and the way in works", CrudPages);
        ATest("make:crud in an app without a sign-in", CrudWithoutSignIn);
        ATest("Studio's generator leaves the accounts to admins", StudiosCrud);
        ATest("make:crud's fields: as words or --fields; what isn't one is refused", Fields);
        ATest("Unknown commands and options are refused with one line", UnknownWords);
        ATest("A folder without an app: one line, and nothing is made", NoApp);
        ATest("Migrations run in the order they were made", MigrationNames);
        ATest("migrate:rollback stays rolled back", Migrations);
        ATest("Empty lists say so; ui:add --all", Lists);
        ATest("Without the sqlite3 program", WithoutSqlite);
        ATest("Production without a key has a warning", Production);
        ATest("The guide's first page and steps, word by word", Guide);
        ATest("A page without a title has the app's name", Titles);
        ATest("Where a page sends a visitor who isn't signed in", LoginPath);
        ATest("lyncs build, and an app that moved with its cache", Build);
    });

    /// <summary>Fails with one line that says <paramref name="part"/>.</summary>
    private static void Refused(string part, params string[] args)
    {
        var r = Failed(part, args);
        AssertEqual(1, r.Err.Trim().Split('\n').Length, "one line: " + r.Err);
    }

    private static Ran Did(params string[] args)
    {
        var r = Done(args);
        LynReset.All();
        return r;
    }

    private static string Made(params string[] options)
    {
        string dir = Temp("my-shop");
        Did(options.Prepend(dir).Prepend("new").ToArray());
        return dir;
    }

    /// <summary>The app in <paramref name="dir"/>, its tables made.</summary>
    private static void Opened(string dir, Action<LynApp> use)
    {
        Did("migrate", dir);
        var app = LynApp.FromDir(dir);
        try
        {
            app.RunStartup();
            use(app);
        }
        finally
        {
            app.Project.Dispose();
            LynReset.All();
        }
    }

    private static (string Name, string? Value)[] F(params string?[] form) => Enumerable.Range(0, form.Length / 2).Select(i => (form[2 * i]!, form[2 * i + 1])).ToArray();

    private static int _visitors;

    /// <summary>A form, sent by another visitor each time (the tries are counted).</summary>
    private static LynResponse Post(LynApp app, string path, (string Name, string? Value)[] form, string? cookie = null, string? ip = null, string site = "same-origin")
    {
        var headers = new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded", ["Sec-Fetch-Site"] = site };
        if (cookie is not null) headers["Cookie"] = cookie;
        return Call(app, "POST", path, headers, string.Join('&', form.Where(f => f.Value is not null).Select(f => f.Name + "=" + Uri.EscapeDataString(f.Value!))), ip ?? "10.1.1." + ++_visitors % 250);
    }

    private static LynResponse Page(LynApp app, string path, string? cookie = null) => Call(app, "GET", path, cookie is null ? null : new() { ["Cookie"] = cookie });

    private static LynResponse Rpc(LynApp app, string? cookie, string fn, params object?[] args)
    {
        var headers = new Dictionary<string, string> { ["X-Lyn-Rpc"] = "1", ["Content-Type"] = "application/json" };
        if (cookie is not null) headers["Cookie"] = cookie;
        return Call(app, "POST", "/_lyn/rpc", headers, Map(("fn", fn), ("args", args.ToList())));
    }

    private static string To(LynResponse res) => res.Status + " " + res.Headers.GetValueOrDefault("Location");
    private static string Session(LynResponse res) => CookieOf(res, "lyn_session");

    private static string SignedUp(LynApp app, string name)
    {
        var res = Post(app, "/register", F("name", name, "email", $" {name}@Example.com ", "password", "password-" + name));
        AssertEqual("303 /dashboard", To(res), "sign up " + name + ": " + To(res));
        return Session(res);
    }

    private static object? Studio(LynApp app, string action, object body)
    {
        var res = Call(app, "POST", "/_lyn/studio/api/" + action, new() { ["Host"] = "localhost", ["X-Lyn-Studio"] = "1", ["Content-Type"] = "application/json" }, body);
        AssertEqual(200, res.Status, action + ": " + res.Body());
        return LynJson.Parse(res.Body());
    }

    // ------------------------------------------------------------------------------------------ the shell

    private static ProcessStartInfo Shell(string dir, string? path, params string[] words)
    {
        var psi = new ProcessStartInfo("/bin/sh") { WorkingDirectory = dir, UseShellExecute = false };
        foreach (string w in words) psi.ArgumentList.Add(w);
        if (path is not null) psi.Environment["PATH"] = path;
        foreach (string mine in new[] { "LYN_LAUNCHER", "LYN_ENV", "APP_ENV", "APP_KEY", "APP_NAME" }) psi.Environment.Remove(mine);
        return psi;
    }

    private static Ran Sh(string dir, string? path, string line)
    {
        var r = Lyn.Util.ChildProcess.Run(Shell(dir, path, "-ec", line), null, TimeSpan.FromMinutes(5));
        return new Ran(r.ExitCode, r.Stdout, r.Stderr);
    }

    /// <summary>Starts a shell line that serves, waits for the address, and returns what it said until then.</summary>
    private static string Serves(string dir, string? path, string line, int port, params string[] env)
    {
        var psi = Shell(dir, path, "-c", line);
        psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        for (int i = 0; i < env.Length; i += 2) psi.Environment[env[i]] = env[i + 1];
        using var p = Process.Start(psi)!;
        var said = new System.Text.StringBuilder();
        void Heard(object _, DataReceivedEventArgs e) { lock (said) said.AppendLine(e.Data); }
        string Said() { lock (said) return said.ToString(); }
        p.OutputDataReceived += Heard;
        p.ErrorDataReceived += Heard;
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            for (int i = 0; i < 1200; i++)
            {
                if (p.HasExited) throw new InvalidOperationException(line + " ended: " + Said());
                try
                {
                    AssertEqual(200, (int)http.GetAsync($"http://127.0.0.1:{port}/").GetAwaiter().GetResult().StatusCode, line + ": " + Said());
                    return Said();
                }
                catch (HttpRequestException) { Thread.Sleep(100); }
            }
            throw new InvalidOperationException(line + " doesn't answer: " + Said());
        }
        finally
        {
            p.Kill(true);
            p.WaitForExit();
        }
    }

    /// <summary>The lines to copy: two spaces in front.</summary>
    private static List<string> Steps(string printed) =>
        printed[printed.Position("Next:")..].Split('\n').Where(l => l.StartsWith("  ", StringComparison.Ordinal) && !l.StartsWith("   ", StringComparison.Ordinal)).Select(l => l.Trim()).ToList();

    /// <summary>bin/lyncs, with this source in it.</summary>
    private static void BuildLauncher()
    {
        if (_built) return;
        var r = Lyn.Util.ChildProcess.Run(Shell(RepoRoot, null, "-c", "DOTNET_NOLOGO=1 dotnet build src/Lyn.Cs.Cli/Lyn.Cs.Cli.csproj -c Release -v quiet -nologo"), null, TimeSpan.FromMinutes(5));
        AssertEqual(0, r.ExitCode, r.Stdout + r.Stderr);
        _built = true;
    }

    private static bool _built;

    private static string Links()
    {
        string bin = Path.Combine(Temp(), "a bin");
        Directory.CreateDirectory(bin);
        File.CreateSymbolicLink(Path.Combine(bin, "one"), Launcher);
        File.CreateSymbolicLink(Path.Combine(bin, "lyncs"), "one"); // a link to a link, from its own folder
        return bin;
    }

    private static void PrintedSteps()
    {
        if (OperatingSystem.IsWindows()) return;
        BuildLauncher();
        string home = Temp(), bin = Links(), plain = Environment.GetEnvironmentVariable("PATH")!, withLink = bin + ":" + plain;
        foreach (var (path, line, name) in new[] { (withLink, "lyncs new 'my shop'", "lyncs"), (plain, $"'{bin}/lyncs' new it --saas", null), (withLink, "lyncs new small --minimal", "lyncs") })
        {
            var made = Sh(home, path, line);
            AssertEqual(0, made.Code, line + ": " + made);
            var steps = Steps(made.Out);
            string serve = steps[^1];
            steps.RemoveAt(steps.Count - 1);
            AssertTrue(steps[0].StartsWith("cd ", StringComparison.Ordinal) && serve.EndsWith(" serve", StringComparison.Ordinal), "cd first, serve last: " + made.Out);
            AssertEqual(line.Contains("--minimal") ? 1 : 2, steps.Count, "migrate only where there are tables: " + made.Out);
            if (name is not null) AssertEqual("lyncs serve", serve, "the plain name when it is on the PATH: " + serve);
            else AssertTrue(serve.StartsWith('/') || serve.StartsWith("'/", StringComparison.Ordinal), "its whole path when it isn't: " + serve);
            var ran = Sh(home, path, string.Join('\n', steps));
            AssertEqual(0, ran.Code, string.Join("; ", steps) + ": " + ran);
            int port = FreePort();
            string said = Serves(home, path, $"{steps[0]} && {serve} --port={port}", port);
            AssertContains(said, $"http://127.0.0.1:{port}/_lyn/studio");
        }
        Same(List("it", "my shop", "small"), Directory.GetFileSystemEntries(home).Select(Path.GetFileName).Order(StringComparer.Ordinal), "nothing else is left in the folder");
    }

    private static void TheLauncher()
    {
        if (OperatingSystem.IsWindows()) return;
        BuildLauncher();
        var r = Sh(Temp(), null, $"'{Links()}/lyncs' version");
        AssertTrue(r.Code == 0 && r.Out.StartsWith("lyn-cs " + LynConfig.Version, StringComparison.Ordinal) && r.Err == "", "by a link: " + r);
        // Without the SDK, or with another one
        string tools = Temp(), copy = Temp();
        foreach (string t in new[] { "bash", "dirname", "readlink", "grep", "cut", "paste", "cat" })
            if (new[] { "/usr/bin", "/bin" }.Select(d => Path.Combine(d, t)).FirstOrDefault(File.Exists) is { } there) File.CreateSymbolicLink(Path.Combine(tools, t), there);
        Directory.CreateDirectory(Path.Combine(copy, "bin")); // (one that isn't built)
        File.Copy(Launcher, Path.Combine(copy, "bin", "lyncs"));
        r = Sh(copy, tools, "bash bin/lyncs version");
        AssertTrue(r.Code == 1 && r.Err.Trim().Split('\n').Length == 1, "one sentence: " + r);
        AssertContains(r.Err, "sudo add-apt-repository ppa:dotnet/backports && sudo apt install dotnet-sdk-11.0");
        AssertContains(r.Err, "there is no dotnet command");
        File.WriteAllText(Path.Combine(tools, "dotnet"), "#!/bin/sh\necho '10.0.100 [/usr/lib/dotnet/sdk]'\n");
        File.SetUnixFileMode(Path.Combine(tools, "dotnet"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        AssertContains(Sh(copy, tools, "bash bin/lyncs version").Err, "this machine has 10.0.100");
    }

    private static void PrintedNames()
    {
        if (OperatingSystem.IsWindows()) return;
        string here = Temp(), other = Temp(), mine = Write(here, "lyncs", ""), another = Write(other, "lyncs", "");
        AssertEqual("lyncs", LynCli.Self(mine, here));
        AssertEqual("lyncs", LynCli.Self(mine, Temp() + ":" + here + ":" + other), "the first on the PATH");
        AssertEqual(LynCli.ShellQuoted(mine), LynCli.Self(mine, other + ":" + here), "another program has the name");
        AssertEqual(LynCli.ShellQuoted(mine), LynCli.Self(mine, null));
        AssertTrue(LynCli.Self(null, "") is var said && (said.StartsWith("dotnet ", StringComparison.Ordinal) || said.TrimStart('\'').StartsWith('/')), "without bin/lyncs: " + said);
        foreach (var (word, quoted) in new[] { ("a/b-c.d", "a/b-c.d"), ("my shop", "'my shop'"), ("it's", "'it'\\''s'"), ("-x", "'-x'"), ("$HOME", "'$HOME'"), ("", "''"), ("a\nb", "'a\nb'") })
        {
            AssertEqual(quoted, LynCli.ShellQuoted(word));
            AssertEqual(word, Sh("/", null, "printf %s " + quoted).Out);
        }
    }

    // ------------------------------------------------------------------------------------------ the starters

    private static void Starters()
    {
        foreach (string preset in new[] { "", "--minimal", "--api", "--saas" })
        {
            string dir = preset == "" ? Made() : Made(preset);
            if (!OperatingSystem.IsWindows()) AssertEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(dir, ".env")), preset + ": only its owner reads .env");
            var ignored = File.ReadAllLines(Path.Combine(dir, ".gitignore"));
            foreach (string line in new[] { ".env", ".lyn-cache/", "/storage/", "bin/", "obj/", "build/", "dist/", "database/*.sqlite", "database/*.sqlite-*" }) AssertTrue(ignored.Contains(line), preset + ": .gitignore has " + line);
            AssertContains(Did("check", dir).Out, "compiled cleanly");
            Opened(dir, app =>
            {
                AssertEqual(200, Page(app, preset == "--api" ? "/api/ping" : "/").Status, preset);
                if (preset != "--api") AssertContains(Page(app, "/").Body(), "My Shop");
                bool accounts = preset is "" or "--saas";
                foreach (string page in new[] { "/login", "/register" }) AssertEqual(accounts ? 200 : 404, Page(app, page).Status, preset + " " + page);
                foreach (string page in new[] { "/dashboard", "/projects", "/settings" })
                {
                    bool there = page == "/dashboard" ? accounts : preset == "--saas";
                    AssertEqual(there ? "302 /login?next=%2F" + page[1..] : "404 ", To(Page(app, page)), preset + " " + page + " without a sign-in");
                }
                foreach (var (_, body) in new[] { "/login", "/register" }.Where(_ => accounts).Select(p => (p, Page(app, p).Body()))) AssertContains(body, " — My Shop</title>");
            });
        }
        Refused("one kind of app", "new", Temp("x"), "--api", "--saas");
        Done("new", Temp("x"), "--api", "--api");
    }

    private static void AccountsOfTheStarter() => Opened(Made(), app =>
    {
        foreach (string?[] c in new[] { new[] { "", "a@b.co", "password1", "name" }, new[] { new string('n', 121), "a@b.co", "password1", "name" }, new[] { "Ann", "ann", "password1", "email" }, new[] { "Ann", "a@b.co\nx", "password1", "email" },
            new[] { "Ann", "a@b.co", "short", "password" }, new[] { "Ann", "a@b.co", null, "password" } })
            AssertEqual("303 /register?problem=" + c[3], To(Post(app, "/register", F("name", c[0], "email", c[1], "password", c[2]))), string.Join(' ', c));
        AssertEqual(0L, LynDb.Table("users").Count(), "none of them made an account");

        string ann = SignedUp(app, "ann");
        var row = LynDb.Table("users").First()!;
        AssertEqual("ann@example.com", row["email"], "the address is kept in lower case");
        AssertEqual("user", row["role"], "nobody becomes an admin by signing up");
        AssertTrue(row["password"] is string hash && hash.StartsWith("pbkdf2", StringComparison.Ordinal) && LynAuth.VerifyPassword("password-ann", hash), "a hash, not the password");
        AssertContains(Page(app, "/dashboard", ann).Body(), "Hello, ann");
        AssertContains(Page(app, "/", ann).Body(), "Sign out");
        foreach (string page in new[] { "/login", "/register" }) AssertEqual("302 /dashboard", To(Page(app, page, ann)), "who is signed in has no need of " + page);
        AssertEqual("303 /register?problem=taken", To(Post(app, "/register", F("name", "x", "email", "ANN@example.com", "password", "password1"))), "one account for an address");
        AssertContains(Page(app, "/register?problem=taken").Body(), "be used. If it is yours");
        Post(app, "/register", F("name", "eve", "email", "eve@example.com", "password", "password1", "role", "admin", "id", "1"));
        AssertEqual("user", LynDb.Table("users").Where("email", "eve@example.com").First()!["role"], "a role in the form means nothing");

        AssertEqual("303 /login?problem=wrong&next=%2Fdashboard", To(Post(app, "/login", F("email", "ann@example.com", "password", "wrong", "next", "/dashboard"))));
        AssertEqual("303 /login?problem=wrong", To(Post(app, "/login", F("email", "nobody@example.com", "password", "wrong"))), "an unknown address looks the same");
        AssertContains(Page(app, "/login?problem=wrong").Body(), "The email address or the password is wrong.");
        AssertEqual("303 /projects?x=1", To(Post(app, "/login", F("email", " Ann@example.com", "password", "password-ann", "next", "/projects?x=1"))), "goes on where the visitor wanted to");
        foreach (string away in new[] { "https://evil.example", "//evil.example", "/\\evil.example", "javascript:alert(1)" })
            AssertEqual("303 /dashboard", To(Post(app, "/login", F("email", "ann@example.com", "password", "password-ann", "next", away))), "never to " + away);
        string shown = Page(app, "/login?next=%22%3E%3Cscript%3E&problem=%3Cb%3E").Body();
        AssertFalse(shown.Contains("\"><script>") || shown.Contains("<b>"), "what the address says is only text");

        AssertEqual(2, Enumerable.Range(0, 12).Count(_ => Post(app, "/login", F("email", "ann@example.com", "password", "wrong"), ip: "10.9.9.9").Status == 429), "ten tries a minute");
        AssertEqual(403, Post(app, "/login", F("email", "ann@example.com", "password", "password-ann"), site: "cross-site").Status, "another site can't sign a visitor in");

        AssertEqual("303 /", To(Post(app, "/logout", F(), ann)));
        AssertEqual(302, Page(app, "/dashboard", ann).Status, "a copy of the old cookie is worth nothing");
    });

    private static void OwnProjectsOnly() => Opened(Made("--saas"), app =>
    {
        string ann = SignedUp(app, "ann"), bob = SignedUp(app, "bob");
        AssertContains(Rpc(app, ann, "addProject", "Plan of Ann").Body(), "Plan of Ann");
        AssertEqual(422, Rpc(app, ann, "addProject", " ").Status, "it needs a name");
        foreach (var (fn, args) in new (string, object[])[] { ("addProject", new object[] { "x" }), ("deleteProject", new object[] { 1 }) })
            AssertEqual(401, Rpc(app, null, fn, args).Status, fn + " without a sign-in");
        AssertEqual(404, Rpc(app, bob, "deleteProject", 1).Status, "nobody deletes another's");
        AssertNotContains(Page(app, "/projects", bob).Body(), "Plan of", "or sees it");
        foreach (string? who in new[] { null, bob }) AssertNotContains(Rpc(app, who, "myProjects").Body(), "Plan of");
        AssertContains(Page(app, "/projects", ann).Body(), "Plan of Ann");
        AssertTrue(Regex.IsMatch(Page(app, "/dashboard", ann).Body(), @"1\s*project\b"), "the dashboard counts them");
        AssertEqual(200, Rpc(app, ann, "deleteProject", 1).Status);
        AssertEqual(0L, LynDb.Table("projects").Count());
    });

    private static void Settings() => Opened(Made("--saas"), app =>
    {
        string ann = SignedUp(app, "ann"), bob = SignedUp(app, "bob");
        foreach (string form in new[] { "/settings/name", "/settings/password" }) AssertEqual(401, Post(app, form, F("name", "x")).Status, form + " without a sign-in");
        AssertEqual("303 /settings?problem=name", To(Post(app, "/settings/name", F("name", " "), ann)));
        var named = Post(app, "/settings/name", F("name", "Annie", "id", "2"), ann);
        AssertEqual("303 /settings?saved=1", To(named));
        AssertContains(Page(app, "/settings?saved=1", Session(named)).Body(), "Annie");
        AssertEqual("bob", LynDb.Table("users").Where("id", 2).First()!["name"], "only one's own");
        AssertEqual("303 /settings?problem=current", To(Post(app, "/settings/password", F("current", "wrong", "password", "password2"), ann)));
        AssertEqual("303 /settings?problem=password", To(Post(app, "/settings/password", F("current", "password-ann", "password", "short"), ann)));
        var changed = Post(app, "/settings/password", F("current", "password-ann", "password", "password2"), ann);
        AssertEqual(302, Page(app, "/dashboard", ann).Status, "other sessions of the account end");
        AssertEqual(200, Page(app, "/dashboard", Session(changed)).Status, "this one goes on");
        AssertEqual(200, Page(app, "/dashboard", bob).Status, "and everybody else's");
        LynDb.Table("users").Where("id", 1).Delete();
        AssertEqual("303 /", To(Post(app, "/settings/name", F("name", "Ghost"), Session(changed))), "an account that is gone is signed out");
    });

    // ------------------------------------------------------------------------------------------ make:crud

    private static void CrudPages()
    {
        string dir = Made();
        Did("migrate", dir);
        var product = Did("make:crud", "Product", dir, "--fields=name:string,price:float");
        AssertContains(product.Out, "People who are signed in can open it: make an account at http://127.0.0.1:8080/register");
        AssertEqual(2, Steps(product.Out).Count, "migrate and serve: " + product.Out);
        var users = Did("make:crud", "User", dir);
        AssertEqual(1, Steps(users.Out).Count, "the table is there: " + users.Out);
        AssertContains(users.Out, "Admins can open it");
        AssertContains(Did("make:crud", "Note", "body:text", "stars:int:nullable", dir, "--public").Out, "Everybody can open it. Careful");
        Opened(dir, app =>
        {
            string ann = SignedUp(app, "ann");
            foreach (string page in new[] { "/products", "/users" }) AssertEqual("302 /login?next=%2F" + page[1..], To(Page(app, page)), page + " sends a guest to the sign-in");
            AssertEqual(200, Page(app, "/notes").Status, "/notes is for everybody");
            AssertEqual(200, Page(app, "/products", ann).Status, "who signed in opens it");
            foreach (string fn in new[] { "createProduct", "listProducts" }) AssertEqual(401, Rpc(app, null, fn, fn == "createProduct" ? new object[] { Map(("name", "Tea"), ("price", 2)) } : Array.Empty<object>()).Status, fn + " asks too");
            AssertEqual(200, Rpc(app, ann, "createProduct", Map(("name", "Tea"), ("price", 2.5))).Status);
            AssertContains(Page(app, "/products", ann).Body(), "Tea");
            foreach (string fn in new[] { "createUser", "deleteUser" }) AssertEqual(403, Rpc(app, ann, fn, fn == "createUser" ? Map(("name", "x")) : "1").Status, fn + " isn't for everybody who signed in");
            AssertEqual(403, Page(app, "/users", ann).Status, "nor is the page");
            // The way in, as it is printed
            var sql = Regex.Match(users.Out, "UPDATE users SET role = 'admin' WHERE email = 'you@example.com'");
            AssertTrue(sql.Success, users.Out);
            Studio(app, "db/query", Map(("sql", sql.Value.Replace("you@", "ann@")), ("allowWrite", true)));
            string page2 = Page(app, "/users", ann).Body();
            AssertContains(page2, "ann@example.com", "an admin sees the accounts, without a new sign-in");
            AssertNotContains(page2, "pbkdf2", "but no hash");
            LynDb.Table("users").Where("id", 1).Update(Map(("role", "user")));
            AssertEqual(403, Page(app, "/users", ann).Status, "a role that was taken away is gone");
        });
        Refused("choose one", "make:crud", "Pen", dir, "--public", "--auth", "--fields=name");
    }

    private static void CrudWithoutSignIn()
    {
        string dir = Made("--minimal");
        var r = Did("make:crud", "Book", dir, "--auth");
        AssertContains(r.Out, "this app has no page /login");
        AssertContains(r.Out, "--public --force");
        Opened(dir, app => AssertEqual(401, Page(app, "/books").Status, "closed until then"));
        Did("make:crud", "Book", dir, "--public", "--force");
        Opened(dir, app => AssertEqual(200, Page(app, "/books").Status, "and this opens it"));
        // An app of its own kind: a page /login, no gate "admin" and no register page
        string own = App("lyn.json", "{\"name\":\"Own\",\"database\":\"app.sqlite\",\"port\":9000}", "ui/pages/login.lyncs", "public LynNode Login() { return (<p>in</p>); }");
        r = Did("make:crud", "User", own, "--fields=name:string");
        AssertContains(r.Out, "People with the permission admin can open it: sign in at http://127.0.0.1:9000/login");
        AssertContains(r.Out, "/_lyn/admin");
        AssertContains(Did("make:crud", "Pen", own, "--fields=name:string").Out, "People who are signed in can open it: sign in at http://127.0.0.1:9000/login.");
    }

    private static void StudiosCrud()
    {
        string dir = Made();
        Opened(dir, app =>
        {
            Studio(app, "ui/crud", Map(("model", "User"), ("auth", false)));
            AssertContains(File.ReadAllText(Path.Combine(dir, "ui/pages/users.lyncs")), "[Auth(\"admin\")]", "whatever its box says");
            Studio(app, "ui/crud", Map(("model", "Book"), ("auth", true)));
            string page = File.ReadAllText(Path.Combine(dir, "ui/pages/books.lyncs"));
            AssertTrue(page.Contains("[Auth]\n") && !page.Contains("[Auth(\"admin\")]"), "a page for who is signed in");
        });
        foreach (string model in new[] { "User", "users", "App.Models.User" }) AssertTrue(CrudScaffold.IsAccounts(model), model);
        AssertFalse(CrudScaffold.IsAccounts("Userland"));
    }

    private static void Fields()
    {
        string dir = Made("--minimal");
        var before = FilesOf(dir);
        foreach (var (field, why) in new[] { ("price:money", "Unknown field type 'money' of price: there are string, text"), ("a b:string", "Invalid field name 'a b'"), ("1st", "Invalid field name '1st'"),
            ("name:string:maybe", "can only end in :nullable"), ("name:string:nullable:x", "can only end in :nullable"), ("id:int", "'id': the table has this column by itself") })
            Refused(why, "make:crud", "Thing", dir, "--fields=" + field);
        Refused("Usage: lyncs make:crud", "make:crud", "--fields=name");
        Same(before, FilesOf(dir), "nothing is written");
        Did("make:crud", "Thing", dir, "--fields", "name:string,name:text, note:text:nullable,", "--public", "count:INT", "done:boolean");
        string sql = File.ReadAllText(Directory.GetFiles(Path.Combine(dir, "database", "migrations"), "*_create_things.cs").Single());
        AssertTrue(sql.Contains(".String(\"name\"") && !sql.Contains(".Text(\"name\"") && sql.Contains("\"note\"") && sql.Contains("\"count\"") && sql.Contains("\"done\""), sql);
        Opened(dir, app =>
        {
            Same(List("id", "name", "note", "count", "done", "created_at", "updated_at"), LynDb.Connection().Columns("things"), "the table");
            AssertEqual(200, Rpc(app, null, "createThing", Map(("name", "x"), ("count", 2), ("done", true))).Status);
        });
    }

    // ------------------------------------------------------------------------------------------ mistakes

    private static void UnknownWords()
    {
        string dir = Temp("x");
        Refused("Unknown command: sevre. There are new, serve, check", "sevre", dir);
        Refused("Unknown command: make:blog.", "make:blog", "x");
        Refused("Unknown option --blog for lyncs new: there are --minimal, --api, --saas, --ext (see lyncs help)", "new", dir, "--blog");
        Refused("Unknown option --blog=1", "new", dir, "--blog=1");
        Refused("Unknown option --api=no", "new", dir, "--api=no");
        Refused("--ext needs a value", "new", dir, "--ext");
        Refused("new doesn't take \"shop\"", "new", dir, "shop");
        Refused("Unknown option -x for lyncs ui:list: it takes none", "ui:list", "-x");
        AssertFalse(Directory.Exists(dir), "nothing is written");
        string app = Made("--minimal");
        foreach (var c in Commands.All.Where(c => c.Words == 1 && c.Name is not ("new" or "compile" or "help"))) Refused("Unknown option --nope for lyncs " + c.Name, c.Name, app, "--nope");
        Refused("Unknown option --nope", "make:page", "about", app, "--nope");
        Refused("--format takes text, json or github, not xml", "check", app, "--format=xml");
        foreach (var (args, joined) in new[] { ("--split billing=http://x:1 --port 81", "--split=billing=http://x:1 --port=81"), ("--split " + app, "--split " + app), ("--split --prod", "--split --prod") })
        {
            var serve = Commands.Find("dev")!;
            AssertEqual<string?>(null, Commands.Problem(serve, args.Split("--split ")[1].StartsWith("--") ? args.Split(' ') : args.Contains(app) ? new[] { "--split", app } : args.Split(' ')), args);
            AssertEqual(joined, string.Join(' ', Commands.Joined(serve, args.Contains(app) ? new[] { "--split", app } : args.Split(' '))));
        }
        string help = Done("help").Out;
        foreach (string cmd in "new serve check build clear migrate migrate:rollback migrate:status make:page make:component make:migration make:crud ui:list ui:add schedule:list queue:work version".Split(' ')) AssertContains(help, cmd);
        AssertEqual(help, Done("--help").Out);
        AssertContains(Done("serve", "--help").Out, "Usage: lyncs serve [dir]");
        AssertEqual(Done("version").Out, Done("--version").Out);
        foreach (string old in new[] { "routes", "list" }) AssertContains(Did(old, app).Out, "Pages (1)");
    }

    private static void NoApp()
    {
        string empty = Temp(), said = $"There is no lyn.json in {empty}: ";
        foreach (string cmd in new[] { "serve", "dev", "check", "build", "migrate", "migrate:status", "migrate:rollback", "list", "cache", "queue:failed", "queue:status", "schedule:list", "schedule:run", "split:plan" }) Refused(said, cmd, empty);
        foreach (string kind in new[] { "page", "component", "job", "model", "migration", "crud" }) Refused(said, "make:" + kind, "about", empty);
        Refused(said, "ui:add", "DataTable", empty);
        Refused(said, "ui:add", "--all", empty);
        Refused($"There is no lyn.json in {Path.Combine(empty, "nowhere")}", "check", Path.Combine(empty, "nowhere"));
        AssertEqual(0, Directory.GetFileSystemEntries(empty).Length, "nothing is made");
        AssertContains(ProjectLayoutTests.Cli("check", empty).Err, " new my-app makes an app");
        // An app of the time before lyn.json is one
        Did("check", App("ui/pages/index.lyncs", "public LynNode Home() { return (<p>home</p>); }"));
        if (OperatingSystem.IsWindows()) return;
        // Inside an app, its folders lead to it
        BuildLauncher();
        string app = Made("--minimal");
        var r = Sh(Path.Combine(app, "ui", "pages"), null, $"'{Launcher}' make:page about && '{Launcher}' check");
        AssertTrue(r.Code == 0 && File.Exists(Path.Combine(app, "ui/pages/about.lyncs")), "from a folder of the app: " + r);
        r = Sh(empty, null, $"'{Launcher}' check");
        AssertTrue(r.Code == 1 && Regex.IsMatch(r.Err, @"There is no lyn\.json in .* or above: "), "without a name, it looks above: " + r);
    }

    // ------------------------------------------------------------------------------------------ migrations and lists

    private static void MigrationNames()
    {
        string dir = Made("--minimal"), folder = Path.Combine(dir, "database", "migrations");
        foreach (string name in new[] { "zebra", "apple" }) Did("make:migration", "create_" + name, dir);
        Did("make:crud", "Mango", dir, "--fields=name");
        var app = LynApp.FromDir(dir);
        Studio(app, "ui/crud", Map(("model", "Banana"), ("fields", "name:string")));
        app.Project.Dispose();
        var names = FilesOf(folder).Where(f => f != ".gitkeep").ToList();
        Same(List("zebra", "apple", "mangos", "bananas"), names.Select(n => Regex.Replace(n, @".*_create_|\.cs", "")), "they run in the order they were made: " + string.Join(' ', names));
        foreach (string n in names) AssertTrue(Regex.IsMatch(n, @"\AM\d{4}_\d\d_\d\d_\d{6}_create_\w+\.cs\z"), n);
        // After one with a time to come, and after a name of an older Lyn C#
        foreach (var (last, next) in new[] { ("M2099_12_31_235959_z.cs", "M2100_01_01_000000_later.cs"), ("M20991231235958_z.cs", "M2099_12_31_235959_later.cs"), ("M2099_99_99_999999_z.cs", null) })
        {
            string other = App("lyn.json", "{}", "database/migrations/" + last, "");
            Did("make:migration", "later", other);
            string made = FilesOf(Path.Combine(other, "database", "migrations")).Single(f => f.EndsWith("_later.cs", StringComparison.Ordinal));
            AssertTrue(next is null ? made.StartsWith("M20", StringComparison.Ordinal) && !made.StartsWith("M2099", StringComparison.Ordinal) : made == next, $"after {last}: {made}");
        }
    }

    private static void Migrations()
    {
        string dir = Made("--saas"), users = "M2026_01_01_000001_create_users", projects = "M2026_01_01_000002_create_projects";
        AssertContains(Did("migrate:status", dir).Out, "[pending] " + users);
        AssertContains(Did("migrate", dir).Out, $"Migrated: {users}, {projects}");
        AssertContains(Did("migrate:rollback", dir, "--step=1").Out, "Rolled back: " + projects);
        string status = Did("migrate:status", dir).Out;
        AssertContains(status, "[pending] " + projects, "it stays rolled back");
        AssertFalse(status.Contains("[pending] " + users), status);
        Did("migrate", dir);
        AssertContains(Did("migrate", dir).Out, "Nothing to migrate");
    }

    private static void Lists()
    {
        string dir = Made("--minimal");
        AssertContains(Did("schedule:list", dir).Out, "No scheduled tasks");
        AssertEqual("No failed jobs.", Did("queue:failed", dir).Out.Trim());
        AssertEqual(4, Did("ui:add", "--all", dir).Out.Trim().Split('\n').Count(l => l.StartsWith("Added ", StringComparison.Ordinal)));
        AssertEqual(4, Did("ui:add", "--all", dir).Out.Trim().Split('\n').Count(l => l.Contains("is there already")), "a second time");
        AssertEqual(4, Did("ui:add", "--all", dir, "--force").Out.Trim().Split('\n').Count(l => l.StartsWith("Added ", StringComparison.Ordinal)));
        Did("check", dir);
        foreach (string[] args in new[] { new[] { "ui:add" }, new[] { "ui:add", "DataTable", dir, "--all" } }) AssertEqual(1, ProjectLayoutTests.Cli(args).Code, string.Join(' ', args));
        string busy = App("lyn.json", "{\"name\":\"Busy\"}", "app/LynStartup.cs", "using Lyn.Http;\nusing Lyn.Queue;\npublic static class LynStartup { public static void Configure(LynApp app) {\n"
            + "    LynQueue.Configure(System.IO.Path.Combine(app.Config.Root, \"jobs\"));\n    LynQueue.Define(\"send\", 1, (p, j) => throw new System.InvalidOperationException(\"no mail\")); } }");
        Stderr(() =>
        {
            InApp(busy, _ => LynQueue.Dispatch("send", Map()));
            ProjectLayoutTests.Cli("queue:work", busy, "--once");
            LynReset.All();
            AssertContains(Did("queue:failed", busy).Out, "no mail", "the failed job");
        });
    }

    // ------------------------------------------------------------------------------------------ the machine

    private static string Dotnet()
    {
        string name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        return Environment.GetEnvironmentVariable("PATH")!.Split(Path.PathSeparator).Select(d => Path.Combine(d, name)).First(File.Exists);
    }

    private static string Program(string args) => $"exec '{Dotnet()}' '{Path.Combine(AppContext.BaseDirectory, "lyncs.dll")}' {args}";

    private static void WithoutSqlite()
    {
        if (OperatingSystem.IsWindows()) return;
        string none = Temp(), dir = Temp("app");
        AssertContains(Sh(none, none, Program($"new '{dir}'")).Out, "sudo apt install sqlite3", "new says what the app needs");
        var r = Sh(none, none, Program($"migrate '{dir}'"));
        AssertEqual(1, r.Code, "migrate without sqlite3: " + r);
        AssertContains(r.Err, LynDb.SqliteMissing);
        int port = FreePort();
        AssertContains(Serves(none, none, Program($"serve '{dir}' --port={port}"), port), LynDb.SqliteMissing, "serve starts, and says it");
    }

    private static void Production()
    {
        if (OperatingSystem.IsWindows()) return;
        string dir = Made("--minimal");
        File.WriteAllText(Path.Combine(dir, ".env"), "APP_NAME=Shop\n");
        int port = FreePort();
        string said = Serves(dir, null, Program($"serve --port={port}"), port, "APP_ENV", "production");
        AssertContains(said, "WARNING: neither APP_KEY nor LYN_APP_SECRET is set");
        AssertNotContains(said, "/_lyn/studio");
        port = FreePort();
        AssertNotContains(Serves(dir, null, Program($"serve --port={port}"), port), "APP_KEY nor", "development doesn't need it");
    }

    /// <summary>The guide's pages, word by word, in the app new makes; README and guide say the steps that new prints.</summary>
    private static void Guide()
    {
        string guide = File.ReadAllText(Path.Combine(RepoRoot, "docs/getting-started.md")), readme = File.ReadAllText(Path.Combine(RepoRoot, "README.md"));
        foreach (string doc in new[] { guide, readme })
        {
            AssertContains(doc, "lyncs new my-app\ncd my-app\nlyncs migrate\nlyncs serve\n", "the steps");
            AssertContains(doc, "sudo add-apt-repository ppa:dotnet/backports", "what the machine needs");
            AssertContains(doc, "dotnet-sdk-11.0 sqlite3 git", "what the machine needs");
        }
        string dir = Made();
        var pages = Regex.Matches(guide, @"^// (ui/pages/\S+\.lyncs)\n.*?(?=^```)", RegexOptions.Multiline | RegexOptions.Singleline).Select(m => (File: m.Groups[1].Value, Code: m.Value)).DistinctBy(p => p.File == "ui/pages/hello.lyncs" ? p.Code : p.File).ToList();
        AssertTrue(pages.Count >= 4, string.Join(", ", pages.Select(p => p.File)));
        foreach (var (file, code) in pages) Write(dir, file, code);
        AssertContains(guide, Did("check", dir).Out.Trim(), "check answers as the guide says");
        Did("make:crud", "Book", dir, "--fields=title:string,price:float"); // the guide's next step
        Opened(dir, app =>
        {
            AssertContains(Page(app, "/hello").Body(), "<title>Hello from Lyn C#</title>");
            AssertContains(Rpc(app, null, "addNote", "Learn Roslyn").Body(), "Learn Roslyn");
            AssertContains(Page(app, "/users/42").Body(), "42");
            AssertEqual(200, Page(app, "/books", SignedUp(app, "ann")).Status);
        });
    }

    private static void Titles()
    {
        const string page = "public LynNode Home() { return (<p>home</p>); }";
        void Has(string title, string dir)
        {
            InApp(dir, t => t.Get("/").AssertOk().AssertSee($"<title>{title}</title>"));
        }
        Has("By lyn.json", App("lyn.json", "{\"name\":\"By lyn.json\"}", ".env", "APP_NAME=Env\n", "ui/pages/index.lyncs", page));
        Has("By env", App("lyn.json", "{}", ".env", "APP_NAME=\"By env\"\n", "ui/pages/index.lyncs", page));
        string dir = Temp("my-shop");
        Write(dir, "ui/pages/index.lyncs", page);
        Has("My Shop", dir);
    }

    private static void LoginPath()
    {
        const string secret = "[Auth]\npublic LynNode Secret() { return (<p>secret</p>); }", login = "public LynNode Login() { return (<p>in</p>); }";
        void Goes(string to, params string[] files) => InApp(App(files.Concat(new[] { "ui/pages/secret.lyncs", secret }).ToArray()), t =>
        {
            var r = t.Get("/secret");
            AssertEqual(to, To(r.Raw), string.Join(' ', files));
        });
        Goes("401 ");
        Goes("401 ", "ui/pages/[slug].lyncs", "public LynNode Any(string slug) { return (<p>any</p>); }");
        Goes("302 /login?next=%2Fsecret", "ui/pages/login.lyncs", login);
        Goes("302 /in?next=%2Fsecret", "ui/pages/login.lyncs", login, "lyn.json", "{\"login_path\":\"/in\"}");
        Goes("401 ", "ui/pages/login.lyncs", login, "lyn.json", "{\"login_path\":\"\"}");
        // A sign-in page that needs a sign-in itself doesn't send people around in circles
        InApp(App("ui/pages/login.lyncs", "[Auth]\n" + login), t => t.Get("/login").AssertStatus(401));
    }

    private static void Build()
    {
        string dir = Made("--saas");
        var r = Did("build", dir);
        AssertContains(r.Out, "Built 10 source files");
        AssertTrue(r.Out.Contains(" migrate\n") && r.Out.Contains(" serve --prod\n"), r.Out);
        Write(dir, "ui/pages/bad.lyncs", "public LynNode Bad() { return (<p>{missing}</p>); }");
        var bad = Failed("bad.lyncs:1", "build", dir);
        AssertEqual("", bad.Out);
        File.Delete(Path.Combine(dir, "ui/pages/bad.lyncs"));
        LynReset.All();
        // The whole folder moved, its cache with it
        Did("cache", dir);
        string moved = Path.Combine(Path.GetDirectoryName(dir)!, "moved");
        Directory.Move(dir, moved);
        Did("check", moved);
        Opened(moved, app => AssertEqual(200, Page(app, "/").Status, "works in its new place"));
    }
}
