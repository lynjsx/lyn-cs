using System.Security.Cryptography;
using System.Text;
using Lyn.Json;

namespace Lyn.Compiler;

/// <summary>
/// Compiles a single .lyncs source file into C# SSR code + tree-shaken JS island bundles + 1:1 line map.
/// </summary>
public static class FileCompiler
{
    public sealed class CompiledFile
    {
        public string File { get; }
        public string ClassName { get; }
        public string FullClassName { get; }
        public string Hash { get; }
        public string CSharpCode { get; }
        public Dictionary<string, string> JsComponents { get; }
        public Dictionary<string, JsEmitter.CompMeta> Meta { get; }
        public Analyzer.Analysis Analysis { get; }
        /// <summary>The server functions (of any file) that this file's browser code calls.</summary>
        public HashSet<string> BrowserCalls { get; init; } = new(StringComparer.Ordinal);
        public int[] LineMap { get; internal set; } = Array.Empty<int>();

        /// <summary>
        /// Per generated line: true when it is code Lyn wrote for a .lyncs line rather than a copy of it (a JSX node's
        /// code, say). It maps to the line its code starts on, so what is on it may come from that line or later ones.
        /// </summary>
        public bool[] RewrittenFlags { get; internal set; } = Array.Empty<bool>();

        public bool IsRewritten(int generatedLine) =>
            generatedLine > 0 && generatedLine < RewrittenFlags.Length && RewrittenFlags[generatedLine];

        public CompiledFile(
            string file, string className, string fullClassName, string hash, string csCode,
            Dictionary<string, string> jsComponents, Dictionary<string, JsEmitter.CompMeta> meta, Analyzer.Analysis analysis)
        {
            File = file;
            ClassName = className;
            FullClassName = fullClassName;
            Hash = hash;
            CSharpCode = csCode;
            JsComponents = jsComponents;
            Meta = meta;
            Analysis = analysis;
        }

        public int SourceLine(int generatedLine) =>
            generatedLine > 0 && generatedLine < LineMap.Length ? LineMap[generatedLine] : 0;
    }

    /// <param name="projectServerFns">The public server functions of the project's other files, which browser code can call too</param>
    public static CompiledFile CompileSource(string source, string file = "<eval>", string? className = null, IReadOnlySet<string>? projectServerFns = null)
    {
        string hash = Sha1Hex(source);
        string cls = !string.IsNullOrWhiteSpace(className)
            ? className
            : ("F_" + Sha1Hex(file + "\0" + hash)[..12]);

        var analysis = new Analyzer(source, file).Analyze();
        var emitted = new CSharpEmitter(analysis, cls).Emit();
        var js = new JsEmitter(analysis, emitted.Plans, projectServerFns).Emit();

        string metaBlock = EmitMetaMethods(js.Meta);
        var (completed, marks) = emitted.Complete();
        string csCode = completed.Replace("    // __LYN_META_SLOT__", metaBlock, StringComparison.Ordinal);

        var cf = new CompiledFile(
            file, cls, "Lyn.Compiled." + cls, hash, csCode, js.Components, js.Meta, analysis) { BrowserCalls = js.ServerCalls };
        cf.LineMap = BuildLineMap(marks, csCode);
        cf.RewrittenFlags = BuildRewrittenFlags(marks, cf.LineMap.Length);
        return cf;
    }

    public static CompiledFile CompileFile(string path, string? className = null, IReadOnlySet<string>? projectServerFns = null)
    {
        string abs = Path.GetFullPath(path);
        string src = File.ReadAllText(abs, Encoding.UTF8);
        return CompileSource(src, abs, className, projectServerFns);
    }

    /// <summary>
    /// The public server functions of these files: RPC names are global, so browser code in one file can call a
    /// function of another. A file that doesn't parse is left out (compiling it reports the error).
    /// </summary>
    public static HashSet<string> ProjectServerFunctions(IEnumerable<string> paths, Func<string, string>? read = null)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (string p in paths)
        {
            try
            {
                string abs = Path.GetFullPath(p);
                names.UnionWith(JsEmitter.RpcFunctions(new Analyzer(read is null ? File.ReadAllText(abs, Encoding.UTF8) : read(abs), abs).Analyze()));
            }
            catch (LynErrors.CompileError) { /* reported when the file compiles */ }
        }
        return names;
    }

    public static int[] BuildLineMap(List<CSharpEmitter.LineMark> marks, string csCode)
    {
        int lines = 1;
        foreach (char c in csCode) if (c == '\n') lines++;
        int[] map = new int[lines + 1];
        for (int k = 0; k < marks.Count; k++)
        {
            var m = marks[k];
            int end = k + 1 < marks.Count ? marks[k + 1].GenLine : lines + 1;
            for (int g = m.GenLine; g < end && g <= lines; g++)
            {
                map[g] = m.SrcLine == 0 ? 0 : (m.Linear ? m.SrcLine + (g - m.GenLine) : m.SrcLine);
            }
        }
        return map;
    }

    /// <summary>For each generated line: is it code Lyn wrote for a .lyncs line (a mark that isn't line for line)?</summary>
    public static bool[] BuildRewrittenFlags(List<CSharpEmitter.LineMark> marks, int size)
    {
        var flags = new bool[size];
        for (int k = 0; k < marks.Count; k++)
        {
            var m = marks[k];
            int end = k + 1 < marks.Count ? marks[k + 1].GenLine : size;
            if (m.SrcLine == 0 || m.Linear) continue;
            for (int g = m.GenLine; g < end && g < size; g++) flags[g] = true;
        }
        return flags;
    }

    /// <summary>
    /// The public server functions of the project a file is in (the sources of the nearest lyn.json above it, else the
    /// .lyncs files of the nearest ui/ folder), for compiling one file on its own (lyncs compile, the language server).
    /// </summary>
    public static HashSet<string> ProjectServerFunctionsAround(string file)
    {
        try
        {
            var above = new List<string>();
            for (string? dir = Path.GetDirectoryName(Path.GetFullPath(file)); dir is not null; dir = Path.GetDirectoryName(dir)) above.Add(dir);
            if (above.Find(d => File.Exists(Path.Combine(d, "lyn.json"))) is { } root) return ProjectServerFunctions(LynConfig.ForEditor(root).SourceFiles());
            if (above.Find(d => Path.GetFileName(d).Equals("ui", StringComparison.OrdinalIgnoreCase)) is { } ui)
                return ProjectServerFunctions(Directory.EnumerateFiles(ui, "*.lyncs", SearchOption.AllDirectories));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new HashSet<string>(StringComparer.Ordinal);
    }

    private static string EmitMetaMethods(Dictionary<string, JsEmitter.CompMeta> meta)
    {
        var sb = new StringBuilder();
        sb.Append("    private static List<string> __metaModules(string name) => name switch\n    {\n");
        foreach (var kv in meta)
        {
            var q = kv.Value.Modules.Select(LynJson.Quote);
            sb.Append($"        {LynJson.Quote(kv.Key)} => new List<string> {{ {string.Join(", ", q)} }},\n");
        }
        sb.Append("        _ => new List<string>()\n    };\n");

        sb.Append("    private static List<string> __metaCs(string name) => name switch\n    {\n");
        foreach (var kv in meta)
        {
            var q = kv.Value.CsHelpers.Select(LynJson.Quote);
            sb.Append($"        {LynJson.Quote(kv.Key)} => new List<string> {{ {string.Join(", ", q)} }},\n");
        }
        sb.Append("        _ => new List<string>()\n    };");
        return sb.ToString();
    }

    public static string Sha1Hex(string input)
    {
        byte[] dig = SHA1.HashData(Encoding.UTF8.GetBytes(input ?? ""));
        return Convert.ToHexString(dig).ToLowerInvariant();
    }
}
