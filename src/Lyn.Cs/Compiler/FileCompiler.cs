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
        public string CSharpCode { get; private set; }
        public Dictionary<string, string> JsComponents { get; }
        public Dictionary<string, JsEmitter.CompMeta> Meta { get; }
        public Analyzer.Analysis Analysis { get; }
        /// <summary>The server functions (of any file) that this file's browser code calls.</summary>
        public HashSet<string> BrowserCalls { get; init; } = new(StringComparer.Ordinal);
        /// <summary>The code of components with event handlers, with a source map (see JsSourceMap); only when compiled for the dev server.</summary>
        public Dictionary<string, string> DebugJs { get; internal set; } = new(StringComparer.Ordinal);
        /// <summary>CSharpCode has #line directives: the debugger and stack traces name the .lyncs file and its lines themselves.</summary>
        internal bool LineDirectives { get; private set; }
        public int[] LineMap { get; internal set; } = Array.Empty<int>();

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

        /// <summary>
        /// Puts a #line directive before each line of CSharpCode that LineMap gives another place than the line before it, so
        /// that a .NET debugger stops on .lyncs lines. Lines inside a string literal can't have one.
        /// </summary>
        internal void AddLineDirectives()
        {
            if (LineDirectives) return;
            var code = new StringBuilder();
            var map = new List<int> { 0 };
            var strings = CSharpScan.Tokens(CSharpCode).Where(t => t.Kind is CSharpScan.Kind.String or CSharpScan.Kind.Interpolated).ToList();
            int pos = 0, at = 0, next = 0; // next: the source line the compiler gives this one (0: none)
            string[] lines = CSharpCode.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                int want = SourceLine(i + 1);
                while (at < strings.Count && strings[at].End <= pos) at++;
                bool inString = at < strings.Count && strings[at].Start < pos;
                if (want != next && !inString)
                {
                    code.Append(want == 0 ? "#line hidden" : $"#line {want} \"{File}\"").Append('\n');
                    map.Add(want);
                    next = want;
                }
                code.Append(lines[i]);
                if (i < lines.Length - 1) code.Append('\n');
                map.Add(want);
                if (next > 0) next++;
                pos += lines[i].Length + 1;
            }
            CSharpCode = code.ToString();
            LineMap = map.ToArray();
            LineDirectives = true;
        }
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
        return cf;
    }

    /// <summary>Compiles a file's browser code once more, with source maps (CompiledFile.DebugJs), for the dev server.</summary>
    internal static void AddSourceMaps(CompiledFile cf, IReadOnlySet<string>? projectServerFns = null)
    {
        string source = cf.Analysis.RawSource ?? "";
        if (!JsSourceMap.Usable(source) || !cf.JsComponents.Values.Any(js => js.Contains("(s, p, ", StringComparison.Ordinal))) return;
        // From the source: emitting a component fills in parts of its plan
        var analysis = new Analyzer(source, cf.File).Analyze();
        var (js, handlers) = new JsEmitter(analysis, new CSharpEmitter(analysis, cf.ClassName).Emit().Plans, projectServerFns).EmitMarked();
        foreach (var (name, marked) in js.Components)
            if (handlers.TryGetValue(name, out var at) && JsSourceMap.Finish(marked, cf.JsComponents[name], name, cf.File, source, at) is string debug)
                cf.DebugJs[name] = debug;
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
    public static HashSet<string> ProjectServerFunctions(IEnumerable<string> paths)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (string p in paths)
        {
            try
            {
                string abs = Path.GetFullPath(p);
                names.UnionWith(JsEmitter.RpcFunctions(new Analyzer(File.ReadAllText(abs, Encoding.UTF8), abs).Analyze()));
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

    /// <summary>
    /// The public server functions of the project a file is in (the .lyncs files under the nearest ui/ folder above
    /// it), for compiling one file on its own (lyncs compile, the language server).
    /// </summary>
    public static HashSet<string> ProjectServerFunctionsAround(string file)
    {
        try
        {
            for (string? dir = Path.GetDirectoryName(Path.GetFullPath(file)); dir is not null; dir = Path.GetDirectoryName(dir))
            {
                if (Path.GetFileName(dir).Equals("ui", StringComparison.OrdinalIgnoreCase))
                    return ProjectServerFunctions(Directory.EnumerateFiles(dir, "*.lyncs", SearchOption.AllDirectories));
            }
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
