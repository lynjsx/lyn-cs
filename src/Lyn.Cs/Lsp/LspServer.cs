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
        ("state", "T state(T initial)", "Declare reactive component state at top level of a component. Change it in event handlers, or compute it in the body."),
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

    public void RunStdio() => Run(Console.OpenStandardInput(), Console.OpenStandardOutput());

    public void Run(Stream input, Stream output)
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
                outMsgs.Add(PublishDiagnostics(uri, text));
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
                    outMsgs.Add(PublishDiagnostics(uri, text));
                }
                break;
            }

            case "textDocument/didSave":
            {
                var td = paramMap.GetValueOrDefault("textDocument") as Dictionary<string, object?>;
                string uri = td?.GetValueOrDefault("uri")?.ToString() ?? "";
                if (_docs.TryGetValue(uri, out var text)) outMsgs.Add(PublishDiagnostics(uri, text));
                break;
            }

            case "textDocument/didClose":
            {
                var td = paramMap.GetValueOrDefault("textDocument") as Dictionary<string, object?>;
                string uri = td?.GetValueOrDefault("uri")?.ToString() ?? "";
                _docs.TryRemove(uri, out _);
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

    private static Dictionary<string, object?> PublishDiagnostics(string uri, string text)
    {
        var diags = new List<Dictionary<string, object?>>();
        try
        {
            string path = UriToPath(uri);
            FileCompiler.CompileSource(text, path, null, FileCompiler.ProjectServerFunctionsAround(path));
        }
        catch (LynErrors.CompileError ce)
        {
            int line = Math.Max(0, ce.Line - 1);
            int col = Math.Max(0, ce.Column - 1);
            diags.Add(new Dictionary<string, object?>
            {
                ["range"] = new Dictionary<string, object?>
                {
                    ["start"] = new Dictionary<string, object?> { ["line"] = line, ["character"] = col },
                    ["end"] = new Dictionary<string, object?> { ["line"] = line, ["character"] = col + 1 }
                },
                ["severity"] = 1,
                ["source"] = "lyn-cs",
                ["message"] = ce.Message
            });
        }
        return new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["method"] = "textDocument/publishDiagnostics",
            ["params"] = new Dictionary<string, object?> { ["uri"] = uri, ["diagnostics"] = diags }
        };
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

    private static string UriToPath(string uri) =>
        uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(new Uri(uri).LocalPath) : uri;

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

    private static void WriteMessage(Stream output, Dictionary<string, object?> msg)
    {
        byte[] body = Encoding.UTF8.GetBytes(LynJson.Stringify(msg));
        byte[] hdr = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        output.Write(hdr, 0, hdr.Length);
        output.Write(body, 0, body.Length);
        output.Flush();
    }
}
