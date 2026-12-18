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

        stdout.WriteLine($"Created Lyn C# ({preset}) app in {dir}");
        stdout.WriteLine($"Run: lyncs serve {target}");
        return 0;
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
              [--service] [--worker]
              [--split | --split=billing,reports | --split=billing=http://host:port] [--replicas=N]
  check [dir] [--format text|json|github] Compile & type-check all .lyncs files via Roslyn
  list [dir] [--json]                   List discovered pages, [Route] endpoints, and RPCs
  compile <file.lyncs> [--js]           Inspect generated C# class or tree-shaken ES2020 JS
  cache [dir] / clear [dir]             Pre-compile or clear .lyn-cache
  make:component|make:page <Name>       Scaffold a component or page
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
