using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Lyn.Auth;
using Lyn.Compiler;
using Lyn.Db;
using Lyn.Env;
using Lyn.Http;
using Lyn.Json;
using Lyn.Runtime;

namespace Lyn.Admin;

/// <summary>
/// Application Admin Console mounted at /_lyn/admin.
/// Auto-discovers [Admin] endpoints, RPCs, admin-only functions, convention /api/admin/* routes,
/// and AdminRegistry items into 9 typed renderers, with CSV Import/Export, rate-limited Login,
/// Localhost Dev Quick Sign-In, built-in 9-guide Docs dock, and Granular RBAC management.
/// </summary>
public sealed class AdminPanel
{
    public const string DefaultPrefix = "/_lyn/admin";
    public const string HeaderName = "X-Lyn-Admin";
    public const string HostsEnv = "LYN_ADMIN_HOSTS";
    public const string SessionCookie = "lyn_admin_session";

    private const long SessionTtlSeconds = 8L * 3600L;
    private const int LoginRateMax = 10;
    private const long LoginRateWindowMs = 60_000L;

    private static readonly HashSet<string> AdminRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "admin", "super", "superadmin", "super_admin", "owner"
    };
    private static readonly ConcurrentDictionary<string, Queue<long>> LoginAttempts = new(StringComparer.Ordinal);
    // Failed sign-ins per account, whatever address they came from
    private static readonly ConcurrentDictionary<string, Queue<long>> AccountFailures = new(StringComparer.Ordinal);
    // Addresses that signed in to an account before: someone else's guesses don't lock them out of it
    private static readonly ConcurrentDictionary<string, bool> KnownSignIns = new(StringComparer.Ordinal);
    private const int AccountFailureMax = 20;
    private const long AccountFailureWindowMs = 600_000L;

    /// <summary>Ability (gate or permission) that lets someone who isn't a full admin manage roles and groups, within
    /// the permissions they have themselves.</summary>
    public const string RbacAbility = "admin.rbac";

    public delegate object? Authenticator(string identifier, string password, LynRequest request);

    public sealed class Config
    {
        public string Title { get; set; } = "Lyn Admin";
        public Func<LynRequest, bool>? Guard { get; set; }
        public string? Ability { get; set; }
        public Authenticator? Authenticate { get; set; }
        public bool BuiltInLogin { get; set; } = true;
        public bool? RequireLogin { get; set; }
        public bool AutoDiscover { get; set; } = true;
        public bool IncludeAll { get; set; }
        public bool AllowLoopbackDev { get; set; }
        public List<string> AllowedHosts { get; set; } = new();
        public string Prefix { get; set; } = DefaultPrefix;
        public string RpcPath { get; set; } = "/_lyn/rpc";
        public Func<string?>? StudioUrl { get; set; }
    }

    private sealed record HandlerTarget(
        string Kind,
        LynProject.EndpointRoute? Endpoint,
        ServerRegistry.Entry? Rpc,
        LynProject.AdminFnEntry? AdminFn,
        AdminRegistry.RegisteredItem? Registered,
        Dictionary<string, object?> Meta);

    public sealed record DiscoveryResult(
        List<Dictionary<string, object?>> Groups,
        List<Dictionary<string, object?>> Items,
        Dictionary<string, object?> InternalHandlers);

    private readonly LynProject _project;
    private readonly Config _cfg;

    public string Prefix => _cfg.Prefix;
    public string Title => _cfg.Title;

    public AdminPanel(LynProject project, Config? cfg = null)
    {
        _project = project;
        _cfg = cfg ?? new Config();
        if (string.IsNullOrWhiteSpace(_cfg.Prefix)) _cfg.Prefix = DefaultPrefix;
        _cfg.Prefix = "/" + _cfg.Prefix.Trim().Trim('/');
        if (_cfg.Prefix == "/") _cfg.Prefix = DefaultPrefix;
    }

    public bool Handles(string? path) =>
        !string.IsNullOrEmpty(path) && (path == _cfg.Prefix || path.StartsWith(_cfg.Prefix + "/", StringComparison.Ordinal));

    public static bool HasEnvCredentials() =>
        !string.IsNullOrEmpty(LynEnv.Get("LYN_ADMIN_PASSWORD_HASH")) || !string.IsNullOrEmpty(LynEnv.Get("LYN_ADMIN_PASSWORD"));

    public static void ClearRateLimits()
    {
        LoginAttempts.Clear();
        AccountFailures.Clear();
        KnownSignIns.Clear();
    }

    public Dictionary<string, object?>? ResolveAdminSessionUser(LynRequest? req)
    {
        string? token = req?.Cookie(SessionCookie);
        if (string.IsNullOrEmpty(token)) return null;
        try
        {
            // Only a token minted for the Admin cookie: an app session or a Bearer API token is refused
            var decoded = LynAuth.VerifyToken(LynAuth.AdminPurpose, token);
            if (decoded is null) return null;
            // A quick sign-in counts only where, and while, it could be made. A session that doesn't say how it was made
            // (before v0.8.1) may be one, so it is over
            decoded.Remove(MadeByClaim, out object? madeBy);
            if (madeBy as string is not (MadeByPassword or MadeByQuickSignIn)) return null;
            if (madeBy as string == MadeByQuickSignIn && !QuickSignInAllowed(req!)) return null;
            if (decoded.GetValueOrDefault(AccountClaim) is not string fingerprint) return NormalizeUser(decoded);

            // Signed in with a stored account: look it up again, so a deleted account, a changed password or a lowered
            // role counts now and not when the cookie expires
            string id = Str(decoded.GetValueOrDefault("id"));
            var row = id.Length == 0 ? null : LynAuth.StoredAccount(id);
            if (row is null || !LynAuth.SecureCompare(LynAuth.PasswordFingerprint(row), fingerprint)) return null;
            return NormalizeUser(row);
        }
        catch { return null; }
    }

    private const string AccountClaim = "_account";
    private const string MadeByClaim = "_made_by";
    private const string MadeByPassword = "password";
    private const string MadeByQuickSignIn = "quick";

    private static string SessionToken(Dictionary<string, object?> claims, string madeBy) =>
        LynAuth.SignToken(LynAuth.AdminPurpose, new Dictionary<string, object?>(claims) { [MadeByClaim] = madeBy }, SessionTtlSeconds);

    public LynResponse Handle(LynRequest req)
    {
        var hostErr = HostError(req);
        if (hostErr is not null) return WithSecurityHeaders(hostErr);

        string sub = req.Path.Length > _cfg.Prefix.Length ? req.Path[_cfg.Prefix.Length..] : "/";
        if (sub.Length == 0) sub = "/";
        string method = req.Method;

        if (sub == "/login")
        {
            if (!_cfg.BuiltInLogin) return WithSecurityHeaders(LynResponse.Text("Not Found", 404));
            if (method is not ("GET" or "HEAD"))
                return WithSecurityHeaders(LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Method Not Allowed" }, 405, new Dictionary<string, string> { ["Allow"] = "GET, HEAD" }));
            return WithSecurityHeaders(LynResponse.Html(method == "HEAD" ? "" : RenderLoginHtml(req)));
        }

        if (sub == "/api/login")
        {
            var err = RequireAdminCall(req);
            if (err is not null) return WithSecurityHeaders(err);
            if (!_cfg.BuiltInLogin)
                return WithSecurityHeaders(LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Built-in login is disabled" }, 404));
            return WithSecurityHeaders(ApiLogin(req));
        }

        if (sub == "/api/dev-login")
        {
            var err = RequireAdminCall(req);
            if (err is not null) return WithSecurityHeaders(err);
            return WithSecurityHeaders(ApiDevLogin(req));
        }

        if (sub == "/api/logout")
        {
            var err = RequireAdminCall(req);
            if (err is not null) return WithSecurityHeaders(err);
            return WithSecurityHeaders(ApiLogout(req));
        }

        bool isApi = sub.StartsWith("/api/", StringComparison.Ordinal);
        var adminSession = ResolveAdminSessionUser(req);
        object? rawUser = adminSession ?? req.User ?? LynAuth.User();
        var activeUser = NormalizeUser(rawUser);

        if (isApi)
        {
            var err = RequireAdminCall(req);
            if (err is not null) return WithSecurityHeaders(err);
        }

        var refused = AccessError(req, isApi, adminSession is not null, rawUser);
        if (refused is not null) return WithSecurityHeaders(refused);

        if (sub == "/")
        {
            if (method is not ("GET" or "HEAD"))
                return WithSecurityHeaders(LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Method Not Allowed" }, 405, new Dictionary<string, string> { ["Allow"] = "GET, HEAD" }));
            return WithSecurityHeaders(LynResponse.Html(method == "HEAD" ? "" : RenderAdminHtml()));
        }

        if (isApi)
            return WithSecurityHeaders(HandleApi(sub[5..], req, activeUser, rawUser, adminSession is not null));

        return WithSecurityHeaders(LynResponse.Text("Not Found", 404));
    }

    // --- Discovery ---

    public (List<Dictionary<string, object?>> Groups, List<Dictionary<string, object?>> Items) DiscoverPublic(bool filterByUser, object? activeUser)
    {
        var (g, i, _) = DiscoverInternal(filterByUser, activeUser);
        return (g, i);
    }

    private (List<Dictionary<string, object?>> Groups, List<Dictionary<string, object?>> Items, Dictionary<string, HandlerTarget> Handlers) DiscoverInternal(bool filterByUser, object? activeUser)
    {
        var items = new List<Dictionary<string, object?>>();
        var handlers = new Dictionary<string, HandlerTarget>(StringComparer.Ordinal);
        var seenFn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var ep in _project.Endpoints)
        {
            seenFn.Add(ep.Name);
            string primary = ep.Methods.Count > 0 ? ep.Methods[0] : "GET";
            var item = InspectEndpoint(ep, primary);
            if (item is null) continue;
            if (filterByUser && !CanUserAccessItem(item, activeUser)) continue;
            items.Add(item);
            handlers[item["id"]!.ToString()!] = new HandlerTarget("endpoint", ep, null, null, null, item);
        }

        foreach (var rpc in _project.ServerRegistry.All())
        {
            if (!seenFn.Add(rpc.Name)) continue;
            var item = InspectRpc(rpc);
            if (item is null) continue;
            if (filterByUser && !CanUserAccessItem(item, activeUser)) continue;
            items.Add(item);
            handlers[item["id"]!.ToString()!] = new HandlerTarget("rpc", null, rpc, null, null, item);
        }

        foreach (var af in _project.AdminOnlyFunctions)
        {
            if (!seenFn.Add(af.Name)) continue;
            if (af.Admin is null || af.Admin.Hidden) continue;
            var item = BuildItem("admin_rpc:" + af.Name, "admin_rpc", af.Name, af.Method, af.Params, af.Auth, af.Permissions, af.Admin, null, null, af.DocSummary, _project.DisplayPath(af.File) + ":" + af.Line, "attribute");
            if (filterByUser && !CanUserAccessItem(item, activeUser)) continue;
            items.Add(item);
            handlers[item["id"]!.ToString()!] = new HandlerTarget("admin_rpc", null, null, af, null, item);
        }

        foreach (var reg in AdminRegistry.Registered().Values)
        {
            if (reg.Meta.Hidden) continue;
            var item = BuildRegisteredItem(reg);
            if (filterByUser && !CanUserAccessItem(item, activeUser)) continue;
            items.Add(item);
            handlers[item["id"]!.ToString()!] = new HandlerTarget("registered", null, null, null, reg, item);
        }

        items.Sort((a, b) =>
        {
            int c = ToInt(a.GetValueOrDefault("order"), 100).CompareTo(ToInt(b.GetValueOrDefault("order"), 100));
            if (c != 0) return c;
            c = string.Compare(Str(a.GetValueOrDefault("title")), Str(b.GetValueOrDefault("title")), StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.Compare(Str(a.GetValueOrDefault("id")), Str(b.GetValueOrDefault("id")), StringComparison.Ordinal);
        });

        var regGroups = AdminGroups.Groups();
        var groupMap = new Dictionary<string, Dictionary<string, object?>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            string grpName = Str(item.GetValueOrDefault("group"));
            regGroups.TryGetValue(grpName, out var reg);
            int? itemGroupOrder = item.GetValueOrDefault("groupOrder") is int igo ? igo : null;
            int itemOrder = ToInt(item.GetValueOrDefault("order"), 100);
            if (!groupMap.TryGetValue(grpName, out var gm))
            {
                string finalName = reg is not null ? reg.Name : grpName;
                gm = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["name"] = finalName,
                    ["slug"] = Slugify(finalName),
                    ["icon"] = reg?.Icon ?? "",
                    ["order"] = reg?.Order ?? itemGroupOrder ?? itemOrder,
                    ["description"] = reg?.Description ?? "",
                    ["count"] = 0,
                    ["types"] = new Dictionary<string, int>(StringComparer.Ordinal)
                };
                groupMap[grpName] = gm;
            }
            else if (reg is null && itemGroupOrder.HasValue && itemGroupOrder.Value < ToInt(gm["order"], 100))
            {
                gm["order"] = itemGroupOrder.Value;
            }
            gm["count"] = ToInt(gm["count"], 0) + 1;
            var types = (Dictionary<string, int>)gm["types"]!;
            string t = Str(item.GetValueOrDefault("type"));
            types[t] = types.GetValueOrDefault(t) + 1;
        }

        var groups = groupMap.Values.ToList();
        groups.Sort((a, b) =>
        {
            int c = ToInt(a["order"], 100).CompareTo(ToInt(b["order"], 100));
            return c != 0 ? c : string.Compare(Str(a["name"]), Str(b["name"]), StringComparison.OrdinalIgnoreCase);
        });

        return (groups, items, handlers);
    }

    private Dictionary<string, object?>? InspectEndpoint(LynProject.EndpointRoute ep, string primary)
    {
        string id = $"endpoint:{primary}:{ep.Pattern}";
        string source = _project.DisplayPath(ep.File) + ":" + ep.Line;
        if (ep.Admin is not null)
        {
            if (ep.Admin.Hidden) return null;
            return BuildItem(id, "endpoint", ep.Name, ep.Method, ep.FnParams, ep.Auth, ep.Permissions, ep.Admin, ep, primary, ep.DocSummary, source, "attribute");
        }
        if (!_cfg.IncludeAll && !(_cfg.AutoDiscover && MatchesConvention(ep.Name, ep.Pattern, ep.Auth))) return null;
        return BuildItem(id, "endpoint", ep.Name, ep.Method, ep.FnParams, ep.Auth, ep.Permissions, InferMeta(ep.Name, ep.Method, ep, primary), ep, primary, ep.DocSummary, source, _cfg.IncludeAll ? "all" : "convention");
    }

    private Dictionary<string, object?>? InspectRpc(ServerRegistry.Entry rpc)
    {
        string id = "rpc:" + rpc.Name;
        string source = _project.DisplayPath(rpc.File) + ":" + rpc.Line;
        if (rpc.Admin is not null)
        {
            if (rpc.Admin.Hidden) return null;
            return BuildItem(id, "rpc", rpc.Name, rpc.Method, rpc.Params, rpc.Auth, rpc.Permissions, rpc.Admin, null, null, rpc.DocSummary, source, "attribute");
        }
        if (!_cfg.IncludeAll && !(_cfg.AutoDiscover && MatchesConvention(rpc.Name, null, rpc.Auth))) return null;
        return BuildItem(id, "rpc", rpc.Name, rpc.Method, rpc.Params, rpc.Auth, rpc.Permissions, InferMeta(rpc.Name, rpc.Method, null, "POST"), null, null, rpc.DocSummary, source, _cfg.IncludeAll ? "all" : "convention");
    }

    private static bool MatchesConvention(string? fnName, string? path, Analyzer.AuthAnn? auth)
    {
        if (!string.IsNullOrEmpty(path))
        {
            string p = path.ToLowerInvariant();
            if (p == "/admin" || p.StartsWith("/admin/", StringComparison.Ordinal) || p == "/api/admin"
                || p.StartsWith("/api/admin/", StringComparison.Ordinal) || p.Contains("/admin/", StringComparison.Ordinal))
                return true;
        }
        if (!string.IsNullOrEmpty(fnName))
        {
            string low = fnName.ToLowerInvariant();
            if (low.StartsWith("admin_", StringComparison.Ordinal)
                || (fnName.StartsWith("admin", StringComparison.Ordinal) && fnName.Length > 5 && char.IsUpper(fnName[5])))
                return true;
        }
        return auth?.Ability is not null && auth.Ability.Contains("admin", StringComparison.OrdinalIgnoreCase);
    }

    private static AdminMeta InferMeta(string fnName, MethodInfo method, LynProject.EndpointRoute? ep, string httpMethod)
    {
        string group = "General";
        if (ep?.Pattern is not null)
        {
            var segs = ep.Pattern.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Where(s => !s.StartsWith('{') && !s.StartsWith(':')).ToList();
            while (segs.Count > 0 && (segs[0].Equals("api", StringComparison.OrdinalIgnoreCase) || segs[0].Equals("admin", StringComparison.OrdinalIgnoreCase)))
                segs.RemoveAt(0);
            if (segs.Count > 0) group = Humanize(segs[0]);
        }

        string low = fnName.ToLowerInvariant();
        string m = httpMethod.ToUpperInvariant();
        var pTypes = method.GetParameters().Select(p => p.ParameterType).ToArray();
        bool hasUpload = pTypes.Any(t => t == typeof(UploadedFile));
        bool hasParams = pTypes.Any(t => t != typeof(LynRequest));
        string pathLow = (ep?.Pattern ?? "").ToLowerInvariant();

        string type;
        if ((hasUpload && Regex.IsMatch(low + " " + pathLow, "(import|csv|bulk)")) || Regex.IsMatch(low, "^(import_|csv_import|bulk_import|import[a-z])"))
            type = AdminType.Import;
        else if (Regex.IsMatch(low, "(stats|metrics|kpi|summary|overview|counts)")) type = AdminType.Stats;
        else if (Regex.IsMatch(low, "(audit|log|logs|activity|activities|events|feed|history)")) type = AdminType.Log;
        else if (Regex.IsMatch(low, "(chart|breakdown|series|trend|distribution)")) type = AdminType.Chart;
        else if (Regex.IsMatch(low, "(health|status|info|config|detail|inspect|get_|show_)")) type = AdminType.Detail;
        else if (m == "GET" || Regex.IsMatch(low, "^(list_|all_|search_|find_|browse_|fetch_)")) type = AdminType.Table;
        else if (m == "DELETE" || Regex.IsMatch(low, "^(delete_|remove_|purge_|prune_|clear_|reset_|flush_|run_|trigger_|dispatch_|revoke_|suspend_|ban_)")) type = AdminType.Action;
        else type = hasParams ? AdminType.Form : AdminType.Action;

        bool danger = m == "DELETE" || Regex.IsMatch(low, "(delete|remove|purge|prune|flush|revoke|reset|drop|destroy|ban|suspend)");
        string title = Humanize(fnName);
        return new AdminMeta
        {
            Group = group, Type = type, Title = title, Danger = danger,
            Confirm = danger ? $"Are you sure you want to run {title}?" : null
        };
    }

    private static Dictionary<string, object?> BuildItem(
        string id, string kind, string fn, MethodInfo method, List<Analyzer.Param> declared,
        Analyzer.AuthAnn? auth, List<Analyzer.PermissionAnn> perms, AdminMeta admin,
        LynProject.EndpointRoute? ep, string? primaryMethod, string docSummary, string source, string discovery)
    {
        string title = !string.IsNullOrWhiteSpace(admin.Title) ? admin.Title.Trim() : Humanize(fn);
        string desc = !string.IsNullOrEmpty(admin.Description) ? admin.Description : docSummary;
        var placeholders = ep?.ParamNames ?? new List<string>();
        var parameters = ExtractMethodParams(method, declared, admin.Fields, placeholders, ep, primaryMethod);

        bool hasUpload = parameters.Any(p => Equals(p["input"], "file"));
        bool hasRequired = parameters.Any(p => Equals(p["required"], true) && (p["default"] is null || Equals(p["default"], "")));
        bool autoLoad = admin.AutoLoad ?? (AdminMeta.DefaultAutoLoad(admin.Type) && !hasRequired);

        string? authAbility = admin.Ability;
        if (string.IsNullOrEmpty(authAbility) && !string.IsNullOrEmpty(auth?.Ability)) authAbility = auth.Ability;
        if (string.IsNullOrEmpty(authAbility))
        {
            var firstPerm = perms.FirstOrDefault(p => p.Enforce);
            if (firstPerm is not null) authAbility = firstPerm.Key;
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = id, ["kind"] = kind, ["group"] = admin.Group, ["groupSlug"] = Slugify(admin.Group),
            ["groupOrder"] = admin.GroupOrder, ["type"] = admin.Type, ["title"] = title, ["description"] = desc,
            ["icon"] = admin.Icon, ["order"] = admin.Order, ["ability"] = authAbility,
            ["method"] = ep is not null ? primaryMethod : "POST", ["path"] = ep?.Pattern, ["fn"] = fn,
            ["placeholders"] = placeholders, ["hasUpload"] = hasUpload, ["params"] = parameters,
            ["columns"] = new List<string>(admin.Columns), ["source"] = source, ["confirm"] = admin.Confirm,
            ["danger"] = admin.Danger, ["autoLoad"] = autoLoad,
            ["submitLabel"] = !string.IsNullOrWhiteSpace(admin.SubmitLabel) ? admin.SubmitLabel.Trim() : DefaultSubmitLabel(admin.Type),
            ["discovery"] = discovery
        };
    }

    private static Dictionary<string, object?> BuildRegisteredItem(AdminRegistry.RegisteredItem reg)
    {
        var admin = reg.Meta;
        string title = !string.IsNullOrWhiteSpace(admin.Title) ? admin.Title.Trim() : Humanize(reg.Id);
        var parameters = reg.Params.Select(p =>
        {
            string tk = ClassifyType(null, p.CsType);
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = p.Name, ["label"] = Humanize(p.Name), ["csType"] = p.CsType, ["typeKind"] = tk,
                ["input"] = p.CsType == "UploadedFile" ? "file" : InferInputType(p.Name, tk),
                ["source"] = "arg", ["required"] = p.Required, ["nullable"] = p.Nullable,
                ["default"] = p.DefaultValue, ["placeholder"] = "", ["help"] = "",
                ["options"] = new List<object?>(), ["min"] = null, ["max"] = null,
                ["step"] = tk == "int" ? "1" : (tk == "float" ? "any" : null), ["rows"] = 3
            };
        }).ToList();

        bool hasUpload = parameters.Any(p => Equals(p["input"], "file"));
        bool hasRequired = parameters.Any(p => Equals(p["required"], true) && (p["default"] is null || Equals(p["default"], "")));
        bool autoLoad = admin.AutoLoad ?? (AdminMeta.DefaultAutoLoad(admin.Type) && !hasRequired);

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = "registered:" + reg.Id, ["kind"] = "admin_rpc", ["group"] = admin.Group, ["groupSlug"] = Slugify(admin.Group),
            ["groupOrder"] = admin.GroupOrder, ["type"] = admin.Type, ["title"] = title, ["description"] = admin.Description,
            ["icon"] = admin.Icon, ["order"] = admin.Order, ["ability"] = admin.Ability,
            ["method"] = "POST", ["path"] = null, ["fn"] = reg.Id, ["placeholders"] = new List<string>(),
            ["hasUpload"] = hasUpload, ["params"] = parameters, ["columns"] = new List<string>(admin.Columns),
            ["source"] = reg.Source, ["confirm"] = admin.Confirm, ["danger"] = admin.Danger,
            ["autoLoad"] = autoLoad, ["submitLabel"] = !string.IsNullOrWhiteSpace(admin.SubmitLabel) ? admin.SubmitLabel.Trim() : DefaultSubmitLabel(admin.Type),
            ["discovery"] = "registered"
        };
    }

    private static List<Dictionary<string, object?>> ExtractMethodParams(
        MethodInfo method, List<Analyzer.Param> declared, Dictionary<string, Dictionary<string, object?>> overrides,
        List<string> placeholders, LynProject.EndpointRoute? ep, string? primaryMethod)
    {
        var outList = new List<Dictionary<string, object?>>();
        var pathSet = new HashSet<string>(placeholders, StringComparer.Ordinal);
        bool takesBody = ep is not null && primaryMethod is "POST" or "PUT" or "PATCH";
        var pInfos = method.GetParameters();

        for (int i = 0; i < pInfos.Length; i++)
        {
            var pi = pInfos[i];
            var dec = i < declared.Count ? declared[i] : null;
            string name = dec?.Name ?? pi.Name ?? $"arg{i}";
            if (pi.ParameterType == typeof(LynRequest) || name is "req" or "request") continue;

            bool isUpload = pi.ParameterType == typeof(UploadedFile);
            string csType = dec?.Type ?? pi.ParameterType.Name;
            string typeKind = ClassifyType(pi.ParameterType, csType);
            bool hasDefault = dec?.DefaultExpr is not null || pi.HasDefaultValue;
            object? defVal = dec?.DefaultExpr is not null ? ServerRegistry.ParseDefaultLiteral(dec.DefaultExpr) : (pi.HasDefaultValue ? pi.DefaultValue : null);
            bool nullable = !pi.ParameterType.IsValueType || Nullable.GetUnderlyingType(pi.ParameterType) is not null;

            overrides.TryGetValue(name, out var ov);
            ov ??= new Dictionary<string, object?>();
            string input = ov.GetValueOrDefault("type") is string ot && ot.Length > 0
                ? ot.Trim().ToLowerInvariant()
                : (isUpload ? "file" : InferInputType(name, typeKind));
            var options = ov.GetValueOrDefault("options") as List<Dictionary<string, object?>> ?? new List<Dictionary<string, object?>>();
            if (options.Count > 0 && !(ov.GetValueOrDefault("type") is string ot2 && ot2.Length > 0)) input = "select";

            string source = "arg";
            if (ep is not null)
                source = pathSet.Contains(name) ? "path" : (isUpload ? "file" : (takesBody ? "body" : "query"));

            bool required = ov.TryGetValue("required", out var reqObj) && reqObj is bool rb ? rb : (pathSet.Contains(name) || !hasDefault);
            outList.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = name, ["label"] = ov.GetValueOrDefault("label") is string ol && ol.Length > 0 ? ol : Humanize(name),
                ["csType"] = csType, ["typeKind"] = typeKind, ["input"] = input, ["source"] = source,
                ["required"] = required, ["nullable"] = nullable,
                ["default"] = ov.ContainsKey("default") ? ov["default"] : defVal,
                ["placeholder"] = ov.GetValueOrDefault("placeholder")?.ToString() ?? "",
                ["help"] = ov.GetValueOrDefault("help")?.ToString() ?? "",
                ["options"] = options, ["min"] = ov.GetValueOrDefault("min"), ["max"] = ov.GetValueOrDefault("max"),
                ["step"] = ov.ContainsKey("step") ? ov["step"] : (typeKind == "int" ? "1" : (typeKind == "float" ? "any" : null)),
                ["rows"] = ov.TryGetValue("rows", out var rv) && rv is not null ? Convert.ToInt32(rv) : 3
            });
        }
        return outList;
    }

    // --- API Handlers ---

    private LynResponse HandleApi(string action, LynRequest req, Dictionary<string, object?>? activeUser, object? rawUser, bool isAdminSession)
    {
        try
        {
            if (action == "rbac" || action.StartsWith("rbac/", StringComparison.Ordinal))
            {
                var refused = RbacError(action, req, rawUser, isAdminSession);
                if (refused is not null) return refused;
            }
            return action switch
            {
                "schema" => ApiSchema(req, activeUser, rawUser),
                "invoke" => ApiInvoke(req, rawUser),
                "rbac" => ApiRbacState(req),
                "rbac/permissions" => ApiRbacPermissions(req),
                "rbac/roles" => ApiRbacRoles(req),
                "rbac/groups" => ApiRbacGroups(req),
                "rbac/inspect" => ApiRbacInspect(req),
                _ => LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Unknown admin API endpoint" }, 404)
            };
        }
        catch (ArgumentException ae)
        {
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = ae.Message }, 422);
        }
        catch (Exception ex)
        {
            string msg = ShowErrorDetails() ? ex.Message : "Internal Server Error";
            if (!ShowErrorDetails()) Console.Error.WriteLine("[lyn] admin error: " + LynResponse.LogBlock(ex.ToString()));
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = msg }, 500);
        }
    }

    private LynResponse ApiSchema(LynRequest req, Dictionary<string, object?>? activeUser, object? rawUser)
    {
        if (req.Method != "GET")
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Method Not Allowed" }, 405, new Dictionary<string, string> { ["Allow"] = "GET" });

        bool filter = _cfg.Ability is not null || _cfg.Guard is not null || rawUser is not null;
        var (groups, items, _) = DiscoverInternal(filter, rawUser);

        var byType = new Dictionary<string, int>(StringComparer.Ordinal);
        int eps = 0, rpcs = 0, adminRpcs = 0;
        foreach (var it in items)
        {
            string t = Str(it["type"]);
            byType[t] = byType.GetValueOrDefault(t) + 1;
            string k = Str(it["kind"]);
            if (k == "endpoint") eps++; else if (k == "rpc") rpcs++; else adminRpcs++;
        }

        return LynResponse.Json(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["ok"] = true, ["title"] = _cfg.Title, ["prefix"] = _cfg.Prefix,
            ["framework"] = "lyn-cs", ["dotnetVersion"] = Environment.Version.ToString(),
            ["rpcPath"] = _cfg.RpcPath, ["studioUrl"] = _cfg.StudioUrl?.Invoke(),
            ["mode"] = HasExplicitAuth() ? "guarded" : "dev-loopback",
            ["loggedIn"] = activeUser is not null, ["loginAvailable"] = HasAuthBackend(),
            ["user"] = activeUser,
            ["rbacSummary"] = new Dictionary<string, object?>
            {
                ["permissions"] = Permissions.DiscoverInProject(_project).Count,
                ["roles"] = Permissions.ListRoles().Count,
                ["groups"] = Permissions.ListUserGroups().Count
            },
            ["counts"] = new Dictionary<string, object?>
            {
                ["total"] = items.Count, ["groups"] = groups.Count,
                ["endpoints"] = eps, ["rpcs"] = rpcs, ["adminRpcs"] = adminRpcs, ["byType"] = byType
            },
            ["groups"] = groups, ["items"] = items
        });
    }

    private LynResponse ApiInvoke(LynRequest req, object? rawUser)
    {
        if (req.Method != "POST")
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Method Not Allowed" }, 405, new Dictionary<string, string> { ["Allow"] = "POST" });

        string id;
        Dictionary<string, object?> args;
        if ((req.Header("content-type") ?? "").Contains("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            id = req.Form().GetValueOrDefault("id")?.Trim() ?? "";
            args = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var kv in req.Form()) if (kv.Key != "id") args[kv.Key] = kv.Value;
            foreach (var kv in req.Files) args[kv.Key] = kv.Value;
        }
        else
        {
            var payload = req.JsonMap();
            id = payload.GetValueOrDefault("id")?.ToString()?.Trim() ?? "";
            args = payload.GetValueOrDefault("args") as Dictionary<string, object?> ?? new Dictionary<string, object?>(StringComparer.Ordinal);
        }

        if (id.Length == 0)
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Specify an admin item id" }, 400);

        var (_, _, handlers) = DiscoverInternal(false, rawUser);
        if (!handlers.TryGetValue(id, out var target))
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = $"Unknown admin action '{id}'" }, 404);
        if (!CanUserAccessItem(target.Meta, rawUser))
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Forbidden" }, 403);

        var sw = Stopwatch.StartNew();
        var ctx = new ComponentContext(new ContextStore(), _project.LiveHub, rawUser);
        try
        {
            object? result = ComponentContext.WithContext(ctx, () =>
            {
                if (target.Registered is not null) return target.Registered.Handler(new Dictionary<string, object?>(args), req);
                if (target.AdminFn is not null)
                {
                    ServerRegistry.CheckGlobalGuard(target.AdminFn.Name, rawUser);
                    return _project.ServerRegistry.InvokeNamed(target.AdminFn.Name, target.AdminFn.Instance, target.AdminFn.Method, target.AdminFn.Params, target.AdminFn.Auth, target.AdminFn.Permissions, target.AdminFn.RateLimit, args, rawUser, req.ClientIp, req, target.AdminFn.Middlewares);
                }
                if (target.Rpc is not null)
                {
                    ServerRegistry.CheckGlobalGuard(target.Rpc.Name, rawUser);
                    return _project.ServerRegistry.InvokeNamed(target.Rpc.Name, target.Rpc.Target, target.Rpc.Method, target.Rpc.Params, target.Rpc.Auth, target.Rpc.Permissions, target.Rpc.RateLimit, args, rawUser, req.ClientIp, req, target.Rpc.Middlewares);
                }
                if (target.Endpoint is not null)
                    return _project.ServerRegistry.InvokeNamed(target.Endpoint.Name, target.Endpoint.Instance, target.Endpoint.Method, target.Endpoint.FnParams, target.Endpoint.Auth, target.Endpoint.Permissions, target.Endpoint.RateLimit, args, rawUser, req.ClientIp, req, target.Endpoint.Middlewares);
                throw new LynErrors.HttpError("No handler bound for " + id, 500);
            });
            sw.Stop();
            double ms = Math.Round(sw.Elapsed.TotalMilliseconds, 2);

            if (result is LynResponse lr)
            {
                object? bodyVal = lr.Body();
                try { string s = lr.Body().Trim(); if (s.StartsWith('{') || s.StartsWith('[')) bodyVal = LynJson.Parse(s); } catch { /* raw */ }
                return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = lr.Status < 400, ["status"] = lr.Status, ["result"] = bodyVal, ["durationMs"] = ms }, lr.Status >= 400 ? lr.Status : 200);
            }
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["status"] = 200, ["result"] = result, ["durationMs"] = ms });
        }
        catch (LynErrors.ValidationError ve)
        {
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["status"] = 422, ["error"] = ve.Message, ["errors"] = ve.Errors, ["durationMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 2) }, 422);
        }
        catch (LynErrors.HttpError he)
        {
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["status"] = he.Status, ["error"] = he.Message, ["durationMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 2) }, he.Status);
        }
        catch (Exception ex)
        {
            string msg = ShowErrorDetails() ? ex.Message : "Internal Server Error";
            if (!ShowErrorDetails()) Console.Error.WriteLine("[lyn] admin error: " + LynResponse.LogBlock(ex.ToString()));
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["status"] = 500, ["error"] = msg, ["durationMs"] = Math.Round(sw.Elapsed.TotalMilliseconds, 2) }, 500);
        }
    }

    private LynResponse ApiRbacState(LynRequest req)
    {
        if (req.Method != "GET")
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Method Not Allowed" }, 405, new Dictionary<string, string> { ["Allow"] = "GET" });
        bool hasDb = LynDb.HasConnection();
        if (hasDb && !Permissions.HasTables()) try { Permissions.EnsureTables(); } catch { /* ignore */ }
        return LynResponse.Json(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["ok"] = true, ["dbAvailable"] = true, ["storageMode"] = hasDb ? "database" : "memory",
            ["permissions"] = Permissions.DiscoverInProject(_project),
            ["roles"] = Permissions.ListRoles(),
            ["groups"] = Permissions.ListUserGroups(),
            ["users"] = RbacUsers()
        });
    }

    private LynResponse ApiRbacPermissions(LynRequest req)
    {
        if (req.Method == "POST")
        {
            var body = req.JsonMap();
            if (body.Count == 0) return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "JSON payload required" }, 400);
            var saved = Permissions.SaveCustomPermission(Str(body.GetValueOrDefault("key")), Str(body.GetValueOrDefault("label")), Str(body.GetValueOrDefault("category")), Str(body.GetValueOrDefault("description")));
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["permission"] = saved });
        }
        if (req.Method == "DELETE")
        {
            var body = req.JsonMap();
            string key = body.Count > 0 ? Str(body.GetValueOrDefault("key")) : (req.Query("key") ?? "");
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["deleted"] = Permissions.DeleteCustomPermission(key) });
        }
        return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Method Not Allowed" }, 405);
    }

    private LynResponse ApiRbacRoles(LynRequest req)
    {
        if (req.Method == "POST")
        {
            var body = req.JsonMap();
            if (body.Count == 0) return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "JSON payload required" }, 400);
            int id = ToInt(body.GetValueOrDefault("id"), 0);
            string name = Str(body.GetValueOrDefault("name"));
            string? slug = body.GetValueOrDefault("slug") as string;
            string desc = Str(body.GetValueOrDefault("description"));
            var perms = ToStringList(body.GetValueOrDefault("permissions"));
            var role = id > 0 ? Permissions.UpdateRole(id, name, desc, perms, slug) : Permissions.CreateRole(name, slug, desc, perms);
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["role"] = role });
        }
        if (req.Method == "DELETE")
        {
            var body = req.JsonMap();
            int id = body.Count > 0 ? ToInt(body.GetValueOrDefault("id"), 0) : ToInt(req.Query("id"), 0);
            if (id <= 0) return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Role id is required" }, 400);
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["deleted"] = Permissions.DeleteRole(id) });
        }
        return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Method Not Allowed" }, 405);
    }

    private LynResponse ApiRbacGroups(LynRequest req)
    {
        if (req.Method == "POST")
        {
            var body = req.JsonMap();
            if (body.Count == 0) return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "JSON payload required" }, 400);
            int id = ToInt(body.GetValueOrDefault("id"), 0);
            string name = Str(body.GetValueOrDefault("name"));
            string? slug = body.GetValueOrDefault("slug") as string;
            string desc = Str(body.GetValueOrDefault("description"));
            var roleIds = ToIntList(body.GetValueOrDefault("roleIds"));
            var memberIds = ToStringList(body.GetValueOrDefault("memberIds"));
            var group = id > 0 ? Permissions.UpdateUserGroup(id, name, desc, roleIds, memberIds, slug) : Permissions.CreateUserGroup(name, slug, desc, roleIds, memberIds);
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["group"] = group });
        }
        if (req.Method == "DELETE")
        {
            var body = req.JsonMap();
            int id = body.Count > 0 ? ToInt(body.GetValueOrDefault("id"), 0) : ToInt(req.Query("id"), 0);
            if (id <= 0) return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "User group id is required" }, 400);
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["deleted"] = Permissions.DeleteUserGroup(id) });
        }
        return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Method Not Allowed" }, 405);
    }

    private LynResponse ApiRbacInspect(LynRequest req)
    {
        if (req.Method != "GET")
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Method Not Allowed" }, 405);
        string userId = (req.Query("userId") ?? "").Trim();
        if (userId.Length == 0)
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Specify userId" }, 400);
        var info = Permissions.InspectUser(userId);
        string checkKey = (req.Query("check") ?? "").Trim();
        if (checkKey.Length > 0)
        {
            info["check"] = new Dictionary<string, object?>
            {
                ["key"] = checkKey,
                ["allowed"] = Permissions.Allowed(checkKey, info["user"])
            };
        }
        info["ok"] = true;
        return LynResponse.Json(info);
    }

    // --- Auth: Login, Localhost Dev Quick Login, Logout, Access Control ---

    private LynResponse ApiLogin(LynRequest req)
    {
        if (req.Method != "POST")
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Method Not Allowed" }, 405);

        if (IsLoginRateLimited(req.ClientIp))
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Too many login attempts; please wait a minute" }, 429);

        var body = req.JsonMap();
        string identifier = (Str(body.GetValueOrDefault("email")) is { Length: > 0 } em ? em : Str(body.GetValueOrDefault("identifier"))).Trim();
        string password = Str(body.GetValueOrDefault("password"));
        if (password.Length == 0)
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Password is required" }, 422);

        // Env mode has one account, whatever name was typed
        string accountKey = AccountKey(_cfg.Authenticate is null && HasEnvCredentials() ? "\0env" : identifier);
        string knownKey = accountKey + "@" + TrustedProxies.RateKey(req.ClientIp);
        if (!ReserveAccountAttempt(accountKey) && !KnownSignIns.ContainsKey(knownKey))
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Too many failed sign-ins for this account; please try again later" }, 429);

        Dictionary<string, object?>? user = null;
        Dictionary<string, object?>? claims = null;
        if (_cfg.Authenticate is not null)
        {
            object? res = _cfg.Authenticate(identifier, password, req);
            if (res is bool b && b) user = new Dictionary<string, object?> { ["id"] = identifier, ["email"] = identifier, ["name"] = identifier, ["role"] = "admin" };
            else if (res is not null && res is not bool) user = NormalizeUser(res);
        }
        else if (HasEnvCredentials())
        {
            string expectedUser = LynEnv.Get("LYN_ADMIN_USER") ?? "admin";
            string? pwHash = LynEnv.Get("LYN_ADMIN_PASSWORD_HASH");
            string? pwPlain = LynEnv.Get("LYN_ADMIN_PASSWORD");
            bool pwOk = !string.IsNullOrEmpty(pwHash)
                ? LynAuth.VerifyPassword(password, pwHash)
                : (!string.IsNullOrEmpty(pwPlain) && LynAuth.SecureCompare(password, pwPlain));
            bool userOk = string.IsNullOrEmpty(identifier) || identifier.Equals(expectedUser, StringComparison.OrdinalIgnoreCase);
            if (pwOk && userOk)
                user = new Dictionary<string, object?> { ["id"] = "env-admin", ["email"] = expectedUser, ["name"] = expectedUser, ["role"] = "admin" };
        }
        else
        {
            // For an unknown account LynAuth.Attempt runs a dummy check at the default cost
            var found = LynAuth.Attempt(identifier, password);
            if (found is not null)
            {
                user = NormalizeUser(found);
                string id = Str(found.GetValueOrDefault(LynAuth.IdColumn));
                var stored = id.Length == 0 ? null : LynAuth.StoredAccount(id);
                if (stored is not null)
                    claims = new Dictionary<string, object?> { ["id"] = id, [AccountClaim] = LynAuth.PasswordFingerprint(stored) };
            }
        }

        if (user is null)
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Invalid credentials" }, 401);
        AccountFailures.TryRemove(accountKey, out _);
        Cache.SharedCounters.Clear("admin-account:" + accountKey, (int)(AccountFailureWindowMs / 1000));
        if (KnownSignIns.Count > MaxTrackedLoginIps) KnownSignIns.Clear();
        KnownSignIns[knownKey] = true;

        // Any account of the app can sign in here, so it must be an admin: by the configured ability or by its role
        bool isAdmin = !string.IsNullOrEmpty(_cfg.Ability)
            ? LynAuth.Can(_cfg.Ability, user)
            : _cfg.Guard is not null || _cfg.Authenticate is not null || HasEnvCredentials() || IsFullAdmin(user) || LynAuth.Can("admin", user);
        if (!isAdmin)
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Forbidden" }, 403);

        string token = SessionToken(claims ?? user, MadeByPassword);
        return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["user"] = user })
            .WithCookie(SessionCookie, token, (int)SessionTtlSeconds, "/", httpOnly: true, secure: LynResponse.SecureCookieFor(req), sameSite: "Lax");
    }

    private LynResponse ApiDevLogin(LynRequest req)
    {
        if (req.Method != "POST")
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Method Not Allowed" }, 405);
        if (!QuickSignInAllowed(req))
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Localhost quick sign-in is disabled outside local development, and when an admin password, guard, ability or authenticator is set" + LocalVisitor.Reason(req) }, 403);

        var body = req.JsonMap();
        string userId = Str(body.GetValueOrDefault("id") ?? body.GetValueOrDefault("userId")).Trim();
        var admins = DevAdminAccounts();
        var chosen = admins.FirstOrDefault(u => Str(u.GetValueOrDefault("id")) == userId);
        if (chosen is null && string.IsNullOrEmpty(userId))
            chosen = admins.FirstOrDefault() ?? new Dictionary<string, object?> { ["id"] = "dev-admin", ["name"] = "Local Dev Admin", ["email"] = "admin@localhost", ["role"] = "admin" };
        if (chosen is null)
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Admin account not found" }, 404);

        string token = SessionToken(chosen, MadeByQuickSignIn);
        return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true, ["user"] = chosen })
            .WithCookie(SessionCookie, token, (int)SessionTtlSeconds, "/", httpOnly: true, secure: LynResponse.SecureCookieFor(req), sameSite: "Lax");
    }

    private LynResponse ApiLogout(LynRequest req)
    {
        // Ends the session on the server too: a copy of the cookie kept elsewhere no longer signs in
        LynAuth.RevokeToken(req.Cookie(SessionCookie));
        return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = true })
            .WithCookie(SessionCookie, "", 0, "/", httpOnly: true, secure: LynResponse.SecureCookieFor(req), sameSite: "Lax");
    }

    private bool ShowErrorDetails() => _project.Config.Dev && !LynConfig.IsProductionEnv();

    private bool IsLoginRateLimited(string ip)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (LoginAttempts.Count > MaxTrackedLoginIps) PruneAttempts(LoginAttempts, now, LoginRateWindowMs);
        var q = LoginAttempts.GetOrAdd(TrustedProxies.RateKey(ip), _ => new Queue<long>());
        lock (q)
        {
            while (q.Count > 0 && now - q.Peek() >= LoginRateWindowMs) q.Dequeue();
            if (q.Count >= LoginRateMax) return true;
            q.Enqueue(now);
        }
        return Cache.SharedCounters.Over("admin-ip:" + TrustedProxies.RateKey(ip), LoginRateMax, (int)(LoginRateWindowMs / 1000));
    }

    private const int MaxTrackedLoginIps = 10_000;

    // Drops entries with no attempt left in the window, so the map can't grow without bound
    private static void PruneAttempts(ConcurrentDictionary<string, Queue<long>> map, long now, long windowMs)
    {
        foreach (var kv in map)
        {
            lock (kv.Value)
            {
                while (kv.Value.Count > 0 && now - kv.Value.Peek() >= windowMs) kv.Value.Dequeue();
                if (kv.Value.Count == 0) map.TryRemove(kv.Key, out _);
            }
        }
    }

    // A fixed-size key: the typed name may be long, and shouldn't stay in memory
    private static string AccountKey(string identifier) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(identifier.Trim().ToLowerInvariant())));

    // Counted before the password is checked (and forgotten when it is right), so parallel guesses can't all pass the
    // limit at once. False when the account has had too many.
    private static bool ReserveAccountAttempt(string key)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (AccountFailures.Count > MaxTrackedLoginIps) PruneAttempts(AccountFailures, now, AccountFailureWindowMs);
        var q = AccountFailures.GetOrAdd(key, _ => new Queue<long>());
        lock (q)
        {
            while (q.Count > 0 && now - q.Peek() >= AccountFailureWindowMs) q.Dequeue();
            if (q.Count >= AccountFailureMax) return false;
            q.Enqueue(now);
        }
        return !Cache.SharedCounters.Over("admin-account:" + key, AccountFailureMax, (int)(AccountFailureWindowMs / 1000));
    }

    // --- Who may manage roles, groups and memberships ---

    private static string RoleOf(object? user) => user is null ? "" : Str(Permissions.ExtractField(user, "role")).Trim();

    private static bool IsFullAdmin(object user) =>
        AdminRoles.Contains(RoleOf(user)) || Permissions.EffectivePermissions(user).Contains("*");

    /// <summary>
    /// Getting into the console isn't enough for the RBAC screens: whoever writes roles can give themselves every
    /// permission. Full admins may do anything. Someone with the "admin.rbac" ability may manage roles and groups made
    /// of permissions they have themselves, and no system role.
    /// </summary>
    private LynResponse? RbacError(string action, LynRequest req, object? rawUser, bool isAdminSession)
    {
        bool namedAccess = _cfg.Guard is not null || !string.IsNullOrEmpty(_cfg.Ability);
        // Nobody signed in: local development, or the app's own Guard let the request in
        if (rawUser is null || IsFullAdmin(rawUser)) return null;
        // Local development without any configured access rule
        if (!HasExplicitAuth() && IsLocalDevRequest(req)) return null;
        // Authenticate or LYN_ADMIN_PASSWORD, and no role that says less than "admin"
        if (isAdminSession && !namedAccess && RoleOf(rawUser).Length == 0) return null;

        LynResponse Refuse(string why) => LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = why }, 403);
        if (!LynAuth.Can(RbacAbility, rawUser))
            return Refuse($"Managing roles and groups needs an admin role or the '{RbacAbility}' permission");
        if (req.Method is "GET" or "HEAD" || action is not ("rbac/roles" or "rbac/groups")) return null;

        var own = Permissions.EffectivePermissions(rawUser);
        bool Covered(IEnumerable<string> keys) => keys.All(k => own.Any(grant => Permissions.Matches(grant, k)));
        var roles = Permissions.ListRoles().ToDictionary(r => Convert.ToInt32(r["id"]));
        bool RoleCovered(int id) =>
            roles.TryGetValue(id, out var r) && !Equals(r["isSystem"], true) && Covered((List<string>)r["permissions"]!);

        var body = req.JsonMap();
        int target = body.Count > 0 ? ToInt(body.GetValueOrDefault("id"), 0) : ToInt(req.Query("id"), 0);
        if (action == "rbac/roles")
        {
            if (target > 0 && !RoleCovered(target)) return Refuse("This role has permissions you don't have");
            if (!Covered(ToStringList(body.GetValueOrDefault("permissions")))) return Refuse("You can only grant permissions you have yourself");
            return null;
        }
        if (target > 0)
        {
            var group = Permissions.ListUserGroups().FirstOrDefault(g => Convert.ToInt32(g["id"]) == target);
            if (group is null || !((List<int>)group["roleIds"]!).All(RoleCovered)) return Refuse("This group has a role with permissions you don't have");
        }
        return ToIntList(body.GetValueOrDefault("roleIds")).All(RoleCovered) ? null : Refuse("You can only assign roles made of permissions you have yourself");
    }

    private bool HasExplicitAuth() =>
        _cfg.Guard is not null || !string.IsNullOrEmpty(_cfg.Ability) || _cfg.Authenticate is not null || HasEnvCredentials();

    private bool HasAuthBackend() =>
        _cfg.Authenticate is not null || HasEnvCredentials() || LynAuth.ImpersonatableAccounts(1).Count > 0;

    private bool IsLocalDevRequest(LynRequest req)
    {
        if (LynConfig.IsProductionEnv() || !_project.Config.Dev || !LocalVisitor.IsLocal(req)) return false;
        return LynApp.IsLocalHostHeader(req.Header("host"), _project.Config.StudioHosts);
    }

    /// <summary>
    /// Signing in without a password: only while nothing else says who may come in, and only at localhost or a loopback
    /// address. A name in studio_hosts or LYN_ADMIN_HOSTS doesn't do: a tunnel's name is one.
    /// </summary>
    private bool QuickSignInAllowed(LynRequest req) =>
        !HasExplicitAuth() && IsLocalDevRequest(req) && LocalVisitor.IsLocalHost(req.Header("host"));

    private List<Dictionary<string, object?>> DevAdminAccounts() =>
        RbacUsers().Where(u => AdminRoles.Contains(Str(u.GetValueOrDefault("role")))).ToList();

    private List<Dictionary<string, object?>> RbacUsers()
    {
        var accs = LynAuth.ImpersonatableAccounts(200);
        return accs.Select(row =>
        {
            string id = Str(row.GetValueOrDefault(LynAuth.IdColumn) ?? row.GetValueOrDefault("id"));
            string email = Str(row.GetValueOrDefault("email"));
            string name = Str(row.GetValueOrDefault("name"));
            if (name.Length == 0) name = email.Length > 0 ? email : "#" + id;
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = id, ["name"] = name, ["email"] = email, ["role"] = Str(row.GetValueOrDefault("role"))
            };
        }).ToList();
    }

    private bool CanUserAccessItem(Dictionary<string, object?> item, object? activeUser)
    {
        string ability = Str(item.GetValueOrDefault("ability")).Trim();
        if (ability.Length == 0) return true;
        if (_cfg.Ability is not null || _cfg.Guard is not null || activeUser is not null)
            return LynAuth.Can(ability, activeUser);
        return _cfg.AllowLoopbackDev;
    }

    private LynResponse? AccessError(LynRequest req, bool isApi, bool isAdminSession, object? activeUser)
    {
        if (_cfg.Guard is not null)
        {
            if (!_cfg.Guard(req))
            {
                return isApi
                    ? LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Forbidden" }, 403)
                    : LynResponse.Html(RenderForbiddenHtml("Your request was rejected by the configured admin guard."), 403);
            }
            return null;
        }

        // (a password that is set is asked for, also by the console every app has in development)
        bool mustLogin = _cfg.RequireLogin ?? (HasEnvCredentials() || (HasExplicitAuth() && !_cfg.AllowLoopbackDev));
        // Being signed in to the app doesn't make someone an admin: without an Ability that says who is, it takes the
        // console's own session (Authenticate, LYN_ADMIN_PASSWORD, an admin account) or local development
        bool admitted = string.IsNullOrEmpty(_cfg.Ability) ? isAdminSession : activeUser is not null;
        if (!admitted)
        {
            if (!mustLogin && _cfg.AllowLoopbackDev && IsLocalDevRequest(req)) return null;
            if (isApi) return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Authentication required" }, 401);
            if (_cfg.BuiltInLogin) return LynResponse.Redirect(_cfg.Prefix + "/login", 302);
            return LynResponse.Html(RenderForbiddenHtml("Sign in to access the admin console."), 401);
        }

        if (!string.IsNullOrEmpty(_cfg.Ability) && !LynAuth.Can(_cfg.Ability, activeUser))
        {
            return isApi
                ? LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Forbidden" }, 403)
                : LynResponse.Html(RenderForbiddenHtml($"Missing required ability '{_cfg.Ability}'."), 403);
        }
        return null;
    }

    private LynResponse? HostError(LynRequest req)
    {
        var hosts = new HashSet<string>(_cfg.AllowedHosts.Select(h => h.Trim().ToLowerInvariant()), StringComparer.OrdinalIgnoreCase);
        string? envHosts = LynEnv.Get(HostsEnv);
        if (!string.IsNullOrWhiteSpace(envHosts))
            foreach (string h in envHosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                hosts.Add(h.ToLowerInvariant());
        if (hosts.Count == 0) return null;

        string? reqHost = req.Header("host");
        if (string.IsNullOrEmpty(reqHost)) return null;
        string clean = reqHost.Trim().ToLowerInvariant();
        int colon = clean.LastIndexOf(':');
        if (colon > 0 && !clean.StartsWith('[')) clean = clean[..colon];
        if (!hosts.Contains(clean))
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Admin host not allowed" }, 403);
        return null;
    }

    private static LynResponse? RequireAdminCall(LynRequest req)
    {
        if (req.Header(HeaderName) != "1")
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = $"Missing {HeaderName}: 1 header" }, 403);
        string? site = req.Header("sec-fetch-site");
        if (site is not null && site.Equals("cross-site", StringComparison.OrdinalIgnoreCase))
            return LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Cross-site admin request refused" }, 403);
        return null;
    }

    private static LynResponse WithSecurityHeaders(LynResponse res)
    {
        res.WithHeader("Cache-Control", "no-store");
        res.WithHeader("Content-Security-Policy", "frame-ancestors 'none'");
        res.WithHeader("X-Frame-Options", "DENY");
        return res;
    }

    // --- Template Rendering ---

    private string RenderAdminHtml() =>
        LoadResource("admin.html")
            .Replace("__ADMIN_TITLE__", LynProject.EscHtml(_cfg.Title), StringComparison.Ordinal)
            .Replace("__ADMIN_PREFIX__", LynProject.EscHtml(_cfg.Prefix), StringComparison.Ordinal)
            .Replace("__BASE_JSON__", LynJson.Quote(_cfg.Prefix), StringComparison.Ordinal);

    private string RenderLoginHtml(LynRequest req)
    {
        string studioUrl = _cfg.StudioUrl?.Invoke() ?? "";
        const string extSvg = "<svg class=\"ico\" width=\"12\" height=\"12\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\"><path d=\"M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6\"/><polyline points=\"15 3 21 3 21 9\"/><line x1=\"10\" y1=\"14\" x2=\"21\" y2=\"3\"/></svg>";
        string studioLink = studioUrl.Length > 0 ? $"<a class=\"pill\" href=\"{LynProject.EscHtml(studioUrl)}\"><span>Studio</span>{extSvg}</a>" : "";
        string devPicker = "";
        if (QuickSignInAllowed(req))
        {
            const string shieldSvg = "<svg class=\"ico\" width=\"13\" height=\"13\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\"><path d=\"M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z\"/></svg>";
            var admins = DevAdminAccounts();
            if (admins.Count == 0)
            {
                admins = new List<Dictionary<string, object?>>
                {
                    new() { ["id"] = "", ["name"] = "Local Dev Admin", ["email"] = "admin@localhost", ["role"] = "admin" }
                };
            }
            var rows = new StringBuilder();
            foreach (var a in admins)
            {
                string aid = LynProject.EscHtml(Str(a.GetValueOrDefault("id")));
                string aname = LynProject.EscHtml(Str(a.GetValueOrDefault("name")));
                string aemail = LynProject.EscHtml(Str(a.GetValueOrDefault("email")));
                string arole = LynProject.EscHtml(Str(a.GetValueOrDefault("role")));
                if (arole.Length == 0) arole = "admin";
                rows.Append($"<button type=\"button\" class=\"dev-acc\" data-dev-id=\"{aid}\">")
                    .Append($"<span class=\"dev-acc-info\"><strong>{aname}</strong>")
                    .Append(aemail.Length > 0 ? $"<span class=\"dev-acc-mail\">{aemail}</span>" : "")
                    .Append("</span>")
                    .Append($"<span class=\"dev-acc-right\"><span class=\"badge-admin\">{arole}</span><span class=\"dev-go\">Sign In</span></span>")
                    .Append("</button>");
            }
            devPicker = $"<div class=\"dev-box\"><div class=\"dev-head\">{shieldSvg}<span>Localhost Dev &mdash; Quick Admin Sign-In</span></div><div class=\"dev-list\">{rows}</div></div>";
        }

        return LoadResource("login.html")
            .Replace("__ADMIN_TITLE__", LynProject.EscHtml(_cfg.Title), StringComparison.Ordinal)
            .Replace("__ADMIN_PREFIX__", LynProject.EscHtml(_cfg.Prefix), StringComparison.Ordinal)
            .Replace("__STUDIO_LINK__", studioLink, StringComparison.Ordinal)
            .Replace("__DEV_PICKER__", devPicker, StringComparison.Ordinal)
            .Replace("__BASE_JSON__", LynJson.Quote(_cfg.Prefix), StringComparison.Ordinal);
    }

    private string RenderForbiddenHtml(string reason) =>
        LoadResource("forbidden.html")
            .Replace("__ADMIN_TITLE__", LynProject.EscHtml(_cfg.Title), StringComparison.Ordinal)
            .Replace("__FORBIDDEN_REASON__", LynProject.EscHtml(reason), StringComparison.Ordinal)
            .Replace("__BASE_JSON__", LynJson.Quote(_cfg.Prefix), StringComparison.Ordinal);

    private static string LoadResource(string fileName)
    {
        Assembly asm = typeof(AdminPanel).Assembly;
        using var stream = asm.GetManifestResourceStream("Lyn.Admin.Resources." + fileName)
            ?? throw new FileNotFoundException($"Embedded Admin resource '{fileName}' not found");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    // --- Utilities ---

    private static Dictionary<string, object?>? NormalizeUser(object? raw)
    {
        if (raw is null) return null;
        if (raw is Dictionary<string, object?> d) return LynAuth.StripPassword(d);
        if (raw is IDictionary id)
        {
            var m = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (DictionaryEntry e in id) m[Str(e.Key)] = e.Value;
            return LynAuth.StripPassword(m);
        }
        return new Dictionary<string, object?> { ["name"] = raw.ToString() };
    }

    private static string Str(object? v) => v?.ToString() ?? "";
    private static int ToInt(object? v, int def) => v is null ? def : (int.TryParse(v.ToString(), out int i) ? i : def);

    private static List<string> ToStringList(object? v) =>
        v is IEnumerable en && v is not string ? en.Cast<object?>().Where(x => x is not null).Select(x => x!.ToString()!).ToList() : new List<string>();

    private static List<int> ToIntList(object? v) =>
        v is IEnumerable en && v is not string ? en.Cast<object?>().Select(x => ToInt(x, 0)).Where(i => i > 0).ToList() : new List<int>();

    private static string ClassifyType(Type? t, string csType)
    {
        if (t is not null)
        {
            Type eff = Nullable.GetUnderlyingType(t) ?? t;
            if (eff == typeof(bool)) return "bool";
            if (eff == typeof(int) || eff == typeof(long) || eff == typeof(short) || eff == typeof(byte)) return "int";
            if (eff == typeof(double) || eff == typeof(float) || eff == typeof(decimal)) return "float";
            if (typeof(ICollection).IsAssignableFrom(eff) || eff.IsArray) return "array";
        }
        string n = (csType ?? "").Trim().TrimEnd('?');
        if (n is "bool" or "Boolean") return "bool";
        if (n is "int" or "long" or "short" or "byte" or "Int32" or "Int64") return "int";
        if (n is "double" or "float" or "decimal" or "Double" or "Single" or "Decimal") return "float";
        if (n.StartsWith("List", StringComparison.Ordinal) || n.StartsWith("Dict", StringComparison.Ordinal) || n.EndsWith("[]", StringComparison.Ordinal)) return "array";
        return "string";
    }

    private static string InferInputType(string name, string typeKind)
    {
        if (typeKind == "bool") return "checkbox";
        if (typeKind is "int" or "float") return "number";
        if (typeKind == "array") return "json";
        string low = name.ToLowerInvariant();
        if (low.Contains("password") || low.Contains("secret") || low.Contains("token")) return "password";
        if (low.Contains("email")) return "email";
        if (low.Contains("url") || low.Contains("uri") || low.Contains("link") || low.Contains("website")) return "url";
        if (low.EndsWith("date") && !low.Contains("datetime")) return "date";
        if (Regex.IsMatch(low, "(body|content|message|description|notes|bio|reason|markdown|html|sql|csv)")) return "textarea";
        return "text";
    }

    private static string DefaultSubmitLabel(string type) => type switch
    {
        AdminType.Table or AdminType.Log => "Load",
        AdminType.Stats or AdminType.Chart or AdminType.Detail => "Fetch",
        AdminType.Form => "Submit",
        AdminType.Action => "Run Action",
        AdminType.Import => "Import CSV",
        _ => "Execute"
    };

    private static string Humanize(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Item";
        string spaced = Regex.Replace(raw.Replace('_', ' ').Replace('-', ' '), "([a-z])([A-Z])", "$1 $2");
        var words = spaced.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", words.Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    private static string Slugify(string s) => Regex.Replace(s.Trim().ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
}
