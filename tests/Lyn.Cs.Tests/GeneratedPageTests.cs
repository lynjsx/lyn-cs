using Lyn.Env;
using Lyn.Json;
using Lyn.Testing;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>
/// Whole numbers that a browser would round, and how .env is read. (The pages of make:crud: SharedRulesTests, ProjectLayoutTests)
/// </summary>
public static class GeneratedPageTests
{
    private const long Low = 9007199254740992, High = Low + 1; // JavaScript has one number for both

    public static void Run() => Suite("Large numbers and .env (v0.8.2)", () =>
    {
        Test("LynJson.Exact: whole numbers that JavaScript would round are texts, all others stay", Exact);
        Test(".env: a comment behind a quoted value isn't part of it, so APP_ENV=\"production\" # live is production", EnvComments);
        LynReset.All();
        Test(".env: what was read right before is read as before", EnvAsBefore);
        LynReset.All();
    });

    private static Dictionary<string, object?> Map(params (string Key, object? Value)[] kv) => kv.ToDictionary(p => p.Key, p => p.Value);

    private static void Exact()
    {
        var row = Map(("a", ulong.MaxValue), ("b", -Low), ("c", Low - 1), ("d", (decimal)High), ("e", 0.5m), ("f", null), ("g", "x"), ("h", 7));
        AssertEqual("""[{"a":"18446744073709551615","b":"-9007199254740992","c":9007199254740991,"d":"9007199254740993","e":0.5,"f":null,"g":"x","h":7}]""",
            LynJson.Stringify(LynJson.Exact(new[] { row })));
        AssertTrue(LynJson.Exact((Dictionary<string, object?>?)null) is null);
    }

    private static string? Read(string text, string key, System.Text.Encoding? encoding = null)
    {
        string file = Path.Combine(MakeTempDir("lyncs_env_"), ".env");
        try
        {
            File.WriteAllText(file, text, encoding ?? new System.Text.UTF8Encoding(false));
            LynEnv.Reset();
            LynEnv.Load(file);
            return LynEnv.LoadedValue(key);
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    private static void EnvComments()
    {
        foreach (string line in new[]
        {
            "APP_ENV=\"production\" # live", "APP_ENV='production' # live", "APP_ENV = \"production\"\t# live", "APP_ENV=\"production\" #",
            "APP_ENV=\"production\" # the \"live\" one", "APP_ENV='production' # it's 'live'", "APP_ENV=production\t# live", "export APP_ENV=\"production\" # live\r"
        })
        {
            AssertEqual("production", Read("\uFEFF" + line + "\nNEXT=1\n", "APP_ENV"), line);
            AssertTrue(LynConfig.IsProductionEnv(), line);
        }
        // Each by itself: a plain comment, export, Windows line endings, and a letter that isn't UTF-8 (é in Latin-1)
        foreach (string text in new[]
        {
            "APP_ENV=production # x", "export APP_ENV=production", "\uFEFFAPP_ENV=production", "A=1\r\nAPP_ENV=production\r\nB=1\r\n", "A=1\r\nAPP_ENV=\"production\" # x\r\nB=1\r\n",
            "NAME=Caf\u00E9\nAPP_ENV=production\n", "NAME=\"Caf\u00E9\"\nAPP_ENV=\"production\" # Caf\u00E9\n"
        })
        {
            AssertEqual("production", Read(text, "APP_ENV", text.Contains('\u00E9') ? System.Text.Encoding.Latin1 : null), text);
            AssertTrue(LynConfig.IsProductionEnv(), text);
        }
    }

    private static void EnvAsBefore()
    {
        foreach (var (written, read) in new[]
        {
            ("\"a # b\"", "a # b"), ("'a # b'", "a # b"), ("a#b", "a#b"), ("a # b", "a"), ("\"say \\\"hi\\\" # now\"", "say \"hi\" # now"),
            ("\"\"", ""), ("''", ""), ("\"", "\""), ("\"a", "\"a"), ("\"a\"b\"", "a\"b"), ("\"C:\\\\dir\"", "C:\\dir"), ("", ""), ("\"a\\tb\"", "a\tb"), ("'a\\tb'", "a\\tb")
        })
            AssertEqual(read, Read("K=" + written, "K"), written + " gave " + Read("K=" + written, "K"));
    }
}
