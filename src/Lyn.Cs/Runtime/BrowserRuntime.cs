using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Lyn.Json;

namespace Lyn.Runtime;

/// <summary>
/// Loads prebuilt runtime/dist/*.js &amp; cs.json (from filesystem or embedded assembly resources)
/// and emits minimal tree-shaken script tags for interactive islands.
/// </summary>
public static class BrowserRuntime
{
    private static readonly string[] ModuleOrder =
    {
        "blocks", "components", "context", "server", "live", "call", "nav", "hmr"
    };

    private static readonly Regex ScriptCloseRe = new("</(script)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex CleanAssetRe = new("[^a-zA-Z0-9_-]", RegexOptions.Compiled);

    private static string? _distDir;
    private static Dictionary<string, object?>? _manifest;
    private static Dictionary<string, object?>? _csSpec;
    private static readonly ConcurrentDictionary<string, string> AssetCache = new(StringComparer.Ordinal);

    public static void SetDistDir(string? dir)
    {
        _distDir = dir;
        _manifest = null;
        _csSpec = null;
        AssetCache.Clear();
    }

    public static string? ResolveDistDir()
    {
        if (!string.IsNullOrEmpty(_distDir) && Directory.Exists(_distDir)) return _distDir;
        var cands = new List<string>();
        string? home = Environment.GetEnvironmentVariable("LYN_CS_HOME");
        // Looking in the working directory and the folders above the program is for developing Lyn itself. In production
        // it would serve a runtime/dist/lyn.js someone else put in one of them (/tmp, a shared home): only LYN_CS_HOME,
        // SetDistDir or the files built into the assembly count there.
        bool search = !LynConfig.IsProductionEnv();
        if (search) cands.Add(Path.GetFullPath("runtime/dist"));
        if (!string.IsNullOrWhiteSpace(home)) cands.Add(Path.Combine(home, "runtime", "dist"));
        string? cur = search ? AppContext.BaseDirectory : null;
        for (int i = 0; i < 6 && !string.IsNullOrEmpty(cur); i++)
        {
            cands.Add(Path.Combine(cur, "runtime", "dist"));
            cur = Directory.GetParent(cur)?.FullName;
        }
        foreach (string c in cands)
        {
            if (File.Exists(Path.Combine(c, "lyn.js")))
            {
                _distDir = c;
                return c;
            }
        }
        return null;
    }

    private static string? LoadDistFile(string fileName)
    {
        string? dir = ResolveDistDir();
        if (!string.IsNullOrEmpty(dir))
        {
            string path = Path.Combine(dir, fileName);
            if (File.Exists(path)) return File.ReadAllText(path, Encoding.UTF8);
        }
        Assembly asm = typeof(BrowserRuntime).Assembly;
        string resName = "Lyn.Runtime.Dist." + fileName;
        using Stream? stream = asm.GetManifestResourceStream(resName);
        if (stream is null) return null;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static Dictionary<string, object?> Manifest()
    {
        if (_manifest is null)
        {
            string? raw = LoadDistFile("manifest.json");
            _manifest = raw is not null
                ? LynJson.ParseObject(raw)
                : new Dictionary<string, object?> { ["version"] = "dev" };
        }
        return _manifest;
    }

    public static string Version()
    {
        var m = Manifest();
        return m.TryGetValue("version", out var v) && v is not null ? v.ToString()! : "dev";
    }

    public static string AssetJs(string name)
    {
        string clean = CleanAssetRe.Replace(name ?? "", "");
        if (clean.Length == 0) return "";
        if (AssetCache.TryGetValue(clean, out var hit)) return hit;
        // Unknown names aren't kept: there is no end to the names a client can ask for
        string? js = LoadDistFile(clean + ".js");
        return js is null ? "" : AssetCache.GetOrAdd(clean, js);
    }

    public static string EmitCsHelpers(IEnumerable<string>? usedCs)
    {
        if (usedCs is null) return "";
        var initial = new List<string>(usedCs);
        if (initial.Count == 0) return "";

        if (_csSpec is null)
        {
            string? raw = LoadDistFile("cs.json");
            _csSpec = raw is not null ? LynJson.ParseObject(raw) : new Dictionary<string, object?>();
        }

        var funcs = _csSpec.TryGetValue("functions", out var fo) && fo is Dictionary<string, object?> fd
            ? fd : new Dictionary<string, object?>();
        var helpers = _csSpec.TryGetValue("helpers", out var ho) && ho is Dictionary<string, object?> hd
            ? hd : new Dictionary<string, object?>();
        var needs = _csSpec.TryGetValue("needs", out var no) && no is Dictionary<string, object?> nd
            ? nd : new Dictionary<string, object?>();

        var needFn = new SortedSet<string>(StringComparer.Ordinal);
        var needHelper = new SortedSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>(initial);

        while (queue.Count > 0)
        {
            string fn = queue.Dequeue();
            if (!funcs.ContainsKey(fn) || !needFn.Add(fn)) continue;
            if (needs.TryGetValue(fn, out var depsObj) && depsObj is List<object?> deps)
            {
                foreach (var d in deps)
                {
                    if (d is null) continue;
                    string ds = d.ToString()!;
                    if (helpers.ContainsKey(ds)) needHelper.Add(ds);
                    else if (funcs.ContainsKey(ds) && !needFn.Contains(ds)) queue.Enqueue(ds);
                }
            }
        }
        if (needFn.Count == 0) return "";

        var hq = new Queue<string>(needHelper);
        var seenH = new HashSet<string>(StringComparer.Ordinal);
        while (hq.Count > 0)
        {
            string h = hq.Dequeue();
            if (!seenH.Add(h)) continue;
            if (needs.TryGetValue(h, out var depsObj) && depsObj is List<object?> deps)
            {
                foreach (var d in deps)
                {
                    if (d is null) continue;
                    string ds = d.ToString()!;
                    if (helpers.ContainsKey(ds) && !seenH.Contains(ds))
                    {
                        needHelper.Add(ds);
                        hq.Enqueue(ds);
                    }
                }
            }
        }

        var hCode = new StringBuilder();
        foreach (string h in needHelper) hCode.Append(helpers[h]).Append('\n');
        var fCodes = new List<string>(needFn.Count);
        foreach (string f in needFn) fCodes.Add(funcs[f]?.ToString() ?? "");

        return "__pe.cs=Object.assign(__pe.cs||{},(({php,global})=>{"
            + hCode
            + "const cs={" + string.Join(",", fCodes) + "};return cs;})({php:__pe.php,global:window}));\n";
    }

    public static string RuntimeTags(
        IEnumerable<string>? modules,
        IEnumerable<string>? usedCs,
        string? compJs,
        string? assetBase,
        bool dev,
        bool spa,
        bool hasIslands,
        string? stateHtml,
        IReadOnlyList<string>? mappedJs = null)
    {
        if (!hasIslands && !spa && !dev && string.IsNullOrEmpty(compJs)) return "";

        string baseUrl = string.IsNullOrEmpty(assetBase) ? "/_lyn/assets" : assetBase.TrimEnd('/');
        string v = Version();
        var sb = new StringBuilder();
        sb.Append($"<script src=\"{baseUrl}/lyn.js?v={v}\" data-lyn-runtime></script>\n");

        var mods = new HashSet<string>(modules ?? Array.Empty<string>(), StringComparer.Ordinal);
        if (spa || dev) mods.Add("nav");
        if (dev) mods.Add("hmr");

        // Each module is a file of its own, which the browser caches (?v= changes with the runtime). They come before the
        // components, which a browser runs after them. SPA navigation (nav.js loadScripts) loads the files a new page has
        // and this one doesn't before it runs the new page's components, so its islands hydrate with what they need; a
        // module already on the page is kept (__lyn.extend)
        foreach (string m in ModuleOrder)
        {
            if (mods.Contains(m)) sb.Append($"<script src=\"{baseUrl}/{m}.js?v={v}\"></script>\n");
        }

        string csBundle = EmitCsHelpers(usedCs);
        string inline = csBundle + (compJs ?? "");
        if (!string.IsNullOrEmpty(inline))
        {
            inline = EscapeInlineScript(inline);
            sb.Append("<script data-lyn-components>\n").Append(inline).Append("\n</script>\n");
        }
        // Components with a source map, for the local developer: each is a script of its own, whose lines count from the tag
        foreach (string js in mappedJs ?? Array.Empty<string>())
            sb.Append("<script data-lyn-components>").Append(EscapeInlineScript(js)).Append("</script>\n");
        if (!string.IsNullOrEmpty(stateHtml)) sb.Append(stateHtml);
        return sb.ToString();
    }

    // For JSON in a <script type="application/json">: "<\!--" of EscapeInlineScript is JavaScript but no JSON, and
    // JSON.parse refuses it, so a value with an HTML comment in it would leave its component without its state
    internal static string EscapeInlineJson(string json) => json.Replace("<", "\\u003c");

    public static string EscapeInlineScript(string? js)
    {
        if (string.IsNullOrEmpty(js)) return "";
        return ScriptCloseRe.Replace(js, "<\\/$1").Replace("<!--", "<\\!--");
    }
}
