using System.Diagnostics;
using System.Globalization;
using System.Text;
using Lyn;
using Lyn.Http;
using Lyn.Json;
using Lyn.Testing;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

/// <summary>What the tests of Studio's and the Admin Console's contract share.</summary>
internal static class Contract
{
    public static readonly string RepoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    public static readonly string Fixtures = Path.Combine(RepoRoot, "tests", "Lyn.Cs.Tests", "fixtures");

    public static Dictionary<string, object?> Map(params (string Key, object? Value)[] fields)
    {
        var m = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (k, v) in fields) m[k] = v;
        return m;
    }

    public static List<object?> List(params object?[] items) => items.ToList();

    /// <summary>JSON with sorted names, so that two values can be compared whatever made them.</summary>
    public static string Canonical(object? v) => v switch
    {
        System.Collections.IDictionary d => "{" + string.Join(",", d.Keys.Cast<object>().Select(k => (Key: k.ToString()!, Value: d[k])).OrderBy(e => e.Key, StringComparer.Ordinal)
            .Select(e => LynJson.Quote(e.Key) + ":" + Canonical(e.Value))) + "}",
        string s => LynJson.Quote(s),
        double or float or decimal => Convert.ToDouble(v, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture),
        System.Collections.IEnumerable l => "[" + string.Join(",", l.Cast<object?>().Select(Canonical)) + "]",
        _ => LynJson.Stringify(v)
    };

    public static void Same(object? expected, object? actual, string what)
    {
        Assertions++;
        string e = Canonical(expected), a = Canonical(actual);
        if (e != a) throw new InvalidOperationException($"{what}: expected {e}, got {a}");
    }

    /// <summary>A project folder with these files (path, content, path, content...).</summary>
    public static string Project(params string[] files)
    {
        string dir = MakeTempDir("lyncs_contract_");
        for (int i = 0; i < files.Length; i += 2) Write(dir, files[i], files[i + 1]);
        return dir;
    }

    public static string Write(string dir, string file, string content)
    {
        string path = Path.Combine(dir, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        // Coarse file clocks: a change is noticed whatever the clock says
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(Interlocked.Increment(ref _writes)));
        return path;
    }

    private static int _writes;

    public static Dictionary<string, object?> At(object? of, params object[] path)
    {
        object? v = Value(of, path);
        return v as Dictionary<string, object?> ?? throw new InvalidOperationException($"No object at {string.Join('.', path)}: {Canonical(of)}");
    }

    public static object? Value(object? of, params object[] path)
    {
        foreach (object p in path)
            of = p is int i ? ((List<object?>)of!)[i] : (of as Dictionary<string, object?> ?? throw new InvalidOperationException($"No object above {p}: {Canonical(of)}")).GetValueOrDefault((string)p);
        return of;
    }

    public static List<object?> Items(object? of, params object[] path) =>
        Value(of, path) as List<object?> ?? throw new InvalidOperationException($"No list at {string.Join('.', path)}: {Canonical(of)}");

    /// <summary>The one object of a list whose <paramref name="key"/> is <paramref name="value"/>.</summary>
    public static Dictionary<string, object?> By(object? of, string list, string key, object value) =>
        Items(of, list).Cast<Dictionary<string, object?>>().FirstOrDefault(o => Canonical(o.GetValueOrDefault(key)) == Canonical(value))
        ?? throw new InvalidOperationException($"No {key} = {value} in {Canonical(Value(of, list))}");

    public static Dictionary<string, object?> Pick(Dictionary<string, object?> of, params string[] keys) => keys.ToDictionary(k => k, k => of.GetValueOrDefault(k));

    public static void Keys(string what, object? of, params string[] keys) =>
        Same(keys.Order(StringComparer.Ordinal), ((Dictionary<string, object?>)of!).Keys.Order(StringComparer.Ordinal), what + " has the contract's names");

    public static LynResponse Call(LynApp app, string method, string path, Dictionary<string, string>? headers = null, object? body = null, string ip = "127.0.0.1") =>
        app.Handle(new LynRequest(method, path, null, new Dictionary<string, string>(headers ?? new(), StringComparer.OrdinalIgnoreCase),
            body switch { null => null, byte[] b => b, string s => Encoding.UTF8.GetBytes(s), _ => Encoding.UTF8.GetBytes(LynJson.Stringify(body)) }, ip));

    public static Dictionary<string, string> With(Dictionary<string, string> headers, params string[] more)
    {
        var all = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < more.Length; i += 2) all[more[i]] = more[i + 1];
        return all;
    }

    /// <summary>name=value of the answer's cookie.</summary>
    public static string CookieOf(LynResponse res, string name) =>
        res.SetCookies.Select(c => c.Split(';')[0]).FirstOrDefault(c => c.StartsWith(name + "=", StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"No cookie {name} in: {string.Join(" / ", res.SetCookies)}");

    public static void Throws(string part, Action action, string? what = null)
    {
        var e = AssertThrows<Exception>(action, what);
        AssertContains(e.Message, part, $"{what ?? "The error"}: \"{e.Message}\" doesn't say \"{part}\"");
    }

    public static int Position(this string text, string of) => text.IndexOf(of, StringComparison.Ordinal);
}

/// <summary>
/// The "shapes" blocks of lyn-php's docs/studio-api.md (fixtures/studio-api/shapes.txt), and whether an answer has the names
/// and types they say, and no others.
/// </summary>
internal sealed class ContractShapes
{
    /// <summary>What this port adds to the contract's answers (additions the pages don't read).</summary>
    private static readonly HashSet<string> Own = new(StringComparer.Ordinal)
    {
        "ui/crud.migration", "ui/export.bundle.language"
    };

    private sealed class Type
    {
        public string? Word, Text;
        public Type? List, Rest;
        public List<Type>? OneOf;
        public Dictionary<string, Type>? Fields;
        public readonly HashSet<string> Optional = new();
    }

    private static readonly Dictionary<string, Type> Shapes = Read();
    public static readonly HashSet<string> Compared = new(StringComparer.Ordinal);
    public static IEnumerable<string> Actions => Shapes.Keys;

    /// <summary>Fails where <paramref name="answer"/> isn't what the contract says for the action.</summary>
    public static void Check(string action, object? answer)
    {
        string name = action.Split('?')[0];
        if (!Shapes.TryGetValue(name, out var shape)) return;
        var problems = new List<string>();
        Compare(answer, shape, name, problems);
        Contract.Same(Array.Empty<string>(), problems, action + " answers as the contract says");
        Compared.Add(name);
    }

    private static void Compare(object? v, Type t, string at, List<string> problems)
    {
        if (t.OneOf is not null)
        {
            List<string>? least = null;
            foreach (var one in t.OneOf)
            {
                var found = new List<string>();
                Compare(v, one, at, found);
                if (found.Count == 0) return;
                if (least is null || found.Count < least.Count) least = found;
            }
            problems.AddRange(least!);
        }
        else if (t.Text is not null)
        {
            if (v as string != t.Text) problems.Add($"{at} is {Contract.Canonical(v)}, not \"{t.Text}\"");
        }
        else if (t.Word is not null)
        {
            bool fits = t.Word switch
            {
                "any" => true, "string" => v is string, "number" => v is int or long or double or decimal, "bool" => v is bool, "null" => v is null, "true" => v is true,
                _ => throw new InvalidOperationException("Unknown type " + t.Word)
            };
            if (!fits) problems.Add($"{at} is {Contract.Canonical(v)}, not {t.Word}");
        }
        else if (t.List is not null)
        {
            if (v is not List<object?> list) problems.Add($"{at} is no list: {Contract.Canonical(v)}");
            else foreach (object? one in list) Compare(one, t.List, at + "[]", problems);
        }
        else if (v is not Dictionary<string, object?> m) problems.Add($"{at} is no object: {Contract.Canonical(v)}");
        else
        {
            foreach (var (name, type) in t.Fields!)
            {
                if (m.TryGetValue(name, out object? value)) Compare(value, type, at + "." + name, problems);
                else if (!t.Optional.Contains(name)) problems.Add($"{at}.{name} is missing");
            }
            foreach (var (name, value) in m)
            {
                string key = at + "." + name;
                if (t.Fields.ContainsKey(name) || Own.Contains(key)) continue;
                if (t.Rest is not null) Compare(value, t.Rest, key, problems);
                else problems.Add(key + " is not in the contract");
            }
        }
    }

    private static Dictionary<string, Type> Read()
    {
        var lines = File.ReadAllLines(Path.Combine(Contract.Fixtures, "studio-api", "shapes.txt")).Where(l => !l.StartsWith('#'));
        var reader = new ContractShapes(string.Join('\n', lines));
        var shapes = new Dictionary<string, Type>(StringComparer.Ordinal);
        for (string name; (name = reader.Word("/")).Length > 0;)
        {
            reader.Eat("=");
            shapes[name] = reader.Union();
        }
        return shapes;
    }

    private readonly string _s;
    private int _at;

    private ContractShapes(string text) => _s = text;

    private Type Union()
    {
        var all = new List<Type> { One() };
        while (Next("|")) { Eat("|"); all.Add(One()); }
        return all.Count == 1 ? all[0] : new Type { OneOf = all };
    }

    private Type One()
    {
        var t = new Type();
        if (Next("["))
        {
            Eat("[");
            t.List = Union();
            Eat("]");
        }
        else if (Next("\""))
        {
            int end = _s.IndexOf('"', _at + 1);
            t.Text = _s[(_at + 1)..end];
            _at = end + 1;
        }
        else if (Next("{"))
        {
            Eat("{");
            t.Fields = new(StringComparer.Ordinal);
            while (!Next("}"))
            {
                if (Next("<"))
                {
                    _at = _s.IndexOf('>', _at) + 1;
                    Eat(":");
                    t.Rest = Union();
                }
                else
                {
                    string name = Word("");
                    if (Next("?")) { Eat("?"); t.Optional.Add(name); }
                    Eat(":");
                    t.Fields[name] = Union();
                }
                if (Next(",")) Eat(",");
            }
            Eat("}");
        }
        else t.Word = Word("");
        return t;
    }

    /// <summary>The name here, "" at the end.</summary>
    private string Word(string more)
    {
        Next("");
        int from = _at;
        while (_at < _s.Length && (char.IsLetterOrDigit(_s[_at]) || _s[_at] == '_' || more.Contains(_s[_at]))) _at++;
        return _at > from || _at == _s.Length ? _s[from.._at] : throw new InvalidOperationException("No name at: " + _s[from..Math.Min(_s.Length, from + 40)]);
    }

    private bool Next(string mark)
    {
        while (_at < _s.Length && char.IsWhiteSpace(_s[_at])) _at++;
        return _s.AsSpan(_at).StartsWith(mark, StringComparison.Ordinal);
    }

    private void Eat(string mark)
    {
        if (!Next(mark)) throw new InvalidOperationException($"Expected {mark} at: {_s[_at..Math.Min(_s.Length, _at + 40)]}");
        _at += mark.Length;
    }
}
