namespace Lyn.Compiler;

/// <summary>
/// What must be so for the browser to read a value, as decision diagrams: a tree over conditions, each asked at most
/// once and in one order, where equal parts are one node. So two conditions that say the same are the same number,
/// and a state condition that is asked twice (n > 0 in two ifs) has one answer. Conditions the server decides are C#;
/// the others are the browser's, which the server only knows can be either.
/// </summary>
internal sealed class Truths
{
    public const int False = 0, True = 1;
    private const int Most = 200_000;

    private readonly record struct Node(int Atom, int Hi, int Lo);

    private readonly List<Node> _nodes = new() { new(int.MaxValue, 0, 0), new(int.MaxValue, 1, 1) };
    private readonly Dictionary<Node, int> _known = new();
    private readonly List<(string Yes, string No)?> _atoms = new();
    private readonly Dictionary<string, int> _browsers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _servers = new(StringComparer.Ordinal);
    private readonly Dictionary<(int, int, int), int> _ite = new();
    private readonly Dictionary<int, int> _possible = new();

    /// <summary>A condition the server decided: the C# for it being true, and false (neither when it wasn't decided).</summary>
    public int Server(string yes, string no)
    {
        if (!_servers.TryGetValue(yes, out int atom)) _servers[yes] = atom = New((yes, no));
        return Make(atom, True, False);
    }

    /// <summary>A condition only the browser knows; the same key is the same condition (null: like no other).</summary>
    public int Browser(string? key)
    {
        int atom;
        if (key is null) atom = New(null);
        else if (!_browsers.TryGetValue(key, out atom)) _browsers[key] = atom = New(null);
        return Make(atom, True, False);
    }

    private int New((string, string)? atom)
    {
        _atoms.Add(atom);
        return _atoms.Count - 1;
    }

    private int Make(int atom, int hi, int lo)
    {
        if (hi == lo) return hi;
        var n = new Node(atom, hi, lo);
        if (_known.TryGetValue(n, out int id)) return id;
        if (_nodes.Count >= Most)
            throw new CSharpToJs.UnsupportedCodeException("The conditions here depend on each other in too many ways for the compiler to tell which values the server may send. Compute some of them in one variable before the first `if` that reads state, or split the component", "") { AtLine = true };
        _nodes.Add(n);
        return _known[n] = _nodes.Count - 1;
    }

    public int Not(int f) => Ite(f, False, True);
    public int And(int f, int g) => Ite(f, g, False);
    public int Or(int f, int g) => Ite(f, True, g);
    public int And(IEnumerable<int> all) => all.Aggregate(True, And);
    public int Or(IEnumerable<int> any) => any.Aggregate(False, Or);

    /// <summary>g where f is so, h where it isn't.</summary>
    public int Ite(int f, int g, int h)
    {
        if (f == True) return g;
        if (f == False) return h;
        if (g == h) return g;
        if (g == True && h == False) return f;
        if (_ite.TryGetValue((f, g, h), out int known)) return known;
        int atom = Math.Min(_nodes[f].Atom, Math.Min(_nodes[g].Atom, _nodes[h].Atom));
        int hi = Ite(Where(f, atom, true), Where(g, atom, true), Where(h, atom, true));
        int lo = Ite(Where(f, atom, false), Where(g, atom, false), Where(h, atom, false));
        return _ite[(f, g, h)] = Make(atom, hi, lo);
    }

    private int Where(int f, int atom, bool yes) => _nodes[f].Atom != atom ? f : yes ? _nodes[f].Hi : _nodes[f].Lo;

    /// <summary>Whether f can be so, whatever the browser's conditions are: only the server's are left.</summary>
    public int Possible(int f)
    {
        if (f <= True) return f;
        if (_possible.TryGetValue(f, out int known)) return known;
        var n = _nodes[f];
        int hi = Possible(n.Hi), lo = Possible(n.Lo);
        // (the atoms below come later in the order, so this is a diagram again)
        return _possible[f] = _atoms[n.Atom] is null ? Or(hi, lo) : Make(n.Atom, hi, lo);
    }

    /// <summary>
    /// Writes diagrams of server conditions as C#. One that wasn't decided (its code didn't run, or failed) counts as
    /// neither: what follows from both its answers still holds.
    /// </summary>
    /// <param name="name">Gives a part that is used more than once a variable: its name</param>
    public string Text(int f, IReadOnlyCollection<int> all, Dictionary<int, string> written, Func<int, string, string> name)
    {
        var uses = new Dictionary<int, int>();
        void Count(int x)
        {
            uses[x] = uses.GetValueOrDefault(x) + 1;
            if (x <= True || uses[x] > 1) return;
            Count(_nodes[x].Hi);
            Count(_nodes[x].Lo);
        }
        foreach (int x in all) Count(x);

        string Write(int x)
        {
            if (x <= True) return x == True ? "true" : "false";
            if (written.TryGetValue(x, out string? known)) return known;
            var (atom, hi, lo) = _nodes[x];
            var (yes, no) = _atoms[atom] ?? throw new InvalidOperationException("a browser's condition in C#");
            string text = (hi, lo) switch
            {
                (True, False) => yes,
                (False, True) => no,
                (True, _) => $"({yes} || {Write(lo)})",
                (_, True) => $"({no} || {Write(hi)})",
                (False, _) => $"({no} && {Write(lo)})",
                (_, False) => $"({yes} && {Write(hi)})",
                _ => $"(({no} || {Write(hi)}) && ({yes} || {Write(lo)}))"
            };
            return written[x] = text.Length > 40 && (uses.GetValueOrDefault(x) > 1 || text.Length > 600) ? name(x, text) : text;
        }
        return Write(f);
    }
}
