using System.Text.RegularExpressions;
using Lyn.Compiler;
using Lyn.Http;
using Lyn.Runtime;
using static Lyn.Cs.Tests.HardeningRound2Tests;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// if, else and switch in a component's body (docs/components.md, "Conditions: if"): what they assign and return
/// follows state in the browser, what the browser can't follow is a compile error, and what the server rules out
/// isn't sent.
/// </summary>
public static class ConditionsTests
{
    private const string Inc = "<button class=\"inc\" onClick={() => { n = n + 1; }}>+</button>";
    private const string Secret = "S3CRET-4711";

    /// <summary>The server functions and the page around a component's body.</summary>
    private static string Page(string body, string signature = "") => $$"""
        private string load_secret() => "{{Secret}}";
        private bool boom() { throw new InvalidOperationException("boom"); }
        public LynNode Home({{signature}}) {
        {{body}}
        }

        """;

    private const string Helpers = """
        const T = (sel) => { const el = $(sel); return el ? el.textContent : null; };
        const click = async (sel) => { $(sel).dispatchEvent({ type: 'click' }); await settle(); };

        """;

    /// <summary>Runs scenario in the fake browser on a page with that body. T(sel) is an element's text, click(sel) clicks it and waits.</summary>
    private static void Run(string body, string scenario, string signature = "", string query = "")
    {
        var app = LynApp.FromDir(NewApp(Page(body, signature)));
        var page = PageOf(app, "/", query);
        if (!HasNode()) return;
        InBrowser(new() { ["/"] = page }, Helpers + scenario + "\nassert.deepStrictEqual(errors, []);");
    }

    /// <summary>What .l shows at first and after each click on .inc.</summary>
    private static void Shows(string body, params string?[] texts) => ShowsAt(body, ".l", texts);

    private static void ShowsAt(string body, string sel, params string?[] texts) => Run(body,
        string.Join("\n", texts.Select((t, i) => (i > 0 ? "await click('.inc');\n" : "")
            + $"assert.strictEqual(T({Json.LynJson.Quote(sel)}), {(t is null ? "null" : Json.LynJson.Quote(t))}, 'after {i} clicks');")));

    private static string BodyOf(string body, string signature, string query)
    {
        var res = LynApp.FromDir(NewApp(Page(body, signature))).Handle(new LynRequest("GET", "/", query));
        AssertEqual(200, res.Status, res.Body());
        return res.Body();
    }

    private static string Js(string body, string signature = "") =>
        FileCompiler.CompileSource(Page(body, signature), "home.lyncs").JsComponents["Home"];

    /// <summary>Compiling body fails on that line of it (the first is 1), with these words.</summary>
    private static void Fails(int line, string body, params string[] words)
    {
        var e = AssertThrows<LynErrors.CompileError>(() => FileCompiler.CompileSource(Page(body), "home.lyncs"));
        AssertEqual(line + 3, e.Line, e.Message);
        foreach (string w in words) AssertContains(e.Message, w);
    }

    /// <summary>secret is nowhere in the page of a guest, and in the admin's where shown is.</summary>
    private static void Guarded(string body, string adminQuery = "admin=1", bool sent = true)
    {
        string signature = "bool admin = false, bool open = false, string code = \"\"";
        AssertNotContains(BodyOf(body, signature, ""), Secret, "a guest's page: " + body);
        AssertNotContains(BodyOf(body, signature, "open=1"), Secret, "a guest's page that starts open: " + body);
        if (sent) AssertContains(BodyOf(body, signature, adminQuery), Secret, "an admin's page: " + body);
    }

    public static void Run()
    {
        Suite("Conditions: values assigned in if, else and switch", Values);
        Suite("Conditions: state() variables the body computes", ComputedStates);
        Suite("Conditions: returns", Returns);
        Suite("Conditions: Page.title, Page.head, Page.redirect", PageCalls);
        Suite("Conditions: what the server decides isn't sent", NotSent);
        Suite("Conditions: compile errors", Errors);
    }

    private static void Values()
    {
        string end = $"return <div><p class=\"l\">{{label}}</p>{Inc}</div>;";

        Test("a value assigned in an if, with one before it", () =>
            Shows("int n = state(0);\nstring label = \"zero\";\nif (n > 0) { label = \"some\"; }\n" + end, "zero", "some"));

        Test("a value declared without one, assigned in if and else, without braces", () =>
            Shows("int n = state(0);\nstring label;\nif (n > 0) label = $\"{n} of them\"; else label = \"zero\";\n" + end, "zero", "1 of them", "2 of them"));

        Test("else if, nested ifs, var and nullable locals", () => Shows("""
            int n = state(0);
            var label = "zero";
            int? extra = null;
            if (n == 1)
                label = "one";
            else if (n > 1)
            {
                extra = n * 10;
                if (n > 2) { label = "many"; }
                else label = "two";
            }
            return <div><p class="l">{label}{extra}</p>
            """ + Inc + "</div>;", "zero", "one", "two20", "many30"));

        Test("a switch statement on constants, with cases that share a body and a default", () => Shows("""
            int n = state(0);
            string label;
            switch (n)
            {
                case 0: label = "zero"; break;
                case 1:
                case 2: { label = "few"; break; }
                default:
                    label = "many";
                    break;
            }
            """ + "\n" + end, "zero", "few", "few", "many"));

        Test("+=, ++ and a value read between two assignments", () => Shows("""
            int n = state(0);
            string label = "a";
            int c = n;
            if (n > 0) { label += "b"; c++; }
            string before = label;
            if (n > 1) label = label + before;
            return <div><p class="l">{before}/{label}/{c}</p>
            """ + Inc + "</div>;", "a/a/0", "ab/ab/2", "ab/abab/3"));

        Test("a value the server computed, read where an if didn't change it", () =>
        {
            string body = "int n = state(start);\nstring word = \"w\";\nstring label = \"z\";\nlabel = word + word;\nPage.title(word + 1);\nif (n == 1) { label += \"!\"; Page.title(\"one\"); }\n" + end;
            foreach (string start in new[] { "0", "1" })
                Run(body, $"const t = {{ 0: ['ww', 'w1'], 1: ['ww!', 'one'], 2: ['ww', 'w1'] }};\nfor (let i = {start}; i < 3; i++) {{ assert.deepStrictEqual([T('.l'), document.title], t[i]); await click('.inc'); }}", "int start = 0", "start=" + start);
        });

        Test("&, | and ^ on booleans give true or false", () => Run("""
            int n = state(0);
            bool on = state(false);
            bool a = n > 0 | n < 0;
            string label = "no";
            if (a == true) label = "yes";
            return <div><p class="l">{label} {str(n | 4)} {map(new List<int> { 1 }, i => { bool f = false; f |= n > 0; if (f == true) return <i>in</i>; return <i>out</i>; })}</p><b class="on">{on == true ? "on" : "off"}</b>
              <button class="inc" onClick={() => { n = n + 1; on |= n > 0; }}>+</button></div>;
            """, "assert.strictEqual(T('.l'), 'no 4 out');\nawait click('.inc');\nassert.strictEqual(T('.l'), 'yes 5 in');\nassert.strictEqual(T('.on'), 'on');"));

        Test("a condition that is a computed local, and one on computed values", () => Shows("""
            int n = state(0);
            var big = n > 1;
            string label = "small";
            if (big) label = "big";
            string size = "s";
            if (label == "big") size = "xl";
            return <div><p class="l">{label} {size}</p>
            """ + Inc + "</div>;", "small s", "small s", "big xl"));

        Test("markup assigned in branches, with handlers", () => Run("""
            int n = state(0);
            LynNode label = <b class="l">zero</b>;
            if (n > 0) { label = <button class="l" onClick={() => { n = 0; }}>{n} back</button>; }
            return <div>{label}<button class="inc" onClick={() => { n = n + 1; }}>+</button></div>;
            """, """
            assert.strictEqual(T('b.l'), 'zero');
            await click('.inc');
            assert.strictEqual(T('button.l'), '1 back');
            await click('button.l');
            assert.strictEqual(T('b.l'), 'zero');
            """));

        Test("a handler reads the value of now", () => Run("""
            int n = state(0);
            string log = state("");
            string label = "zero";
            if (n > 0) label = "some";
            return <div><p class="l">{log}</p><button class="inc" onClick={() => { n = n + 1; }}>+</button><button class="log" onClick={() => { log = log + label; }}>log</button></div>;
            """, """
            await click('.log');
            await click('.inc');
            await click('.log');
            assert.strictEqual(T('.l'), 'zerosome');
            """));

        Test("a condition on props only: the server's value, and both with state", () =>
        {
            string body = "int n = state(0);\nstring label = \"guest\";\nif (admin) { label = \"admin\"; if (n > 0) label = $\"admin {n}\"; }\n" + end;
            Run(body, "await click('.inc'); assert.strictEqual(T('.l'), 'admin 1');", "bool admin = false", "admin=1");
            Run(body, "await click('.inc'); assert.strictEqual(T('.l'), 'guest');", "bool admin = false");
        });

        Test("a value changed in a loop that has nothing to do with state, or that browser code doesn't read, compiles", () =>
        {
            Shows("int n = state(0);\nstring label = \"\";\nforeach (int i in new[] { 1, 2 }) label += i;\nint seen = 0;\nwhile (seen < n) { seen++; }\n" + end, "12", "12");
        });

        Test("an if in a component without state adds no JavaScript", () =>
        {
            AssertEqual("", Js("string label = \"a\";\nif (admin) label = \"b\";\nif (label == \"c\") return <p>c</p>;\nreturn <p>{label}</p>;", "bool admin = false"));
        });

        Test("a condition on a list, with a lambda that has one of its own", () => Shows("""
            List<int> rows = state(new List<int> { 1, 2 });
            string kind = state("a");
            int found = count(rows, r => (kind == "a" || (r > 1 && r < 9)) && r > 0);
            string label = "few";
            if (found > 2 || (found == 2 && admin)) label = "many";
            return <div><p class="l">{found > 1 ? label : "none"}</p><button class="inc" onClick={() => { rows = new List<int> { 1, 2, 3 }; }}>+</button></div>;
            """.Replace("admin", "kind == \"b\""), "few", "many"));

        Test("the server's own lines keep their numbers", () =>
        {
            string source = Page("int n = state(0);\nstring label = \"a\";\nif (n > 0)\n    label = \"b\";\nelse\n{\n    label = missing_thing;\n}\n" + end);
            var e = AssertThrows<LynErrors.CompileError>(() => LynApp.FromDir(NewApp(source)));
            AssertEqual(10, e.Line, e.Message);
        });
    }

    private static void ComputedStates()
    {
        string end = $"return <div><p class=\"l\">{{level}}</p>{Inc}</div>;";

        // The body with state(...) declarations, and the same one with plain locals
        static void Same(string body, string signature = "", params string[] queries)
        {
            string plain = System.Text.RegularExpressions.Regex.Replace(body, @"(level|next) = state\((.*)\);", "$1 = $2;");
            AssertTrue(plain != body, "a plain form");
            AssertEqual(Js(plain, signature), Js(body, signature), "the browser's code: " + body);
            // (each app has its own nonces, file versions and source maps, which name its folder)
            string Page(string b, string q) { string h = BodyOf(b, signature, q); int at = h.IndexOf("<body", StringComparison.Ordinal); return System.Text.RegularExpressions.Regex.Replace(h[Math.Max(at, 0)..], @"(nonce=""|\?v=|data-csrf="")[^""&]*|(//# source\w+=).*", "$1$2"); }
            foreach (string q in queries.Prepend("")) AssertEqual(Page(plain, q), Page(body, q), "the page: " + body);
        }

        Test("if, else if and else: the server's value, then what state makes of it, as with a plain local", () =>
        {
            string body = "int n = state(start);\nstring level = state(\"none\");\nif (n > 1) level = \"high\"; else if (n > 0) { level = \"low\"; }\n" + end;
            AssertContains(BodyOf(body, "int start = 0", "start=2"), "high");
            Run(body, "for (const l of ['none', 'low', 'high', 'high']) { assert.strictEqual(T('.l'), l); await click('.inc'); }", "int start = 0");
            Run(body, "assert.strictEqual(T('.l'), 'high');", "int start = 0", "start=2");
            Same(body, "int start = 0", "start=1", "start=2");
        });

        Test("an unconditional assignment, +=, a switch, and a chain of computed values", () =>
        {
            string body = "int n = state(0);\nint level = state(1);\nlevel = n * 10;\nlevel += 1;\nstring next = state(\"-\");\nif (level > 10) next = $\"over {level}\";\nreturn <div><p class=\"l\">{level} {next}</p>" + Inc + "</div>;";
            Shows(body, "1 -", "11 over 11", "21 over 21");
            Same(body);
            string cases = "int n = state(0);\nstring level = state(\"\");\nswitch (n) { case 0: level = \"zero\"; break; default: level = \"more\"; break; }\n" + end;
            Shows(cases, "zero", "more");
            Same(cases);
        });

        Test("one that depends on nothing reactive is computed once, on the server", () =>
        {
            string body = "string level = state(\"user\");\nif (admin) level = \"admin\";\nreturn <p class=\"l\">{level}</p>;";
            AssertContains(BodyOf(body, "bool admin = false", "admin=1"), "admin");
            AssertEqual("", Js(body, "bool admin = false"));
            Same(body, "bool admin = false", "admin=1");
            Run("int n = state(0);\nstring level = state(\"user\");\nif (admin) level = \"admin\";\n" + end, "await click('.inc'); assert.strictEqual(T('.l'), 'admin');", "bool admin = false", "admin=1");
        });

        Test("its declared type stays: var, null, target-typed new(), nullable types, state()", () => Shows("""
            int n = state(0);
            var none = state(null);
            var empty = state();
            var text = state("x");
            int? count = state(null);
            List<int> rows = state(new());
            if (n > 0) { none = "some"; empty = "full"; text = "y"; count = n; rows = new List<int> { n, n }; }
            return <div><p class="l">{none}{empty}{text}{count}{rows.Count}</p>
            """ + Inc + "</div>;", "x0", "somefully12", "somefully22"));

        Test("a secret that only an admin's branch reads isn't sent to a guest", () =>
        {
            Guarded("bool isOpen = state(open);\nstring secret = load_secret();\nstring label = state(\"none\");\nif (admin) { if (isOpen) label = secret; }\nreturn <p onClick={() => { isOpen = !isOpen; }}>{label}</p>;");
            Guarded("bool isOpen = state(open);\nstring secret = load_secret();\nstring label = state(\"none\");\nif (isOpen && admin) label = secret;\nreturn <p onClick={() => { isOpen = !isOpen; }}>{label}</p>;");
            Guarded("bool isOpen = state(open);\nstring secret = load_secret();\nbool show = state(false);\nif (admin) show = isOpen;\nif (show) return <p>{secret}</p>;\nreturn <button onClick={() => { isOpen = true; }}>x</button>;");
        });

        Test("assigned in the body and changed in browser code: an error on the body's line", () =>
        {
            string[] words = { "state variable \"level\" is computed in the component body and also changed in an event handler", "Change it in one place: compute it in the body, or let handlers change it and compute a second variable from it" };
            foreach (string change in new[] { "level = 5", "level++", "--level", "level += 2", "if (n > 1) { level = 5; }" })
                Fails(4, $"int n = state(0);\nint level = state(1);\n\nif (n > 2) level = 3;\nreturn <p onClick={{() => {{ {change}; }}}}>{{level}}</p>;", words);
            foreach (string change in new[] { "level.Add(1)", "level[0] = 2", "level[0]++" })
                Fails(3, $"int n = state(0);\nList<int> level = state(new List<int> {{ 1 }});\nif (n > 2) level = new List<int>();\nreturn <p onClick={{() => {{ {change}; }}}}>{{level.Count}}</p>;", words);
            Fails(4, "int n = state(0);\nint level = state(1);\nif (n > 2)\n    level = 3;\nreturn <div>{n > 0 ? <p onClick={() => { level = 0; }}>{level}</p> : null}" + Inc + "</div>;", words);
            Fails(2, "string level = state(\"a\");\nif (word == \"x\") level = \"b\";\nreturn <p onClick={() => { level = \"c\"; }}>{level}</p>;", words);
        });

        Test("the example of docs/components.md", () =>
        {
            string level = DocChallengeTests.DocSnippet("components.md", "// ui/components/Level.lyncs");
            var page = PageOf(LynApp.FromDir(NewApp(level)), "/");
            if (!HasNode()) return;
            InBrowser(new() { ["/"] = page }, "for (const t of ['low 0', 'low 1', 'low 2', 'high 3']) { assert.strictEqual($('button').textContent, t); $('button').dispatchEvent({ type: 'click' }); await settle(); }");
        });

        Test("a handler's own variable of that name, and one that only reads it", () =>
        {
            Shows("int n = state(0);\nstring level = state(\"a\");\nList<int> rows = new List<int> { 1 };\nif (n > 0) level = \"b\";\nreturn <div><p class=\"l\">{level}</p><button class=\"inc\" onClick={() => { n = n + count(rows, level => { level = 1; return true; }); }}>+</button></div>;", "a", "b");
            Run("int n = state(0);\nstring log = state(\"\");\nstring level = state(\"a\");\nif (n > 0) level = \"b\";\nreturn <div><p class=\"l\">{log}</p><button class=\"inc\" onClick={() => { n = n + 1; }}>+</button><button class=\"log\" onClick={() => { log = log + level; }}>log</button></div>;",
                "await click('.log'); await click('.inc'); await click('.log'); assert.strictEqual(T('.l'), 'ab');");
        });

        Test("context(), live() and call() variables can still only be changed in handlers", () =>
        {
            foreach (string decl in new[] { "int m = context(\"m\", 0);", "int m = live(2);", "var m = call(() => 5);" })
                Fails(3, "int n = state(0);\n" + decl + "\nif (n > 0) m = 5;\nreturn <p>{m}" + Inc + "</p>;", "`m` is state", "event handlers");
        });

        Test("the server's own lines keep their numbers", () =>
        {
            string source = Page("int n = state(0);\nvar level = state(\n    null\n);\nif (n > 0)\n    level = missing_thing;\n" + end);
            var e = AssertThrows<LynErrors.CompileError>(() => LynApp.FromDir(NewApp(source)));
            AssertEqual(9, e.Line, e.Message);
        });
    }

    private static void Returns()
    {
        Test("an early return, and back, with handlers in both", () => Run("""
            int n = state(0);
            if (n > 1) { return <section class="many"><button class="back" onClick={() => { n = 0; }}>{n}</button></section>; }
            return <div class="few"><button class="inc" onClick={() => { n = n + 1; }}>{n}</button></div>;
            """, """
            await click('.inc');
            assert.strictEqual(T('.few'), '1');
            await click('.inc');
            assert.strictEqual($('.few'), null);
            assert.strictEqual(T('.many'), '2');
            await click('.back');
            assert.strictEqual(T('.few'), '0');
            await click('.inc');
            assert.strictEqual(T('.few'), '1');
            """));

        Test("if and else that both return, the server starting in either", () =>
        {
            const string body = """
                int n = state(start);
                if (n > 0)
                    return <p class="some">{n}<button class="b" onClick={() => { n = 0; }}>0</button></p>;
                else
                    return <p class="zero">{n}<button class="b" onClick={() => { n = 1; }}>1</button></p>;
                """;
            Run(body, "await click('.b'); assert.strictEqual(T('.some'), '10'); await click('.b'); assert.strictEqual(T('.zero'), '01');", "int start = 0");
            Run(body, "await click('.b'); assert.strictEqual(T('.zero'), '01'); await click('.b'); assert.strictEqual(T('.some'), '10');", "int start = 0", "start=5");
        });

        Test("nested returns, a return of null, of text and of a value with markup", () => Run("""
            int n = state(0);
            LynNode box = <div class="box"><button class="inc" onClick={() => { n = n + 1; }}>{n}</button></div>;
            if (n > 0)
            {
                if (n == 2) return <p class="two">{box}</p>;
                if (n == 3) { return "three"; }
                if (n == 4) return null;
            }
            return box;
            """, """
            const S = $('[data-pe-id]').__peState;
            assert.strictEqual(T('.box'), '0');
            await click('.inc');
            await click('.inc');
            assert.strictEqual(T('.two'), '2');
            await click('.inc');
            assert.strictEqual($('[data-pe-id]').textContent, 'three');
            S.n = 4;
            await settle();
            assert.strictEqual($('[data-pe-id]').textContent, '');
            S.n = 5;
            await settle();
            assert.strictEqual(T('.box'), '5');
            """));

        Test("the examples of docs/components.md, and a component that is hidden", () =>
        {
            string inbox = DocChallengeTests.DocSnippet("components.md", "// ui/pages/inbox.lyncs");
            string salaries = DocChallengeTests.DocSnippet("components.md", "// ui/components/Salaries.lyncs");
            var page = PageOf(LynApp.FromDir(NewApp(inbox)), "/");
            var app = LynApp.FromDir(NewApp(salaries));
            AssertNotContains(app.Handle(new LynRequest("GET", "/")).Body(), "5100");
            var admin = PageOf(app, "/", "isAdmin=1");
            if (!HasNode()) return;
            InBrowser(new() { ["/"] = page }, """
                assert.strictEqual($('h2').textContent, '1 messages');
                $('li').dispatchEvent({ type: 'click' });
                await settle();
                assert.strictEqual($('p').textContent, 'Lunch at noon?');
                $('button').dispatchEvent({ type: 'click' });
                await settle();
                assert.strictEqual($('li').textContent, 'Hello');
                """);
            InBrowser(new() { ["/"] = admin }, "$('button').dispatchEvent({ type: 'click' }); await settle(); assert.strictEqual($('li').textContent, 'Ann: 5100');");
            string hidden = "public LynNode Badge() => <b>new</b>;\npublic LynNode Home() {\n    bool open = state(false);\n    return <div onClick={() => { open = !open; }}><p class=\"h\" hidden={!open}><Badge /></p></div>;\n}\n";
            InBrowser(new() { ["/"] = PageOf(LynApp.FromDir(NewApp(hidden)), "/") }, """
                assert.ok($('.h').hasAttribute('hidden'));
                $('div').dispatchEvent({ type: 'click' });
                await settle();
                assert.ok(!$('.h').hasAttribute('hidden'));
                assert.strictEqual($('.h').textContent, 'new');
                """);
        });

        Test("text next to text in a return the server wrote", () =>
            Shows("int n = state(0);\nif (n < 9) return <p class=\"l\">{n} of {9}{n > 0 ? \"!\" : null}" + Inc + "</p>;\nreturn null;", "0 of 9+", "1 of 9!+", "2 of 9!+"));

        Test("a switch that returns, and a ?: as the whole return", () =>
        {
            Shows("int n = state(0);\nswitch (n) { case 0: return <p class=\"l\">zero" + Inc + "</p>; case 1: return <p class=\"l\">one" + Inc + "</p>; default: return <p class=\"l\">many</p>; }",
                "zero+", "one+", "many");
            Shows("int n = state(0);\nreturn n > 0 ? <p class=\"l\">some</p> : <i class=\"l\">zero" + Inc + "</i>;", "zero+", "some");
        });

        Test("a return that only props choose: each one is alive, the server decides", () =>
        {
            const string body = """
                int n = state(0);
                if (!admin) return <p class="guest"><button class="inc" onClick={() => { n = n + 1; }}>{n}</button></p>;
                return <section class="admin"><button class="inc" onClick={() => { n = n + 10; }}>{n}</button></section>;
                """;
            Run(body, "await click('.inc'); assert.strictEqual(T('.guest'), '1'); assert.strictEqual($('.admin'), null);", "bool admin = false");
            Run(body, "await click('.inc'); assert.strictEqual(T('.admin'), '10'); assert.strictEqual($('.guest'), null);", "bool admin = false", "admin=1");
            AssertNotContains(Js(body, "bool admin = false"), "blocks", "the server's choice needs no rendering in the browser");
            const string ternary = """
                int n = state(0);
                return admin ? <b class="l" onClick={() => { n = n + 10; }}>{n}</b> : <i class="l" onClick={() => { n = n + 1; }}>{n}</i>;
                """;
            Run(ternary, "await click('i.l'); assert.strictEqual(T('i.l'), '1');", "bool admin = false");
            Run(ternary, "await click('b.l'); assert.strictEqual(T('b.l'), '10');", "bool admin = false", "admin=1");
        });

        Test("props and state choose together, in both orders", () =>
        {
            foreach (string cond in new[] { "admin && n > 0", "n > 0 && admin", "(admin) && (n > 0)" })
            {
                string body = $"int n = state(0);\nif ({cond}) return <p class=\"l\">yes</p>;\nreturn <p class=\"l\">no{Inc}</p>;";
                Run(body, "assert.strictEqual(T('.l'), 'no+'); await click('.inc'); assert.strictEqual(T('.l'), 'yes');", "bool admin = false", "admin=1");
                Run(body, "await click('.inc'); assert.strictEqual(T('.l'), 'no+');", "bool admin = false");
            }
            const string nested = """
                int n = state(0);
                if (admin) { if (n > 0) return <p class="l">admin</p>; }
                return <p class="l">rest<button class="inc" onClick={() => { n = n + 1; }}>+</button></p>;
                """;
            Run(nested, "await click('.inc'); assert.strictEqual(T('.l'), 'admin');", "bool admin = false", "admin=1");
            Run(nested, "await click('.inc'); assert.strictEqual(T('.l'), 'rest+');", "bool admin = false");
        });

        Test("values computed after a return, each return with its own", () => Shows("""
            int n = state(0);
            string label = "zero";
            if (n == 1) { label = "one"; return <p class="l">{label}<button class="inc" onClick={() => { n = n + 1; }}>+</button></p>; }
            label = label + "!";
            if (n > 1) label = $"many {n}";
            return <p class="l">{label}<button class="inc" onClick={() => { n = n + 1; }}>+</button></p>;
            """, "zero!+", "one+", "many 2+"));

        Test("a return before any state, in a page with state", () =>
        {
            const string body = """
                if (!admin) return <p>not for you</p>;
                int n = state(0);
                return <p class="l" onClick={() => { n = n + 1; }}>{n}</p>;
                """;
            AssertNotContains(BodyOf(body, "bool admin = false", ""), "data-pe-id");
            Run(body, "await click('.l'); assert.strictEqual(T('.l'), '1');", "bool admin = false", "admin=1");
        });

        Test("a throw, a server condition the browser couldn't run, and a local function", () => Run("""
            int n = state(0);
            var rows = new List<int> { 3, 1, 2 };
            string pad(string s) { return s.PadLeft(3, '.'); }
            string first = pad(str(rows.OrderBy(r => r).First()));
            if (rows.Count == 0) throw new InvalidOperationException("no rows");
            if (n > 0 && rows.OrderBy(r => r).First() == 1) return <p class="l">{first} {n}</p>;
            return <button class="inc" onClick={() => { n = n + 1; }}>+</button>;
            """, "await click('.inc'); assert.strictEqual(T('.l'), '..1 1');"));
    }

    private static void PageCalls()
    {
        Test("Page.title in if and else follows state; one after a return applies while that return doesn't", () =>
        {
            Run("int n = state(0);\nif (n > 0) { Page.title($\"{n} new\"); } else { Page.title(\"none\"); }\nreturn <div>" + Inc + "</div>;",
                "assert.strictEqual(document.title, 'none'); await click('.inc'); assert.strictEqual(document.title, '1 new');");
            Run("""
                int n = state(0);
                Page.title("start");
                if (n == 1) return <div><button class="inc" onClick={() => { n = n + 1; }}>+</button></div>;
                Page.title($"n is {n}");
                return <div><button class="inc" onClick={() => { n = n + 1; }}>+</button></div>;
                """, """
                assert.strictEqual(document.title, 'n is 0');
                await click('.inc');
                assert.strictEqual(document.title, 'start');
                await click('.inc');
                assert.strictEqual(document.title, 'n is 2');
                """);
        });

        Test("each return that props choose has its own title", () =>
        {
            const string body = """
                int n = state(0);
                if (!admin) { Page.title("guest"); return <div><button class="inc" onClick={() => { n = n + 1; }}>+</button></div>; }
                Page.title($"admin {n}");
                return <div><button class="inc" onClick={() => { n = n + 1; }}>+</button></div>;
                """;
            Run(body, "await click('.inc'); assert.strictEqual(document.title, 'guest');", "bool admin = false");
            Run(body, "await click('.inc'); assert.strictEqual(document.title, 'admin 1');", "bool admin = false", "admin=1");
        });

        Test("Page.redirect and Page.head in branches", () =>
        {
            string body = "int n = state(0);\nif (n == 1) Page.head(\"<meta name='robots' content='noindex'>\");\nif (n > 1 && admin) { Page.redirect(\"/done\"); }\nreturn <div>" + Inc + "</div>;";
            Run(body, """
                const went = [];
                __lyn.navigate = (url) => { went.push(url); };
                await click('.inc');
                assert.strictEqual($$('meta').filter((m) => m.getAttribute('name') === 'robots').length, 1);
                await click('.inc');
                assert.strictEqual($$('meta').filter((m) => m.getAttribute('name') === 'robots').length, 0);
                assert.deepStrictEqual(went, ['/done']);
                """, "bool admin = false", "admin=1");
            Run(body, """
                const went = [];
                __lyn.navigate = (url) => { went.push(url); };
                await click('.inc');
                await click('.inc');
                assert.deepStrictEqual(went, []);
                """, "bool admin = false");
        });
    }

    private static void NotSent()
    {
        const string act = "<button onClick={() => { open = !open; }}>x</button>";

        Test("returns a guest doesn't get: the secret is nowhere in the response", () =>
        {
            Guarded("bool isOpen = state(open);\nstring secret = load_secret();\nif (!admin) return <p onClick={() => { isOpen = !isOpen; }}>denied</p>;\nif (isOpen) return <p>{secret}</p>;\nreturn <button onClick={() => { isOpen = true; }}>x</button>;");
            Guarded("bool isOpen = state(open);\nstring secret = load_secret();\nif (admin) { if (isOpen) return <p>{secret}</p>; }\nreturn <button onClick={() => { isOpen = true; }}>x</button>;");
            Guarded("bool isOpen = state(open);\nstring secret = load_secret();\nreturn admin ? <p onClick={() => { console.log(secret); }}>x</p> : <i onClick={() => { isOpen = true; }}>x</i>;");
            // The admin's page starts closed, and has it for when the browser opens it
            Run("bool isOpen = state(open);\nstring secret = load_secret();\nif (!admin) return <p>denied</p>;\nif (isOpen) return <p class=\"l\">{secret}</p>;\nreturn <button class=\"b\" onClick={() => { isOpen = true; }}>x</button>;",
                $"await click('.b'); assert.strictEqual(T('.l'), '{Secret}');", "bool admin = false, bool open = false", "admin=1");
        });

        Test("values assigned in a branch a guest doesn't get", () =>
        {
            const string ret = "return <p onClick={() => { isOpen = !isOpen; }}>{isOpen ? label : \"-\"}</p>;";
            Guarded("bool isOpen = state(open);\nstring secret = load_secret();\nstring label = \"none\";\nif (admin) label = secret;\n" + ret);
            Guarded("bool isOpen = state(open);\nstring secret = load_secret();\nstring label = \"none\";\nif (isOpen) { if (admin) label = secret; }\nreturn <p onClick={() => { isOpen = !isOpen; }}>{label}</p>;");
            Guarded("bool isOpen = state(open);\nstring secret = load_secret();\nstring label = \"none\";\nif (admin) { if (isOpen) label = secret; }\nreturn <p onClick={() => { isOpen = !isOpen; }}>{label}</p>;");
            Guarded("bool isOpen = state(open);\nstring secret = load_secret();\nstring label;\nswitch (admin) { case true: label = isOpen ? secret : \"-\"; break; default: label = isOpen ? \"o\" : \"c\"; break; }\nreturn <p onClick={() => { isOpen = !isOpen; }}>{label}</p>;");
        });

        Test("mixed conditions, in both orders, with || and ! and through locals", () =>
        {
            foreach (string cond in new[] { "admin && isOpen", "isOpen && admin", "(isOpen) && (admin && n < 5)", "!(!admin || !isOpen)", "both", "isOpen && (n == 0 && admin)" })
                Guarded($"bool isOpen = state(open);\nint n = state(0);\nstring secret = load_secret();\nbool both = admin && isOpen;\nif ({cond}) return <p>{{secret}}</p>;\nreturn <button onClick={{() => {{ isOpen = true; }}}}>x</button>;");
            foreach (string cond in new[] { "!admin || !isOpen", "!isOpen || !admin" })
                Guarded($"bool isOpen = state(open);\nstring secret = load_secret();\nif ({cond}) return <button onClick={{() => {{ isOpen = true; }}}}>x</button>;\nelse return <p>{{secret}}</p>;");
            foreach (string cond in new[] { "admin && isOpen", "isOpen && admin" })
                Guarded($"bool isOpen = state(open);\nstring secret = load_secret();\nstring label = \"none\";\nif ({cond}) label = secret;\nreturn <p onClick={{() => {{ isOpen = !isOpen; }}}}>{{label}}</p>;");
        });

        Test("a condition held in a local, in a local that holds another one, and negated", () =>
        {
            const string locals = """
                bool isOpen = state(open);
                string secret = load_secret();
                bool show = admin && isOpen;
                var hide = !admin || !isOpen;
                bool again = show;
                bool hidden = !again;
                bool flipped = !(hide);
                bool single = admin & isOpen;
                bool later = false;
                if (isOpen) later = admin;
                """;
            foreach (string cond in new[]
            {
                "show", "!hide", "again", "!hidden", "flipped", "!(!admin || !isOpen)", "!(hide || false)", "show == true", "hide == false",
                "hide != true", "admin & isOpen", "!(!admin | !isOpen)", "single", "later", "again && !hide", "(show ? true : false)"
            })
            {
                Guarded($"{locals}\nif ({cond}) return <b>{{secret}}</b>;\nreturn <button onClick={{() => {{ isOpen = true; }}}}>x</button>;");
                Guarded($"{locals}\nstring label = \"none\";\nif ({cond}) {{ label = secret; }}\nreturn <p onClick={{() => {{ isOpen = !isOpen; }}}}>{{label}}</p>;");
                Guarded($"{locals}\nreturn <p onClick={{() => {{ isOpen = !isOpen; }}}}>{{{cond} ? <b>{{secret}}</b> : null}}</p>;");
            }
            foreach (string cond in new[] { "hide", "!show", "hidden", "!again" })
                Guarded($"{locals}\nif ({cond}) return <button onClick={{() => {{ isOpen = true; }}}}>x</button>;\nreturn <b>{{secret}}</b>;");
            // And it still switches for an admin
            Run("int n = state(0);\nvar hide = !admin || n == 0;\nif (!hide) return <b class=\"l\">in</b>;\nreturn <p class=\"l\">out" + Inc + "</p>;",
                "await click('.inc'); assert.strictEqual(T('.l'), 'in');", "bool admin = false", "admin=1");
        });

        Test("a condition held in a local that is set in several steps", () =>
        {
            var flags = new (string Set, string Is)[]
            {
                ("bool show = false; if (admin) { show = n > 0; }", "show"),
                ("bool show; if (admin) { show = n > 0; } else { show = false; }", "show"),
                ("bool show = n > 0; if (!admin) { show = false; }", "show"),
                ("bool show = n > 0; show = show && admin;", "show"),
                ("bool show = n > 0; show &= admin;", "show"),
                ("bool show = admin; show &= n > 0;", "show"),
                ("bool hide = n == 0; hide |= !admin;", "!hide"),
                ("bool hide = false; if (!admin) { hide = true; } else if (n == 0) { hide = true; }", "!hide"),
                ("bool show = admin ? n > 0 : false;", "show"),
                ("bool show = !admin ? false : n > 0;", "show"),
                ("bool show = n > 0 ? admin : false;", "show"),
                ("bool show = false; if (n > 0) { if (admin) show = true; }", "show"),
                ("bool show = n > 0; bool b = show; if (!admin) b = false; show = b;", "show"),
                ("bool show = n > 0; switch (admin) { case false: show = false; break; }", "show"),
                ("bool? show = null; if (admin) { show = n > 0; }", "show ?? false"),
                ("bool? show = null; if (admin) { show = n > 0; }", "show == true"),
                ("bool? hide = true; if (admin) { hide = null; if (n == 0) hide = true; }", "hide != true"),
                ("bool show = admin && n > 0;", "show != false"),
                ("bool show = admin && n > 0;", "show.Equals(true)"),
                ("bool show = n > 0; if (!admin) { show = false; }", "show == true"),
                ("bool show = n > 0; if (!admin) { show = false; }", "show != false"),
                ("bool show = n > 0; if (!admin) { show = false; }", "!(show == false)"),
                ("bool show = n > 0; if (!admin) { show = false; }", "true == show"),
                ("bool show = n > 0; if (!admin) { show = false; }", "false != show"),
                ("bool show = n > 0; if (!admin) { show = false; }", "!(false == show)"),
                ("bool show = n > 0; if (!admin) { show = false; }", "show == true == true"),
                ("bool show = n > 0; show = show & admin;", "show"),
                ("bool hide = n == 0; hide = hide | !admin;", "hide == false"),
                ("bool show = n > 0 && admin; show ^= false;", "show"),
                ("bool hide = n > 0 && admin; hide ^= true;", "!hide"),
                ("string? x = null; if (admin) { x = n > 0 ? secret : null; }", "x != null"),
                ("string? x = null; if (admin && n > 0) { x = \"x\"; }", "x is not null"),
                ("string? x = null; if (admin && n > 0) { x = \"x\"; }", "null != x"),
                ("string? x = null; if (n > 0) { x = admin ? \"x\" : null; }", "!(x == null)"),
                ("string? x = null; if (n > 0) { x = admin ? \"x\" : null; }", "!(x is null)"),
                ("int level = 0; if (admin) { level = n; }", "level > 0"),
                ("int level = 0; if (n > 0) { level += admin ? 3 : 0; }", "level > 0"),
                ("int level = 1; if (n > 0) { level = level * 2; if (!admin) level = level - 1; }", "level == 2"),
                ("string mode = \"a\"; if (n > 0) { mode += admin ? \"b\" : \"c\"; }", "mode == \"ab\""),
                ("int level = 0; if (admin) { level += n; }", "level > 0"),
                ("int level = n; if (!admin) { level = 0; }", "level > 0 && secret != \"\""),
                ("string mode = \"no\"; if (admin && n > 0) { mode = \"yes\"; }", "mode == \"yes\""),
                ("var mode = admin && n > 0 ? \"yes\" : \"no\";", "mode == \"yes\""),
                ("string? mode = null; if (n > 0) { mode = admin ? \"yes\" : \"no\"; }", "mode == \"yes\""),
            };
            const string head = "int n = state(open ? 1 : 0);\nstring secret = load_secret();\n", more = "<a class=\"inc\" onClick={() => { n = n + 1; }}>+</a>";
            string signature = "bool admin = false, bool open = false";
            bool all = Environment.GetEnvironmentVariable("LYN_ALL") == "1"; // every page in the fake browser too, rather than one in seven
            // Each in a page of its own, of one app
            string[] Forms(string set, string show) => new[]
            {
                $"{set}\nstring v = \"no\";\nif ({show}) {{ v = secret; }}\nreturn <p><b class=\"l\">{{v}}</b>{more}</p>;",
                $"{set}\nif (!({show})) {{ return <p><b class=\"l\">no</b>{more}</p>; }}\nstring v = secret;\nreturn <p><i>{{n}}</i><b class=\"l\">{{v}}</b>{more}</p>;",
                $"{set}\nstring v = {show} ? secret : \"no\";\nreturn <p><b class=\"l\">{{v}}</b>{more}</p>;",
                $"{set}\nreturn <p><b class=\"l\">{{{show} ? secret : \"no\"}}</b>{more}</p>;",
                $"return <p>{{map(new List<int> {{ 1 }}, i => {{ {set} if ({show}) return <b class=\"l\">{{secret}}</b>; return <b class=\"l\">no</b>; }})}}{more}</p>;",
                $"return <p>{{map(new List<int> {{ 1 }}, i => {{ {set} string v = {show} ? secret : \"no\"; return <b class=\"l\">{{v}}</b>; }})}}{more}</p>;",
            };
            var bodies = flags.SelectMany(f => Forms(f.Set, f.Is)).ToList();
            string dir = NewApp();
            for (int i = 0; i < bodies.Count; i++)
                File.WriteAllText(Path.Combine(dir, "ui", "pages", $"p{i}.lyncs"), Page(head + bodies[i], signature).Replace("LynNode Home(", $"LynNode P{i}("));
            var app = LynApp.FromDir(dir);
            for (int i = 0; i < bodies.Count; i++)
            {
                string Get(string query) => (string)PageOf(app, $"/p{i}", query)["body"]!;
                AssertNotContains(Get(""), Secret, "a guest's page: " + bodies[i]);
                AssertNotContains(Get("open=1"), Secret, "a guest's page that starts open: " + bodies[i]);
                AssertContains(Get("admin=1"), Secret, "an admin's page: " + bodies[i]);
                AssertContains(Get("admin=1&open=1"), Secret, "an admin's page that starts open: " + bodies[i]);
                if ((!all && i % 7 != 0) || !HasNode()) continue;
                foreach (string query in new[] { "", "admin=1", "admin=1&open=1" })
                {
                    string what = Json.LynJson.Quote(bodies[i]);
                    string closed = $"assert.strictEqual(T('.l'), 'no', {what});\n", open = $"assert.strictEqual(T('.l'), {(query == "" ? "'no'" : $"'{Secret}'")}, {what});\n";
                    InBrowser(new() { ["/"] = PageOf(app, $"/p{i}", query) }, Helpers + (query.Contains("open") ? open : closed + "await click('.inc');\n" + open) + "assert.deepStrictEqual(errors, []);");
                }
            }
        });

        Test("the same condition on state, asked twice", () =>
        {
            const string head = "int n = state(open ? 1 : 0);\nstring secret = load_secret();\n", more = "<a class=\"inc\" onClick={() => { n = n + 1; }}>+</a>";
            string signature = "bool admin = false, bool open = false";
            string Shown(string v) => $"return <p><b class=\"l\">{v}</b>{more}</p>;";
            string Item(string item) => $"return <p>{{map(new List<int> {{ 1 }}, i => {{ {item} }})}}{more}</p>;";
            foreach (string body in new[]
            {
                $"if (n > 0 && !admin) {Shown("no")}\nif (n > 0) {Shown("{secret}")}\n{Shown("no")}",
                $"if (n > 0 && !admin) {Shown("no")}\nelse if (n > 0) {Shown("{secret}")}\n{Shown("no")}",
                $"if (!admin && n > 0) {{ {Shown("no")} }}\nif (n > 0) {{ {Shown("{secret}")} }}\n{Shown("no")}",
                $"if (n == 0 || !admin) {Shown("no")}\nif (n != 0) {Shown("{secret}")}\n{Shown("no")}",
                $"string v = \"no\";\nif (n > 0 && !admin) v = \"no\";\nelse if (n > 0) v = secret;\n{Shown("{v}")}",
                $"string v;\nif (n > 0 && !admin) {{ v = \"no\"; }} else {{ v = \"no\"; if (n > 0) {{ v = secret; }} }}\n{Shown("{v}")}",
                $"bool denied = n > 0 && !admin;\nstring v = denied ? \"no\" : n > 0 ? secret : \"no\";\n{Shown("{v}")}",
                $"bool on = n > 0;\nif (on && !admin) {Shown("no")}\nif (n > 0) {Shown("{secret}")}\n{Shown("no")}",
                $"bool on = n > 0;\nbool off = !on;\nif (!admin && !off) {Shown("no")}\nstring v = \"no\";\nif (on) v = secret;\n{Shown("{v}")}",
                $"int m = n * 2;\nif (m > 1 && !admin) {Shown("no")}\nif (m > 1) {Shown("{secret}")}\n{Shown("no")}",
                Shown("{n > 0 && !admin ? \"no\" : n > 0 ? secret : \"no\"}"),
                Item($"if (n > 0 && !admin) return <b class=\"l\">no</b>; if (n > 0) return <b class=\"l\">{{secret}}</b>; return <b class=\"l\">no</b>;"),
                Item($"if (n >= i && !admin) return <b class=\"l\">no</b>; else if (n >= i) return <b class=\"l\">{{secret}}</b>; return <b class=\"l\">no</b>;"),
                Item($"bool on = n >= i; return <b class=\"l\">{{on && !admin ? \"no\" : on ? secret : \"no\"}}</b>;"),
            })
            {
                Guarded(head + body);
                AssertContains(BodyOf(head + body, signature, "admin=1&open=1"), Secret, body);
                Run(head + body, $"assert.strictEqual(T('.l'), 'no');\nawait click('.inc');\nassert.strictEqual(T('.l'), '{Secret}');", signature, "admin=1");
                Run(head + body, "assert.strictEqual(T('.l'), 'no');\nawait click('.inc');\nassert.strictEqual(T('.l'), 'no');", signature);
            }
            // What it reads changed in between, or it gives something else each time: not the same condition
            foreach (string body in new[]
            {
                $"int c = n;\nif (c > 0 && !admin) {Shown("no")}\nc = c + 1;\nif (c > 0) {Shown("{secret}")}\n{Shown("no")}",
                $"string w = open ? \"\" : \"x\";\nif (w + n == \"x0\" && !admin) {Shown("no")}\nw = \"x\";\nif (w + n == \"x0\") {Shown("{secret}")}\n{Shown("no")}",
                Item($"int c = n; if (c > 0 && !admin) return <b class=\"l\">no</b>; c = c + i; if (c > 0) return <b class=\"l\">{{secret}}</b>; return <b class=\"l\">no</b>;"),
            })
                AssertContains(BodyOf(head + body, signature, ""), Secret, "a guest can get there: " + body);
        });

        Test("many conditions that depend on each other compile in no time, or say so", () =>
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var body = new System.Text.StringBuilder("int n = state(0);\nint m = state(0);\nstring secret = load_secret();\nint c = 0;\nbool f = false;\nstring v = \"no\";\n");
            for (int i = 0; i < 14; i++) body.Append($"if (c > {i} && n != {i} || f && admin) {{ c = n + {i}; }}\nif (m == {i}) {{ f = !f; }} else if (c == {i}) {{ f = admin && n > {i}; }}\n");
            body.Append("if (f && c > 3 && admin) v = secret;\nreturn <p onClick={() => { n = n + 1; }}>{v}</p>;");
            try { Guarded(body.ToString(), sent: false); }
            catch (LynErrors.CompileError e) { AssertContains(e.Message, "too many"); }
            AssertTrue(watch.Elapsed < TimeSpan.FromSeconds(60), $"took {watch.Elapsed}");
        });

        Test("a value assigned where a return in another branch leaves one way on", () =>
            Guarded("bool isOpen = state(open);\nint n = state(0);\nstring secret = load_secret();\nstring a = \"a\";\nif (n == 0) { if (isOpen && admin) a = secret; else return <p onClick={() => { isOpen = true; }}>x</p>; }\nreturn <p onClick={() => { n = 1; }}>{a}</p>;"));

        Test("the later operands of a condition", () =>
        {
            foreach (string cond in new[] { "admin && word == secret", "word != \"\" && (admin && word == secret)", "!(!admin || word != secret)" })
                Guarded($"string word = state(code);\nstring secret = load_secret();\nif ({cond}) return <p>right</p>;\nreturn <input onInput={{e => {{ word = e.target.value; }}}} />;");
            Guarded("string word = state(code);\nstring secret = load_secret();\nreturn <p onClick={() => { word = \"\"; }}>{admin && word == secret ? \"right\" : \"wrong\"}</p>;");
        });

        Test("?:, && and permission=... in markup, and handlers of markup that wasn't rendered", () =>
        {
            const string head = "bool isOpen = state(open);\nstring secret = load_secret();\n";
            Guarded(head + "return <div>{admin && isOpen ? <p>{secret}</p> : null}" + act.Replace("open", "isOpen") + "</div>;");
            Guarded(head + "return <div>{isOpen ? <p>{admin ? secret : \"-\"}</p> : null}" + act.Replace("open", "isOpen") + "</div>;");
            Guarded(head + "return <div>{admin ? <button onClick={() => { console.log(secret, isOpen); }}>log</button> : null}</div>;");
            Guarded(head + "return <div>{map(list(1, 2), i => admin ? <button onClick={() => { console.log(secret, i); }}>log</button> : <i onClick={() => { isOpen = true; }}>x</i>)}</div>;");
            Guarded(head + "return <div>{code switch { \"admin\" => <button onClick={() => { console.log(secret); }}>log</button>, _ => <i onClick={() => { isOpen = true; }}>x</i> }}</div>;", "code=admin");
            Guarded(head + "return <div><button permission=\"secrets\" onClick={() => { console.log(secret); }}>log</button>{isOpen ? <b permission=\"secrets\">{secret}</b> : null}</div>;", sent: false);
        });

        Test("statements in a lambda's body", () =>
        {
            const string head = "int n = state(open ? 1 : 0);\nstring secret = load_secret();\n";
            string List(string item) => head + "return <div>{map(new List<int> { 1, 2 }, i => { " + item + " })}<a onClick={() => { n = n + 1; }}>x</a><u>{n}</u></div>;";
            const string yes = "return <b title={str(n)}>{secret}</b>;", no = " return <i onClick={() => { n = i; }}>-</i>;";
            foreach (string item in new[]
            {
                "if (admin) " + yes + no,
                "if (!admin) return <i onClick={() => { n = i; }}>-</i>; " + yes,
                "if (!admin) { if (n > 5) return <u/>; else return <i/>; } " + yes,
                "if (n > 5) return <u/>; else if (!admin) return <i/>; else " + yes,
                "bool show = admin && n >= 0; if (show) " + yes + no,
                "var hide = !admin || i > 5; if (!hide) " + yes + no,
                "bool show = false; if (admin) show = true; if (show) " + yes + no,
                "bool show = admin; bool also = show && n >= 0; return <p>{also ? secret : \"\"}{n}</p>;",
                "bool show = admin; return <p>{show ? <b>{secret}</b> : null}{n}</p>;",
                "string role = admin ? \"a\" : \"g\"; if (role == \"a\") " + yes + no,
                "string text = secret + i; if (!admin) return <i onClick={() => { n = i; }}>-</i>; return <b>{text}{n}</b>;",
                "string text = secret + i; string more = text + n; return <p>{admin ? more : \"-\"}</p>;",
                "switch (admin) { case true: " + yes + " default:" + no + " }",
                "switch (code) { case \"x\": return <u/>; case \"y\": case \"admin\": " + yes + " } " + no,
            })
                Guarded(List(item), "admin=1&code=admin");
            string signature = "bool admin = false, bool open = false, string code = \"\"";
            Run("int n = state(0);\nstring word = load_secret();\nreturn <div><p class=\"l\">{map(new List<int> { 1, 2 }, i => { string text = word + i; string kind = \"none\"; if (n == i) kind = \"same\"; else if (n > i) { kind = \"more\"; } if (!admin && n > 1) return <i>-</i>; switch (kind) { case \"same\": return <b>{text}</b>; case \"more\": kind = \"big\"; break; } return <i>{kind}</i>; })}</p>" + Inc + "</div>;",
                $"assert.strictEqual(T('.l'), 'nonenone');\nawait click('.inc');\nassert.strictEqual(T('.l'), '{Secret}1none');\nawait click('.inc');\nassert.strictEqual(T('.l'), 'big{Secret}2');", signature, "admin=1");
        });

        Test("Page.title, Page.head and Page.redirect after a return, and in a branch", () =>
        {
            const string head = "bool isOpen = state(open);\nstring secret = load_secret();\n";
            const string deny = "if (!admin) return <p onClick={() => { isOpen = !isOpen; }}>denied</p>;\n";
            string ret = "\nreturn <div>" + act.Replace("open", "isOpen") + "</div>;";
            foreach (string call in new[] { "Page.title(isOpen ? secret : \"x\");", "Page.head(isOpen ? \"<meta name='d' content='\" + secret + \"'>\" : \"\");", "if (isOpen) Page.redirect(\"/\" + secret);" })
            {
                Guarded(head + deny + call + ret, call.Contains("redirect") ? "admin=1" : "admin=1&open=1");
                Guarded(head + "if (admin) { " + call + " }" + ret);
            }
            Run("int n = state(0);\nif (!admin) return <p>" + Inc + "</p>;\nif (n > 0) Page.redirect(\"/in\");\nreturn <p>" + Inc + "</p>;", """
                const went = [];
                __lyn.navigate = (url) => { went.push(url); };
                await click('.inc');
                assert.deepStrictEqual(went, []);
                """, "bool admin = false");
        });

        Test("a condition on state doesn't hold back what it shows later, and one the server ruled out doesn't run", () =>
        {
            AssertContains(BodyOf("bool isOpen = state(false);\nstring secret = load_secret();\nif (isOpen) return <p>{secret}</p>;\nreturn <button onClick={() => { isOpen = true; }}>x</button>;", "", ""), Secret);
            // boom() would throw: && stops before it, in the if and in what the server decides ahead
            BodyOf("bool isOpen = state(false);\nif (admin && boom()) return <p>a</p>;\nif (isOpen && admin && boom()) return <p>b</p>;\nreturn <button onClick={() => { isOpen = true; }}>x</button>;", "bool admin = false", "");
        });

        Test("props that browser code doesn't read stay on the server", () =>
        {
            const string body = "int n = state(0);\nif (n > 0 && !open) return <p>{a}</p>;\nreturn <button onClick={() => { n = n + 1; }}>x</button>;";
            string page = BodyOf(body, "bool open = false, string a = \"\", string b = \"\"", "a=AAAA1&b=BBBB2");
            AssertContains(page, "AAAA1");
            AssertNotContains(page, "BBBB2");
            AssertNotContains(BodyOf(body, "bool open = false, string a = \"\", string b = \"\"", "a=AAAA1&b=BBBB2&open=1"), "AAAA1");
        });
    }

    private static void Errors()
    {
        string end = "\nreturn <p>{label}" + Inc + "</p>;";

        Test("a value that state changes in a loop, a try or in place", () =>
        {
            Fails(4, "int n = state(0);\nstring label = \"\";\nfor (int i = 0; i < n; i++)\n    label += \"*\";" + end, "`label`", "a loop", "if/else");
            Fails(3, "int n = state(0);\nstring label = \"\";\ntry { label = str(10 / n); } catch (Exception) { }" + end, "`label`", "a try");
            Fails(3, "int n = state(0);\nvar label = new List<int>();\nif (n > 0) label.Add(n);" + end, "`label`", "in place");
        });

        Test("a variable a condition on state declares", () =>
        {
            Fails(3, "int n = state(0);\nstring label = \"\";\nif (n > 0 && word is string w && w.Length > 1) label = w;" + end.Replace("{label}", "{label}{n}"), "w");
            Js("int n = state(0);\nif (word is string w && w.Length > 1 && n > 0) return <p>x</p>;\nreturn <p>" + Inc + "</p>;", "object? word = null");
        });

        Test("`is true` in a condition on state", () =>
        {
            foreach (string cond in new[] { "show is true", "show is not false" })
                Fails(3, $"int n = state(0);\nbool show = n > 0;\nif ({cond}) return <p>x</p>;\nreturn <p>{Inc}</p>;", "only `is null` and `is not null` are translated");
        });

        Test("a switch the browser can't follow", () =>
            Fails(5, "int n = state(0);\nstring label = \"\";\nswitch (n)\n{\n    case > 3: label = \"many\"; break;\n}" + end, "`label`", "switch"));

        Test("a return that depends on state, in a loop, a try or such a switch", () =>
        {
            Fails(4, "int n = state(0);\nforeach (int i in new[] { 1, 2 })\n{\n    if (i == n) return <p>{i}</p>;\n}\nreturn <p>" + Inc + "</p>;", "this return is inside a loop", "?:");
            Fails(3, "int n = state(0);\nif (n > 0)\n    try { return <p>a</p>; } catch (Exception) { }\nreturn <p>" + Inc + "</p>;", "a try");
            Fails(4, "int n = state(0);\nswitch (n)\n{\n    case > 3: return <p>many</p>;\n}\nreturn <p>" + Inc + "</p>;", "a switch");
            // Not when the server decides them
            Js("int n = state(0);\nforeach (int i in new[] { 1, 2 })\n{\n    if (i == m) return <p>{i}" + Inc + "</p>;\n}\nreturn <p>" + Inc + "</p>;", "int m = 0");
        });

        Test("a value computed on the server after a return that depends on state", () =>
        {
            Fails(3, "int n = state(0);\nif (n > 0) return <p>" + Inc + "</p>;\nstring label = load_secret();" + end, "`label` is computed after a return that depends on state", "before the first `if`");
            // Before it is fine, and so is one the browser can compute
            Js("int n = state(0);\nstring a = load_secret();\nif (n > 0) return <p>" + Inc + "</p>;\nstring label = upper(a) + n;" + end);
        });

        Test("state() in a branch, or after a return that depends on state; a change to state that depends on it", () =>
        {
            Fails(3, "int n = state(0);\nif (n > 0) {\n    int m = state(1);\n}\nreturn <p>" + Inc + "</p>;", "state()", "top level");
            Fails(3, "int n = state(0);\nif (n > 0) return <p>" + Inc + "</p>;\nint m = state(1);\nreturn <p>{m}</p>;", "state(", "before the first `if`");
            Fails(3, "int n = state(0);\nint m = context(\"m\", 0);\nif (n > 0) m = 5;\nreturn <p>{m}" + Inc + "</p>;", "`m` is state", "event handlers");
        });

        Test("a handler that assigns to a computed value; a component, children or <body> where the browser renders", () =>
        {
            Fails(4, "int n = state(0);\nstring label = \"a\";\nif (n > 0) label = \"b\";\nreturn <p onClick={() => { label = \"c\"; n = 1; }}>{label}</p>;", "`label` is computed from state");
            Fails(2, "int n = state(0);\nif (n > 0) return <p><Badge /></p>;\nreturn <p>" + Inc + "</p>;", "<Badge>", "server only", "hidden");
            Fails(2, "int n = state(0);\nif (n > 0) return <body></body>;\nreturn <p>" + Inc + "</p>;", "<body>");
            var e = AssertThrows<LynErrors.CompileError>(() => Js("int n = state(0);\nif (n > 0) return <p>{children}</p>;\nreturn <p>" + Inc + "</p>;", "LynNode? children = null"));
            AssertContains(e.Message, "`children` is markup the server rendered");
            AssertEqual(5, e.Line, e.Message);
        });

        Test("JSX in a Page.head that depends on state", () =>
        {
            Fails(2, "int n = state(0);\nPage.head(<meta name=\"n\" content={n} />);\nreturn <p>" + Inc + "</p>;", "a string, not JSX");
            Js("int n = state(0);\nPage.head(<meta name=\"n\" content=\"1\" />);\nreturn <p>" + Inc + "</p>;");
        });

        Test("Page.title in a loop that depends on state", () =>
            Fails(2, "int n = state(0);\nfor (int i = 0; i < n; i++) Page.title(str(i));\nreturn <p>" + Inc + "</p>;", "Page.title()", "a loop"));
    }
}
