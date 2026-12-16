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
    }

    public static CompiledFile CompileSource(string source, string file = "<eval>", string? className = null)
    {
        string hash = Sha1Hex(source);
        string cls = !string.IsNullOrWhiteSpace(className)
            ? className
            : ("F_" + Sha1Hex(file + "\0" + hash)[..12]);

        var analysis = new Analyzer(source, file).Analyze();
        var emitted = new CSharpEmitter(analysis, cls).Emit();
        var js = new JsEmitter(analysis, emitted.Plans).Emit();

        string metaBlock = EmitMetaMethods(js.Meta);
        string csCode = emitted.CSharpCode.Replace("    // __LYN_META_SLOT__", metaBlock, StringComparison.Ordinal);

        var cf = new CompiledFile(
            file, cls, "Lyn.Compiled." + cls, hash, csCode, js.Components, js.Meta, analysis);
        cf.LineMap = BuildLineMap(emitted.LineMarks, csCode);
        return cf;
    }

    public static CompiledFile CompileFile(string path, string? className = null)
    {
        string abs = Path.GetFullPath(path);
        string src = File.ReadAllText(abs, Encoding.UTF8);
        return CompileSource(src, abs, className);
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
