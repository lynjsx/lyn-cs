using System.Collections.Concurrent;
using System.Text;
using Lyn.Compiler;
using Lyn.Json;

namespace Lyn.Lsp;

/// <summary>
/// Built-in zero-dependency Language Server Protocol (LSP 3.17) server for .lyncs files (`lyncs lsp`).
/// Supports initialize, didOpen/didChange/didSave/didClose, live diagnostics, completions, hover, documentSymbol, and definition.
/// </summary>
public sealed class LspServer
{
    private static readonly (string Name, string Detail, string Doc)[] BuiltinSymbols =
    {
        ("state", "T state(T initial)", "Declare reactive component state at top level of a component."),
        ("context", "T context(string key, T fallback)", "Read and subscribe to shared cross-island context."),
        ("live", "T live(string channel, T initial)", "Subscribe to realtime LiveHub updates with automatic SSR + browser re-fetch."),
        ("call", "LynCall call(string urlOrCallback, Dict? opts)", "Reactive async fetch / multipart upload wrapper with .data, .status, .error, .errorData, .code, .loading, .progress, .run()."),
        ("validate", "Dict validate(Dict data, Dictionary<string,string> rules)", "Validate input rules and throw HTTP 422 ValidationError with field errors."),
        ("isAllowed", "bool isAllowed(string permission)", "Check granular RBAC permission in SSR and browser hydration."),
        ("navigate", "void navigate(string url, Dict? opts)", "Navigate via SPA swap, shallow URL update (shallow: true), or full reload."),
        ("liveNotify", "LiveEvent liveNotify(string channel, object? payload)", "Broadcast an update to subscribed live() islands."),
        ("dispatch", "string dispatch(string jobName, Dict? payload)", "Dispatch a durable background job and return its tracking ID."),
        ("jobProgress", "Dict? jobProgress(string jobId)", "Read live progress snapshot for a queued job."),
        ("zIndexNext", "int zIndexNext(string layer)", "Allocate next semantic stacking z-index (modal, popover, toast, tooltip)."),
        ("Page.title", "void Page.title(string title)", "Set reactive page <title> (updates document.title automatically on state changes)."),
        ("Page.meta", "void Page.meta(string name, string content)", "Emit <meta> tag into page <head>."),
        ("Page.redirect", "void Page.redirect(string url, int status = 302)", "Redirect the current page request.")
    };

    private readonly ConcurrentDictionary<string, string> _docs = new(StringComparer.Ordinal);
    private bool _shutdown;

    /// <summary>After an edit, the C# check runs once typing pauses this long (didOpen and didSave check at once).</summary>
    public const int ChangeDebounceMs = 300;
    /// <summary>A C# check that takes longer is given up: the page then shows Lyn's own findings only.</summary>
    public const int HostCheckTimeoutMs = 20000;
    /// <summary>The timeout in use (tests shorten it).</summary>
    internal static int HostCheckTimeout = HostCheckTimeoutMs;

    // While Run serves a stream, C# checks run off the request path and publish when they finish; without it
    // (HandleMessage called directly) they run inline, so the result is in what HandleMessage returns.
    private volatile Stream? _asyncOut;
    private readonly object _writeLock = new();
    private readonly ConcurrentDictionary<string, long> _generations = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _pending = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private static int _loggedNoRoslyn;

    /// <summary>False: only Lyn's own compiler runs (no C# compiler check).</summary>
    public bool HostChecks { get; set; } = true;

    public void RunStdio() => Run(Console.OpenStandardInput(), Console.OpenStandardOutput());

    public void Run(Stream input, Stream output)
    {
        _asyncOut = output;
        try
        {
            while (true)
            {
                string? msgJson = ReadMessage(input);
                if (msgJson is null) break;
                var msg = LynJson.ParseObject(msgJson);
                var responses = HandleMessage(msg);
                foreach (var resp in responses) WriteMessage(output, resp);
                if (_shutdown && Equals(msg.GetValueOrDefault("method"), "exit")) break;
            }
        }
        finally
        {
            _asyncOut = null;
            foreach (var kv in _pending) kv.Value.Cancel();
            _pending.Clear();
        }
    }

    public List<Dictionary<string, object?>> HandleMessage(Dictionary<string, object?> msg)
    {
        var outMsgs = new List<Dictionary<string, object?>>();
        string method = msg.GetValueOrDefault("method")?.ToString() ?? "";
        object? id = msg.GetValueOrDefault("id");
        var paramMap = msg.GetValueOrDefault("params") as Dictionary<string, object?> ?? new Dictionary<string, object?>();

        switch (method)
        {
            case "initialize":
                outMsgs.Add(Result(id, new Dictionary<string, object?>
                {
                    ["capabilities"] = new Dictionary<string, object?>
                    {
                        ["textDocumentSync"] = 1,
                        ["completionProvider"] = new Dictionary<string, object?> { ["triggerCharacters"] = new[] { ".", "<", "[", "\"" } },
                        ["hoverProvider"] = true,
                        ["documentSymbolProvider"] = true,
                        ["definitionProvider"] = true
                    },
                    ["serverInfo"] = new Dictionary<string, object?> { ["name"] = "lyn-cs-lsp", ["version"] = LynConfig.Version }
                }));
                break;

            case "shutdown":
                _shutdown = true;
                outMsgs.Add(Result(id, null));
                break;

            case "textDocument/didOpen":
            {
                var td = paramMap.GetValueOrDefault("textDocument") as Dictionary<string, object?>;
                string uri = td?.GetValueOrDefault("uri")?.ToString() ?? "";
                string text = td?.GetValueOrDefault("text")?.ToString() ?? "";
                _docs[uri] = text;
                AddIfAny(outMsgs, PublishDiagnostics(uri, text, 0));
                break;
            }

            case "textDocument/didChange":
            {
                var td = paramMap.GetValueOrDefault("textDocument") as Dictionary<string, object?>;
                string uri = td?.GetValueOrDefault("uri")?.ToString() ?? "";
                if (paramMap.GetValueOrDefault("contentChanges") is List<object?> changes && changes.Count > 0
                    && changes[^1] is Dictionary<string, object?> lastChange)
                {
                    string text = lastChange.GetValueOrDefault("text")?.ToString() ?? "";
                    _docs[uri] = text;
                    AddIfAny(outMsgs, PublishDiagnostics(uri, text, ChangeDebounceMs));
                }
                break;
            }

            case "textDocument/didSave":
            {
                var td = paramMap.GetValueOrDefault("textDocument") as Dictionary<string, object?>;
                string uri = td?.GetValueOrDefault("uri")?.ToString() ?? "";
                if (paramMap.GetValueOrDefault("text") is string saved) _docs[uri] = saved;
                if (_docs.TryGetValue(uri, out var text)) AddIfAny(outMsgs, PublishDiagnostics(uri, text, 0));
                break;
            }

            case "textDocument/didClose":
            {
                var td = paramMap.GetValueOrDefault("textDocument") as Dictionary<string, object?>;
                string uri = td?.GetValueOrDefault("uri")?.ToString() ?? "";
                _docs.TryRemove(uri, out _);
                _generations.AddOrUpdate(uri, 1, (_, g) => g + 1);
                if (_pending.TryRemove(uri, out var closing)) closing.Cancel();
                outMsgs.Add(new Dictionary<string, object?>
                {
                    ["jsonrpc"] = "2.0", ["method"] = "textDocument/publishDiagnostics",
                    ["params"] = new Dictionary<string, object?> { ["uri"] = uri, ["diagnostics"] = new List<object?>() }
                });
                break;
            }

            case "textDocument/completion":
                outMsgs.Add(Result(id, CompletionItems(paramMap)));
                break;

            case "textDocument/hover":
                outMsgs.Add(Result(id, HoverAt(paramMap)));
                break;

            case "textDocument/documentSymbol":
                outMsgs.Add(Result(id, DocumentSymbols(paramMap)));
                break;

            case "textDocument/definition":
                outMsgs.Add(Result(id, DefinitionAt(paramMap)));
                break;

            default:
                if (id is not null) outMsgs.Add(Result(id, null));
                break;
        }
        return outMsgs;
    }

    private static void AddIfAny(List<Dictionary<string, object?>> list, Dictionary<string, object?>? msg)
    {
        if (msg is not null) list.Add(msg);
    }

    private static Dictionary<string, object?> Diagnostic(int line, int col, int endCol, int severity, string message, string source) => new()
    {
        ["range"] = new Dictionary<string, object?>
        {
            ["start"] = new Dictionary<string, object?> { ["line"] = line, ["character"] = col },
            ["end"] = new Dictionary<string, object?> { ["line"] = line, ["character"] = Math.Max(endCol, col + 1) }
        },
        ["severity"] = severity,
        ["source"] = source,
        ["message"] = message
    };

    private static Dictionary<string, object?> Publication(string uri, List<Dictionary<string, object?>> diags) => new()
    {
        ["jsonrpc"] = "2.0",
        ["method"] = "textDocument/publishDiagnostics",
        ["params"] = new Dictionary<string, object?> { ["uri"] = uri, ["diagnostics"] = diags }
    };

    /// <summary>
    /// Lyn's own compiler runs at once; when it accepts the page, the C# compiler checks the code it generates
    /// (undeclared names, syntax and type errors in the page's C#). The page's diagnostics are published once,
    /// with both. Returns the publication when it is ready now, or null when a background check will send it.
    /// </summary>
    private Dictionary<string, object?>? PublishDiagnostics(string uri, string text, int delayMs)
    {
        long gen = _generations.AddOrUpdate(uri, 1, (_, g) => g + 1);
        if (_pending.TryRemove(uri, out var previous)) previous.Cancel();

        var diags = new List<Dictionary<string, object?>>();
        string path = UriToPath(uri);
        bool isFile = uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
        FileCompiler.CompiledFile? cf = null;
        try
        {
            cf = FileCompiler.CompileSource(text, path, HostCheck.ClassName, FileCompiler.ProjectServerFunctionsAround(path));
        }
        catch (LynErrors.CompileError ce)
        {
            diags.Add(Diagnostic(Math.Max(0, ce.Line - 1), Math.Max(0, ce.Column - 1), Math.Max(0, ce.Column - 1) + 1, 1, ce.Message, "lyn-cs"));
        }
        if (cf is null || !HostChecks || !RoslynAvailable()) return Publication(uri, diags);

        string? root = isFile ? HostCheck.ProjectRoot(path) : null;
        if (_asyncOut is null) return Publication(uri, HostDiagnostics(cf, text, root, CancellationToken.None));

        var cts = new CancellationTokenSource();
        _pending[uri] = cts;
        var compiled = cf;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0) await Task.Delay(delayMs, cts.Token).ConfigureAwait(false);
                await _checkGate.WaitAsync(cts.Token).ConfigureAwait(false);
                List<Dictionary<string, object?>> found;
                try
                {
                    if (!IsCurrent(uri, gen)) return;
                    var work = Task.Run(() => HostDiagnostics(compiled, text, root, cts.Token));
                    try
                    {
                        found = await work.WaitAsync(TimeSpan.FromMilliseconds(HostCheckTimeout), cts.Token).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        cts.Cancel();
                        Console.Error.WriteLine($"lyn-cs lsp: the C# check took over {HostCheckTimeout} ms on {uri}; showing Lyn's own diagnostics only");
                        found = new List<Dictionary<string, object?>>();
                    }
                }
                finally
                {
                    _checkGate.Release();
                }
                if (!IsCurrent(uri, gen)) return; // the page changed meanwhile: a newer check follows
                var output = _asyncOut;
                if (output is not null) WriteMessage(output, Publication(uri, found));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Console.Error.WriteLine("lyn-cs lsp: C# check failed: " + ex.Message); }
            finally
            {
                _pending.TryRemove(new KeyValuePair<string, CancellationTokenSource>(uri, cts));
            }
        });
        return null;
    }

    private bool IsCurrent(string uri, long gen) => _generations.TryGetValue(uri, out long now) && now == gen;

    private static bool RoslynAvailable()
    {
        if (RoslynCompiler.CanCheck) return true;
        if (Interlocked.Exchange(ref _loggedNoRoslyn, 1) == 0)
            Console.Error.WriteLine("lyn-cs lsp: the .NET SDK's Roslyn compiler doesn't load here; only Lyn's own errors are reported. Install the .NET SDK to see the C# compiler's.");
        return false;
    }

    /// <summary>The C# compiler's findings in a compiled page, as LSP diagnostics (empty when it finds nothing or can't run).</summary>
    private static List<Dictionary<string, object?>> HostDiagnostics(FileCompiler.CompiledFile cf, string text, string? root, CancellationToken cancel)
    {
        var list = new List<Dictionary<string, object?>>();
        try
        {
            foreach (var p in HostCheck.Check(cf, text, root, cancel) ?? new List<HostCheck.Problem>())
                list.Add(Diagnostic(p.Line - 1, p.Column - 1, p.EndColumn - 1, p.IsError ? 1 : 2, p.Message, "csharp"));
        }
        catch (OperationCanceledException) { throw; }
        // Roslyn is called through reflection: a cancelled check (a newer edit, a close, the timeout) arrives wrapped
        catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is OperationCanceledException oce)
        {
            throw new OperationCanceledException(oce.Message, oce, oce.CancellationToken);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("lyn-cs lsp: C# check failed: " + ex.Message);
        }
        return list;
    }

    /// <summary>
    /// The diagnostics for a page's text, as the language server publishes them (Lyn's compiler, then the C#
    /// compiler): for tests and tools. <paramref name="path"/> places the page in its project (src/*.cs, other pages).
    /// </summary>
    public static List<Dictionary<string, object?>> DiagnosticsFor(string path, string text)
    {
        var s = new LspServer();
        var pub = s.PublishDiagnostics(new Uri(Path.GetFullPath(path)).AbsoluteUri, text, 0)!;
        return (List<Dictionary<string, object?>>)((Dictionary<string, object?>)pub["params"]!)["diagnostics"]!;
    }

    private List<Dictionary<string, object?>> CompletionItems(Dictionary<string, object?> paramMap)
    {
        var items = BuiltinSymbols.Select(b => new Dictionary<string, object?>
        {
            ["label"] = b.Name, ["kind"] = 3, ["detail"] = b.Detail, ["documentation"] = b.Doc
        }).ToList();

        string uri = (paramMap.GetValueOrDefault("textDocument") as Dictionary<string, object?>)?.GetValueOrDefault("uri")?.ToString() ?? "";
        if (_docs.TryGetValue(uri, out var text))
        {
            try
            {
                var an = new Analyzer(text, UriToPath(uri)).Analyze();
                foreach (var c in an.Components)
                    items.Add(new Dictionary<string, object?> { ["label"] = c.Name, ["kind"] = 7, ["detail"] = $"Component <{c.Name} />" });
                foreach (var f in an.Functions)
                    items.Add(new Dictionary<string, object?> { ["label"] = f.Name, ["kind"] = 3, ["detail"] = $"{f.ReturnType} {f.Name}()" });
            }
            catch { /* partial syntax while typing */ }
        }
        return items;
    }

    private Dictionary<string, object?>? HoverAt(Dictionary<string, object?> paramMap)
    {
        string word = WordAtPosition(paramMap);
        if (word.Length == 0) return null;
        var hit = BuiltinSymbols.FirstOrDefault(b => b.Name == word || b.Name.EndsWith("." + word, StringComparison.Ordinal));
        if (hit.Name is not null)
        {
            return new Dictionary<string, object?>
            {
                ["contents"] = new Dictionary<string, object?> { ["kind"] = "markdown", ["value"] = $"```csharp\n{hit.Detail}\n```\n{hit.Doc}" }
            };
        }
        return null;
    }

    private List<Dictionary<string, object?>> DocumentSymbols(Dictionary<string, object?> paramMap)
    {
        string uri = (paramMap.GetValueOrDefault("textDocument") as Dictionary<string, object?>)?.GetValueOrDefault("uri")?.ToString() ?? "";
        var syms = new List<Dictionary<string, object?>>();
        if (!_docs.TryGetValue(uri, out var text)) return syms;
        try
        {
            var an = new Analyzer(text, UriToPath(uri)).Analyze();
            foreach (var c in an.Components) syms.Add(MakeSymbol(c.Name, 5, c.Line));
            foreach (var f in an.Functions) syms.Add(MakeSymbol(f.Name, 12, f.Line));
        }
        catch { /* ignore */ }
        return syms;
    }

    private Dictionary<string, object?>? DefinitionAt(Dictionary<string, object?> paramMap)
    {
        string uri = (paramMap.GetValueOrDefault("textDocument") as Dictionary<string, object?>)?.GetValueOrDefault("uri")?.ToString() ?? "";
        string word = WordAtPosition(paramMap);
        if (word.Length == 0 || !_docs.TryGetValue(uri, out var text)) return null;
        try
        {
            var an = new Analyzer(text, UriToPath(uri)).Analyze();
            int? line = an.Components.FirstOrDefault(c => c.Name == word)?.Line
                ?? an.Functions.FirstOrDefault(f => f.Name == word)?.Line;
            if (line.HasValue)
            {
                int l = Math.Max(0, line.Value - 1);
                return new Dictionary<string, object?>
                {
                    ["uri"] = uri,
                    ["range"] = new Dictionary<string, object?>
                    {
                        ["start"] = new Dictionary<string, object?> { ["line"] = l, ["character"] = 0 },
                        ["end"] = new Dictionary<string, object?> { ["line"] = l, ["character"] = word.Length }
                    }
                };
            }
        }
        catch { /* ignore */ }
        return null;
    }

    private string WordAtPosition(Dictionary<string, object?> paramMap)
    {
        string uri = (paramMap.GetValueOrDefault("textDocument") as Dictionary<string, object?>)?.GetValueOrDefault("uri")?.ToString() ?? "";
        var pos = paramMap.GetValueOrDefault("position") as Dictionary<string, object?>;
        if (!_docs.TryGetValue(uri, out var text) || pos is null) return "";
        int line = Convert.ToInt32(pos.GetValueOrDefault("line") ?? 0);
        int ch = Convert.ToInt32(pos.GetValueOrDefault("character") ?? 0);
        string[] lines = text.Split('\n');
        if (line < 0 || line >= lines.Length) return "";
        string row = lines[line];
        int start = Math.Clamp(ch, 0, row.Length);
        int end = start;
        while (start > 0 && (char.IsLetterOrDigit(row[start - 1]) || row[start - 1] == '_')) start--;
        while (end < row.Length && (char.IsLetterOrDigit(row[end]) || row[end] == '_')) end++;
        return row.Substring(start, end - start);
    }

    private static Dictionary<string, object?> MakeSymbol(string name, int kind, int line)
    {
        int l = Math.Max(0, line - 1);
        var range = new Dictionary<string, object?>
        {
            ["start"] = new Dictionary<string, object?> { ["line"] = l, ["character"] = 0 },
            ["end"] = new Dictionary<string, object?> { ["line"] = l, ["character"] = name.Length }
        };
        return new Dictionary<string, object?> { ["name"] = name, ["kind"] = kind, ["range"] = range, ["selectionRange"] = range };
    }

    private static Dictionary<string, object?> Result(object? id, object? result) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    private static string UriToPath(string uri)
    {
        try
        {
            return uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(new Uri(uri).LocalPath) : uri;
        }
        catch (UriFormatException)
        {
            return uri;
        }
    }

    private static string? ReadMessage(Stream input)
    {
        int contentLength = -1;
        var lineBuf = new List<byte>();
        while (true)
        {
            lineBuf.Clear();
            int b;
            while ((b = input.ReadByte()) >= 0)
            {
                if (b == '\n') break;
                if (b != '\r') lineBuf.Add((byte)b);
            }
            if (b < 0 && lineBuf.Count == 0) return null;
            string line = Encoding.ASCII.GetString(lineBuf.ToArray());
            if (line.Length == 0) break;
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                int.TryParse(line[15..].Trim(), out contentLength);
        }
        if (contentLength <= 0) return null;
        byte[] payload = new byte[contentLength];
        int read = 0;
        while (read < contentLength)
        {
            int n = input.Read(payload, read, contentLength - read);
            if (n <= 0) return null;
            read += n;
        }
        return Encoding.UTF8.GetString(payload);
    }

    private void WriteMessage(Stream output, Dictionary<string, object?> msg)
    {
        byte[] body = Encoding.UTF8.GetBytes(LynJson.Stringify(msg));
        byte[] hdr = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        lock (_writeLock)
        {
            output.Write(hdr, 0, hdr.Length);
            output.Write(body, 0, body.Length);
            output.Flush();
        }
    }
}
