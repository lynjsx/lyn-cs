using System.IO.Pipes;
using System.Text;
using Lyn.Json;
using Lyn.Lsp;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// lyncs lsp reports what the C# compiler says about a page's code: names that are never declared, syntax and type
/// errors, at their .lyncs line, and nothing for pages that build.
/// </summary>
public static class LspHostCheckTests
{
    private const string Page = """
namespace App.Ui.Pages;

public List<Dict> listItems() {
    string label = AppStore.Prefix();
    return AppStore.Items(label);
}

public LynNode Items() {
    List<Dict> items = state(listItems());
    string title = state("");
    int total = items.Count;
    return (
        <section>
            <h1>Items ({total})</h1>
            <input value={title} onInput={e => { title = e.target.value; }} />
            <ul>{map(items, it => (<li>{get(it, "name")}</li>))}</ul>
        </section>
    );
}

public LynNode Footer() {
    string year = "2026";
    return (
        <footer>
            <p>Made in {year}</p>
        </footer>
    );
}
""";

    private const string Store = """
using Dict = System.Collections.Generic.Dictionary<string, object?>;

namespace Lyn.Compiled;

public static class AppStore
{
    public static string Prefix() => "item";
    public static List<Dict> Items(string label) => new() { new Dict { ["name"] = label + " 1" } };
}
""";

    private static string RepoRoot => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static int Line(Dictionary<string, object?> d) =>
        Convert.ToInt32(((Dictionary<string, object?>)((Dictionary<string, object?>)d["range"]!)["start"]!)["line"]) + 1;

    private static int Col(Dictionary<string, object?> d) =>
        Convert.ToInt32(((Dictionary<string, object?>)((Dictionary<string, object?>)d["range"]!)["start"]!)["character"]) + 1;

    private static string Describe(List<Dictionary<string, object?>> ds) =>
        string.Join(" | ", ds.Select(d => $"L{Line(d)}:{Col(d)} {d["message"]}"));

    private static Dictionary<string, object?> Only(List<Dictionary<string, object?>> ds, string what)
    {
        AssertEqual(1, ds.Count, $"{what}: one diagnostic ({Describe(ds)})");
        AssertEqual(1, Convert.ToInt32(ds[0]["severity"]), $"{what}: an error");
        return ds[0];
    }

    private static string MakeProject()
    {
        string dir = MakeTempDir("lyncs_lsp_hostcheck_");
        File.WriteAllText(Path.Combine(dir, "lyn.json"), "{\"title\": \"Host check\"}\n");
        Directory.CreateDirectory(Path.Combine(dir, "src"));
        File.WriteAllText(Path.Combine(dir, "src", "AppStore.cs"), Store);
        Directory.CreateDirectory(Path.Combine(dir, "ui", "pages"));
        File.WriteAllText(Path.Combine(dir, "ui", "pages", "index.lyncs"), Page);
        return dir;
    }

    public static void Run()
    {
        Suite("LSP: C# compiler checks (undeclared names, syntax and type errors at their .lyncs line)", () =>
        {
            string app = MakeProject();
            string page = Path.Combine(app, "ui", "pages", "index.lyncs");
            List<Dictionary<string, object?>> Diags(string text) => LspServer.DiagnosticsFor(page, text);
            try
            {
                Test("(a) a name that is never declared is reported at its line, in the compiler's wording", () =>
                {
                    var d = Only(Diags(Page.Replace("return AppStore.Items(label);", "return AppStore.Items(lable);")), "undefined name");
                    AssertEqual(5, Line(d), "undefined name: line");
                    AssertEqual(27, Col(d), "undefined name: column");
                    AssertContains(d["message"]!.ToString()!, "CS0103: The name 'lable' does not exist in the current context");
                    AssertEqual("csharp", d["source"]);

                    d = Only(Diags(Page.Replace("int total = items.Count;", "int total = itemz.Count;")), "undefined name in a component");
                    AssertEqual(11, Line(d), "undefined name in a component: line");
                    AssertEqual(17, Col(d), "undefined name in a component: column");
                });

                Test("(b) an extra trailing + is reported at its line", () =>
                {
                    var ds = Diags(Page.Replace("string label = AppStore.Prefix();", "string label = AppStore.Prefix() +;"));
                    AssertTrue(ds.Count >= 1, "trailing +: reported");
                    AssertTrue(ds.All(d => Line(d) == 4), "trailing +: on line 4 (" + Describe(ds) + ")");
                    AssertTrue(ds.Any(d => d["message"]!.ToString()!.StartsWith("CS1525", StringComparison.Ordinal)), "trailing +: invalid expression term");

                    // At the end of a function's last line, before the closing brace Lyn writes: the compiler reports
                    // it right after the +, on that line, as on plain C#
                    ds = Diags(Page.Replace("return AppStore.Items(label);", "return AppStore.Items(label) +"));
                    AssertTrue(ds.Count >= 1 && ds.All(d => Line(d) == 5), "trailing + at the end of a function: on its line (" + Describe(ds) + ")");

                    var t = Only(Diags(Page.Replace("int total = items.Count;", "int total = \"many\";")), "type error");
                    AssertEqual(11, Line(t), "type error: line");
                    AssertContains(t["message"]!.ToString()!, "CS0029");
                });

                Test("(c) a page that builds, with the project's src/*.cs, gives no diagnostics", () =>
                {
                    AssertEqual(0, Diags(Page).Count, "clean page: " + Describe(Diags(Page)));
                    AssertEqual(0, LspServer.DiagnosticsFor(Path.Combine(app, "ui", "pages", "other.lyncs"),
                        "public LynNode Other() { return <p>{AppStore.Prefix()}</p>; }\n").Count, "clean page that uses a helper class");
                });

                Test("JSX: an error in a server-rendered expression is at its own line and column", () =>
                {
                    var d = Only(Diags(Page.Replace("<p>Made in {year}</p>", "<p>Made in {yeer}</p>")), "undefined name in JSX");
                    AssertEqual(25, Line(d), "undefined name in JSX: line");
                    AssertEqual(25, Col(d), "undefined name in JSX: column");

                    d = Only(Diags(Page.Replace("<p>Made in {year}</p>", "<p>Made in {year +}</p>")), "trailing + in JSX");
                    AssertEqual(25, Line(d), "trailing + in JSX: line");
                    AssertEqual(31, Col(d), "trailing + in JSX: at the closing brace");

                    var ds = Diags(Page.Replace("</section>", "</div>"));
                    AssertEqual(1, ds.Count, "Lyn compile error: one diagnostic");
                    AssertEqual("lyn-cs", ds[0]["source"], "Lyn compile error: from Lyn's compiler");
                });

                Test("The server over a stream: the check runs off the request path, quick edits publish once", () =>
                {
                    string uri = new Uri(page).AbsoluteUri;
                    using var toServer = new AnonymousPipeServerStream(PipeDirection.Out);
                    using var serverIn = new AnonymousPipeClientStream(PipeDirection.In, toServer.ClientSafePipeHandle);
                    var fromServer = new SyncStream();
                    var srv = new LspServer();
                    var thread = new Thread(() => srv.Run(serverIn, fromServer)) { IsBackground = true };
                    thread.Start();

                    Send(toServer, new() { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "initialize", ["params"] = new Dictionary<string, object?>() });
                    Send(toServer, new()
                    {
                        ["jsonrpc"] = "2.0", ["method"] = "textDocument/didOpen",
                        ["params"] = new Dictionary<string, object?>
                        {
                            ["textDocument"] = new Dictionary<string, object?>
                            {
                                ["uri"] = uri, ["languageId"] = "lyncs", ["version"] = 1,
                                ["text"] = Page.Replace("return AppStore.Items(label);", "return AppStore.Items(lable);")
                            }
                        }
                    });
                    var first = WaitFor(fromServer, uri, 1);
                    AssertEqual(1, first.Count, "server: didOpen publishes the compiler's error");
                    AssertEqual(5, Line(first[0]), "server: at its line");

                    for (int v = 2; v <= 4; v++)
                    {
                        string text = v < 4 ? Page.Replace("items.Count", $"itemz{v}.Count") : Page;
                        Send(toServer, new()
                        {
                            ["jsonrpc"] = "2.0", ["method"] = "textDocument/didChange",
                            ["params"] = new Dictionary<string, object?>
                            {
                                ["textDocument"] = new Dictionary<string, object?> { ["uri"] = uri, ["version"] = v },
                                ["contentChanges"] = new List<object?> { new Dictionary<string, object?> { ["text"] = text } }
                            }
                        });
                    }
                    var second = WaitFor(fromServer, uri, 2);
                    AssertEqual(0, second.Count, "server: the fixed text clears the error");
                    Thread.Sleep(LspServer.ChangeDebounceMs * 3);
                    AssertEqual(2, Publications(fromServer, uri).Count, "server: quick edits publish once, for the last text");

                    Send(toServer, new() { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "shutdown" });
                    Send(toServer, new() { ["jsonrpc"] = "2.0", ["method"] = "exit" });
                    AssertTrue(thread.Join(10000), "server: exits");
                });

                Test("No diagnostics for any page or component in examples/ and the UI kit", () =>
                {
                    var files = new List<string>();
                    files.AddRange(Directory.EnumerateFiles(Path.Combine(RepoRoot, "examples"), "*.lyncs", SearchOption.AllDirectories));
                    files.AddRange(Directory.EnumerateFiles(Path.Combine(RepoRoot, "src", "Lyn.Cs", "Ui"), "*.lyncs", SearchOption.AllDirectories));
                    AssertTrue(files.Count >= 30, $"examples found ({files.Count})");
                    foreach (string f in files.OrderBy(f => f, StringComparer.Ordinal))
                    {
                        var ds = LspServer.DiagnosticsFor(f, File.ReadAllText(f));
                        AssertEqual(0, ds.Count, $"no diagnostics for {f}: {Describe(ds)}");
                    }
                });
            }
            finally
            {
                try { Directory.Delete(app, true); } catch { /* best effort */ }
            }
        });
    }

    private static void Send(Stream s, Dictionary<string, object?> msg)
    {
        byte[] body = Encoding.UTF8.GetBytes(LynJson.Stringify(msg));
        byte[] hdr = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        s.Write(hdr);
        s.Write(body);
        s.Flush();
    }

    private static List<List<Dictionary<string, object?>>> Publications(SyncStream s, string uri)
    {
        byte[] all = s.Snapshot();
        var found = new List<List<Dictionary<string, object?>>>();
        int i = 0;
        while (i < all.Length)
        {
            int hdrEnd = IndexOf(all, "\r\n\r\n"u8.ToArray(), i);
            if (hdrEnd < 0) break;
            string hdr = Encoding.ASCII.GetString(all, i, hdrEnd - i);
            int len = int.Parse(hdr[(hdr.IndexOf(':') + 1)..].Trim());
            if (hdrEnd + 4 + len > all.Length) break;
            var msg = LynJson.ParseObject(Encoding.UTF8.GetString(all, hdrEnd + 4, len));
            if (Equals(msg.GetValueOrDefault("method"), "textDocument/publishDiagnostics")
                && msg["params"] is Dictionary<string, object?> p && Equals(p["uri"], uri))
            {
                found.Add(((List<object?>)p["diagnostics"]!).Cast<Dictionary<string, object?>>().ToList());
            }
            i = hdrEnd + 4 + len;
        }
        return found;
    }

    private static int IndexOf(byte[] hay, byte[] needle, int from)
    {
        for (int i = from; i + needle.Length <= hay.Length; i++)
        {
            bool ok = true;
            for (int k = 0; k < needle.Length && ok; k++) ok = hay[i + k] == needle[k];
            if (ok) return i;
        }
        return -1;
    }

    private static List<Dictionary<string, object?>> WaitFor(SyncStream s, string uri, int nth)
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < until)
        {
            var got = Publications(s, uri);
            if (got.Count >= nth) return got[nth - 1];
            Thread.Sleep(50);
        }
        throw new InvalidOperationException($"no publishDiagnostics #{nth} for {uri}");
    }

    /// <summary>A write-only stream the server writes to from several threads, read back with Snapshot.</summary>
    private sealed class SyncStream : Stream
    {
        private readonly MemoryStream _ms = new();
        public byte[] Snapshot() { lock (_ms) return _ms.ToArray(); }
        public override void Write(byte[] buffer, int offset, int count) { lock (_ms) _ms.Write(buffer, offset, count); }
        public override void Flush() { }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => Snapshot().Length;
        public override long Position { get => Length; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
