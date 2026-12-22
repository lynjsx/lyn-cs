using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;

using Lyn.Util;

namespace Lyn.Compiler;

/// <summary>
/// Zero-NuGet-dependency in-process C# compiler powered by the installed .NET SDK's Roslyn assemblies
/// (Microsoft.CodeAnalysis.CSharp.dll loaded dynamically once per process) with automatic csc.dll fallback.
/// Compiles generated .lyncs C# code + embedded PDB symbols into a collectible AssemblyLoadContext for instant HMR!
/// </summary>
public static class RoslynCompiler
{
    public sealed class CollectibleContext : AssemblyLoadContext
    {
        public CollectibleContext(string name) : base(name, isCollectible: true) { }
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }

    public sealed record CompiledAssembly(Assembly Assembly, CollectibleContext LoadContext, byte[] PeBytes);

    public sealed record CompilerDiagnostic(string Id, string Message, string FilePath, int Line, int Column);

    private sealed class RoslynLoadContext : AssemblyLoadContext
    {
        private readonly string _roslynDir;
        public RoslynLoadContext(string roslynDir) : base("LynRoslynCompiler", isCollectible: false)
        {
            _roslynDir = roslynDir;
        }
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            string cand = Path.Combine(_roslynDir, assemblyName.Name + ".dll");
            if (File.Exists(cand)) return LoadFromAssemblyPath(cand);
            return null;
        }
    }

    private static readonly object InitLock = new();
    private static bool _initialized;
    private static string? _roslynBinCoreDir;
    private static Assembly? _codeAnalysisAsm;
    private static Assembly? _csharpAsm;
    private static string[]? _referencePaths;

    public static CompiledAssembly Compile(
        string assemblyName,
        IReadOnlyList<(string FileName, string SourceCode)> sources,
        Dictionary<string, FileCompiler.CompiledFile> byClassName,
        Action<byte[]>? inspect = null)
    {
        EnsureRoslyn();
        if (_codeAnalysisAsm is not null && _csharpAsm is not null)
        {
            return Load(assemblyName, EmitInProcess(assemblyName, sources, byClassName), inspect);
        }
        if (!string.IsNullOrEmpty(_roslynBinCoreDir))
        {
            return Load(assemblyName, EmitViaCscProcess(assemblyName, sources, byClassName), inspect);
        }
        throw new InvalidOperationException(
            "Unable to locate .NET SDK Roslyn compiler (Microsoft.CodeAnalysis.CSharp.dll / csc.dll). Ensure the .NET SDK is installed and DOTNET_ROOT or PATH is set.");
    }

    /// <param name="inspect">Sees the assembly before any of it is loaded, and throws to refuse it.</param>
    private static CompiledAssembly Load(string assemblyName, byte[] peBytes, Action<byte[]>? inspect)
    {
        inspect?.Invoke(peBytes);
        var ctx = new CollectibleContext(assemblyName);
        using var ms = new MemoryStream(peBytes);
        return new CompiledAssembly(ctx.LoadFromStream(ms), ctx, peBytes);
    }

    /// <summary>A console program from one source file (its bytes), or null when Roslyn can't load in-process.</summary>
    internal static byte[]? CompileProgram(string assemblyName, string source) =>
        CanCheck ? EmitInProcess(assemblyName, new[] { (assemblyName + ".cs", source) }, new(), "ConsoleApplication") : null;

    private static void EnsureRoslyn()
    {
        if (_initialized) return;
        lock (InitLock)
        {
            if (_initialized) return;
            _referencePaths = CollectReferencePaths();
            _roslynBinCoreDir = FindRoslynBinCoreDir();
            if (!string.IsNullOrEmpty(_roslynBinCoreDir))
            {
                try
                {
                    var alc = new RoslynLoadContext(_roslynBinCoreDir);
                    string caPath = Path.Combine(_roslynBinCoreDir, "Microsoft.CodeAnalysis.dll");
                    string csPath = Path.Combine(_roslynBinCoreDir, "Microsoft.CodeAnalysis.CSharp.dll");
                    if (File.Exists(caPath) && File.Exists(csPath))
                    {
                        _codeAnalysisAsm = alc.LoadFromAssemblyPath(caPath);
                        _csharpAsm = alc.LoadFromAssemblyPath(csPath);
                    }
                }
                catch
                {
                    _codeAnalysisAsm = null;
                    _csharpAsm = null;
                }
            }
            _initialized = true;
        }
    }

    private static string[] CollectReferencePaths()
    {
        var refs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa && tpa.Length > 0)
        {
            foreach (string path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                if (File.Exists(path)) refs.Add(path);
            }
        }
        string lynLoc = typeof(RoslynCompiler).Assembly.Location;
        if (!string.IsNullOrEmpty(lynLoc) && File.Exists(lynLoc)) refs.Add(lynLoc);
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                if (!asm.IsDynamic && !string.IsNullOrEmpty(asm.Location) && File.Exists(asm.Location))
                    refs.Add(asm.Location);
            }
            catch { /* ignore */ }
        }
        return refs.ToArray();
    }

    /// <summary>
    /// SDK folders (named by version, e.g. sdk/9.0.300, sdk/11.0.101), best first: the SDKs whose major version
    /// matches the running runtime, then the rest, each group newest first. Versions are compared as versions:
    /// as strings "9.0.300" sorts after "11.0.101", which picked an older SDK's Roslyn for the .lyncs code.
    /// </summary>
    public static List<string> OrderSdkDirs(IEnumerable<string> dirs, int runtimeMajor)
    {
        static Version Parse(string dir)
        {
            string name = Path.GetFileName(dir.TrimEnd('/', '\\'));
            int dash = name.IndexOfAny(new[] { '-', '+' });
            string core = dash >= 0 ? name[..dash] : name;
            return Version.TryParse(core, out var v) ? v : new Version(0, 0);
        }
        static bool IsPrerelease(string dir) => Path.GetFileName(dir.TrimEnd('/', '\\')).IndexOfAny(new[] { '-', '+' }) >= 0;
        return dirs
            .OrderByDescending(d => Parse(d).Major == runtimeMajor)
            .ThenByDescending(Parse)
            .ThenBy(IsPrerelease)
            .ToList();
    }

    private static string? FindRoslynBinCoreDir()
    {
        var roots = new List<string>();
        string? envRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(envRoot)) roots.Add(envRoot);

        // Walk up from System.Private.CoreLib.dll (typically <dotnet>/shared/Microsoft.NETCore.App/<ver>/)
        try
        {
            string? coreDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
            for (int i = 0; i < 5 && !string.IsNullOrEmpty(coreDir); i++)
            {
                if (Directory.Exists(Path.Combine(coreDir, "sdk")))
                {
                    roots.Add(coreDir);
                    break;
                }
                coreDir = Directory.GetParent(coreDir)?.FullName;
            }
        }
        catch { /* ignore */ }

        roots.Add("/opt/homebrew/opt/dotnet/libexec");
        roots.Add("/usr/local/share/dotnet");
        roots.Add("/usr/share/dotnet");
        roots.Add(@"C:\Program Files\dotnet");

        foreach (string root in roots.Distinct(StringComparer.Ordinal))
        {
            string sdkParent = Path.Combine(root, "sdk");
            if (!Directory.Exists(sdkParent)) continue;
            foreach (string sd in OrderSdkDirs(Directory.GetDirectories(sdkParent), Environment.Version.Major))
            {
                string cand = Path.Combine(sd, "Roslyn", "bincore");
                if (File.Exists(Path.Combine(cand, "Microsoft.CodeAnalysis.CSharp.dll"))
                    || File.Exists(Path.Combine(cand, "csc.dll")))
                {
                    return cand;
                }
            }
        }

        // Last resort: query `dotnet --list-sdks`
        try
        {
            var psi = new ProcessStartInfo("dotnet", "--list-sdks")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            string output = ChildProcess.Run(psi, null, TimeSpan.FromSeconds(15)).Stdout;
            var listed = new List<string>();
            foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                int lb = line.IndexOf('[');
                int rb = line.IndexOf(']');
                if (lb > 0 && rb > lb)
                    listed.Add(Path.Combine(line.Substring(lb + 1, rb - lb - 1).Trim(), line[..lb].Trim()));
            }
            foreach (string sd in OrderSdkDirs(listed, Environment.Version.Major))
            {
                string cand = Path.Combine(sd, "Roslyn", "bincore");
                if (Directory.Exists(cand)) return cand;
            }
        }
        catch { /* ignore */ }

        return null;
    }

    private static byte[] EmitInProcess(
        string assemblyName,
        IReadOnlyList<(string FileName, string SourceCode)> sources,
        Dictionary<string, FileCompiler.CompiledFile> byClassName,
        string outputKind = "DynamicallyLinkedLibrary")
    {
        var ca = _codeAnalysisAsm!;
        var cs = _csharpAsm!;

        Type syntaxTreeType = cs.GetType("Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree", true)!;
        Type parseOptsType = cs.GetType("Microsoft.CodeAnalysis.CSharp.CSharpParseOptions", true)!;
        Type compilationType = cs.GetType("Microsoft.CodeAnalysis.CSharp.CSharpCompilation", true)!;
        Type compOptsType = cs.GetType("Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions", true)!;
        Type baseSyntaxTreeType = ca.GetType("Microsoft.CodeAnalysis.SyntaxTree", true)!;
        Type metadataRefType = ca.GetType("Microsoft.CodeAnalysis.MetadataReference", true)!;
        Type outputKindType = ca.GetType("Microsoft.CodeAnalysis.OutputKind", true)!;
        Type emitOptsType = ca.GetType("Microsoft.CodeAnalysis.Emit.EmitOptions", true)!;
        Type debugFmtType = ca.GetType("Microsoft.CodeAnalysis.Emit.DebugInformationFormat", true)!;
        Type diagSeverityType = ca.GetType("Microsoft.CodeAnalysis.DiagnosticSeverity", true)!;

        // ParseOptions.Default
        object? defaultParseOpts = parseOptsType.GetProperty("Default", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        MethodInfo parseTextMethod = syntaxTreeType.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .First(m => m.Name == "ParseText"
                && m.GetParameters().Length >= 3
                && m.GetParameters()[0].ParameterType == typeof(string)
                && m.GetParameters()[1].ParameterType == parseOptsType
                && m.GetParameters()[2].ParameterType == typeof(string));

        var treesList = Array.CreateInstance(baseSyntaxTreeType, sources.Count);
        for (int i = 0; i < sources.Count; i++)
        {
            var pInfos = parseTextMethod.GetParameters();
            var invokeArgs = new object?[pInfos.Length];
            invokeArgs[0] = sources[i].SourceCode;
            invokeArgs[1] = defaultParseOpts;
            invokeArgs[2] = sources[i].FileName;
            for (int pi = 3; pi < pInfos.Length; pi++)
            {
                if (pInfos[pi].ParameterType == typeof(Encoding)) invokeArgs[pi] = Encoding.UTF8;
                else invokeArgs[pi] = pInfos[pi].HasDefaultValue ? pInfos[pi].DefaultValue : null;
            }
            object tree = parseTextMethod.Invoke(null, invokeArgs)!;
            treesList.SetValue(tree, i);
        }

        // MetadataReferences
        MethodInfo createFromFile = metadataRefType.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .First(m => m.Name == "CreateFromFile" && m.GetParameters().Length >= 1 && m.GetParameters()[0].ParameterType == typeof(string));
        var refsArray = Array.CreateInstance(metadataRefType, _referencePaths!.Length);
        for (int i = 0; i < _referencePaths.Length; i++)
        {
            var pInfos = createFromFile.GetParameters();
            var invokeArgs = new object?[pInfos.Length];
            invokeArgs[0] = _referencePaths[i];
            for (int pi = 1; pi < pInfos.Length; pi++)
                invokeArgs[pi] = pInfos[pi].HasDefaultValue ? pInfos[pi].DefaultValue : null;
            refsArray.SetValue(createFromFile.Invoke(null, invokeArgs)!, i);
        }

        // CSharpCompilationOptions(OutputKind)
        object dllKind = Enum.Parse(outputKindType, outputKind);
        ConstructorInfo optsCtor = compOptsType.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .OrderBy(c => c.GetParameters().Length)
            .First(c => c.GetParameters().Length >= 1 && c.GetParameters()[0].ParameterType == outputKindType);
        var optParams = optsCtor.GetParameters();
        var optArgs = new object?[optParams.Length];
        optArgs[0] = dllKind;
        for (int pi = 1; pi < optParams.Length; pi++)
            optArgs[pi] = optParams[pi].HasDefaultValue ? optParams[pi].DefaultValue : null;
        object compOpts = optsCtor.Invoke(optArgs);

        // CSharpCompilation.Create(assemblyName, syntaxTrees, references, options)
        MethodInfo createComp = compilationType.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .First(m => m.Name == "Create" && m.GetParameters().Length == 4);
        object compilation = createComp.Invoke(null, new object?[] { assemblyName, treesList, refsArray, compOpts })!;

        // EmitOptions with DebugInformationFormat.Embedded
        object embeddedPdb = Enum.Parse(debugFmtType, "Embedded");
        ConstructorInfo emitCtor = emitOptsType.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .First(c => c.GetParameters().Any(p => p.ParameterType == debugFmtType));
        var emitParams = emitCtor.GetParameters();
        var emitCtorArgs = new object?[emitParams.Length];
        for (int pi = 0; pi < emitParams.Length; pi++)
        {
            if (emitParams[pi].ParameterType == debugFmtType) emitCtorArgs[pi] = embeddedPdb;
            else emitCtorArgs[pi] = emitParams[pi].HasDefaultValue ? emitParams[pi].DefaultValue : null;
        }
        object emitOpts = emitCtor.Invoke(emitCtorArgs);

        using var peStream = new MemoryStream();
        MethodInfo emitMethod = compilation.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .First(m => m.Name == "Emit"
                && m.GetParameters().Length >= 6
                && m.GetParameters()[0].ParameterType == typeof(Stream)
                && m.GetParameters().Any(p => p.ParameterType == emitOptsType));
        var emParams = emitMethod.GetParameters();
        var emArgs = new object?[emParams.Length];
        emArgs[0] = peStream;
        for (int pi = 1; pi < emParams.Length; pi++)
        {
            if (emParams[pi].ParameterType == emitOptsType) emArgs[pi] = emitOpts;
            else emArgs[pi] = emParams[pi].HasDefaultValue ? emParams[pi].DefaultValue : null;
        }
        object emitResult = emitMethod.Invoke(compilation, emArgs)!;
        bool success = (bool)emitResult.GetType().GetProperty("Success")!.GetValue(emitResult)!;

        if (!success)
        {
            object errorSeverity = Enum.Parse(diagSeverityType, "Error");
            var diagnostics = (System.Collections.IEnumerable)emitResult.GetType().GetProperty("Diagnostics")!.GetValue(emitResult)!;
            var errMessages = new List<string>();
            string firstFile = "<lyncs>";
            int firstLine = 1;
            int firstCol = 1;
            bool capturedFirst = false;

            foreach (object diag in diagnostics)
            {
                object sev = diag.GetType().GetProperty("Severity")!.GetValue(diag)!;
                if (!sev.Equals(errorSeverity)) continue;
                string id = diag.GetType().GetProperty("Id")!.GetValue(diag)?.ToString() ?? "CS0000";
                string msg = diag.GetType().GetMethod("GetMessage", new[] { typeof(IFormatProvider) })?.Invoke(diag, new object?[] { null })?.ToString()
                    ?? diag.ToString() ?? "";
                object loc = diag.GetType().GetProperty("Location")!.GetValue(diag)!;
                object lineSpan = loc.GetType().GetMethod("GetLineSpan")!.Invoke(loc, null)!;
                string path = lineSpan.GetType().GetProperty("Path")!.GetValue(lineSpan)?.ToString() ?? "";
                object startPos = lineSpan.GetType().GetProperty("StartLinePosition")!.GetValue(lineSpan)!;
                int genLine = (int)startPos.GetType().GetProperty("Line")!.GetValue(startPos)! + 1;
                int genCol = (int)startPos.GetType().GetProperty("Character")!.GetValue(startPos)! + 1;

                var mapped = MapGeneratedLocation(path, genLine, genCol, byClassName);
                if (!capturedFirst)
                {
                    firstFile = mapped.File;
                    firstLine = mapped.Line;
                    firstCol = mapped.Col;
                    capturedFirst = true;
                }
                errMessages.Add($"{mapped.File}:{mapped.Line}:{mapped.Col}: {id}: {msg}");
            }

            throw new LynErrors.CompileError(
                errMessages.Count > 0 ? string.Join("\n", errMessages) : "C# compilation failed",
                firstFile, firstLine, firstCol);
        }

        return peStream.ToArray();
    }

    /// <summary>A problem Roslyn found, in generated-code coordinates (0-based offsets, 1-based line and column).</summary>
    public sealed record CheckDiagnostic(string Id, string Message, bool IsError, int Line, int Column, int Start, int End);

    /// <summary>Whether <see cref="Check"/> can run here: the SDK's Roslyn assemblies load in-process.</summary>
    public static bool CanCheck
    {
        get
        {
            EnsureRoslyn();
            return _codeAnalysisAsm is not null && _csharpAsm is not null;
        }
    }

    private static object? _checkBase;

    /// <summary>
    /// Type-checks the sources together, as a build would compile them, without emitting anything, and returns the
    /// errors and warnings in <paramref name="onlyFile"/> (one of the sources' names). Null when Roslyn can't load
    /// in-process. Nullable annotations are on, as in a csc build (-nullable:enable).
    /// </summary>
    public static List<CheckDiagnostic>? Check(IReadOnlyList<(string FileName, string SourceCode)> sources, string onlyFile, CancellationToken cancel = default)
    {
        if (!CanCheck) return null;
        var ca = _codeAnalysisAsm!;
        var cs = _csharpAsm!;
        Type syntaxTreeType = cs.GetType("Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree", true)!;
        Type parseOptsType = cs.GetType("Microsoft.CodeAnalysis.CSharp.CSharpParseOptions", true)!;
        Type compilationType = cs.GetType("Microsoft.CodeAnalysis.CSharp.CSharpCompilation", true)!;
        Type compOptsType = cs.GetType("Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions", true)!;
        Type baseSyntaxTreeType = ca.GetType("Microsoft.CodeAnalysis.SyntaxTree", true)!;
        Type metadataRefType = ca.GetType("Microsoft.CodeAnalysis.MetadataReference", true)!;
        Type outputKindType = ca.GetType("Microsoft.CodeAnalysis.OutputKind", true)!;
        Type nullableType = ca.GetType("Microsoft.CodeAnalysis.NullableContextOptions", true)!;

        object? defaultParseOpts = parseOptsType.GetProperty("Default", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        MethodInfo parseTextMethod = syntaxTreeType.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .First(m => m.Name == "ParseText"
                && m.GetParameters().Length >= 3
                && m.GetParameters()[0].ParameterType == typeof(string)
                && m.GetParameters()[1].ParameterType == parseOptsType
                && m.GetParameters()[2].ParameterType == typeof(string));
        var trees = Array.CreateInstance(baseSyntaxTreeType, sources.Count);
        for (int i = 0; i < sources.Count; i++)
        {
            var pInfos = parseTextMethod.GetParameters();
            var args = new object?[pInfos.Length];
            args[0] = sources[i].SourceCode;
            args[1] = defaultParseOpts;
            args[2] = sources[i].FileName;
            for (int pi = 3; pi < pInfos.Length; pi++)
            {
                if (pInfos[pi].ParameterType == typeof(Encoding)) args[pi] = Encoding.UTF8;
                else if (pInfos[pi].ParameterType == typeof(CancellationToken)) args[pi] = cancel;
                else args[pi] = pInfos[pi].HasDefaultValue ? pInfos[pi].DefaultValue : null;
            }
            trees.SetValue(parseTextMethod.Invoke(null, args)!, i);
        }

        // A compilation with the references and no code, made once: each check adds its trees to it, which keeps
        // the symbols Roslyn made for the referenced assemblies (a new compilation would bind them all again)
        if (_checkBase is null)
        {
            MethodInfo createFromFile = metadataRefType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .First(m => m.Name == "CreateFromFile" && m.GetParameters().Length >= 1 && m.GetParameters()[0].ParameterType == typeof(string));
            var refs = Array.CreateInstance(metadataRefType, _referencePaths!.Length);
            for (int i = 0; i < _referencePaths.Length; i++)
            {
                var pInfos = createFromFile.GetParameters();
                var args = new object?[pInfos.Length];
                args[0] = _referencePaths[i];
                for (int pi = 1; pi < pInfos.Length; pi++) args[pi] = pInfos[pi].HasDefaultValue ? pInfos[pi].DefaultValue : null;
                refs.SetValue(createFromFile.Invoke(null, args)!, i);
            }

            ConstructorInfo optsCtor = compOptsType.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                .OrderBy(c => c.GetParameters().Length)
                .First(c => c.GetParameters().Length >= 1 && c.GetParameters()[0].ParameterType == outputKindType);
            var optParams = optsCtor.GetParameters();
            var optArgs = new object?[optParams.Length];
            optArgs[0] = Enum.Parse(outputKindType, "DynamicallyLinkedLibrary");
            for (int pi = 1; pi < optParams.Length; pi++) optArgs[pi] = optParams[pi].HasDefaultValue ? optParams[pi].DefaultValue : null;
            object compOpts = optsCtor.Invoke(optArgs);
            MethodInfo? withNullable = compOptsType.GetMethod("WithNullableContextOptions", new[] { nullableType });
            if (withNullable is not null) compOpts = withNullable.Invoke(compOpts, new[] { Enum.Parse(nullableType, "Enable") })!;

            MethodInfo createComp = compilationType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .First(m => m.Name == "Create" && m.GetParameters().Length == 4);
            _checkBase = createComp.Invoke(null, new object?[] { "LynLspCheck", Array.CreateInstance(baseSyntaxTreeType, 0), refs, compOpts })!;
        }
        MethodInfo addTrees = _checkBase.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .First(m => m.Name == "AddSyntaxTrees" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.IsArray);
        object compilation = addTrees.Invoke(_checkBase, new object?[] { trees })!;
        MethodInfo getDiags = compilation.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .First(m => m.Name == "GetDiagnostics" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(CancellationToken));
        var diagnostics = (System.Collections.IEnumerable)getDiags.Invoke(compilation, new object?[] { cancel })!;

        var found = new List<CheckDiagnostic>();
        foreach (object diag in diagnostics)
        {
            Type dt = diag.GetType();
            string sev = dt.GetProperty("Severity")!.GetValue(diag)!.ToString()!;
            if (sev != "Error" && sev != "Warning") continue;
            if (dt.GetProperty("IsSuppressed")?.GetValue(diag) is true) continue;
            object loc = dt.GetProperty("Location")!.GetValue(diag)!;
            object? tree = loc.GetType().GetProperty("SourceTree")!.GetValue(loc);
            string? path = tree?.GetType().GetProperty("FilePath")?.GetValue(tree)?.ToString();
            if (!string.Equals(path, onlyFile, StringComparison.Ordinal)) continue;
            object span = loc.GetType().GetProperty("SourceSpan")!.GetValue(loc)!;
            int start = (int)span.GetType().GetProperty("Start")!.GetValue(span)!;
            int end = (int)span.GetType().GetProperty("End")!.GetValue(span)!;
            object lineSpan = loc.GetType().GetMethod("GetLineSpan")!.Invoke(loc, null)!;
            object startPos = lineSpan.GetType().GetProperty("StartLinePosition")!.GetValue(lineSpan)!;
            int line = (int)startPos.GetType().GetProperty("Line")!.GetValue(startPos)! + 1;
            int col = (int)startPos.GetType().GetProperty("Character")!.GetValue(startPos)! + 1;
            string id = dt.GetProperty("Id")!.GetValue(diag)?.ToString() ?? "CS0000";
            string msg = dt.GetMethod("GetMessage", new[] { typeof(IFormatProvider) })?.Invoke(diag, new object?[] { null })?.ToString() ?? diag.ToString() ?? "";
            found.Add(new CheckDiagnostic(id, msg, sev == "Error", line, col, start, end));
        }
        return found;
    }

    private static readonly Regex CscErrRe = new(@"^(.+?)\((\d+),(\d+)\):\s*error\s+(CS\d+):\s*(.+)$", RegexOptions.Compiled);

    internal static byte[] EmitViaCscProcess(
        string assemblyName,
        IReadOnlyList<(string FileName, string SourceCode)> sources,
        Dictionary<string, FileCompiler.CompiledFile> byClassName)
    {
        // 0700 from the start: another local user who could write here could swap the assembly loaded below
        string tmpDir = Directory.CreateTempSubdirectory("lyncs-build-").FullName;
        try
        {
            string outDll = Path.Combine(tmpDir, assemblyName + ".dll");
            string rspPath = Path.Combine(tmpDir, "build.rsp");
            var rsp = new StringBuilder();
            rsp.AppendLine("-target:library");
            rsp.AppendLine("-debug:embedded");
            rsp.AppendLine("-nullable:enable");
            rsp.AppendLine($"-out:\"{outDll}\"");
            foreach (string r in _referencePaths!)
                rsp.AppendLine($"-r:\"{r}\"");
            // Generated files keep their names (errors are mapped back by them). The project's own src/*.cs come with a full
            // path, which Path.Combine would return as it is: the copy would overwrite the original.
            int copy = 0;
            var copies = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (fn, code) in sources)
            {
                string srcPath = Path.Combine(tmpDir, Path.IsPathRooted(fn) || Path.GetFileName(fn) != fn ? $"src{copy++}.cs" : fn);
                copies[srcPath] = fn;
                File.WriteAllText(srcPath, code, Encoding.UTF8);
                rsp.AppendLine($"\"{srcPath}\"");
            }
            File.WriteAllText(rspPath, rsp.ToString(), Encoding.UTF8);

            string cscDll = Path.Combine(_roslynBinCoreDir!, "csc.dll");
            var psi = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            psi.ArgumentList.Add("exec");
            psi.ArgumentList.Add(cscDll);
            psi.ArgumentList.Add("@" + rspPath);
            var run = ChildProcess.Run(psi, null, TimeSpan.FromMinutes(5));
            string stdout = run.Stdout;
            string stderr = run.Stderr;

            if (run.ExitCode != 0 || !File.Exists(outDll))
            {
                string combined = (stdout + "\n" + stderr).Trim();
                foreach (string line in combined.Split('\n'))
                {
                    var m = CscErrRe.Match(line.Trim());
                    if (m.Success)
                    {
                        var mapped = MapGeneratedLocation(copies.GetValueOrDefault(m.Groups[1].Value, m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), byClassName);
                        throw new LynErrors.CompileError($"{m.Groups[4].Value}: {m.Groups[5].Value}", mapped.File, mapped.Line, mapped.Col);
                    }
                }
                throw new LynErrors.CompileError("C# compilation failed:\n" + combined, "<lyncs>", 1, 1);
            }

            return File.ReadAllBytes(outDll);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { /* best-effort cleanup */ }
        }
    }

    private static (string File, int Line, int Col) MapGeneratedLocation(
        string genPath, int genLine, int genCol, Dictionary<string, FileCompiler.CompiledFile> byClassName)
    {
        string stem = Path.GetFileNameWithoutExtension(genPath ?? "");
        if (byClassName.TryGetValue(stem, out var cf))
        {
            int srcLine = cf.SourceLine(genLine);
            if (srcLine > 0) return (cf.File, srcLine, genCol);
            return (cf.File, 1, 1);
        }
        return (string.IsNullOrEmpty(genPath) ? "<lyncs>" : genPath, Math.Max(1, genLine), Math.Max(1, genCol));
    }
}
