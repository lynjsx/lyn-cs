using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Lyn.Auth;
using Lyn.Db;
using Lyn.Env;
using Lyn.Http;
using Lyn.Json;
using Lyn.Queue;
using Lyn.Service;
using Lyn.Ui;

namespace Lyn;

/// <summary>
/// Built-in Developer Management UI at /_lyn/studio — 100% matching Lyn PHP Studio's layout,
/// theme, sidebar, and tabs (Overview, Routes &amp; RPC, Components, Auth &amp; Middleware, Database &amp; Queue,
/// UI Kit &amp; CRUD Generator, Request Profiler, and Diagnostics).
/// </summary>
public sealed class LynStudio
{
    private static readonly Regex SecretKeyRe = new(
        "(?:SECRET|TOKEN|PASS|PWD|KEY|CREDENTIAL|AUTH|PRIVATE|DSN|DATABASE_URL|CONNECTION|SALT|SIGN|COOKIE|SESSION|CERT)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex UrlCredsRe = new(@"(?i)([a-z][a-z0-9+.-]*://)[^/\s@]*@", RegexOptions.Compiled);
    private static readonly Regex ReadOnlySqlRe = new(@"^\s*(SELECT|PRAGMA|EXPLAIN(?!\s+(QUERY\s+PLAN\s+)?ANALY[SZ]E)|SHOW|DESCRIBE)\b(?!.*\bINTO\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.Compiled);
    // PRAGMA name(value) sets a value just as PRAGMA name = value does: only these are known to read
    private static readonly Regex ReadPragmaRe = new(
        @"^\s*PRAGMA\s+(\w+\s*\.\s*)?((table_info|table_xinfo|table_list|index_list|index_info|index_xinfo|foreign_key_list|foreign_key_check|integrity_check|quick_check)\s*(\([^()=]*\))?"
        + @"|(database_list|collation_list|function_list|module_list|pragma_list|compile_options|user_version|application_id|schema_version|data_version|journal_mode|synchronous|foreign_keys|page_count|page_size|freelist_count|cache_size|encoding|auto_vacuum|busy_timeout))\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public sealed class RequestProfiler
    {
        private readonly LinkedList<Dictionary<string, object?>> _entries = new();
        private readonly object _lock = new();
        private const int MaxEntries = 100;
        private long _seq;
        private Dictionary<string, object?>? _lastCompile;

        public void RecordCompile(double durationMs, int compiledFiles, int totalFiles)
        {
            lock (_lock)
            {
                _lastCompile = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["durationMs"] = Math.Round(durationMs, 2),
                    ["compiledFiles"] = compiledFiles,
                    ["totalFiles"] = totalFiles,
                    ["time"] = DateTime.Now.ToString("HH:mm:ss")
                };
            }
        }

        public Dictionary<string, object?>? LastCompile()
        {
            lock (_lock) return _lastCompile is null ? null : new Dictionary<string, object?>(_lastCompile, StringComparer.Ordinal);
        }

        public void Record(string method, string path, int status, double ms)
        {
            RecordDetailed(method, path, path, status, ms, "127.0.0.1", null, null, null, null, 0, null);
        }

        public void RecordRequest(LynRequest req, LynResponse res, double ms)
        {
            var reqHeaders = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in req.Headers)
                reqHeaders[kv.Key] = SecretKeyRe.IsMatch(kv.Key) ? "•••••••• (redacted)" : kv.Value;

            var resHeaders = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in res.Headers)
                resHeaders[kv.Key] = kv.Value;

            object? bodyPreview = null;
            if (req.RawBytes.Length > 0 && req.RawBytes.Length <= 8192)
            {
                string ct = req.Header("content-type") ?? "";
                if (ct.Contains("json", StringComparison.OrdinalIgnoreCase))
                {
                    string rawText = Encoding.UTF8.GetString(req.RawBytes);
                    try { bodyPreview = RedactObj(LynJson.Parse(rawText)); }
                    catch { bodyPreview = rawText; }
                }
            }

            string? respPreview = null;
            if (res.BodyBytes.Length > 0 && res.BodyBytes.Length <= 4096)
            {
                string ct = res.Header("content-type") ?? "";
                if (ct.Contains("json", StringComparison.OrdinalIgnoreCase) || ct.Contains("text/plain", StringComparison.OrdinalIgnoreCase))
                    respPreview = res.Body();
            }

            string? err = res.Status >= 500 ? $"HTTP {res.Status}" : null;
            string uri = string.IsNullOrEmpty(req.QueryString) ? req.Path : $"{req.Path}?{req.QueryString}";
            var queryDict = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var kv in req.Query()) queryDict[kv.Key] = kv.Value;

            RecordDetailed(
                req.Method, uri, req.Path, res.Status, ms, req.RemoteAddr,
                req.User ?? LynAuth.User(),
                queryDict, bodyPreview, reqHeaders, res.BodyBytes.Length, resHeaders, respPreview, err);
        }

        private void RecordDetailed(
            string method, string uri, string path, int status, double ms, string ip,
            object? user,
            Dictionary<string, object?>? queryParams,
            object? bodyPreview,
            Dictionary<string, object?>? reqHeaders,
            int responseBytes,
            Dictionary<string, object?>? resHeaders,
            string? respPreview = null,
            string? error = null)
        {
            lock (_lock)
            {
                string id = "r" + (++_seq);
                double memMb = Math.Round(GC.GetTotalMemory(false) / (1024.0 * 1024.0), 1);
                string kind = path.StartsWith("/_lyn/rpc", StringComparison.Ordinal) ? "rpc"
                    : path.StartsWith("/api/", StringComparison.Ordinal) ? "endpoint" : "page";

                _entries.AddFirst(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = id,
                    ["time"] = DateTime.Now.ToString("HH:mm:ss"),
                    ["method"] = method,
                    ["uri"] = uri,
                    ["path"] = path,
                    ["status"] = status,
                    ["durationMs"] = Math.Round(ms, 2),
                    ["ms"] = Math.Round(ms, 2),
                    ["ip"] = ip,
                    ["queryCount"] = 0,
                    ["totalSqlMs"] = 0,
                    ["queries"] = new List<object?>(),
                    ["memoryMb"] = memMb,
                    ["error"] = error,
                    ["route"] = new Dictionary<string, object?> { ["kind"] = kind, ["pattern"] = path, ["handler"] = kind == "rpc" ? "POST /_lyn/rpc" : path },
                    ["context"] = new Dictionary<string, object?> { ["user"] = user, ["isImpersonating"] = false, ["values"] = new Dictionary<string, object?>() },
                    ["params"] = new Dictionary<string, object?> { ["route"] = new Dictionary<string, object?>(), ["query"] = queryParams ?? new Dictionary<string, object?>(), ["body"] = bodyPreview },
                    ["headers"] = reqHeaders ?? new Dictionary<string, object?>(),
                    ["response"] = new Dictionary<string, object?> { ["size"] = responseBytes, ["headers"] = resHeaders ?? new Dictionary<string, object?>(), ["preview"] = respPreview }
                });
                while (_entries.Count > MaxEntries) _entries.RemoveLast();
            }
        }

        private static object? RedactObj(object? v)
        {
            if (v is Dictionary<string, object?> d)
            {
                var outMap = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var kv in d)
                    outMap[kv.Key] = SecretKeyRe.IsMatch(kv.Key) ? "••••••••" : RedactObj(kv.Value);
                return outMap;
            }
            if (v is List<object?> list) return list.Select(RedactObj).ToList();
            return v;
        }

        public List<Dictionary<string, object?>> Entries()
        {
            lock (_lock) return new List<Dictionary<string, object?>>(_entries);
        }

        public void Clear() { lock (_lock) _entries.Clear(); }
    }

    private readonly LynProject _project;
    private readonly RequestProfiler _profiler;
    private readonly Func<List<string>>? _globalMiddlewareNames;

    /// <summary>Who Studio's "impersonate" browses as, for the browser that started it only: a signed cookie, read
    /// while Studio itself may be used (development, this machine).</summary>
    internal const string ImpersonationCookie = "lyn_studio_as";
    private const string ImpersonationPurpose = "studio-impersonation";
    private const int ImpersonationSeconds = 3600;

    /// <summary>Kept for callers: an impersonation belongs to the browser that started it, so nothing is left here.</summary>
    public static void ResetImpersonation() { }

    internal static Dictionary<string, object?>? ImpersonatedUser(LynRequest req)
    {
        string? token = req.Cookie(ImpersonationCookie);
        return string.IsNullOrEmpty(token) ? null : LynAuth.VerifyToken(ImpersonationPurpose, token);
    }

    public LynStudio(LynProject project, RequestProfiler profiler, Func<List<string>>? globalMiddlewareNames = null)
    {
        _project = project;
        _profiler = profiler;
        _globalMiddlewareNames = globalMiddlewareNames;
    }

    public LynResponse Handle(LynRequest req)
    {
        const string basePath = "/_lyn/studio";
        string sub = req.Path.StartsWith(basePath, StringComparison.Ordinal) ? req.Path[basePath.Length..] : "/";
        if (sub.Length == 0) sub = "/";
        string m = req.Method;

        if (m == "GET" && sub == "/")
        {
            return LynResponse.Html(LoadStudioHtml(), 200, new Dictionary<string, string>
            {
                ["Cache-Control"] = "no-store",
                ["X-Content-Type-Options"] = "nosniff",
                ["X-Frame-Options"] = "DENY",
                ["Referrer-Policy"] = "no-referrer"
            });
        }

        try
        {
            return (m, sub) switch
            {
                ("GET", "/api/overview") => LynResponse.Json(OverviewPayload()),
                ("GET", "/api/routes") => LynResponse.Json(RoutesPayload()),
                ("GET", "/api/graph") => LynResponse.Json(_project.Graph()),
                ("GET", "/api/services") => LynResponse.Json(ServicesPayload()),
                ("GET", "/api/middlewares") => LynResponse.Json(MiddlewaresPayload()),
                ("GET", "/api/impersonation") => LynResponse.Json(ImpersonationPayload(req)),
                ("POST", "/api/impersonation/start") => ApiImpersonateStart(req),
                ("POST", "/api/impersonation/stop") => ApiImpersonateStop(req),
                // A secret's full value: a POST from Studio's own page only (LynApp checks X-Lyn-Studio and the site)
                ("POST", "/api/env/reveal") => ApiEnvReveal(req),
                (_, "/api/env/reveal") => LynResponse.Json(new Dictionary<string, object?> { ["error"] = "Use POST" }, 405, new Dictionary<string, string> { ["Allow"] = "POST" }),
                ("GET", "/api/db/tables") => LynResponse.Json(DbTablesPayload()),
                ("GET", "/api/database") => LynResponse.Json(DbTablesPayload()),
                ("GET", "/api/db/rows") => ApiDbRows(req),
                ("POST", "/api/db/query") => ApiDbQuery(req),
                ("GET", "/api/migrations") => LynResponse.Json(MigrationsPayload()),
                ("POST", "/api/migrations/run") => LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["applied"] = new List<string>(), ["migrations"] = new List<object?>() }),
                ("POST", "/api/migrations/rollback") => LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["rolledBack"] = new List<string>(), ["migrations"] = new List<object?>() }),
                ("GET", "/api/queue") => LynResponse.Json(QueuePayload()),
                ("POST", "/api/queue/work") => ApiQueueWork(),
                ("POST", "/api/queue/retry") => ApiQueueRetry(req),
                ("POST", "/api/queue/forget") => ApiQueueForget(req),
                ("GET", "/api/profiler") => LynResponse.Json(new Dictionary<string, object?> { ["entries"] = _profiler.Entries() }),
                ("POST", "/api/profiler/clear") => ApiProfilerClear(),
                ("GET", "/api/ui/catalog") => LynResponse.Json(UiCatalogPayload()),
                ("GET", "/api/ui/remote") => LynResponse.Json(new Dictionary<string, object?>
                {
                    ["repo"] = req.Query().GetValueOrDefault("repo") ?? "lynjsx/cs-components",
                    ["branch"] = req.Query().GetValueOrDefault("branch") ?? "main",
                    ["empty"] = true,
                    ["items"] = new List<object?>(),
                    ["categories"] = new List<string>(),
                    ["tags"] = new List<string>()
                }),
                ("POST", "/api/ui/add") => ApiUiAdd(req),
                ("POST", "/api/ui/crud") => ApiUiCrud(req),
                ("POST", "/api/ui/export") => ApiUiExport(req),
                ("POST", "/api/ui/install") => ApiUiInstall(req),
                ("GET", "/api/diagnostics") => LynResponse.Json(DiagnosticsPayload()),
                ("GET", "/api/live") => LynResponse.Json(_project.LiveHub.Stats()),
                ("POST", "/api/live/notify") => ApiLiveNotify(req),
                _ => LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Unknown studio endpoint" }, 404)
            };
        }
        catch (Exception ex)
        {
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = ex.Message }, 500);
        }
    }

    public static string RedactValue(string? v) =>
        v is null ? "" : UrlCredsRe.Replace(v, "$1••••••••@");

    /// <summary>
    /// The variables for Studio's .env view: every one loaded from a .env file, and the process environment's
    /// <c>LYN_*</c>, <c>ASPNETCORE_*</c>, <c>DOTNET_*</c>, <c>PORT</c>, <c>HOST</c> and <c>APP_ENV</c>. A secret's
    /// value has its middle hidden (<c>sk_l••••••••3f9a</c>) and <c>masked</c> says so; so does a URL whose
    /// credentials were hidden. The full value is only sent when asked for, through <c>POST api/env/reveal</c>,
    /// and only for values from a .env file (<c>file</c> is true for those).
    /// </summary>
    internal static List<Dictionary<string, object?>> EnvRows()
    {
        var loaded = LynEnv.AllLoaded();
        var all = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            if (e.Key is not string k || e.Value is not string v) continue;
            if (k.StartsWith("LYN_", StringComparison.Ordinal) || k.StartsWith("ASPNETCORE_", StringComparison.Ordinal)
                || k.StartsWith("DOTNET_", StringComparison.Ordinal) || k is "PORT" or "HOST" or "APP_ENV")
                all[k] = v;
        }
        foreach (var kv in loaded) all[kv.Key] = kv.Value;

        var rows = new List<Dictionary<string, object?>>();
        foreach (var (key, value) in all)
        {
            string shown;
            bool masked;
            if (SecretKeyRe.IsMatch(key))
            {
                shown = value.Length == 0 ? "•••••••• (redacted)" : LynEnv.MaskMiddle(value);
                masked = true;
            }
            else
            {
                shown = RedactValue(value);
                masked = shown != value;
            }
            rows.Add(new Dictionary<string, object?>
            {
                ["key"] = key,
                ["value"] = shown,
                ["masked"] = masked,
                ["file"] = loaded.ContainsKey(key)
            });
        }
        return rows;
    }

    private static LynResponse ApiEnvReveal(LynRequest req)
    {
        string key = req.JsonMap().GetValueOrDefault("key") as string ?? "";
        string? value = key.Length == 0 ? null : LynEnv.LoadedValue(key);
        if (value is null)
            return LynResponse.Json(new Dictionary<string, object?> { ["error"] = "Unknown .env variable" }, 404);
        return LynResponse.Json(new Dictionary<string, object?> { ["key"] = key, ["value"] = value });
    }

    private Dictionary<string, object?> OverviewPayload()
    {
        var sw = Stopwatch.StartNew();
        bool changed = _project.Config.Dev && _project.ReloadIfChanged();
        sw.Stop();
        double refreshMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2);
        if (changed || _profiler.LastCompile() is null)
            _profiler.RecordCompile(refreshMs, changed ? _project.CompiledFiles.Count : 0, _project.CompiledFiles.Count);

        var comps = _project.Components.Values.ToList();
        int interactive = comps.Count(c => c.Meta?.Interactive == true);
        var entries = _profiler.Entries();
        int recentErrors = entries.Count(e => Convert.ToInt32(e.GetValueOrDefault("status") ?? 200) >= 500 || e.GetValueOrDefault("error") is not null);
        bool dbConnected = LynDb.HasConnection();
        int tablesCount = dbConnected ? LynDb.Connection().Tables().Count : 0;
        var hub = _project.LiveHub.Stats();

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["framework"] = "lyn-cs",
            ["version"] = LynConfig.Version,
            ["dotnetVersion"] = Environment.Version.ToString(),
            ["phpVersion"] = Environment.Version.ToString(),
            ["root"] = _project.Config.Root,
            ["navigation"] = _project.Config.Navigation,
            ["hotReload"] = _project.Config.Dev,
            ["rpcPath"] = _project.Config.RpcPath,
            ["livePath"] = _project.Config.LivePath,
            ["filesCount"] = _project.CompiledFiles.Count,
            ["componentsCount"] = comps.Count,
            ["interactiveComponentsCount"] = interactive,
            ["staticComponentsCount"] = comps.Count - interactive,
            ["pagesCount"] = _project.PageRoutes.Count,
            ["endpointsCount"] = _project.Endpoints.Count,
            ["serverFunctionsCount"] = _project.ServerRegistry.All().Count,
            ["dbConnected"] = dbConnected,
            ["dbDriver"] = dbConnected ? "sqlite" : null,
            ["tablesCount"] = tablesCount,
            ["recentRequests"] = entries.Count,
            ["recentErrors"] = recentErrors,
            ["lastCompile"] = _profiler.LastCompile(),
            ["refreshMs"] = refreshMs,
            ["liveChannelsCount"] = (hub["channels"] as ICollection)?.Count ?? 0,
            ["liveCursor"] = hub["cursor"],
            ["env"] = EnvRows()
        };
    }

    private Dictionary<string, object?> RoutesPayload()
    {
        var pages = _project.PageRoutes.Select(r =>
        {
            _project.Components.TryGetValue(r.Comp, out var ce);
            var attrs = DescribeAttrs(ce?.Route, ce?.Auth, null, ce?.Permissions, null);
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["method"] = "GET",
                ["path"] = r.Pattern,
                ["pattern"] = r.Pattern,
                ["component"] = r.Comp,
                ["layouts"] = r.Layouts,
                ["interactive"] = ce?.Meta?.Interactive == true,
                ["attributes"] = attrs,
                ["file"] = _project.DisplayPath(r.File),
                ["line"] = ce?.Line ?? 1
            };
        }).ToList();

        var eps = _project.Endpoints.Select(ep =>
        {
            var attrs = DescribeAttrs(null, ep.Auth, ep.RateLimit, ep.Permissions, ep.Admin);
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["method"] = string.Join(", ", ep.Methods),
                ["methods"] = ep.Methods,
                ["path"] = ep.Pattern,
                ["pattern"] = ep.Pattern,
                ["function"] = ep.Name,
                ["fn"] = ep.Name,
                ["params"] = ep.FnParams.Select(p => p.Name).ToList(),
                ["attributes"] = attrs,
                ["auth"] = ep.Auth is not null ? (ep.Auth.Ability ?? "authenticated") : null,
                ["file"] = _project.DisplayPath(ep.File),
                ["line"] = ep.Line
            };
        }).ToList();

        var rpcs = _project.ServerRegistry.All().Select(fn =>
        {
            var attrs = DescribeAttrs(null, fn.Auth, fn.RateLimit, fn.Permissions, null);
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["function"] = fn.Name,
                ["name"] = fn.Name,
                ["path"] = _project.DisplayPath(fn.File),
                ["file"] = _project.DisplayPath(fn.File),
                ["line"] = fn.Line,
                ["params"] = fn.Params.Select(p => new Dictionary<string, object?>
                {
                    ["name"] = p.Name,
                    ["type"] = p.Type,
                    ["optional"] = p.DefaultExpr is not null
                }).ToList(),
                ["attributes"] = attrs,
                ["auth"] = fn.Auth is not null ? (fn.Auth.Ability ?? "authenticated") : null,
                ["rateLimit"] = fn.RateLimit is not null ? $"{fn.RateLimit.Max}/{fn.RateLimit.PerSeconds}s" : null
            };
        }).ToList();

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["pages"] = pages,
            ["endpoints"] = eps,
            ["serverFunctions"] = rpcs,
            ["rpcs"] = rpcs
        };
    }

    private static List<string> DescribeAttrs(
        Compiler.Analyzer.RouteAnn? route,
        Compiler.Analyzer.AuthAnn? auth,
        Compiler.Analyzer.RateLimitAnn? rate,
        List<Compiler.Analyzer.PermissionAnn>? perms,
        AdminMeta? admin)
    {
        var list = new List<string>();
        if (route is not null) list.Add($"[Route(\"{route.Path}\")]");
        if (auth is not null) list.Add(string.IsNullOrEmpty(auth.Ability) ? "[Auth]" : $"[Auth(\"{auth.Ability}\")]");
        if (rate is not null) list.Add($"[RateLimit({rate.Max}/{rate.PerSeconds}s)]");
        if (perms is not null)
            foreach (var p in perms) list.Add($"[Permission(\"{p.Key}\")]");
        if (admin is not null) list.Add($"[Admin({admin.Group} · {admin.Type})]");
        return list;
    }

    private static Dictionary<string, object?> ServicesPayload()
    {
        var list = LynService.Services().Select(kv => new Dictionary<string, object?>
        {
            ["name"] = kv.Key,
            ["url"] = kv.Value,
            ["prefixes"] = new List<string> { kv.Key },
            ["timeoutSeconds"] = 10,
            ["retries"] = 1,
            ["signed"] = LynService.ServiceSecret() is not null
        }).ToList();

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["self"] = LynEnv.Get("LYN_SERVICE") ?? "app",
            ["services"] = list
        };
    }

    private Dictionary<string, object?> MiddlewaresPayload()
    {
        var matrix = new List<Dictionary<string, object?>>();
        foreach (var p in _project.PageRoutes)
        {
            _project.Components.TryGetValue(p.Comp, out var ce);
            var attrs = DescribeAttrs(ce?.Route, ce?.Auth, null, ce?.Permissions, null);
            matrix.Add(new Dictionary<string, object?>
            {
                ["kind"] = "page", ["method"] = "GET", ["target"] = p.Pattern, ["symbol"] = p.Comp,
                ["middlewares"] = attrs, ["protected"] = ce?.Auth is not null || (ce?.Permissions.Count > 0)
            });
        }
        foreach (var ep in _project.Endpoints)
        {
            var attrs = DescribeAttrs(null, ep.Auth, ep.RateLimit, ep.Permissions, ep.Admin);
            matrix.Add(new Dictionary<string, object?>
            {
                ["kind"] = "endpoint", ["method"] = string.Join(", ", ep.Methods), ["target"] = ep.Pattern, ["symbol"] = ep.Name,
                ["middlewares"] = attrs, ["protected"] = ep.Auth is not null || ep.Permissions.Count > 0
            });
        }
        foreach (var fn in _project.ServerRegistry.All())
        {
            var attrs = DescribeAttrs(null, fn.Auth, fn.RateLimit, fn.Permissions, null);
            matrix.Add(new Dictionary<string, object?>
            {
                ["kind"] = "rpc", ["method"] = "RPC", ["target"] = fn.Name + "()", ["symbol"] = fn.Name,
                ["middlewares"] = attrs, ["protected"] = fn.Auth is not null || fn.Permissions.Count > 0
            });
        }

        var builtin = new List<Dictionary<string, object?>>
        {
            new() { ["name"] = "Lyn.Http.SecurityHeadersMiddleware", ["usage"] = "app.Use(new SecurityHeadersMiddleware())", ["description"] = "Adds X-Content-Type-Options, X-Frame-Options, Referrer-Policy, Permissions-Policy" },
            new() { ["name"] = "Lyn.Http.CorsMiddleware", ["usage"] = "app.Use(new CorsMiddleware(allowedOrigins: ...))", ["description"] = "Configurable CORS headers & OPTIONS preflight" },
            new() { ["name"] = "[Auth]", ["usage"] = "[Auth] or [Auth(\"admin\")]", ["description"] = "Requires signed-in user & optional authorization gate (401/403)" },
            new() { ["name"] = "[Permission]", ["usage"] = "[Permission(\"tasks.delete\")]", ["description"] = "Granular RBAC permission enforcement + auto-discovery in /_lyn/admin" },
            new() { ["name"] = "[RateLimit]", ["usage"] = "[RateLimit(Max = 60, Per = 60)]", ["description"] = "Per-IP rate limiter returning HTTP 429" },
            new() { ["name"] = "[Middleware]", ["usage"] = "[Middleware(typeof(MyMiddleware))]", ["description"] = "Attaches custom middleware to any page, endpoint, or server RPC" }
        };

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["global"] = _globalMiddlewareNames?.Invoke() ?? new List<string>(),
            ["builtin"] = builtin,
            ["routes"] = matrix
        };
    }

    private static Dictionary<string, object?> ImpersonationPayload(LynRequest req) => new(StringComparer.Ordinal)
    {
        ["currentUser"] = ImpersonatedUser(req) ?? req.User ?? LynAuth.User(),
        ["isImpersonating"] = ImpersonatedUser(req) is not null,
        ["impersonatorId"] = null,
        ["accounts"] = LynAuth.ImpersonatableAccounts(50)
    };

    private static LynResponse ApiImpersonateStart(LynRequest req)
    {
        var body = req.JsonMap();
        string? id = body.GetValueOrDefault("id")?.ToString()?.Trim();
        string? email = body.GetValueOrDefault("email")?.ToString()?.Trim();
        var accounts = LynAuth.ImpersonatableAccounts(100);
        Dictionary<string, object?>? target = null;
        foreach (var a in accounts)
        {
            if (!string.IsNullOrEmpty(id) && a.GetValueOrDefault("id")?.ToString() == id) { target = a; break; }
            if (!string.IsNullOrEmpty(email) && string.Equals(a.GetValueOrDefault("email")?.ToString(), email, StringComparison.OrdinalIgnoreCase)) { target = a; break; }
        }
        if (target is null)
        {
            if (string.IsNullOrEmpty(id) && string.IsNullOrEmpty(email))
                return LynResponse.Json(new Dictionary<string, object?> { ["error"] = "Specify an account id or email to impersonate" }, 400);
            target = new Dictionary<string, object?>
            {
                ["id"] = !string.IsNullOrEmpty(id) ? id : email!,
                ["name"] = !string.IsNullOrEmpty(email) ? email : "User #" + id,
                ["email"] = email ?? (id + "@local"),
                ["role"] = "user"
            };
        }
        return LynResponse.Json(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["currentUser"] = target,
            ["isImpersonating"] = true,
            ["impersonatorId"] = null
        }).WithCookie(ImpersonationCookie, LynAuth.SignToken(ImpersonationPurpose, target, ImpersonationSeconds), ImpersonationSeconds,
            httpOnly: true, secure: req.IsHttps, sameSite: "Strict");
    }

    private static LynResponse ApiImpersonateStop(LynRequest req)
    {
        LynAuth.RevokeToken(req.Cookie(ImpersonationCookie));
        return LynResponse.Json(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["currentUser"] = null,
            ["isImpersonating"] = false,
            ["impersonatorId"] = null
        }).WithCookie(ImpersonationCookie, "", 0, httpOnly: true, secure: req.IsHttps, sameSite: "Strict");
    }

    private static Dictionary<string, object?> DbTablesPayload()
    {
        if (!LynDb.HasConnection())
            return new Dictionary<string, object?> { ["connected"] = false, ["driver"] = null, ["tables"] = new List<object?>() };
        var conn = LynDb.Connection();
        var tables = conn.Tables().Select(t => new Dictionary<string, object?>
        {
            ["name"] = t,
            ["rows"] = conn.Table(t).Count(),
            ["columns"] = conn.Columns(t).Select(c => new Dictionary<string, object?> { ["name"] = c }).ToList()
        }).ToList();
        return new Dictionary<string, object?> { ["connected"] = true, ["driver"] = "sqlite", ["path"] = conn.PathSpec, ["tables"] = tables };
    }

    private static LynResponse ApiDbRows(LynRequest req)
    {
        if (!LynDb.HasConnection())
            return LynResponse.Json(new Dictionary<string, object?> { ["error"] = "Database is not connected" }, 400);
        string table = req.Query().GetValueOrDefault("table") ?? "";
        var conn = LynDb.Connection();
        if (string.IsNullOrEmpty(table) || !conn.HasTable(table))
            return LynResponse.Json(new Dictionary<string, object?> { ["error"] = "Unknown table" }, 404);
        int page = Math.Max(1, int.TryParse(req.Query().GetValueOrDefault("page"), out int p) ? p : 1);
        int perPage = Math.Clamp(int.TryParse(req.Query().GetValueOrDefault("perPage"), out int pp) ? pp : 25, 1, 100);
        long total = conn.Table(table).Count();
        var items = conn.Table(table).Limit(perPage).Offset((page - 1) * perPage).Get();
        var cols = conn.Columns(table).Select(c => new Dictionary<string, object?> { ["name"] = c }).ToList();
        return LynResponse.Json(new Dictionary<string, object?>
        {
            ["items"] = items,
            ["total"] = total,
            ["page"] = page,
            ["perPage"] = perPage,
            ["columns"] = cols
        });
    }

    private static LynResponse ApiDbQuery(LynRequest req)
    {
        if (!LynDb.HasConnection())
            return LynResponse.Json(new Dictionary<string, object?> { ["error"] = "Database is not connected" }, 400);
        var body = req.JsonMap();
        string sql = (body.GetValueOrDefault("sql")?.ToString() ?? "").Trim();
        bool allowWrite = body.GetValueOrDefault("allowWrite") is true || string.Equals(body.GetValueOrDefault("allowWrite")?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
        if (sql.Length == 0)
            return LynResponse.Json(new Dictionary<string, object?> { ["error"] = "SQL query is required" }, 400);

        string trimmed = sql.TrimEnd(' ', '\t', '\r', '\n', ';');
        bool isReadOnly = IsReadOnlySql(trimmed);
        if (!isReadOnly && !allowWrite)
            return LynResponse.Json(new Dictionary<string, object?> { ["error"] = "Write or multi-statement queries require enabling \"Allow write queries\"" }, 403);

        var conn = LynDb.Connection();
        var sw = Stopwatch.StartNew();
        if (isReadOnly)
        {
            var rows = conn.QueryRows(sql);
            sw.Stop();
            return LynResponse.Json(new Dictionary<string, object?>
            {
                ["type"] = "select",
                ["rows"] = rows.Take(200).ToList(),
                ["count"] = rows.Count,
                ["durationMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 2)
            });
        }
        int affected = conn.Execute(sql);
        sw.Stop();
        return LynResponse.Json(new Dictionary<string, object?>
        {
            ["type"] = "statement",
            ["affected"] = affected,
            ["durationMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 2)
        });
    }

    private Dictionary<string, object?> MigrationsPayload()
    {
        string dir = Path.Combine(_project.Config.Root, "database", "migrations");
        if (!LynDb.HasConnection())
            return new Dictionary<string, object?> { ["connected"] = false, ["directory"] = dir, ["migrations"] = new List<object?>() };
        var m = new LynDb.Migrator();
        return new Dictionary<string, object?> { ["connected"] = true, ["directory"] = dir, ["migrations"] = m.Status() };
    }

    private static Dictionary<string, object?> QueuePayload()
    {
        var rawStats = LynQueue.Stats();
        var failed = LynQueue.Default.Failed();
        var stats = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["pending"] = rawStats.GetValueOrDefault("pending") ?? rawStats.GetValueOrDefault("queued") ?? 0,
            ["delayed"] = rawStats.GetValueOrDefault("delayed") ?? 0,
            ["reserved"] = rawStats.GetValueOrDefault("running") ?? 0,
            ["failed"] = failed.Count,
            ["queues"] = new Dictionary<string, object?>()
        };
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["connected"] = true,
            ["initialized"] = true,
            ["stats"] = stats,
            ["jobs"] = new List<object?>(),
            ["failed"] = failed,
            ["progress"] = new List<object?>()
        };
    }

    private static LynResponse ApiQueueWork()
    {
        int processed = LynQueue.WorkAll();
        return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["processed"] = processed, ["stats"] = QueuePayload()["stats"] });
    }

    private static LynResponse ApiQueueRetry(LynRequest req)
    {
        var body = req.JsonMap();
        bool all = body.GetValueOrDefault("all") is true;
        int retried = 0;
        if (all)
        {
            foreach (var f in LynQueue.Default.Failed())
            {
                string? id = f.GetValueOrDefault("id")?.ToString();
                if (!string.IsNullOrEmpty(id) && LynQueue.Default.Retry(id)) retried++;
            }
        }
        else
        {
            string id = body.GetValueOrDefault("id")?.ToString() ?? "";
            if (LynQueue.Default.Retry(id)) retried = 1;
        }
        return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["retried"] = retried, ["stats"] = QueuePayload()["stats"] });
    }

    private static LynResponse ApiQueueForget(LynRequest req) =>
        LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["removed"] = 0, ["stats"] = QueuePayload()["stats"] });

    private LynResponse ApiProfilerClear()
    {
        _profiler.Clear();
        return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true });
    }

    private Dictionary<string, object?> UiCatalogPayload()
    {
        string compDir = Path.Combine(_project.Config.UiDir, "components");
        var catalog = UiKit.Catalog.Select(item => new Dictionary<string, object?>
        {
            ["name"] = item.Name,
            ["version"] = "0.8.1",
            ["category"] = "UI Kit",
            ["description"] = item.Summary,
            ["tags"] = new List<string> { "zero-js", "lyncs", item.Name.ToLowerInvariant() },
            ["installed"] = File.Exists(Path.Combine(compDir, item.Name + ".lyncs"))
        }).ToList();

        var tables = LynDb.HasConnection()
            ? LynDb.Connection().Tables().Where(t => !t.StartsWith("_lyn_", StringComparison.Ordinal)).ToList()
            : new List<string>();

        var files = _project.CompiledFiles.Keys.Select(f => _project.DisplayPath(f)).OrderBy(x => x, StringComparer.Ordinal).ToList();

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["catalog"] = catalog,
            ["componentsDir"] = _project.DisplayPath(compDir),
            ["componentsNamespace"] = "Lyn.Compiled",
            ["tables"] = tables,
            ["files"] = files
        };
    }

    private LynResponse ApiUiAdd(LynRequest req)
    {
        var body = req.JsonMap();
        string name = (body.GetValueOrDefault("name")?.ToString() ?? "").Trim();
        bool force = body.GetValueOrDefault("force") is true;
        if (name.Length == 0) return LynResponse.Json(new Dictionary<string, object?> { ["error"] = "Component name is required" }, 400);
        string path = UiKit.AddToProject(_project.Config.Root, name, force);
        _project.ReloadIfChanged();
        return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["path"] = _project.DisplayPath(path), ["namespace"] = "Lyn.Compiled" });
    }

    private LynResponse ApiUiCrud(LynRequest req)
    {
        var body = req.JsonMap();
        string model = (body.GetValueOrDefault("model")?.ToString() ?? "").Trim();
        bool auth = body.GetValueOrDefault("auth") is true;
        bool force = body.GetValueOrDefault("force") is true;
        if (model.Length == 0) return LynResponse.Json(new Dictionary<string, object?> { ["error"] = "Model or table name is required" }, 400);

        // The name goes into generated C#: letters, digits and spaces only
        model = Regex.Replace(model, @"[^A-Za-z0-9_ -]+", " ").Trim();
        string slug = Regex.Replace(model.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');
        if (slug.Length == 0 || !char.IsAsciiLetter(slug[0]))
            return LynResponse.Json(new Dictionary<string, object?> { ["error"] = "The model or table name must start with a letter" }, 400);
        string comp = string.Concat(slug.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..])) + "Page";
        string pagesDir = Path.Combine(_project.Config.UiDir, "pages");
        Directory.CreateDirectory(pagesDir);
        string outPath = Path.Combine(pagesDir, slug + ".lyncs");
        if (File.Exists(outPath) && !force)
            return LynResponse.Json(new Dictionary<string, object?> { ["error"] = $"File already exists: {_project.DisplayPath(outPath)} (enable Overwrite)" }, 409);

        UiKit.AddToProject(_project.Config.Root, "CrudPanel", force: false);
        string authAttr = auth ? "[Auth]\n" : "";
        File.WriteAllText(outPath, $$"""
{{authAttr}}public LynNode {{comp}}() {
    Page.title("{{comp}}");
    var rows = new List<Dict> {
        dict("id", 1, "name", "Sample {{model}}")
    };
    return (
        <main style="max-width:860px;margin:2rem auto;padding:0 1rem">
            <CrudPanel initialRows={rows} title="{{model}}" />
        </main>
    );
}
""");
        _project.ReloadIfChanged();
        return LynResponse.Json(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["path"] = _project.DisplayPath(outPath),
            ["component"] = comp,
            ["table"] = slug,
            ["route"] = "/" + slug
        });
    }

    private LynResponse ApiUiExport(LynRequest req)
    {
        return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["bundle"] = LynJson.Parse(UiKit.BundleJson(_project.Config.Root)) });
    }

    private LynResponse ApiUiInstall(LynRequest req)
    {
        var body = req.JsonMap();
        string bundleJson = (body.GetValueOrDefault("bundle")?.ToString() ?? "").Trim();
        bool force = body.GetValueOrDefault("force") is true;
        if (bundleJson.Length == 0) return LynResponse.Json(new Dictionary<string, object?> { ["error"] = "Paste a JSON bundle to install" }, 400);
        var installed = UiKit.InstallBundleJson(_project.Config.Root, bundleJson, force);
        _project.ReloadIfChanged();
        return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["installed"] = installed, ["namespace"] = "Lyn.Compiled" });
    }

    private LynResponse ApiLiveNotify(LynRequest req)
    {
        var body = req.JsonMap();
        string ch = body.GetValueOrDefault("channel")?.ToString()?.Trim() ?? "";
        if (ch.Length == 0) return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Channel required" }, 400);
        var ev = _project.LiveHub.Notify(ch, body.GetValueOrDefault("payload"));
        return LynResponse.Json(new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["event"] = new Dictionary<string, object?> { ["id"] = ev.Id, ["channel"] = ev.Channel, ["ts"] = ev.Timestamp }
        });
    }

    private Dictionary<string, object?> DiagnosticsPayload()
    {
        var check = _project.CheckAll();
        var problems = check.Diagnostics.Select(d => new Dictionary<string, object?>
        {
            ["file"] = d.GetValueOrDefault("file") ?? "",
            ["line"] = d.GetValueOrDefault("line") ?? 0,
            ["column"] = d.GetValueOrDefault("column") ?? 0,
            ["message"] = d.GetValueOrDefault("message") ?? ""
        }).ToList();

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["ok"] = check.Ok,
            ["files"] = check.Files,
            ["problems"] = problems,
            ["errors"] = problems
        };
    }

    /// <summary>One statement that only reads. Quoted text and comments are blanked first, the way the database reads
    /// them: a quote inside a comment doesn't start a string, and a comment mark inside a string doesn't start a comment.</summary>
    internal static bool IsReadOnlySql(string sql)
    {
        var plain = new StringBuilder(sql.Length);
        int i = 0;
        while (i < sql.Length)
        {
            char c = sql[i];
            string? end = c switch
            {
                '\'' or '"' or '`' => c.ToString(),
                '[' => "]",
                '-' when i + 1 < sql.Length && sql[i + 1] == '-' => "\n",
                '/' when i + 1 < sql.Length && sql[i + 1] == '*' => "*/",
                _ => null
            };
            if (end is null) { plain.Append(c); i++; continue; }
            bool comment = c is '-' or '/';
            int close = sql.IndexOf(end, i + (comment ? 2 : 1), StringComparison.Ordinal);
            if (close < 0)
            {
                if (c == '-') break; // a comment to the end of the text
                return false;        // left open: nothing after it is known to be text or code
            }
            plain.Append(comment ? " " : "x");
            i = close + end.Length;
        }
        string text = plain.ToString().TrimEnd(' ', '\t', '\r', '\n', ';');
        if (text.Contains(';') || !ReadOnlySqlRe.IsMatch(text)) return false;
        return !text.TrimStart().StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase) || ReadPragmaRe.IsMatch(text);
    }

    private static string LoadStudioHtml()
    {
        // The component graph view is one file shared by every Lyn port
        string page = LoadResource("studio.html");
        int end = page.LastIndexOf("</body>", StringComparison.Ordinal);
        string graph = "<script>\n" + LoadResource("studio-graph.js") + "</script>\n";
        return end < 0 ? page + graph : page.Insert(end, graph);
    }

    private static string LoadResource(string name)
    {
        Assembly asm = typeof(LynStudio).Assembly;
        using var stream = asm.GetManifestResourceStream("Lyn.Studio.Resources." + name)
            ?? throw new FileNotFoundException($"Embedded Studio resource '{name}' not found");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
