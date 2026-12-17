using System.Reflection;
using System.Text;
using Lyn.Json;

namespace Lyn.Ui;

/// <summary>
/// Pre-built UI Kit manager supporting `lyncs ui:list`, `ui:add`, `ui:export`, and `ui:install`.
/// </summary>
public static class UiKit
{
    public sealed record ComponentInfo(string Name, string Summary);

    public static readonly IReadOnlyList<ComponentInfo> Catalog = new List<ComponentInfo>
    {
        new("DataTable", "Live search, column sorting, row selection, per-page selector & pagination"),
        new("VirtualList", "Windowed viewport list for 10,000+ rows at 60fps"),
        new("Pagination", "Reactive numbered page navigation bar"),
        new("CrudPanel", "Search, create, inline edit & delete panel with zero custom JS")
    };

    public static string? SourceFor(string name)
    {
        var match = Catalog.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (match is null) return null;
        Assembly asm = typeof(UiKit).Assembly;
        using var stream = asm.GetManifestResourceStream($"Lyn.Ui.Components.{match.Name}.lyncs");
        if (stream is null) return null;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static string AddToProject(string projectDir, string name, bool force = false)
    {
        var match = Catalog.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown UI component '{name}'. Available: {string.Join(", ", Catalog.Select(c => c.Name))}");
        string src = SourceFor(match.Name) ?? throw new InvalidOperationException($"Missing embedded template for {match.Name}");
        var cfg = LynConfig.Load(projectDir);
        string destDir = Path.Combine(cfg.UiDir, "components");
        Directory.CreateDirectory(destDir);
        string dest = Path.Combine(destDir, match.Name + ".lyncs");
        if (File.Exists(dest) && !force)
            throw new IOException($"{dest} already exists (use --force to overwrite)");
        File.WriteAllText(dest, src, Encoding.UTF8);
        return dest;
    }

    public static string ExportBundle(string projectDir, string outputFile)
    {
        string outPath = Path.GetFullPath(outputFile);
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, BundleJson(projectDir), Encoding.UTF8);
        return outPath;
    }

    internal static string BundleJson(string projectDir)
    {
        var cfg = LynConfig.Load(projectDir);
        string compDir = Path.Combine(cfg.UiDir, "components");
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Directory.Exists(compDir))
        {
            foreach (string f in Directory.EnumerateFiles(compDir, "*.lyncs", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(compDir, f).Replace('\\', '/');
                files[rel] = File.ReadAllText(f, Encoding.UTF8);
            }
        }
        return LynJson.Stringify(new Dictionary<string, object?>
        {
            ["format"] = "lyn-cs-ui-bundle/1",
            ["version"] = LynConfig.Version,
            ["files"] = files
        }, pretty: true);
    }

    /// <summary>Most files one bundle may hold, and the size of one of them.</summary>
    public const int MaxBundleFiles = 500;
    public const int MaxBundleFileBytes = 1024 * 1024;

    public static List<string> InstallBundle(string projectDir, string bundleFile, bool force = false)
    {
        if (new FileInfo(bundleFile).Length > (long)MaxBundleFiles * MaxBundleFileBytes / 10)
            throw new ArgumentException("UI bundle is too large");
        return InstallBundleJson(projectDir, File.ReadAllText(bundleFile, Encoding.UTF8), force);
    }

    internal static List<string> InstallBundleJson(string projectDir, string bundleJson, bool force = false)
    {
        var parsed = LynJson.ParseObject(bundleJson);
        var files = parsed.GetValueOrDefault("files") as Dictionary<string, object?>
            ?? throw new ArgumentException("Invalid UI bundle: missing 'files' map");
        if (files.Count > MaxBundleFiles) throw new ArgumentException($"UI bundle has too many files (max {MaxBundleFiles})");
        var cfg = LynConfig.Load(projectDir);
        string compDir = Path.GetFullPath(Path.Combine(cfg.UiDir, "components"));

        // Every file is checked before the first is written: a bundle with one bad entry installs nothing
        var plan = new List<(string Dest, string Source)>();
        foreach (var kv in files)
        {
            string rel = kv.Key.Replace('\\', '/').TrimStart('/');
            if (rel.Contains("..", StringComparison.Ordinal) || rel.Any(char.IsControl) || rel.Contains(':')
                || !rel.EndsWith(".lyncs", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Unsafe component filename in bundle: {kv.Key}");
            string dest = Path.GetFullPath(Path.Combine(compDir, rel));
            if (!dest.StartsWith(compDir + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new ArgumentException($"Path escapes components dir: {kv.Key}");
            if (kv.Value is not string source) throw new ArgumentException($"Not a text file in bundle: {kv.Key}");
            if (Encoding.UTF8.GetByteCount(source) > MaxBundleFileBytes)
                throw new ArgumentException($"File too large in bundle: {kv.Key} (max {MaxBundleFileBytes} bytes)");
            // A link inside components/ leads the write elsewhere
            for (string? cur = dest; cur is not null && cur.Length > compDir.Length; cur = Path.GetDirectoryName(cur))
            {
                FileSystemInfo info = cur == dest ? new FileInfo(cur) : new DirectoryInfo(cur);
                if (info.LinkTarget is not null) throw new ArgumentException($"Path goes through a symbolic link: {kv.Key}");
            }
            if (File.Exists(dest) && !force) continue;
            plan.Add((dest, source));
        }

        Directory.CreateDirectory(compDir);
        foreach (var (dest, source) in plan)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.WriteAllText(dest, source, Encoding.UTF8);
        }
        return plan.Select(p => p.Dest).ToList();
    }
}
