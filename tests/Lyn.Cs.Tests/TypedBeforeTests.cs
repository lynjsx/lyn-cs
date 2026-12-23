using System.Diagnostics;
using System.Text.RegularExpressions;
using Lyn.Http;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// What a visitor typed or chose in a served page before its scripts ran, in inputs inside a block: it stays when the server wrote
/// the input for the state's value. The page is served by an app and run by test/pages/typed-before.js in jsdom, which has a
/// browser's rules for inputs (npm ci --ignore-scripts; CI has it).
/// </summary>
public static class TypedBeforeTests
{
    /// <summary>Each input, right in a block ({in}: keep) and deeper in one (copy).</summary>
    private const string Fields = """
        <input id="{in}-text" value={text} onInput={ev => { text = str(ev.target.value); }} />
        <input id="{in}-search" type="search" value={text} />
        <input id="{in}-email" type="email" value={mail} />
        <input id="{in}-number" type="number" value={num} onInput={ev => { num = toInt(ev.target.value); }} />
        <input id="{in}-range" type="range" value={num} />
        <input id="{in}-date" type="date" value={day} />
        <input id="{in}-null" value={none} />
        <input id="{in}-false" value={no} />
        <input id="{in}-zero" value={zero} />
        <input id="{in}-true" value={yes} />
        <input id="{in}-free" type="range" />
        <input id="{in}-hidden" type="hidden" value={text} />
        <input id="{in}-file" type="file" />
        <input id="{in}-on" type="checkbox" value={text} checked={yes} onChange={ev => { yes = ev.target.@checked; }} />
        <input id="{in}-off" type="checkbox" value={none} checked={no} />
        <input id="{in}-left" type="checkbox" checked={yes} />
        <input id="{in}-alone" type="radio" value={none} checked={yes} />
        <input id="{in}-a" type="radio" name="{in}" value="a" checked={pick == "a"} />
        <input id="{in}-b" type="radio" name="{in}" value="b" checked={pick == "b"} />
        <input id="{in}-c" type="radio" name="{in}" value="c" checked={pick == "c"} />
        """;

    private const string Page = """
        public LynNode Index() {
            int n = state(0);
            bool open = state(true);
            string text = state("saved");
            string mail = state("saved@example.com");
            int num = state(5);
            string day = state("2026-01-02");
            string? none = state(null);
            bool no = state(false);
            int zero = state(0);
            bool yes = state(true);
            string pick = state("a");
            var rows = state(new List<int> { 1, 2, 3 });
            return <form>
                <p id="n">{n}</p>
                <div>{open ? <section>{n}{KEEP}<input id="both-keep" type="radio" name="both" checked={pick == "b"} /></section> : null}</div>
                <div>{open ? <section><b>x</b><i>{n}</i>{n >= 0 ? <u>{COPY}<input id="both-copy" type="radio" name="both" checked={pick == "a"} /></u> : null}</section> : null}</div>
                <ul>{rows.Select(r => <li key={r}><b>{n}</b>{r > 0 ? <u><input id={"row-" + r} type="radio" name="row" checked={r == zero + 1} /></u> : null}</li>)}</ul>
            </form>;
        }
        """;

    public static void Run() => Suite("Browser: what was typed before the page started", () =>
    {
        foreach (string name in new[] { "untouched", "typed", "reported", "chosen", "anotherState", "anotherChoice", "chosenFile" }) Test(name, () => Case(name));
    });

    private static string? _page;

    private static void Case(string name)
    {
        if (!Directory.Exists(Path.Combine(RepoRoot, "node_modules", "jsdom")))
        {
            AssertTrue(Environment.GetEnvironmentVariable("CI") is null or "", "CI has jsdom (npm ci --ignore-scripts)");
            Console.Error.WriteLine("[TypedBeforeTests] not run without jsdom: npm ci --ignore-scripts");
            return;
        }
        string file = Path.Combine(MakeTempDir("lyncs_typed_"), "page.html");
        File.WriteAllText(file, _page ??= Served());
        var psi = new ProcessStartInfo("node");
        foreach (string a in new[] { Path.Combine(RepoRoot, "test", "pages", "typed-before.js"), file, name }) psi.ArgumentList.Add(a);
        var r = Lyn.Util.ChildProcess.Run(psi, null, TimeSpan.FromMinutes(1));
        AssertEqual(name + ": ok", (r.Stdout + r.Stderr).Trim());
        AssertEqual(0, r.ExitCode);
    }

    /// <summary>The page, with the runtime's scripts in it instead of their addresses.</summary>
    private static string Served()
    {
        string source = Page.Replace("{KEEP}", Fields.Replace("{in}", "keep")).Replace("{COPY}", Fields.Replace("{in}", "copy"));
        var app = LynApp.FromDir(Project("ui/pages/index.lyncs", source));
        var res = Call(app, "GET", "/");
        AssertEqual(200, res.Status, res.Body());
        AssertContains(res.Body(), "<input id=\"keep-text\" value=\"saved\"", "the server fills the inputs in");
        return Regex.Replace(res.Body(), "<script[^>]*\\ssrc=\"([^\"]*)\"[^>]*></script>", m =>
        {
            var script = Call(app, "GET", System.Net.WebUtility.HtmlDecode(m.Groups[1].Value));
            AssertEqual(200, script.Status, m.Groups[1].Value);
            return "<script>" + script.Body().Replace("</script", "<\\/script") + "</script>";
        });
    }
}
