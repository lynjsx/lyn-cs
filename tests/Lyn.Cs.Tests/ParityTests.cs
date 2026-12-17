using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Lyn.Compiler;
using Lyn.Json;
using Lyn.Runtime;
using Lyn.Util;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// Differential test: each fixture is C# browser-subset code, compiled by Roslyn and run on the server, and
/// compiled by CSharpToJs and run in Node with the shipped runtime (dist/lyn.js and the cs.json helpers a page
/// gets). Results are compared as a dump that shows each value's type and each map's keys, with their type, in
/// their order: JSON would hide both (a JS object lists "10" and "2" before "b"; 10 and "10" are the same key).
/// Also checked: a server value sent as JSON (state, RPC results) reads back in the browser as the server's own
/// parser reads it, and a browser value sent as JSON (RPC arguments) reaches the server as the server's would.
/// </summary>
public static class ParityTests
{
    /// <summary>Expressions, each run as <c>return expr;</c>.</summary>
    private static readonly string[] Expressions =
    {
        // Numbers and numeric coercion
        """7.0 / 2""",
        """-7 % 3""",
        """0.1 + 0.2""",
        """10 - 2.5 * 2""",
        """list(num("12"), num(" 5 "), num("1e3"), num(".5"), num("-2.5"), num("abc"), num(""), num(null), num("Infinity"))""",
        """list(num("0x10"), num(true), num(false), num("1,000"), num("1e"), num("5."))""",
        """list(toInt("3.9"), toInt(-3.9), toInt("abc"), toInt(true))""",
        """list(toInt(1e10), toInt(-1e10))""",
        """list(round(2.5), round(-2.5), round(0.5), round(-0.5), round(1.5))""",
        """list(round(1.005, 2), round(1234.5678, 2), round(2.675, 2), round(-1.25, 1))""",
        """list(round(0.125, 2), round(-0.125, 2), round(0.285, 2), round(1.255, 2), round("7.45", 1))""",
        """list(floor(-1.5), ceil(1.2), abs(-3), floor("2.7"))""",
        """list(min(3, 1, 2), max(3, 1, 2), max("10", "9"), min(-1, "x"))""",
        """list(max(listOf(4, 9, 2)), min(list(4.5, "2", 8)))""",
        """list(min(), max())""",
        """list(sum(listOf(1, 2, 3)), sum(list(1, "2", 3.5, true)), sum(listOf(1, 2, 3), x => x * 10))""",
        """list(ceilDiv(7, 2), ceilDiv(6, 3), ceilDiv(5, 0))""",
        """list(formatNumber(1234.5), formatNumber(1234567.891, 0), formatNumber(2.5, 0), formatNumber(0.125, 2))""",
        """list(formatNumber(-2.5, 0), formatNumber(0.375, 2), formatNumber(2.675, 2), formatNumber(-0.4, 0), formatNumber(1e21, 0), formatNumber("x"))""",
        // Strings: str() as Convert.ToString(v, InvariantCulture)
        """list(str(null), str("x"), str(42), str(1.5), str(true), str(false))""",
        // A list or dict is its JSON (DC-16)
        """list(str(list(1, 2, 3)), str(dict("a", 1, "b", list("x", null))), str(list()), str(dict()))""",
        """list(str(0.1 + 0.2), str(1.5e-7), str(0.0001), str(0.00001234), str(1e21), str(123456.789))""",
        """($"n={1.5} b={true} z={null} i={2}")""",
        """list(upper("abc"), lower("ABC"), trim("  x  "), substring("abcdef", 2, 3), substring("abc", 5), replace("banana", "a", "o"))""",
        """list(contains("haystack", "st"), contains(list(1, 2), "2"), startsWith("abc", "ab"), endsWith("abc", "bc"))""",
        """split("a,b,,c", ",")""",
        """split("abc", "")""",
        """join("-", list(1, true, null, 1.5, "x"))""",
        // Truthiness, equality, comparison
        """list(truthy(0), truthy(""), truthy("0"), truthy(null), truthy(0.0), truthy("false"), truthy(false), truthy(list()), truthy(dict()), truthy(-1))""",
        """truthy(0.0 / 0.0)""",
        """list(eq(1, "1"), eq(1, 1.0), eq(2.5, "2.5"), eq(null, ""), eq(null, null), eq("a", "A"), ne(2, "2"))""",
        """list(eq(true, "True"), eq(false, "false"))""",
        """list(1 < 2.5, 2 == 2.0, "a" == "a", 3 != 4, 2 >= 2)""",
        """(truthy("") ? "yes" : "no")""",
        // Lists
        """sort(list("b", "B", "a", "10", "9", "é"))""",
        """sort(list(10, 9, 1))""",
        """sortBy(list(dict("n", 2), dict("n", 10), dict("n", 1)), "n")""",
        """sortBy(list(dict("n", "b"), dict("n", "C"), dict("n", "a")), "n", true)""",
        """list(reverse(listOf(1, 2, 3)), slice(listOf(1, 2, 3, 4, 5), 1, 3), range(1, 4), chunk(listOf(1, 2, 3, 4, 5), 2))""",
        """list(unique(list(1, "1", 2, 2.0, "a", "a")), flatten(list(list(1, 2), 3, list())), concat(listOf(1, 2), 3), concat(listOf(1), listOf(2, 3)), without(list(1, "1", 2), 1))""",
        """list(count(listOf(1, 2, 3, 4), x => x % 2 == 0), any(listOf(1, 2), x => x > 1), all(listOf(1, 2), x => x > 1), any(list()), count(list()))""",
        """map(listOf(1, 2, 3), (x, i) => x * 10 + i)""",
        """filter(list(1, 0, "", null, "a"), x => truthy(x))""",
        """list(find(list(1, 2, 3), x => num(x) > 1), find(list(1, 2, 3), x => num(x) > 5))""",
        """list(size(list(1, 2)), size("héllo"), size(null), len(dict("a", 1)), isEmpty(list()), isEmpty(""))""",
        """list(get(list("a", "b"), 1), get(list("a"), 5, "dflt"), get(dict("a", 1), "b", "dflt"), get(null, "x", 0), get(dict("10", "x"), 10))""",
        // Maps (Dictionary<string, object?>): keys in the order they were added, integer-like ones included
        """dict("b", 1, "a", 2)""",
        """dict("b", 1, "10", 2, "2", 3)""",
        """dict(10, "x", 2, "y", "a", "z")""",
        """dict("2", "x", "10", "y")""",
        """dict("1", "a", 1, "b", "c", "d")""",
        """dict(true, 1, null, 2, 1.5, 3, 2.0, 4)""",
        """dict("__proto__", 1, "a", 2)""",
        """dict("4294967294", "i", "4294967295", "s", "007", "z", "-1", "m", "1", "x")""",
        """stringMap("z", "1", "5", "2")""",
        """mapOf("b", list(1, 2), "a", dict("2", "x", "1", "y"))""",
        """keys(dict("b", 1, "10", 2, "2", 3))""",
        """values(dict("b", 1, "10", 2, "2", 3))""",
        """withKey(dict("b", 1), "10", 2)""",
        """withKey(dict("b", 1, "10", 2), "b", 3)""",
        """withKey(withKey(dict("b", 1), "2", 2), "1", 3)""",
        """withKey(null, "5", 1)""",
    };

    /// <summary>Statement bodies; each returns a value.</summary>
    private static readonly string[] Bodies =
    {
        """string? s = null; return s ?? "fallback";""",
        """var a = "abc"; var b = "XY"; return a.ToUpper() + b.ToLower() + a.Length;""",
        """string? n = null; bool b = false; return $"[{n}][{b}][{1.25}]";""",
        """var m = dict("b", 1); m["10"] = 2; m["2"] = 3; m["a"] = 4; return m;""",
        """var m = dict("b", 1, "10", 2); m["b"] = 5; m["2"] = 6; return keys(m);""",
        """var m = dict("b", 1, "10", 2); var c = new Dictionary<string, object?>(m); c["2"] = 3; return list(m, c);""",
        """var m = dict("x", 1, "5", 2); var c = new Dict(m); return list(keys(c), values(c));""",
        """var k = "x"; var n = 10; return dict(k, 1, n, 2, "y", 3);""",
        """var m = new Dictionary<string, int>(); m["9"] = 1; m["z"] = 2; m["1"] = 3; return list(keys(m), values(m), m.Count);""",
        """Dictionary<string, object?> m = dict("b", 1); m["3"] = 2; return withKey(m, "1", 3);""",
        """var m = new Dictionary<int, string>(); m[10] = "a"; m[2] = "b"; return list(keys(m), values(m));""",
        """var rows = list(dict("id", 10, "n", "a"), dict("id", 2, "n", "b")); return map(rows, r => get(r, "n"));""",
        """var m = dict("a", 1); m["a"] = 2; return m;""",
        """var ids = list("10", "2"); var m = dict("b", 1); m[str(ids[0])] = 2; m[str(ids[1])] = 3; return m;""",
        """var xs = list(1, 2); xs[0] = "z"; return xs;""",
        """var m = dict("b", dict("x", 1)); var inner = (Dict)m["b"]!; inner["7"] = 2; return m;""",
        // Statements the browser compiler translates (DC-02, DC-03, DC-04 and the subset in docs/browser-stdlib.md)
        """var t = 0; for (int i = 0; i < 5; i++) { t += i; } return t;""",
        """int t = 0; int i = 0; while (i < 4) { int sq = i * i; t += sq; i++; } return t;""",
        """var r = ""; for (int i = 0, j = 10; i < 3; i++, j--) { r += i + ":" + j + ","; } return r;""",
        """var n = 0; do { n++; } while (n < 3); return n;""",
        """var s = "x"; var p = 2; var e = 3; var el = 4; var @default = 5; return s + p + e + el + @default;""",
        """var acc = new List<int>(); foreach (var x in listOf(3, 1, 2, 9)) { if (x == 1) continue; if (x == 9) break; acc.Add(x * 2); } return acc;""",
        """var m = dict("b", 1, "a", 2); var r = new List<object?>(); foreach (var (k, v) in m) { r.Add(k); r.Add(v); } return r;""",
        """var m = dict("b", 1); foreach (var kv in m) { return list(kv.Key, kv.Value); } return null;""",
        """var r = new List<string>(); foreach (var k in list(1, 2, 3, 7)) { switch (k) { case 1: r.Add("one"); break; case 2: case 3: r.Add("two-three"); break; default: r.Add("other"); break; } } return r;""",
        """try { throw new ArgumentException("bad"); } catch (InvalidOperationException) { return "ioe"; } catch (ArgumentException ex) { return "arg:" + ex.Message; }""",
        """var log = new List<string>(); try { log.Add("a"); throw new FormatException("f"); } catch (Exception ex) when (ex.Message == "f") { log.Add("caught"); } finally { log.Add("fin"); } return log;""",
        """var a = 1; var b = 2; (a, b) = (b, a); return list(a, b);""",
        """var (x, y) = (3, "q"); return list(x, y);""",
        """int a, b; a = b = 5; return a + b;""",
        """double d = 7.9; int i = (int)d; int j = (int)-2.7; long k = (long)(d * 2); return list(i, j, k, (double)i / 2);""",
        """int Sq(int x) => x * x; int Twice(int x) { return x * 2; } return Sq(4) + Twice(3);""",
        """var x = 1234.567; return list($"{x:N2}", $"{x:F1}", $"{7:D3}", $"{-7:D3}", x.ToString("N0"), $"{2.5:F0}", $"{0.125:F2}", $"{-0.4:F0}");""",
        """var xs = new List<int> { 3, 1, 2 }; xs.Remove(1); return list(xs.Count, xs.Contains(2), xs.IndexOf(2), xs.Sum(), xs.Max(), xs.Any(v => v > 2));""",
        """var m = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 }; m.Remove("a"); return list(m.ContainsKey("a"), m.ContainsKey("b"), m.Count);""",
        """var m = new Dictionary<string, object?> { { "k", 1 } }; m.Add("j", 2); return m;""",
        """int? n = null; n ??= 4; n += 1; var s = "abc"; return list(n, s.Substring(1), s.Contains("b"), "a,b".Split(","), string.Join("-", list(1, 2)), string.IsNullOrEmpty(""));""",
        """return list(Math.Round(2.5), Math.Round(3.5), Math.Round(-2.5), Math.Round(2.345, 2), Math.Clamp(15, 0, 10), Math.Max(2, 3));""",
        """return "\uD83D\uDE00".Length;""",
    };

    /// <summary>
    /// Known differences, documented in docs/limits.md ("C# values in the browser"): the browser's result is
    /// asserted too, so a change (a fix, or a new difference) shows up here.
    /// </summary>
    private static readonly (string Body, string Browser, bool InJson)[] Differences =
    {
        // int / int is an int in C#, a JS number division
        ("""return 7 / 2;""", "num:3.5000000000000000e0", false),
        // A whole-number double is an int in JS: C# writes 1E+17 for the double, as it would for a long
        ("""return str(1e17);""", "str:\"100000000000000000\"", false),
        ("""return str(-0.0);""", "str:\"0\"", false),
        // A long past 2^53 has no exact double
        ("""return 9007199254740993L;""", "num:9007199254740992", true),
        // decimal is a double in the browser: no scale
        ("""return str(1.10m);""", "str:\"1.1\"", false),
        // + with a string: JS writes null and true, C# "" and True (use $"..." or str())
        ("""string? n = null; return "a" + n + true;""", "str:\"anulltrue\"", false),
        // Dictionary<int, V> keys are strings in JS (as in JSON); keys(m) gives strings on both sides
        ("""var m = new Dictionary<int, string>(); m[10] = "a"; m[2] = "b"; return m;""", "{str:\"10\"=str:\"a\",str:\"2\"=str:\"b\"}", false),
        // A SortedDictionary is a map in insertion order in the browser
        ("""var m = new SortedDictionary<string, object?>(); m["b"] = 1; m["a"] = 2; return m;""", "{str:\"b\"=num:1,str:\"a\"=num:2}", false),
        // find() on a list of value types gives default(T) on the server when nothing matches
        ("""return find(listOf(1, 2, 3), x => x > 5);""", "null", false),
        // ToUpperInvariant keeps ß; JS's toUpperCase writes SS
        ("""return upper("ß");""", "str:\"SS\"", false),
        // ToLowerInvariant keeps İ; JS's toLowerCase writes i and a combining dot
        ("""return lower("İ");""", "str:\"i\\u0307\"", false),
        // round(-0.4) is -0 on both sides; JS writes it as "0" (as str(-0.0))
        ("""return str(round(-0.4));""", "str:\"0\"", false),
    };

    /// <summary>Values only the server makes (state, RPC results): checked as JSON read in the browser.</summary>
    private static readonly string[] ServerValues =
    {
        // Dictionary.Remove leaves a free slot that the next key takes: Dictionary's order isn't defined after a
        // removal, but whatever order the server writes, the browser keeps
        """var m = dict("a", 1, "b", 2, "c", 3); m.Remove("b"); m["d"] = 4; return m;""",
        """return new SortedDictionary<string, object?> { ["b"] = 1, ["10"] = 2, ["a"] = 3, ["2"] = 4 };""",
        """return new Dictionary<int, string> { [10] = "a", [2] = "b", [-1] = "c" };""",
        """return dict("\u0000x", 1, "5", 2, "a\"b\\c", 3, "0", 4, "\u00001", 5);""",
        """return dict("outer", dict("2", "x", "1", "y"), "list", list(dict("b", 1, "0", 2)), "empty", dict(), "nums", list(2.5, 2, 1e21, 1.5e-7, -0.0, 1.10m));""",
        """return new Dictionary<string, object?> { ["z"] = 1, ["10"] = 2, ["1"] = 3, ["x"] = list(dict("9", 1, "8", 2)) };""",
        """var m = new Dictionary<string, object?>(); for (int i = 20; i > 0; i--) m[i.ToString()] = i; m["k"] = 0; return m;""",
    };

    private const string JsHarness = """
        globalThis.window = globalThis;
        globalThis.document = { readyState: 'complete', querySelectorAll: () => [], querySelector: () => null, addEventListener() {} };
        const fs = require('fs');
        (0, eval)(fs.readFileSync(process.argv[2], 'utf8'));
        (0, eval)(fs.readFileSync(process.argv[3], 'utf8'));
        const php = __pe.php;
        // (php.ownKeys/json/parseJson are new: the fallbacks let this run against an older runtime)
        const ownKeys = php.ownKeys || Object.keys;
        const toJson = php.json || JSON.stringify;
        const parseJson = php.parseJson || JSON.parse;
        const q = (s) => '"' + s.replace(/[\\"\u0000-\u001f\u007f-￿]/g, (c) => (c === '"' || c === '\\' ? '\\' + c : '\\u' + c.charCodeAt(0).toString(16).padStart(4, '0'))) + '"';
        function num(v) {
          if (Number.isNaN(v)) return 'NaN';
          if (v === Infinity || v === -Infinity) return v > 0 ? 'Infinity' : '-Infinity';
          if (Number.isInteger(v) && Math.abs(v) < 9223372036854775808) return BigInt(v).toString();
          const [m, e] = v.toExponential(16).split('e');
          return m + 'e' + Number(e);
        }
        function dump(v) {
          if (v === null || v === undefined) return 'null';
          if (typeof v === 'boolean') return 'bool:' + v;
          if (typeof v === 'string') return 'str:' + q(v);
          if (typeof v === 'number') return 'num:' + num(v);
          if (Array.isArray(v)) return '[' + v.map(dump).join(',') + ']';
          if (typeof v === 'object') return '{' + ownKeys(v).map((k) => 'str:' + q(k) + '=' + dump(v[k])).join(',') + '}';
          return 'obj:' + q(String(v));
        }
        const cases = JSON.parse(fs.readFileSync(process.argv[4], 'utf8'));
        const inputs = JSON.parse(fs.readFileSync(process.argv[5], 'utf8'));
        const out = { cases: [], inputs: [] };
        for (const body of cases) {
          try {
            const v = new Function(body)();
            out.cases.push({ d: dump(v), j: toJson(v) ?? 'null' });
          } catch (e) {
            out.cases.push({ d: 'throws', j: 'null', e: String(e && e.message) });
          }
        }
        for (const text of inputs) {
          try { out.inputs.push(dump(parseJson(text))); } catch (e) { out.inputs.push('throws: ' + (e && e.message)); }
        }
        process.stdout.write(JSON.stringify(out));
        """;

    private sealed record Fixture(string Label, string Body, bool Browser, string? Differs, bool JsonDiffers = false);

    public static void Run()
    {
        Suite("Parity: C# on the server vs the same code compiled for the browser", () =>
        {
            var fixtures = new List<Fixture>();
            foreach (string e in Expressions) fixtures.Add(new Fixture(e, $"return {e};", true, null));
            foreach (string b in Bodies) fixtures.Add(new Fixture(b, b, true, null));
            foreach (var (b, js, inJson) in Differences) fixtures.Add(new Fixture(b, b, true, js, inJson));
            foreach (string b in ServerValues) fixtures.Add(new Fixture(b, b, false, null));

            // The server's results
            var server = new List<(object? Value, string Dump)>();
            Exception? compileError = null;
            try { server = RunServer(fixtures); }
            catch (Exception ex) { compileError = ex; }

            // The browser's: each body compiled by CSharpToJs, run with the runtime a page gets
            var jsBodies = new List<string>();
            var usedCs = new HashSet<string>(StringComparer.Ordinal);
            var compileFailures = new List<string>();
            foreach (var f in fixtures.Where(f => f.Browser))
            {
                var c2j = new CSharpToJs(new List<JsxNode>(), new HashSet<string>(), new Dictionary<string, string>(),
                    new HashSet<string>(), new Dictionary<string, int>(), new HashSet<string>());
                try
                {
                    jsBodies.Add(c2j.EmitBlockBody(f.Body, false));
                    usedCs.UnionWith(c2j.UsedCs);
                }
                catch (Exception ex)
                {
                    jsBodies.Add("throw new Error('not compiled');");
                    compileFailures.Add($"{f.Label}: {ex.Message}");
                }
            }
            var inputs = compileError is null ? server.Select(s => LynJson.Stringify(s.Value)).ToList() : new List<string>();

            Node? node = null;
            Exception? nodeError = null;
            try { node = RunNode(jsBodies, usedCs, inputs); }
            catch (Exception ex) { nodeError = ex; }

            Test($"{fixtures.Count(f => f.Browser && f.Differs is null)} fixtures give the same values, types and key order on both sides", () =>
            {
                if (compileError is not null) throw compileError;
                if (nodeError is not null) throw nodeError;
                AssertEqual(0, compileFailures.Count, "CSharpToJs could not compile: " + string.Join("; ", compileFailures));
                var failures = new List<string>();
                int j = 0;
                for (int i = 0; i < fixtures.Count; i++)
                {
                    if (!fixtures[i].Browser) continue;
                    var js = node!.Cases[j++];
                    if (fixtures[i].Differs is not null) continue;
                    Assertions++;
                    if (js.Dump != server[i].Dump)
                        failures.Add($"{fixtures[i].Label}\n      C#: {server[i].Dump}\n      JS: {js.Dump}{(js.Error is null ? "" : " (" + js.Error + ")")}");
                }
                if (failures.Count > 0)
                    throw new InvalidOperationException($"{failures.Count} parity mismatch(es) between C# and the browser:\n  - " + string.Join("\n  - ", failures));
            });

            Test($"{fixtures.Count(f => !f.JsonDiffers)} server values sent as JSON read back in the browser as on the server (key order kept)", () =>
            {
                if (compileError is not null) throw compileError;
                if (nodeError is not null) throw nodeError;
                var failures = new List<string>();
                for (int i = 0; i < fixtures.Count; i++)
                {
                    if (fixtures[i].JsonDiffers) continue; // (a documented difference that JSON has too: a long past 2^53)
                    string expected = Dump(LynJson.Parse(inputs[i]));
                    Assertions++;
                    if (node!.Inputs[i] != expected)
                        failures.Add($"{fixtures[i].Label}\n      JSON: {inputs[i]}\n      C#: {expected}\n      JS: {node.Inputs[i]}");
                }
                if (failures.Count > 0)
                    throw new InvalidOperationException($"{failures.Count} JSON read mismatch(es):\n  - " + string.Join("\n  - ", failures));
            });

            Test("Browser values sent as JSON reach the server as the server's own would (key order kept)", () =>
            {
                if (compileError is not null) throw compileError;
                if (nodeError is not null) throw nodeError;
                var failures = new List<string>();
                int j = 0;
                for (int i = 0; i < fixtures.Count; i++)
                {
                    if (!fixtures[i].Browser) continue;
                    var js = node!.Cases[j++];
                    if (fixtures[i].Differs is not null) continue;
                    string expected = Dump(LynJson.Parse(inputs[i]));
                    string got = Dump(LynJson.Parse(js.Json));
                    Assertions++;
                    if (got != expected)
                        failures.Add($"{fixtures[i].Label}\n      C#: {expected}\n      JS: {js.Json}");
                }
                if (failures.Count > 0)
                    throw new InvalidOperationException($"{failures.Count} JSON write mismatch(es):\n  - " + string.Join("\n  - ", failures));
            });

            Test($"{Differences.Length} documented differences (docs/limits.md) are still what the browser gives", () =>
            {
                if (compileError is not null) throw compileError;
                if (nodeError is not null) throw nodeError;
                var failures = new List<string>();
                int j = 0;
                for (int i = 0; i < fixtures.Count; i++)
                {
                    if (!fixtures[i].Browser) continue;
                    var js = node!.Cases[j++];
                    if (fixtures[i].Differs is null) continue;
                    Assertions++;
                    if (js.Dump != fixtures[i].Differs || js.Dump == server[i].Dump)
                        failures.Add($"{fixtures[i].Label}\n      C#: {server[i].Dump}\n      JS: {js.Dump} (documented: {fixtures[i].Differs})");
                }
                if (failures.Count > 0)
                    throw new InvalidOperationException($"{failures.Count} documented difference(s) changed (update the fixture and docs/limits.md):\n  - " + string.Join("\n  - ", failures));
            });
        });
    }

    private static List<(object? Value, string Dump)> RunServer(List<Fixture> fixtures)
    {
        var src = new StringBuilder();
        src.Append("using System;\nusing System.Collections.Generic;\nusing System.Linq;\nusing Lyn;\nusing Lyn.Runtime;\n");
        src.Append("using Dict = System.Collections.Generic.Dictionary<string, object?>;\n\nnamespace Lyn.Compiled;\n\n");
        src.Append("public sealed class LynParityFixtures : LynBase\n{\n");
        for (int i = 0; i < fixtures.Count; i++)
            src.Append($"    public static object? T{i}() {{ {fixtures[i].Body} }}\n");
        src.Append("}\n");
        var asm = RoslynCompiler.Compile("LynParity_" + Guid.NewGuid().ToString("N")[..8],
            new List<(string, string)> { ("LynParityFixtures.cs", src.ToString()) },
            new Dictionary<string, FileCompiler.CompiledFile>());
        var type = asm.Assembly.GetType("Lyn.Compiled.LynParityFixtures")!;
        var results = new List<(object?, string)>();
        for (int i = 0; i < fixtures.Count; i++)
        {
            try
            {
                object? v = type.GetMethod("T" + i)!.Invoke(null, null);
                results.Add((v, Dump(v)));
            }
            catch (Exception)
            {
                results.Add((null, "throws"));
            }
        }
        return results;
    }

    private sealed record JsCase(string Dump, string Json, string? Error);
    private sealed record Node(List<JsCase> Cases, List<string> Inputs);

    private static Node RunNode(List<string> bodies, HashSet<string> usedCs, List<string> inputs)
    {
        string dir = MakeTempDir("lyncs_parity_");
        string lyn = BrowserRuntime.AssetJs("lyn");
        if (lyn.Length == 0) throw new InvalidOperationException("runtime/dist/lyn.js not found");
        File.WriteAllText(Path.Combine(dir, "lyn.js"), lyn);
        File.WriteAllText(Path.Combine(dir, "cs.js"), BrowserRuntime.EmitCsHelpers(usedCs));
        File.WriteAllText(Path.Combine(dir, "cases.json"), LynJson.Stringify(bodies));
        File.WriteAllText(Path.Combine(dir, "inputs.json"), LynJson.Stringify(inputs));
        File.WriteAllText(Path.Combine(dir, "parity.cjs"), JsHarness);
        var psi = new ProcessStartInfo("node");
        foreach (string a in new[] { "parity.cjs", "lyn.js", "cs.js", "cases.json", "inputs.json" }) psi.ArgumentList.Add(Path.Combine(dir, a));
        // A hard limit: a Node child that never exits must fail the test, not hang the suite
        var r = ChildProcess.Run(psi, null, TimeSpan.FromSeconds(60));
        if (r.ExitCode != 0) throw new InvalidOperationException($"node failed (exit {r.ExitCode}):\n{r.Stdout}\n{r.Stderr}");
        var parsed = LynJson.ParseObject(r.Stdout);
        var cases = ((List<object?>)parsed["cases"]!).Cast<Dictionary<string, object?>>()
            .Select(c => new JsCase((string)c["d"]!, (string)c["j"]!, c.TryGetValue("e", out var e) ? e as string : null)).ToList();
        var ins = ((List<object?>)parsed["inputs"]!).Select(x => (string)x!).ToList();
        return new Node(cases, ins);
    }

    /// <summary>The value with its type, and maps' keys with theirs, in their order (as the JS dump writes it).</summary>
    private static string Dump(object? v) => v switch
    {
        null => "null",
        bool b => "bool:" + (b ? "true" : "false"),
        string s => "str:" + Quote(s),
        char c => "str:" + Quote(c.ToString()),
        sbyte or byte or short or ushort or int or uint or long or ulong => "num:" + Convert.ToString(v, CultureInfo.InvariantCulture),
        float or double or decimal => "num:" + Num(Convert.ToDouble(v, CultureInfo.InvariantCulture)),
        IDictionary d => "{" + string.Join(",", Entries(d).Select(e => Dump(e.Key) + "=" + Dump(e.Value))) + "}",
        IEnumerable e => "[" + string.Join(",", e.Cast<object?>().Select(Dump)) + "]",
        _ => "obj:" + Quote(Convert.ToString(v, CultureInfo.InvariantCulture) ?? "")
    };

    private static IEnumerable<(object Key, object? Value)> Entries(IDictionary d)
    {
        var en = d.GetEnumerator();
        while (en.MoveNext()) yield return (en.Key, en.Value);
    }

    private static string Num(double d)
    {
        if (double.IsNaN(d)) return "NaN";
        if (double.IsInfinity(d)) return d > 0 ? "Infinity" : "-Infinity";
        if (Math.Floor(d) == d && Math.Abs(d) < 9223372036854775808.0) return new BigInteger(d).ToString(CultureInfo.InvariantCulture);
        string[] parts = d.ToString("E16", CultureInfo.InvariantCulture).Split('E');
        return parts[0] + "e" + int.Parse(parts[1], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
    }

    private static string Quote(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (char c in s)
        {
            if (c is '"' or '\\') sb.Append('\\').Append(c);
            else if (c < 0x20 || c >= 0x7f) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            else sb.Append(c);
        }
        return sb.Append('"').ToString();
    }
}
