using System.Globalization;
using System.Text;
using Lyn.Compiler;
using Lyn.Env;
using Lyn.Http;
using Lyn.Json;
using Lyn.Lsp;
using Lyn.Queue;
using Lyn.Schedule;
using Lyn.Service;
using Lyn.Ui;

namespace Lyn.Cli;

/// <summary>
/// Full-stack Lyn C# CLI (`lyncs`): new, serve, check, list, compile, cache, clear, make,
/// queue:*, schedule:*, split:plan, ui:*, lsp, version, help.
/// </summary>
public static class LynCli
{
    public static int Run(string[] args, TextWriter? output = null, TextWriter? error = null)
    {
        var stdout = output ?? Console.Out;
        var stderr = error ?? Console.Error;

        if (args.Length == 0) { PrintHelp(stdout); return 0; }
        string cmd = args[0];
        string[] rest = args.Length > 1 ? args[1..] : Array.Empty<string>();

        try
        {
            return cmd switch
            {
                "help" or "-h" or "--help" => ReturnZero(() => PrintHelp(stdout)),
                "version" or "-v" or "--version" => ReturnZero(() => stdout.WriteLine($"lyn-cs {LynConfig.Version} (.NET {Environment.Version})")),
                "new" => CmdNew(rest, stdout, stderr),
                "serve" or "dev" => CmdServe(rest, stdout, stderr),
                "check" => CmdCheck(rest, stdout, stderr),
                "list" or "routes" => CmdList(rest, stdout, stderr),
                "compile" => CmdCompile(rest, stdout, stderr),
                "cache" => CmdCache(rest, stdout, stderr),
                "clear" => CmdClear(rest, stdout, stderr),
                "make" or "make:component" or "make:page" => CmdMake(cmd, rest, stdout, stderr),
                "make:migration" => CmdMakeMigration(rest, stdout, stderr),
                "make:model" => CmdMakeModel(rest, stdout, stderr),
                "make:job" => CmdMakeJob(rest, stdout, stderr),
                "make:crud" => CmdMakeCrud(rest, stdout, stderr),
                "migrate" => CmdMigrate("up", rest, stdout, stderr),
                "migrate:rollback" => CmdMigrate("down", rest, stdout, stderr),
                "migrate:status" => CmdMigrate("status", rest, stdout, stderr),
                "queue:work" => CmdQueueWork(rest, stdout, stderr),
                "queue:status" => CmdQueueStatus(rest, stdout, stderr),
                "queue:failed" => CmdQueueFailed(rest, stdout, stderr),
                "queue:retry" => CmdQueueRetry(rest, stdout, stderr),
                "schedule:list" => CmdScheduleList(rest, stdout, stderr),
                "schedule:run" => CmdScheduleRun(rest, stdout, stderr),
                "schedule:work" => CmdScheduleWork(rest, stdout, stderr),
                "split:plan" => CmdSplitPlan(rest, stdout),
                "ui:list" => CmdUiList(stdout),
                "ui:add" => CmdUiAdd(rest, stdout, stderr),
                "ui:export" => CmdUiExport(rest, stdout, stderr),
                "ui:install" => CmdUiInstall(rest, stdout, stderr),
                "lsp" => ReturnZero(() => new LspServer().RunStdio()),
                _ => UnknownCommand(cmd, stderr)
            };
        }
        catch (Exception ex)
        {
            stderr.WriteLine("Error: " + ex.Message);
            return 1;
        }
    }

    private static int ReturnZero(Action a) { a(); return 0; }

    private static int UnknownCommand(string cmd, TextWriter stderr)
    {
        stderr.WriteLine("Unknown command: " + cmd);
        PrintHelp(stderr);
        return 1;
    }

    private static int CmdNew(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? target = null;
        string preset = "default";
        foreach (string a in args)
        {
            if (a is "--minimal" or "--api" or "--saas") preset = a[2..];
            else if (!a.StartsWith('-')) target = a;
        }
        if (string.IsNullOrWhiteSpace(target))
        {
            stderr.WriteLine("Usage: lyncs new <app-name> [--minimal|--api|--saas]");
            return 1;
        }

        string dir = Path.GetFullPath(target);
        string appName = Path.GetFileName(dir);
        Directory.CreateDirectory(Path.Combine(dir, "ui", "pages"));
        Directory.CreateDirectory(Path.Combine(dir, "ui", "api"));
        Directory.CreateDirectory(Path.Combine(dir, "public"));

        File.WriteAllText(Path.Combine(dir, "lyn.json"), $$"""
{
  "title": {{LynJson.Quote(appName)}},
  "ui": "ui",
  "public": "public",
  "cache": ".lyn-cache",
  "navigation": "spa",
  "dev": true,
  "studio": true
}
""", Encoding.UTF8);

        // Keep secrets and local data out of the app's repository (LynConfig.Load reads .env from the app root)
        string gitignore = Path.Combine(dir, ".gitignore");
        if (!File.Exists(gitignore))
            File.WriteAllText(gitignore, """
.env
.env.*
!.env.example
*.pem
*.key
*.p12
*.sqlite
*.sqlite-*
*.db
*.db-*
.lyn-cache/
/storage/
bin/
obj/
node_modules/

""", new UTF8Encoding(false));

        File.WriteAllText(Path.Combine(dir, "public", "style.css"), """
body { font-family: system-ui, sans-serif; max-width: 760px; margin: 48px auto; padding: 0 20px; color: #0f172a; background: #f8fafc; }
button { padding: 8px 16px; border-radius: 8px; border: 1px solid #cbd5e1; background: #512bd4; color: #fff; font-weight: 600; cursor: pointer; }
.card { background: #fff; border: 1px solid #e2e8f0; border-radius: 12px; padding: 24px; }
""", Encoding.UTF8);

        if (preset != "api")
        {
            File.WriteAllText(Path.Combine(dir, "ui", "pages", "layout.lyncs"), """
public LynNode Layout(Dict props) {
    var children = get(props, "children");
    return (
        <html lang="en">
        <head>
            <meta charset="utf-8" />
            <meta name="viewport" content="width=device-width, initial-scale=1" />
            <link rel="stylesheet" href="/style.css" />
        </head>
        <body>
            <main>{children}</main>
        </body>
        </html>
    );
}
""", Encoding.UTF8);

            File.WriteAllText(Path.Combine(dir, "ui", "pages", "index.lyncs"), $$$"""
public Dict greet(string name) {
    return dict("message", $"Hello from C#, {name}!");
}

public LynNode Home() {
    int count = state(0);
    string note = state("Ready");
    Page.title($"{{{appName}}} ({count})");

    return (
        <section class="card">
            <h1>Welcome to {{{appName}}}</h1>
            <p>Count: <strong>{count}</strong> &middot; {note}</p>
            <button onClick={() => { count = count + 1; }}>Increment</button>
            <button onClick={() => {
                var res = greet("Lyn C#");
                note = str(get(res, "message"));
            }}>Call Server</button>
        </section>
    );
}
""", Encoding.UTF8);
        }

        if (preset is "api" or "saas")
        {
            File.WriteAllText(Path.Combine(dir, "ui", "api", "health.lyncs"), """
[Route("/api/ping")]
public Dict ping() {
    return dict("ok", true, "runtime", "lyn-cs");
}
""", Encoding.UTF8);
        }

        if (preset == "saas")
        {
            // A database, and a Projects page with its migration (what make:crud writes)
            Directory.CreateDirectory(Path.Combine(dir, "src"));
            File.WriteAllText(Path.Combine(dir, "src", "LynStartup.cs"), """
using System.IO;
using Lyn.Db;
using Lyn.Http;

public static class LynStartup
{
    public static void Configure(LynApp app) =>
        LynDb.Connect(Path.Combine(app.Config.Root, "data", "app.sqlite"));
}

""", Encoding.UTF8);
            int made = CmdMakeCrud(new[] { "projects", dir, "--fields=name:string,plan:string" }, TextWriter.Null, stderr);
            if (made != 0) return made;
        }

        WriteVsCode(Path.Combine(dir, ".vscode"), stdout);

        stdout.WriteLine($"Created Lyn C# ({preset}) app in {dir}");
        if (preset == "saas") stdout.WriteLine($"Then: lyncs migrate {target}   (creates the projects table for /projects)");
        stdout.WriteLine($"Run: lyncs serve {target}");
        return 0;
    }

    /// <summary>Debugging in VS Code (docs/studio-lsp-testing.md, "Debug in VS Code"). Files that are there already stay.</summary>
    private static void WriteVsCode(string dir, TextWriter stdout)
    {
        Directory.CreateDirectory(dir);
        void Add(string name, string content)
        {
            string path = Path.Combine(dir, name);
            if (File.Exists(path)) stdout.WriteLine($"Kept existing {path}");
            else File.WriteAllText(path, content, new UTF8Encoding(false));
        }
        // The debugger starts this lyncs itself: it doesn't follow a command on the PATH into the .NET process
        string cli = LynJson.Quote(Path.Combine(AppContext.BaseDirectory, "lyncs.dll"));
        Add("launch.json", $$"""
{
  "version": "0.2.0",
  "configurations": [
    {
      "name": "Lyn: full stack (server + browser)",
      "type": "coreclr",
      "request": "launch",
      "program": {{cli}},
      "args": ["serve", "--port", "8090"],
      "cwd": "${workspaceFolder}",
      "console": "internalConsole",
      "serverReadyAction": {
        "pattern": "App: +(https?://\\S+)",
        "action": "startDebugging",
        "name": "Lyn: browser for full stack"
      }
    },
    {
      "name": "Lyn: server only",
      "type": "coreclr",
      "request": "launch",
      "program": {{cli}},
      "args": ["serve", "--port", "8090"],
      "cwd": "${workspaceFolder}",
      "console": "internalConsole"
    },
    {
      "name": "Lyn: browser only",
      "type": "chrome",
      "request": "launch",
      "url": "http://127.0.0.1:8085",
      "webRoot": "${workspaceFolder}",
      "preLaunchTask": "lyncs serve",
      "skipFiles": ["**/_lyn/**"]
    },
    {
      "name": "Lyn: browser for full stack",
      "type": "chrome",
      "request": "launch",
      "url": "http://127.0.0.1:8090",
      "webRoot": "${workspaceFolder}",
      "presentation": { "hidden": true },
      "skipFiles": ["**/_lyn/**"]
    }
  ]
}

""");
        Add("tasks.json", """
{
  "version": "2.0.0",
  "tasks": [
    {
      "label": "lyncs serve",
      "type": "shell",
      "command": "lyncs serve --reuse",
      "options": { "cwd": "${workspaceFolder}" },
      "isBackground": true,
      "problemMatcher": {
        "owner": "lyn",
        "pattern": { "regexp": "^(__lyn_none__)(\\d+)(.*)$", "file": 1, "line": 2, "message": 3 },
        "background": {
          "activeOnStart": true,
          "beginsPattern": "^__lyn_none__$",
          "endsPattern": "^Lyn C# (\\S+ serving|dev server already running at) "
        }
      }
    }
  ]
}

""");
        Add("settings.json", """
{
  "debug.allowBreakpointsEverywhere": true
}

""");
    }

    private static bool PortTaken(string host, int port)
    {
        try
        {
            using var probe = new DevServer(null!, host, port);
            probe.Bind();
            return false;
        }
        catch (System.Net.Sockets.SocketException e)
        {
            // (an address this computer doesn't have, or a port below 1024, says so itself when the server starts)
            return e.SocketErrorCode == System.Net.Sockets.SocketError.AddressAlreadyInUse;
        }
    }

    /// <summary>Whether the server at url is the dev server of the project in root.</summary>
    private static bool ServesProject(string url, string root)
    {
        try
        {
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };
            using var res = http.Send(new HttpRequestMessage(HttpMethod.Get, url + "/_lyn/hmr"), HttpCompletionOption.ResponseHeadersRead);
            return res.Headers.TryGetValues("X-Lyn-Project", out var ids) && ids.Contains(LynProject.ProjectId(root));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { return false; }
    }

    private static int CmdServe(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string dir = ".";
        string host = "127.0.0.1";
        int port = 8085;
        bool forceProd = false;
        bool serviceOnly = false;
        bool enableAdmin = false;
        bool worker = false;
        bool reuse = false;
        string? splitSpec = null;
        int replicas = 1;
        int? splitPort = null;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--dir" && i + 1 < args.Length) dir = args[++i];
            else if (a.StartsWith("--dir=", StringComparison.Ordinal)) dir = a[6..];
            else if (a == "--port" && i + 1 < args.Length) port = int.Parse(args[++i]);
            else if (a.StartsWith("--port=", StringComparison.Ordinal)) port = int.Parse(a[7..]);
            else if (a == "--host" && i + 1 < args.Length) host = args[++i];
            else if (a.StartsWith("--host=", StringComparison.Ordinal)) host = a[7..];
            else if (a == "--prod") forceProd = true;
            else if (a == "--admin") enableAdmin = true;
            else if (a == "--service") serviceOnly = true;
            else if (a == "--worker") worker = true;
            else if (a == "--reuse") reuse = true;
            else if (a == "--split") splitSpec = i + 1 < args.Length && !args[i + 1].StartsWith('-') && LooksLikeSplitSpec(args[i + 1]) ? args[++i] : "*";
            else if (a.StartsWith("--split=", StringComparison.Ordinal)) splitSpec = a[8..];
            else if (a.StartsWith("--replicas=", StringComparison.Ordinal)) replicas = Math.Clamp(int.Parse(a[11..], CultureInfo.InvariantCulture), 1, 8);
            else if (a.StartsWith("--split-port=", StringComparison.Ordinal)) splitPort = int.Parse(a[13..], CultureInfo.InvariantCulture);
            else if (!a.StartsWith('-')) dir = a;
        }

        if (forceProd) LynConfig.MarkProduction();
        var cfg = LynConfig.Load(dir);
        if (forceProd)
        {
            cfg.Dev = false;
            cfg.Studio = false;
            if (string.IsNullOrEmpty(LynEnv.Get("LYN_APP_SECRET")))
                stderr.WriteLine("WARNING: LYN_APP_SECRET is not set: signing or reading sessions will fail in production.");
        }
        if (serviceOnly) cfg.ServiceOnly = true;
        if (cfg.ServiceOnly && LynService.ServiceSecret() is null)
        {
            stderr.WriteLine("A service node (--service / \"service_only\": true) needs LYN_SERVICE_SECRET to verify callers.");
            return 1;
        }

        // Before the app is built and its services start: they would do so for nothing
        if (port > 0 && PortTaken(host, port))
        {
            string at = $"{host}:{port}", url = $"http://{(host == "0.0.0.0" ? "127.0.0.1" : host)}:{port}";
            if (reuse && ServesProject(url, cfg.Root))
            {
                stdout.WriteLine($"Lyn C# dev server already running at {url}");
                return 0;
            }
            stderr.WriteLine($"{at} is already in use by another server: stop it, or choose another port with --port");
            return 1;
        }

        var app = new LynApp(cfg);
        // --split=billing=http://...: a service that runs elsewhere. --split=billing, or --split alone (every
        // [Service] the app has): started here as child `lyncs serve --service` processes, stopped with this one
        var children = new List<System.Diagnostics.Process>();
        if (!string.IsNullOrWhiteSpace(splitSpec))
        {
            var start = new List<string>();
            foreach (string entry in splitSpec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int eq = entry.IndexOf('=');
                if (eq > 0) LynService.RegisterService(entry[..eq].Trim(), entry[(eq + 1)..].Trim());
                else if (entry == "*") start.AddRange(app.Project.ServerRegistry.All().Where(r => r.Service is not null).Select(r => r.Service!.Name));
                else start.Add(entry);
            }
            if (start.Count > 0)
            {
                try { children = StartServices(cfg.Root, start.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), replicas, splitPort, forceProd, stdout); }
                catch (Exception ex)
                {
                    stderr.WriteLine("Could not start the split services: " + ex.Message);
                    return 1;
                }
            }
            else if (splitSpec == "*") stdout.WriteLine("  --split: the app has no [Service(\"...\")] functions; running as one process.");
            stdout.WriteLine("  Split services: " + LynJson.Stringify(LynService.Services()));
        }
        using var stopChildren = new DisposeAction(() => { foreach (var c in children) Lyn.Util.ChildProcess.Kill(c); });

        bool startupRan;
        try
        {
            startupRan = app.RunStartup();
        }
        catch (Exception ex)
        {
            stderr.WriteLine("Startup failed: " + ex.Message);
            return 1;
        }
        bool hasAdmin = app.Project.AdminOnlyFunctions.Count > 0 || app.Project.Endpoints.Any(e => e.Admin is not null);
        if (enableAdmin || (cfg.Dev && hasAdmin))
            app.Admin(new Lyn.Admin.AdminPanel.Config { Title = cfg.Title + " — Admin" });
        using var server = new DevServer(app, host, port);
        server.Start();
        stdout.WriteLine($"Lyn C# {LynConfig.Version} serving {cfg.Root} (.NET {Environment.Version})");
        stdout.WriteLine($"  App:           {server.BaseUrl}/");
        if (cfg.StudioEnabled())
            stdout.WriteLine($"  Studio:        {server.BaseUrl}/_lyn/studio{(cfg.StudioRemote ? "" : " (loopback clients only)")}");
        if (app.AdminPanel is not null)
            stdout.WriteLine($"  Lyn Admin UI:  {server.BaseUrl}{app.AdminPanel.Prefix}");
        stdout.WriteLine($"  Health:        {server.BaseUrl}/_lyn/health");
        if (startupRan) stdout.WriteLine("  Startup:       Configure(app) ran");

        // --worker: this process works the queue too (one job at a time), and runs scheduled tasks each minute
        using var stopWorker = new CancellationTokenSource();
        Thread? workerThread = null;
        if (worker)
        {
            workerThread = new Thread(() =>
            {
                string last = "";
                while (!stopWorker.IsCancellationRequested)
                {
                    try
                    {
                        LynQueue.Work(1000, 0, stopWhenEmpty: true, stopWorker.Token);
                        string minute = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                        if (minute != last) { last = minute; LynSchedule.RunDue(); }
                    }
                    catch (Exception ex) { Console.Error.WriteLine("[lyn] worker: " + LynResponse.LogBlock(ex.Message)); }
                    stopWorker.Token.WaitHandle.WaitOne(1000);
                }
            }) { IsBackground = true, Name = "lyn-worker" };
            workerThread.Start();
            stdout.WriteLine("  Worker:        queue and schedule run in this process");
        }

        using var quit = new ManualResetEventSlim(false);
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; quit.Set(); };
        quit.Wait();
        stopWorker.Cancel();
        workerThread?.Join(TimeSpan.FromSeconds(30));
        server.Stop();
        return 0;
    }

    private static bool LooksLikeSplitSpec(string a) => a.Contains('=') || !Directory.Exists(a);

    private sealed class DisposeAction(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    /// <summary>
    /// The command that runs this CLI again: the lyncs executable, or `dotnet lyncs.dll`. LYN_CLI (a path to
    /// lyncs or lyncs.dll) overrides it.
    /// </summary>
    internal static System.Diagnostics.ProcessStartInfo SelfCommand()
    {
        string? over = Environment.GetEnvironmentVariable("LYN_CLI");
        string? entry = over ?? System.Reflection.Assembly.GetEntryAssembly()?.Location;
        string? host = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(entry) && entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            var dotnet = new System.Diagnostics.ProcessStartInfo(host is not null && Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? host : "dotnet");
            dotnet.ArgumentList.Add(entry);
            return dotnet;
        }
        return new System.Diagnostics.ProcessStartInfo(over ?? host ?? "lyncs");
    }

    /// <summary>
    /// Starts `lyncs serve --service` for each service (replicas each), on ports from <paramref name="basePort"/> up
    /// or free ones, signs with LYN_SERVICE_SECRET (made up when unset) and registers them with LynService once they
    /// answer. The processes are returned for the caller to stop.
    /// </summary>
    internal static List<System.Diagnostics.Process> StartServices(string dir, IReadOnlyList<string> services, int replicas, int? basePort, bool prod, TextWriter stdout)
    {
        string secret = LynService.ServiceSecret() ?? Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        Environment.SetEnvironmentVariable("LYN_SERVICE_SECRET", secret);
        var started = new List<System.Diagnostics.Process>();
        int next = basePort ?? 0;
        try
        {
            foreach (string name in services)
            {
                var urls = new List<string>();
                for (int r = 0; r < Math.Max(1, replicas); r++)
                {
                    int port = basePort is null ? FreePort() : next++;
                    var psi = SelfCommand();
                    foreach (string a in new[] { "serve", dir, "--service", "--host", "127.0.0.1", "--port", port.ToString(CultureInfo.InvariantCulture) })
                        psi.ArgumentList.Add(a);
                    if (prod) psi.ArgumentList.Add("--prod");
                    psi.Environment["LYN_SERVICE"] = name;
                    psi.Environment["LYN_SERVICE_SECRET"] = secret;
                    psi.UseShellExecute = false;
                    psi.RedirectStandardOutput = true;
                    psi.RedirectStandardError = true;
                    var proc = Lyn.Util.ChildProcess.Start(psi);
                    started.Add(proc);
                    string prefix = $"[{name}] ";
                    proc.OutputDataReceived += (_, e) => { if (e.Data is not null) Console.Out.WriteLine(prefix + e.Data); };
                    proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) Console.Error.WriteLine(prefix + e.Data); };
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    string url = $"http://127.0.0.1:{port}";
                    WaitUntilUp(url, proc, TimeSpan.FromSeconds(120));
                    urls.Add(url);
                }
                LynService.RegisterService(name, string.Join(",", urls), secret);
                stdout.WriteLine($"  Service {name,-10} -> {string.Join(", ", urls)}");
            }
        }
        catch
        {
            foreach (var p in started) Lyn.Util.ChildProcess.Kill(p);
            throw;
        }
        return started;
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        int port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static void WaitUntilUp(string baseUrl, System.Diagnostics.Process proc, TimeSpan limit)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var until = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < until)
        {
            if (proc.HasExited) throw new InvalidOperationException($"the service process at {baseUrl} exited ({proc.ExitCode})");
            try
            {
                using var res = http.GetAsync(baseUrl + "/_lyn/health").GetAwaiter().GetResult();
                if ((int)res.StatusCode < 500) return;
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }
            Thread.Sleep(250);
        }
        throw new TimeoutException($"the service at {baseUrl} did not answer within {limit.TotalSeconds:0}s");
    }

    private static int CmdCheck(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string dir = ".";
        string format = "text";
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--format" && i + 1 < args.Length) format = args[++i];
            else if (a.StartsWith("--format=", StringComparison.Ordinal)) format = a[9..];
            else if (!a.StartsWith('-')) dir = a;
        }

        using var proj = new LynProject(LynConfig.Load(dir));
        var res = proj.CheckAll();

        if (format == "json")
        {
            stdout.WriteLine(LynJson.Stringify(new Dictionary<string, object?> { ["ok"] = res.Ok, ["files"] = res.Files, ["diagnostics"] = res.Diagnostics }));
        }
        else if (format == "github")
        {
            foreach (var d in res.Diagnostics)
                stdout.WriteLine($"::error file={d["file"]},line={d["line"]},col={d["col"]}::{d["message"]}");
        }
        else
        {
            if (res.Ok)
                stdout.WriteLine($"OK: {res.Files} .lyncs files compiled cleanly ({proj.Components.Count} components, {proj.PageRoutes.Count} pages, {proj.Endpoints.Count} endpoints)");
            else
                foreach (var d in res.Diagnostics)
                    stderr.WriteLine($"{d["file"]}:{d["line"]}:{d["col"]}: {d["message"]}");
        }
        return res.Ok ? 0 : 1;
    }

    private static int CmdList(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string dir = ".";
        bool json = false;
        foreach (string a in args)
        {
            if (a == "--json") json = true;
            else if (!a.StartsWith('-')) dir = a;
        }
        using var proj = LynProject.FromDir(dir);
        if (json)
        {
            stdout.WriteLine(LynJson.Stringify(new Dictionary<string, object?>
            {
                ["pages"] = proj.PageRoutes.Select(p => new Dictionary<string, object?> { ["pattern"] = p.Pattern, ["component"] = p.Comp, ["file"] = proj.DisplayPath(p.File) }).ToList(),
                ["endpoints"] = proj.Endpoints.Select(e => new Dictionary<string, object?> { ["methods"] = e.Methods, ["pattern"] = e.Pattern, ["fn"] = e.Name }).ToList(),
                ["rpcs"] = proj.ServerRegistry.All().Where(r => r.CalledFromBrowser).Select(r => r.Name).ToList(),
                ["services"] = proj.ServerRegistry.All().Where(r => !r.CalledFromBrowser && r.Service is not null).Select(r => r.Name).ToList(),
                ["components"] = proj.Components.Keys.ToList()
            }, pretty: true));
            return 0;
        }
        stdout.WriteLine($"Pages ({proj.PageRoutes.Count}):");
        foreach (var p in proj.PageRoutes) stdout.WriteLine($"  {p.Pattern,-24} -> <{p.Comp} />  ({proj.DisplayPath(p.File)})");
        stdout.WriteLine($"Endpoints ({proj.Endpoints.Count}):");
        foreach (var e in proj.Endpoints) stdout.WriteLine($"  {string.Join(",", e.Methods),-8} {e.Pattern,-22} -> {e.Name}()");
        // Only what browser code calls is an RPC; a [Service] function nothing in the browser calls is for the mesh
        var rpcs = proj.ServerRegistry.All().Where(r => r.CalledFromBrowser).ToList();
        stdout.WriteLine($"Server RPCs, called from the browser ({rpcs.Count}):");
        foreach (var r in rpcs) stdout.WriteLine($"  {r.Name}({string.Join(", ", r.Params.Select(p => p.Type + " " + p.Name))})");
        var mesh = proj.ServerRegistry.All().Where(r => !r.CalledFromBrowser && r.Service is not null).ToList();
        if (mesh.Count > 0)
        {
            stdout.WriteLine($"Service functions, signed mesh calls only ({mesh.Count}):");
            foreach (var r in mesh) stdout.WriteLine($"  [{r.Service!.Name}] {r.Name}({string.Join(", ", r.Params.Select(p => p.Type + " " + p.Name))})");
        }
        return 0;
    }

    private static int CmdCompile(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? file = null;
        bool showJs = false;
        foreach (string a in args)
        {
            if (a == "--js") showJs = true;
            else if (!a.StartsWith('-')) file = a;
        }
        if (string.IsNullOrEmpty(file) || !File.Exists(file))
        {
            stderr.WriteLine("Usage: lyncs compile <file.lyncs> [--js]");
            return 1;
        }
        var cf = FileCompiler.CompileFile(file, null, FileCompiler.ProjectServerFunctionsAround(file));
        if (showJs)
        {
            foreach (var kv in cf.JsComponents)
                if (!string.IsNullOrEmpty(kv.Value)) stdout.WriteLine($"// <{kv.Key}>\n{kv.Value}");
        }
        else
        {
            stdout.WriteLine(cf.CSharpCode);
        }
        return 0;
    }

    private static int CmdCache(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string dir = args.FirstOrDefault(a => !a.StartsWith('-')) ?? ".";
        var cfg = LynConfig.Load(dir);
        Directory.CreateDirectory(cfg.CacheDir);
        using var proj = LynProject.FromDir(dir);
        foreach (var kv in proj.CompiledFiles)
        {
            File.WriteAllText(Path.Combine(cfg.CacheDir, kv.Value.ClassName + ".cs"), kv.Value.CSharpCode, Encoding.UTF8);
        }
        stdout.WriteLine($"Cached {proj.CompiledFiles.Count} compiled .lyncs files in {cfg.CacheDir}");
        return 0;
    }

    private static int CmdClear(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string dir = args.FirstOrDefault(a => !a.StartsWith('-')) ?? ".";
        var cfg = LynConfig.Load(dir);
        if (Directory.Exists(cfg.CacheDir)) Directory.Delete(cfg.CacheDir, true);
        stdout.WriteLine("Cleared cache: " + cfg.CacheDir);
        return 0;
    }

    private static int CmdMake(string cmd, string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0) { stderr.WriteLine($"Usage: lyncs {cmd} <Name> [dir]"); return 1; }
        string name = args[0];
        string dir = args.Length > 1 ? args[1] : ".";
        var cfg = LynConfig.Load(dir);
        bool isPage = cmd == "make:page";
        string folder = Path.Combine(cfg.UiDir, isPage ? "pages" : "components");
        Directory.CreateDirectory(folder);
        string compName = char.ToUpperInvariant(name[0]) + name[1..];
        string dest = Path.Combine(folder, (isPage ? name.ToLowerInvariant() : compName) + ".lyncs");
        File.WriteAllText(dest, $$"""
public LynNode {{compName}}() {
    string message = state("Hello from {{compName}}");
    return (
        <section>
            <h2>{message}</h2>
        </section>
    );
}
""", Encoding.UTF8);
        stdout.WriteLine("Created " + dest);
        return 0;
    }

    // --- Generators: migrations, models, jobs, CRUD pages ---

    private static readonly System.Text.RegularExpressions.Regex FieldNameRe = new(@"\A[a-z_][a-z0-9_]{0,62}\z");

    private static string Snake(string name) =>
        System.Text.RegularExpressions.Regex.Replace(
            System.Text.RegularExpressions.Regex.Replace(name.Trim(), @"(?<=[a-z0-9])([A-Z])", "_$1").ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');

    private static string Pascal(string snake) =>
        string.Concat(snake.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

    private static string Singular(string plural) =>
        plural.EndsWith("ies", StringComparison.Ordinal) ? plural[..^3] + "y"
        : plural.EndsWith("ses", StringComparison.Ordinal) || plural.EndsWith("xes", StringComparison.Ordinal) ? plural[..^2]
        : plural.EndsWith('s') && !plural.EndsWith("ss", StringComparison.Ordinal) ? plural[..^1] : plural;

    private static string Plural(string singular) =>
        singular.EndsWith('y') && singular.Length > 1 && !"aeiou".Contains(singular[^2]) ? singular[..^1] + "ies"
        : singular.EndsWith('s') || singular.EndsWith('x') ? singular + "es" : singular + "s";

    /// <summary>--fields=title:string,done:bool,qty:int (string, text, int, bigint, float, bool); default title:string.</summary>
    private static List<(string Name, string Type)> ParseFields(Dictionary<string, string> flags)
    {
        var fields = new List<(string, string)>();
        string spec = flags.GetValueOrDefault("fields") ?? "title:string";
        foreach (string part in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var bits = part.Split(':', 2);
            string name = Snake(bits[0]);
            string type = bits.Length > 1 ? bits[1].Trim().ToLowerInvariant() : "string";
            if (!FieldNameRe.IsMatch(name) || name is "id" or "created_at" or "updated_at")
                throw new ArgumentException($"Invalid field name '{bits[0]}'");
            if (type is not ("string" or "text" or "int" or "bigint" or "float" or "bool"))
                throw new ArgumentException($"Unknown field type '{type}' (string, text, int, bigint, float, bool)");
            fields.Add((name, type));
        }
        return fields;
    }

    private static string SchemaCall((string Name, string Type) f) => f.Type switch
    {
        "text" => $".Text(\"{f.Name}\")",
        "int" => $".Integer(\"{f.Name}\", defaultVal: 0)",
        "bigint" => $".BigInt(\"{f.Name}\")",
        "float" => $".Float(\"{f.Name}\", defaultVal: 0)",
        "bool" => $".Boolean(\"{f.Name}\")",
        _ => $".String(\"{f.Name}\")",
    };

    private static string WriteNew(string path, string content, bool force)
    {
        if (File.Exists(path) && !force) throw new IOException($"{path} exists (pass --force to overwrite)");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, Encoding.UTF8);
        return path;
    }

    private static string MigrationFile(string root, string name, string up, string down, DateTime? at = null)
    {
        string stamp = (at ?? DateTime.UtcNow).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        string cls = $"M{stamp}_{name}";
        return WriteNew(Path.Combine(root, "src", "Migrations", cls + ".cs"), $$"""
using Lyn.Db;

/// <summary>Run with `lyncs migrate`, undone with `lyncs migrate:rollback`.</summary>
public sealed class {{cls}} : LynDb.IMigration
{
    public void Up(LynDb.Conn db) {{up}}

    public void Down(LynDb.Conn db) {{down}}
}

""", false);
    }

    private static int CmdMakeMigration(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var pos = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        if (pos.Count == 0) { stderr.WriteLine("Usage: lyncs make:migration <name> [dir]   (create_notes_table writes a Schema.Create)"); return 1; }
        string name = Snake(pos[0]);
        string root = LynConfig.Load(pos.Count > 1 ? pos[1] : ".").Root;
        var create = System.Text.RegularExpressions.Regex.Match(name, @"\Acreate_([a-z0-9_]+?)(?:_table)?\z");
        string up = create.Success
            ? $"=>\n        LynDb.Schema.Create(db, \"{create.Groups[1].Value}\", t => t.Id().Timestamps());"
            : "{\n        // db.Execute(\"ALTER TABLE ...\");\n    }";
        string down = create.Success
            ? $"=>\n        LynDb.Schema.DropIfExists(db, \"{create.Groups[1].Value}\");"
            : "{\n    }";
        stdout.WriteLine("Created " + MigrationFile(root, name, up, down));
        return 0;
    }

    private static int CmdMakeModel(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var (_, flags) = DirAndFlags(args);
        var pos = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        if (pos.Count == 0) { stderr.WriteLine("Usage: lyncs make:model <Name> [dir] [--fields=title:string,done:bool] [--migration]"); return 1; }
        string singular = Singular(Snake(pos[0]));
        string table = Plural(singular);
        string cls = Pascal(singular);
        string root = LynConfig.Load(pos.Count > 1 ? pos[1] : ".").Root;
        var fields = ParseFields(flags);
        string fillable = string.Join(", ", fields.Select(f => $"\"{f.Name}\""));
        stdout.WriteLine("Created " + WriteNew(Path.Combine(root, "src", "Models", cls + ".cs"), $$"""
using Lyn.Db;

/// <summary>The {{table}} table: {{cls}}.Model.All(), .Find(id), .Create(dict), .Update(id, dict), .Delete(id).</summary>
public static class {{cls}}
{
    public static readonly LynDb.Model Model = new LynDb.Model("{{table}}")
        .Fillable({{fillable}});
}

""", flags.ContainsKey("force")));
        if (flags.ContainsKey("migration"))
            stdout.WriteLine("Created " + MigrationFile(root, $"create_{table}",
                $"=>\n        LynDb.Schema.Create(db, \"{table}\", t => t.Id(){string.Concat(fields.Select(SchemaCall))}.Timestamps());",
                $"=>\n        LynDb.Schema.DropIfExists(db, \"{table}\");"));
        return 0;
    }

    private static int CmdMakeJob(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var (_, flags) = DirAndFlags(args);
        var pos = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        if (pos.Count == 0) { stderr.WriteLine("Usage: lyncs make:job <Name> [dir]"); return 1; }
        string snake = Snake(pos[0]);
        if (snake.EndsWith("_job", StringComparison.Ordinal)) snake = snake[..^4];
        string cls = Pascal(snake) + "Job";
        string root = LynConfig.Load(pos.Count > 1 ? pos[1] : ".").Root;
        stdout.WriteLine("Created " + WriteNew(Path.Combine(root, "src", "Jobs", cls + ".cs"), $$"""
using System.Collections.Generic;
using Lyn.Queue;

/// <summary>
/// The "{{snake}}" job. Call {{cls}}.Define() in LynStartup.Configure; queue one with
/// dispatch("{{snake}}", dict(...)) and run it with `lyncs queue:work`.
/// </summary>
public static class {{cls}}
{
    public static void Define() => LynQueue.Define("{{snake}}", maxAttempts: 3, Handle);

    private static object? Handle(Dictionary<string, object?> payload, LynQueue.JobContext job)
    {
        job.Progress(50, "Working");
        // ... the work, with payload["..."]
        return null;
    }
}

""", flags.ContainsKey("force")));
        stdout.WriteLine($"Next: add {cls}.Define(); to LynStartup.Configure (src/LynStartup.cs)");
        return 0;
    }

    /// <summary>
    /// A working CRUD page backed by the database: a migration for the table, and ui/pages/&lt;table&gt;.lyncs with a
    /// model, list/create/update/delete server functions and the page that calls them.
    /// </summary>
    private static int CmdMakeCrud(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var (_, flags) = DirAndFlags(args);
        var pos = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        if (pos.Count == 0) { stderr.WriteLine("Usage: lyncs make:crud <name> [dir] [--fields=title:string,done:bool] [--auth] [--force]"); return 1; }
        string table = Plural(Singular(Snake(pos[0])));
        if (table.Length == 0 || !char.IsAsciiLetter(table[0])) { stderr.WriteLine("The name must start with a letter"); return 1; }
        string one = Pascal(Singular(table));
        string many = Pascal(table);
        var cfg = LynConfig.Load(pos.Count > 1 ? pos[1] : ".");
        var fields = ParseFields(flags);
        string auth = flags.ContainsKey("auth") ? "[Auth]\n" : "";
        string fillable = string.Join(", ", fields.Select(f => $"\"{f.Name}\""));
        string rules = string.Join(", ", fields.Where(f => f.Type != "bool").Select(f => $"\"{f.Name}\", \"{f.Type switch { "int" or "bigint" => "required|integer", "float" => "required|numeric", "text" => "required", _ => "required|max:255" }}\""));
        string validate = rules.Length == 0 ? "" : $"    validate(input, stringMap({rules}));\n";
        string states = string.Concat(fields.Select(f => f.Type == "bool" ? $"    bool {Camel(f.Name)} = state(false);\n" : $"    string {Camel(f.Name)} = state(\"\");\n"));
        string inputs = string.Concat(fields.Select(f => f.Type == "bool"
            ? $"                <label><input type=\"checkbox\" checked={{{Camel(f.Name)}}} onChange={{e => {{ {Camel(f.Name)} = e.target.@checked; }}}} /> {Pascal(f.Name)}</label>\n"
            : $"                <input placeholder=\"{Pascal(f.Name)}\" value={{{Camel(f.Name)}}} onInput={{e => {{ {Camel(f.Name)} = e.target.value; }}}} />\n"));
        string input = string.Join(", ", fields.Select(f => $"\"{f.Name}\", {Camel(f.Name)}"));
        string reset = string.Concat(fields.Select(f => f.Type == "bool" ? $"{Camel(f.Name)} = false; " : $"{Camel(f.Name)} = \"\"; "));
        string heads = string.Concat(fields.Select(f => $"<th>{Pascal(f.Name)}</th>"));
        string cells = string.Concat(fields.Select(f => f.Type == "bool"
            ? $"<td>{{truthy(get(r, \"{f.Name}\")) ? \"yes\" : \"no\"}}</td>"
            : $"<td>{{get(r, \"{f.Name}\")}}</td>"));

        string page = $$"""
private static readonly LynDb.Model {{many}}Table = new LynDb.Model("{{table}}").Fillable({{fillable}});

{{auth}}public List<Dict> list{{many}}() => LynDb.Table("{{table}}").OrderBy("id", "DESC").Get();

{{auth}}public List<Dict> create{{one}}(Dict input) {
{{validate}}    {{many}}Table.Create(input);
    return list{{many}}();
}

{{auth}}public List<Dict> update{{one}}(int id, Dict input) {
{{validate}}    {{many}}Table.Update(id, input);
    return list{{many}}();
}

{{auth}}public List<Dict> delete{{one}}(int id) {
    {{many}}Table.Delete(id);
    return list{{many}}();
}

{{auth}}public LynNode {{many}}Page() {
    Page.title("{{many}}");
    List<Dict> rows = state(list{{many}}());
{{states}}    string error = state("");
    return (
        <main style="max-width:860px;margin:2rem auto;padding:0 1rem">
            <h1>{{many}}</h1>
            <form onSubmit={e => {
                e.preventDefault();
                try { rows = create{{one}}(dict({{input}})); {{reset}}error = ""; }
                catch (Exception ex) { error = ex.Message; }
            } }>
{{inputs}}                <button type="submit">Add</button>
            </form>
            {error != "" ? <p style="color:#b91c1c">{error}</p> : null}
            <table>
                <thead><tr>{{heads}}<th></th></tr></thead>
                <tbody>{map(rows, r => (
                    <tr key={get(r, "id")}>{{cells}}<td><button onClick={() => { rows = delete{{one}}(toInt(get(r, "id"))); } }>Delete</button></td></tr>
                ))}</tbody>
            </table>
        </main>
    );
}

""";
        bool force = flags.ContainsKey("force");
        string pagePath = WriteNew(Path.Combine(cfg.UiDir, "pages", table + ".lyncs"), page, force);
        string migration = MigrationFile(cfg.Root, $"create_{table}",
            $"=>\n        LynDb.Schema.Create(db, \"{table}\", t => t.Id(){string.Concat(fields.Select(SchemaCall))}.Timestamps());",
            $"=>\n        LynDb.Schema.DropIfExists(db, \"{table}\");");
        stdout.WriteLine("Created " + migration);
        stdout.WriteLine("Created " + pagePath + $"  (/{table})");
        stdout.WriteLine("Next: lyncs migrate");
        return 0;
    }

    private static string Camel(string snake) { string p = Pascal(snake); return char.ToLowerInvariant(p[0]) + p[1..]; }

    private static int CmdMigrate(string what, string[] args, TextWriter stdout, TextWriter stderr)
    {
        var (dir, flags) = DirAndFlags(args);
        var app = LoadApp(dir, stderr);
        if (app is null) return 1;
        using var project = app.Project;
        if (!Lyn.Db.LynDb.HasConnection())
        {
            stderr.WriteLine("No database: connect one in LynStartup.Configure (LynDb.Connect(\"data/app.sqlite\"))");
            return 1;
        }
        var migrator = new Lyn.Db.LynDb.Migrator();
        foreach (var type in project.CompiledTypes()
            .Where(t => typeof(Lyn.Db.LynDb.IMigration).IsAssignableFrom(t) && !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) is not null)
            .OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            var m = (Lyn.Db.LynDb.IMigration)Activator.CreateInstance(type)!;
            migrator.Add(type.Name.StartsWith('M') ? type.Name[1..] : type.Name, m.Up, m.Down);
        }
        switch (what)
        {
            case "up":
                var ran = migrator.Up();
                stdout.WriteLine(ran.Count == 0 ? "Nothing to migrate." : "Migrated: " + string.Join(", ", ran));
                break;
            case "down":
                var rolled = migrator.Down(Math.Max(1, IntFlag(flags, "step", 1)));
                stdout.WriteLine(rolled.Count == 0 ? "Nothing to roll back." : "Rolled back: " + string.Join(", ", rolled));
                break;
            default:
                foreach (var st in migrator.Status()) stdout.WriteLine($"  [{st["status"],-7}] {st["name"]}");
                break;
        }
        return 0;
    }

    /// <summary>
    /// Loads the app as `lyncs serve` does (compiles it and runs LynStartup.Configure), so the queue, job handlers,
    /// scheduled tasks and connections it sets up exist in this process too. Null when it can't start.
    /// </summary>
    internal static LynApp? LoadApp(string dir, TextWriter stderr)
    {
        if (!File.Exists(Path.Combine(dir, "lyn.json")) && !Directory.Exists(Path.Combine(dir, "ui")))
        {
            stderr.WriteLine($"No Lyn app in {Path.GetFullPath(dir)} (no lyn.json or ui/): pass the app's folder");
            return null;
        }
        var app = new LynApp(LynConfig.Load(dir));
        try
        {
            app.RunStartup();
        }
        catch (Exception ex)
        {
            stderr.WriteLine("Startup failed: " + ex.Message);
            return null;
        }
        return app;
    }

    /// <summary>The first argument that isn't a flag (the app's folder), and the --name / --name=value flags.</summary>
    private static (string Dir, Dictionary<string, string> Flags) DirAndFlags(IEnumerable<string> args)
    {
        string dir = ".";
        var flags = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string a in args)
        {
            if (!a.StartsWith("--", StringComparison.Ordinal)) { dir = a; continue; }
            int eq = a.IndexOf('=');
            if (eq > 0) flags[a[2..eq]] = a[(eq + 1)..];
            else flags[a[2..]] = "";
        }
        return (dir, flags);
    }

    private static int IntFlag(Dictionary<string, string> flags, string name, int fallback) =>
        flags.TryGetValue(name, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : fallback;

    private static int CmdQueueWork(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var (dir, flags) = DirAndFlags(args);
        var app = LoadApp(dir, stderr);
        if (app is null) return 1;
        using var project = app.Project;
        bool once = flags.ContainsKey("once");
        bool stopWhenEmpty = once || flags.ContainsKey("stop-when-empty");
        int maxJobs = once ? 1 : IntFlag(flags, "max-jobs", 0);
        if (flags.ContainsKey("lease")) LynQueue.LeaseSeconds = IntFlag(flags, "lease", LynQueue.LeaseSeconds);
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += onCancel;
        try
        {
            if (!stopWhenEmpty) stdout.WriteLine("Working the queue (Ctrl+C to stop)...");
            int processed = LynQueue.Work(IntFlag(flags, "sleep", 1000), maxJobs, stopWhenEmpty, stop.Token);
            stdout.WriteLine($"Processed {processed} queued job(s).");
        }
        finally { Console.CancelKeyPress -= onCancel; }
        return 0;
    }

    private static int CmdQueueStatus(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var app = LoadApp(DirAndFlags(args).Dir, stderr);
        if (app is null) return 1;
        using var project = app.Project;
        stdout.WriteLine(LynJson.Stringify(LynQueue.Stats(), pretty: true));
        return 0;
    }

    private static int CmdQueueFailed(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var app = LoadApp(DirAndFlags(args).Dir, stderr);
        if (app is null) return 1;
        using var project = app.Project;
        stdout.WriteLine(LynJson.Stringify(LynQueue.Failed(), pretty: true));
        return 0;
    }

    private static int CmdQueueRetry(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var pos = args.Where(a => !a.StartsWith('-')).ToList();
        if (pos.Count == 0) { stderr.WriteLine("Usage: lyncs queue:retry <job-id|all> [dir]"); return 1; }
        var app = LoadApp(pos.Count > 1 ? pos[1] : ".", stderr);
        if (app is null) return 1;
        using var project = app.Project;
        if (pos[0] == "all")
        {
            int n = 0;
            foreach (var f in LynQueue.Failed()) if (LynQueue.Retry(f["id"]!.ToString()!)) n++;
            stdout.WriteLine($"Re-queued {n} failed job(s).");
            return 0;
        }
        bool ok = LynQueue.Retry(pos[0], force: args.Contains("--force"));
        stdout.WriteLine(ok ? $"Re-queued {pos[0]}" : $"Job '{pos[0]}' not found (or not failed: --force takes a running one)");
        return ok ? 0 : 1;
    }

    private static int CmdScheduleList(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var app = LoadApp(DirAndFlags(args).Dir, stderr);
        if (app is null) return 1;
        using var project = app.Project;
        var tasks = LynSchedule.Tasks();
        if (tasks.Count == 0) stdout.WriteLine("No scheduled tasks.");
        foreach (var t in tasks) stdout.WriteLine($"  {t.Expression,-16} {t.Name}");
        return 0;
    }

    private static int CmdScheduleRun(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var app = LoadApp(DirAndFlags(args).Dir, stderr);
        if (app is null) return 1;
        using var project = app.Project;
        return RunDueOnce(stdout, DateTimeOffset.UtcNow);
    }

    private static int RunDueOnce(TextWriter stdout, DateTimeOffset at)
    {
        var ran = LynSchedule.RunDue(at);
        var failed = LynSchedule.LastFailures;
        string stamp = at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        if (ran.Count == 0 && failed.Count == 0) stdout.WriteLine($"[{stamp}] No scheduled tasks due.");
        if (ran.Count > 0) stdout.WriteLine($"[{stamp}] Ran: {string.Join(", ", ran)}");
        if (failed.Count > 0) stdout.WriteLine($"[{stamp}] Failed: {string.Join(", ", failed)}");
        return failed.Count > 0 ? 1 : 0;
    }

    /// <summary>The scheduler in the foreground: runs what is due once at the start of every minute.</summary>
    private static int CmdScheduleWork(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var (dir, flags) = DirAndFlags(args);
        var app = LoadApp(dir, stderr);
        if (app is null) return 1;
        using var project = app.Project;
        if (flags.ContainsKey("once")) return RunDueOnce(stdout, DateTimeOffset.UtcNow);
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += onCancel;
        try
        {
            stdout.WriteLine("Running the scheduler (Ctrl+C to stop)...");
            string last = "";
            while (!stop.IsCancellationRequested)
            {
                var now = DateTimeOffset.UtcNow;
                string minute = now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                if (minute != last)
                {
                    last = minute;
                    RunDueOnce(stdout, now);
                }
                stop.Token.WaitHandle.WaitOne(1000);
            }
        }
        finally { Console.CancelKeyPress -= onCancel; }
        return 0;
    }

    private static int CmdSplitPlan(string[] args, TextWriter stdout)
    {
        string dir = args.FirstOrDefault(a => !a.StartsWith('-')) ?? ".";
        using var proj = LynProject.FromDir(dir);
        var bySvc = proj.ServerRegistry.All()
            .Where(r => r.Service is not null)
            .GroupBy(r => r.Service!.Name)
            .ToDictionary(g => g.Key, g => g.Select(r => r.Name).ToList());
        stdout.WriteLine(LynJson.Stringify(new Dictionary<string, object?> { ["services"] = bySvc }, pretty: true));
        return 0;
    }

    private static int CmdUiList(TextWriter stdout)
    {
        stdout.WriteLine("Available Lyn C# UI Kit components:");
        foreach (var c in UiKit.Catalog) stdout.WriteLine($"  {c.Name,-14} {c.Summary}");
        return 0;
    }

    private static int CmdUiAdd(string[] args, TextWriter stdout, TextWriter stderr)
    {
        bool force = args.Contains("--force");
        var pos = args.Where(a => !a.StartsWith('-')).ToList();
        if (pos.Count == 0) { stderr.WriteLine("Usage: lyncs ui:add <ComponentName> [projectDir] [--force]"); return 1; }
        string dest = UiKit.AddToProject(pos.Count > 1 ? pos[1] : ".", pos[0], force);
        stdout.WriteLine("Added " + dest);
        return 0;
    }

    private static int CmdUiExport(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var pos = args.Where(a => !a.StartsWith('-')).ToList();
        string outFile = pos.Count > 0 ? pos[0] : "lyn-ui-bundle.json";
        string dir = pos.Count > 1 ? pos[1] : ".";
        string written = UiKit.ExportBundle(dir, outFile);
        stdout.WriteLine("Exported UI bundle to " + written);
        return 0;
    }

    private static int CmdUiInstall(string[] args, TextWriter stdout, TextWriter stderr)
    {
        bool force = args.Contains("--force");
        var pos = args.Where(a => !a.StartsWith('-')).ToList();
        if (pos.Count == 0) { stderr.WriteLine("Usage: lyncs ui:install <bundle.json> [projectDir] [--force]"); return 1; }
        var written = UiKit.InstallBundle(pos.Count > 1 ? pos[1] : ".", pos[0], force);
        stdout.WriteLine($"Installed {written.Count} component(s).");
        return 0;
    }

    private static void PrintHelp(TextWriter w)
    {
        w.WriteLine($"""
Lyn C# (.lyncs) CLI v{LynConfig.Version} — Zero-dependency full-stack JSX-in-C# framework

Usage: lyncs <command> [options]

Commands:
  new <dir> [--minimal|--api|--saas]    Scaffold a new Lyn C# project
  serve [dir] [--port 8085] [--prod]    Start standalone HTTP server + HMR + Studio + Admin
                                        (--reuse: fine if this project's dev server already runs there)
              [--service] [--worker]
              [--split | --split=billing,reports | --split=billing=http://host:port] [--replicas=N]
  check [dir] [--format text|json|github] Compile & type-check all .lyncs files via Roslyn
  list [dir] [--json]                   List discovered pages, [Route] endpoints, and RPCs
  compile <file.lyncs> [--js]           Inspect generated C# class or tree-shaken ES2020 JS
  cache [dir] / clear [dir]             Pre-compile or clear .lyn-cache
  make:component|make:page <Name>       Scaffold a component or page
  make:crud <name> [dir] [--fields=title:string,done:bool] [--auth]
                                        A database-backed CRUD page and its migration
  make:model <Name> [dir] [--fields=...] [--migration]   A LynDb.Model class in src/Models
  make:migration <name> [dir]           A migration class in src/Migrations
  make:job <Name> [dir]                 A queue job class in src/Jobs
  migrate|migrate:rollback [--step=N]|migrate:status [dir]   Run, undo or list the app's migrations
  queue:work [dir] [--stop-when-empty|--once] [--sleep=ms] [--max-jobs=N] [--lease=s]
                                        Work the app's queue (loads the app; loops until Ctrl+C)
  queue:status|failed [dir]             Inspect the app's jobs
  queue:retry <id|all> [dir] [--force]  Queue failed jobs again (--force: one left running)
  schedule:list|run [dir]               List the app's cron tasks, or run the due ones (for crontab)
  schedule:work [dir] [--once]          Run due tasks every minute in the foreground
  split:plan [dir]                      Inspect [Service] microservice split topology
  ui:list|add|export|install            Manage pre-built UI Kit (DataTable, VirtualList, Pagination, CrudPanel)
  lsp                                   Start built-in LSP 3.17 server over stdio
  version / help                        Show version or help
""");
    }
}
