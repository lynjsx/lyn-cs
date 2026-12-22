using System.Collections.Concurrent;
using Lyn.Env;
using Lyn.Json;

namespace Lyn;

/// <summary>
/// Application configuration loaded from lyn.json plus dot-path runtime config store.
/// </summary>
public sealed class LynConfig
{
    public const string Version = "0.8.1";

    private static volatile bool _productionMarked;
    private static readonly ConcurrentDictionary<string, object?> Store = new(StringComparer.Ordinal);

    public string Root { get; set; }
    public string Title { get; set; } = "Lyn C# App";
    public string UiDir { get; set; }
    public string PublicDir { get; set; }
    public string CacheDir { get; set; }
    public string Navigation { get; set; } = "spa";
    public string RpcPath { get; set; } = "/_lyn/rpc";
    public string LivePath { get; set; } = "/_lyn/live";
    public string AssetBase { get; set; } = "/_lyn/assets";
    public bool Dev { get; set; } = true;
    public bool Studio { get; set; } = true;
    public bool StudioRemote { get; set; }
    public List<string> StudioHosts { get; set; } = new();
    public bool Csrf { get; set; } = true;
    public bool ServiceOnly { get; set; }
    public long MaxBodyBytes { get; set; } = 10L * 1024L * 1024L;
    /// <summary>Limit for RPC calls and application/json bodies (lyn.json "max_json_bytes", default 1 MiB).</summary>
    public long MaxJsonBytes { get; set; } = 1024L * 1024L;
    /// <summary>Proxies whose X-Forwarded-For / X-Forwarded-Proto / X-Forwarded-Host are believed: IPs or CIDR
    /// ranges (lyn.json "trusted_proxies", LYN_TRUSTED_PROXIES). Empty: those headers are ignored.</summary>
    public List<string> TrustedProxies { get; set; } = new();
    /// <summary>Other hosts Page.redirect may send users to (lyn.json "redirect_hosts").</summary>
    public List<string> RedirectHosts { get; set; } = new();
    /// <summary>Strict-Transport-Security max-age sent on HTTPS responses; 0 = off (lyn.json "hsts": true or seconds).</summary>
    public long HstsMaxAge { get; set; }
    /// <summary>Most live() event streams open at once; more get 503 and the browser falls back to polling
    /// (lyn.json "max_live_streams", default 1000, 0 = no limit).</summary>
    public int MaxLiveStreams { get; set; } = 1000;
    public string? LoginPath { get; set; }
    public string? Bootstrap { get; set; }

    public LynConfig(string root)
    {
        Root = Path.GetFullPath(root);
        UiDir = Path.Combine(Root, "ui");
        PublicDir = Path.Combine(Root, "public");
        CacheDir = Path.Combine(Root, ".lyn-cache");
        // Production is decided by the environment for every way a config is made, not only Load()
        if (IsProductionEnv())
        {
            Dev = false;
            Studio = false;
        }
        string? proxies = LynEnv.Get("LYN_TRUSTED_PROXIES");
        if (!string.IsNullOrWhiteSpace(proxies))
            TrustedProxies = proxies.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    public bool StudioEnabled() => Dev && Studio && !IsProductionEnv();

    /// <summary>The body limit for a request: MaxJsonBytes for RPC calls and JSON bodies, else MaxBodyBytes (0 = none).</summary>
    public long BodyLimitFor(string path, string? contentType)
    {
        bool json = path == RpcPath || (contentType ?? "").Contains("json", StringComparison.OrdinalIgnoreCase);
        if (!json || MaxJsonBytes <= 0) return MaxBodyBytes;
        return MaxBodyBytes > 0 ? Math.Min(MaxBodyBytes, MaxJsonBytes) : MaxJsonBytes;
    }

    public static void MarkProduction() => _productionMarked = true;
    public static void ResetProduction() => _productionMarked = false;

    public static bool IsProductionEnv()
    {
        if (_productionMarked) return true;
        string? e1 = LynEnv.Get("LYN_ENV");
        string? e2 = LynEnv.Get("APP_ENV");
        string? e3 = LynEnv.Get("ASPNETCORE_ENVIRONMENT");
        string? e4 = LynEnv.Get("DOTNET_ENVIRONMENT");
        return IsProdValue(e1) || IsProdValue(e2) || IsProdValue(e3) || IsProdValue(e4);
    }

    private static bool IsProdValue(string? v) =>
        !string.IsNullOrWhiteSpace(v) && v.Trim().Equals("production", StringComparison.OrdinalIgnoreCase);

    public static LynConfig Load(string dir)
    {
        string root = Path.GetFullPath(dir);
        string envFile = Path.Combine(root, ".env");
        if (File.Exists(envFile)) LynEnv.Load(envFile);

        var cfg = new LynConfig(root);
        string jsonFile = Path.Combine(root, "lyn.json");
        if (File.Exists(jsonFile))
        {
            var map = LynJson.ParseObject(File.ReadAllText(jsonFile));
            if (map.TryGetValue("title", out var t) && t is string ts && !string.IsNullOrWhiteSpace(ts)) cfg.Title = ts;
            if (map.TryGetValue("ui", out var u) && u is string us && !string.IsNullOrWhiteSpace(us)) cfg.UiDir = Path.GetFullPath(Path.Combine(root, us));
            if (map.TryGetValue("public", out var p) && p is string ps && !string.IsNullOrWhiteSpace(ps)) cfg.PublicDir = Path.GetFullPath(Path.Combine(root, ps));
            if (map.TryGetValue("cache", out var c) && c is string cs && !string.IsNullOrWhiteSpace(cs)) cfg.CacheDir = Path.GetFullPath(Path.Combine(root, cs));
            if (map.TryGetValue("navigation", out var nav) && nav is string ns && !string.IsNullOrWhiteSpace(ns)) cfg.Navigation = ns.Trim().ToLowerInvariant();
            if (map.TryGetValue("rpc_path", out var rp) && rp is string rps && !string.IsNullOrWhiteSpace(rps)) cfg.RpcPath = rps;
            if (map.TryGetValue("live_path", out var lp) && lp is string lps && !string.IsNullOrWhiteSpace(lps)) cfg.LivePath = lps;
            if (map.TryGetValue("asset_base", out var ab) && ab is string abs && !string.IsNullOrWhiteSpace(abs)) cfg.AssetBase = abs.TrimEnd('/');
            if (map.TryGetValue("dev", out var dv) && dv is bool dvb) cfg.Dev = dvb;
            if (map.TryGetValue("studio", out var st) && st is bool stb) cfg.Studio = stb;
            if (map.TryGetValue("studio_remote", out var sr) && sr is bool srb) cfg.StudioRemote = srb;
            if (map.TryGetValue("csrf", out var cf) && cf is bool cfb) cfg.Csrf = cfb;
            if (map.TryGetValue("service_only", out var so) && so is bool sob) cfg.ServiceOnly = sob;
            if (map.TryGetValue("max_body_bytes", out var mb) && mb is not null) cfg.MaxBodyBytes = Convert.ToInt64(mb);
            if (map.TryGetValue("max_json_bytes", out var mj) && mj is not null) cfg.MaxJsonBytes = Convert.ToInt64(mj);
            if (map.TryGetValue("max_live_streams", out var mls) && mls is not null) cfg.MaxLiveStreams = Convert.ToInt32(mls);
            if (map.TryGetValue("trusted_proxies", out var tp) && tp is List<object?> tpl)
                cfg.TrustedProxies = tpl.Where(x => x is not null).Select(x => x!.ToString()!.Trim()).Where(x => x.Length > 0).ToList();
            if (map.TryGetValue("redirect_hosts", out var rh) && rh is List<object?> rhl)
                cfg.RedirectHosts = rhl.Where(x => x is not null).Select(x => x!.ToString()!.Trim().ToLowerInvariant()).Where(x => x.Length > 0).ToList();
            if (map.TryGetValue("hsts", out var hs) && hs is not null)
                cfg.HstsMaxAge = hs is bool hb ? (hb ? 31_536_000 : 0) : Convert.ToInt64(hs);
            if (map.TryGetValue("login_path", out var lpath) && lpath is string lpaths) cfg.LoginPath = lpaths;
            if (map.TryGetValue("bootstrap", out var bs) && bs is string bss) cfg.Bootstrap = bss;
            if (map.TryGetValue("studio_hosts", out var sh) && sh is List<object?> shl)
            {
                cfg.StudioHosts = shl.Where(x => x is not null).Select(x => x!.ToString()!.Trim().ToLowerInvariant()).Where(x => x.Length > 0).ToList();
            }
        }
        if (IsProductionEnv())
        {
            cfg.Dev = false;
            cfg.Studio = false;
        }
        return cfg;
    }

    // --- Global dot-path Config store (`config("a.b", default)`) ---
    public static void Set(string key, object? value) => Store[key] = value;

    public static void LoadDict(Dictionary<string, object?> data, string prefix = "")
    {
        foreach (var kv in data)
        {
            string fullKey = string.IsNullOrEmpty(prefix) ? kv.Key : $"{prefix}.{kv.Key}";
            Store[fullKey] = kv.Value;
            if (kv.Value is Dictionary<string, object?> nested)
                LoadDict(nested, fullKey);
        }
    }

    public static object? Get(string key, object? fallback = null)
    {
        if (Store.TryGetValue(key, out var direct)) return direct ?? fallback;
        string[] parts = key.Split('.');
        if (parts.Length > 1 && Store.TryGetValue(parts[0], out var cur))
        {
            for (int i = 1; i < parts.Length; i++)
            {
                if (cur is Dictionary<string, object?> d && d.TryGetValue(parts[i], out var next))
                    cur = next;
                else
                    return fallback;
            }
            return cur ?? fallback;
        }
        return fallback;
    }

    public static void ResetStore() => Store.Clear();
}
