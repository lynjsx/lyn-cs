using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace Lyn.Compiler;

/// <summary>What code depends on: how the browser learns that its value changed.</summary>
internal enum Level
{
    /// <summary>Nothing that changes in the browser: the server knows the value.</summary>
    None,
    /// <summary>isAllowed(): the browser computes it too, but it is the server's decision.</summary>
    Permission,
    /// <summary>Page.path: changes when the page navigates in place.</summary>
    Path,
    /// <summary>state(), context(), live(), call(), or a value computed from them.</summary>
    State
}

/// <summary>Code of the component's body, with the values its names have where it stands.</summary>
/// <param name="Anchor">Where the server can read those values: before the statement, or, when that only runs for some state, before the if that reads it</param>
internal sealed record Code(string Text, ImmutableDictionary<string, Val> Env, BodyStmt.Slot Anchor, int Line);

/// <summary>A value a variable of the component has from one assignment to the next.</summary>
internal abstract record Val(string Name)
{
    public Level Level { get; init; }
    /// <summary>The C# variable holds the value when the server computes a statement that reads it.</summary>
    public bool OnServer { get; init; } = true;
    /// <summary>It is (or can be) JSX the component wrote.</summary>
    public bool Markup { get; init; }
    /// <summary>Its JSX has event handlers: it is rendered by the browser wherever it is shown.</summary>
    public bool Events { get; init; }
    /// <summary>The C# type it was declared with ("var" or empty: unknown).</summary>
    public string Type { get; init; } = "";
    public int Line { get; init; }
    /// <summary>What is so wherever the variable has this value: what had to be for its assignment to run.</summary>
    public List<Step> Path { get; init; } = new();
}

/// <summary>state(), context(), live() or call(): s.name in the browser.</summary>
internal sealed record StateVal(string Name, string Hook) : Val(Name);

/// <summary>A value the server computed: sent in the island's props when browser code reads it.</summary>
internal sealed record ServerVal(string Name) : Val(Name)
{
    /// <summary>Its code when that is a literal: the browser's code repeats it instead of sending it.</summary>
    public string? Literal { get; init; }
    /// <summary>The C# that reads it (the variable's name, unless it is no variable).</summary>
    public string Read { get; init; } = Name;
    public bool Param { get; init; }
    /// <summary>Two reads of the same name can be two values (each assignment makes one).</summary>
    public int Id { get; init; }
}

/// <summary>A value the browser computes from its code.</summary>
internal sealed record CodeVal(string Name, Code Code) : Val(Name)
{
    /// <summary>Computed after a return that depends on state: the server may never have come there.</summary>
    public bool Late { get; init; }
}

/// <summary>A value that depends on the branch that ran: Cond ? Then : Else.</summary>
internal sealed record ChoiceVal(string Name, Cond Cond, Val Then, Val Else) : Val(Name);

/// <summary>A value that depends on state in a way the browser can't repeat: an error where browser code reads it.</summary>
internal sealed record LostVal(string Name, string Message) : Val(Name);

/// <summary>An if's condition.</summary>
/// <param name="Recorded">Reads no state, and the server comes to the if whatever the state is: it records what it found</param>
internal sealed record Cond(Code Code, ServerCond? Recorded);

/// <summary>A condition the server decides: the browser's code gets true or false (p.$cN).</summary>
internal sealed class ServerCond
{
    public int Id;
    public string Var => $"__lynC{Id}";
    public string Key => $"$c{Id}";
    /// <summary>For one its own if records: where the if starts, and where its then branch does.</summary>
    public BodyStmt.Slot? Before, Then;
    public bool Declared;
}

/// <summary>What a list of statements returns, as a tree over its conditions.</summary>
internal abstract record Ret;
internal sealed record RetLeaf(BodyFlow.Exit Exit) : Ret;
/// <summary>Goes on with the statements after.</summary>
internal sealed record RetNext : Ret { public static readonly RetNext It = new(); }
internal sealed record RetThrow : Ret { public static readonly RetThrow It = new(); }
internal sealed record RetIf(Cond Cond, Ret Then, Ret Else) : Ret;
/// <summary>First, and Then where First goes on.</summary>
internal sealed record RetSeq(Ret First, Ret Then) : Ret;
/// <summary>From here on, what is returned depends on state.</summary>
internal sealed record RetRegion(BodyFlow.Region Region, Ret Tree) : Ret;

/// <summary>One thing that must be so for a statement to run: a branch's condition, or that the statements before it went on.</summary>
internal sealed record Step(Cond? Cond, bool Want, Ret? WentOn);

/// <summary>
/// Follows a component's body as it runs, through its if/else chains, and tells for each variable, at each return,
/// how the browser gets its value: known to the server, or computed from state as a tree of the conditions. Each
/// assignment makes a new value, so code reads the one its variable had where the code stands.
/// </summary>
internal sealed class BodyFlow
{
    /// <summary>A return of the component.</summary>
    internal sealed class Exit
    {
        public int Id;
        public BodyStmt Stmt = null!;
        public Code Code = null!;
        /// <summary>Set when the browser chooses between this return and others, or renders it again as a whole.</summary>
        public Region? Region;
        public Val Title = null!;
        public List<string> Hooks = new();
        public Scope Scope = null!;
        public bool Island = true;
        /// <summary>Where the server has rendered the return, and where it then says what to send.</summary>
        public BodyStmt.Slot? Late, Caps;
        /// <summary>Code as the browser's bindings in a return the server chooses have it: read after rendering.</summary>
        public Code? Binds;
    }

    /// <summary>Returns that state chooses between: one block in the browser.</summary>
    internal sealed class Region
    {
        public BodyStmt.Slot Anchor = null!;
        public Scope Scope = null!;
        public Ret Tree = null!;
        public int Block;
        public int Id;
    }

    /// <summary>What an island gets from the server: the values its browser code reads, each with when it may.</summary>
    internal sealed class Scope
    {
        public Exit? Exit;
        public readonly List<string> Order = new();
        /// <summary>When: the value is sent when that (see Truths) holds, with only conditions of the server in it.</summary>
        public readonly Dictionary<string, (string Value, bool Optional, int When)> Values = new(StringComparer.Ordinal);

        public void Add(string key, string value, bool optional, Truths truths, int when)
        {
            if (!Values.TryGetValue(key, out var v))
            {
                v = (value, optional, Truths.False);
                Order.Add(key);
            }
            Values[key] = v with { When = truths.Or(v.When, truths.Possible(when)) };
        }
    }

    /// <summary>A Page.head() or Page.redirect() that depends on state.</summary>
    internal sealed record Effect(string Kind, Code Code, List<Step> Path);

    private sealed class Ctx
    {
        public ImmutableDictionary<string, Val> Env = null!;
        public List<Step> Path = new();
        /// <summary>Set where state decides whether the statement runs: where the server last didn't depend on it.</summary>
        public BodyStmt.Slot? Hoist;
        public Region? Region;
        /// <summary>In a branch that depends on state (and not merely after such a return).</summary>
        public bool Branch;
        public string? Inside; // "a loop", "a switch", "a try"
        public bool Top;

        public Ctx Copy() => (Ctx)MemberwiseClone();
    }

    public const string TitleName = "$title";

    private static readonly Regex PageCallRe = new(
        @"\A(?:Lyn\.Runtime\.)?Page\s*\.\s*(title|Title|head|Head|redirect|Redirect)\s*\((.*)\)\z", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex AssignRe = new(@"\A@?([A-Za-z_][A-Za-z0-9_]*)\s*(\?\?=|[-+*/%&|^]=|=(?![=>]))(.*)\z", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex CountRe = new(@"\A(?:@?([A-Za-z_][A-Za-z0-9_]*)\s*(\+\+|--)|(\+\+|--)\s*@?([A-Za-z_][A-Za-z0-9_]*))\z", RegexOptions.Compiled);
    private static readonly Regex HookRe = new(@"\A(state|context|live|call)\s*\(", RegexOptions.Compiled);

    private readonly string _file;
    private readonly Analyzer.CompDef _comp;
    private readonly List<JsxNode> _jsx;
    private readonly List<BodyStmt.Slot> _slots;
    private readonly Dictionary<string, HashSet<string>> _closureChanges = new(StringComparer.Ordinal);
    private int _valSeq;
    private int _condSeq;

    public List<BodyStmt> Stmts { get; }
    public List<Exit> Exits { get; private set; } = new();
    public List<Region> Regions { get; private set; } = new();
    public List<Effect> Effects { get; private set; } = new();
    /// <summary>The values and place of each call(...) declaration.</summary>
    public Dictionary<string, Code> Calls { get; } = new(StringComparer.Ordinal);
    public Scope Global { get; } = new();
    /// <summary>The parameters the body gives another value.</summary>
    public HashSet<string> ChangedParams { get; } = new(StringComparer.Ordinal);
    /// <summary>Where the method declares what the slots use.</summary>
    public BodyStmt.Slot Head { get; }

    public BodyFlow(Analyzer.CompDef comp, List<JsxNode> jsx, string file, List<BodyStmt.Slot> slots)
    {
        _comp = comp;
        _jsx = jsx;
        _file = file;
        _slots = slots;
        Head = NewSlot();
        Stmts = BodyParser.Parse(comp.Body, comp.BodyLine);
    }

    public BodyStmt.Slot NewSlot()
    {
        var s = new BodyStmt.Slot { Id = _slots.Count };
        _slots.Add(s);
        return s;
    }

    public ServerCond NewCond() => new() { Id = ++_condSeq };

    private LynErrors.CompileError Error(string message, int line) => new(message, _file, line, 1);

    public void Run()
    {
        var env = ImmutableDictionary.CreateBuilder<string, Val>(StringComparer.Ordinal);
        foreach (var p in _comp.Params)
            env[p.Name] = new ServerVal(p.Name) { Param = true, Type = p.Type, Line = _comp.Line, Id = ++_valSeq };
        var ctx = new Ctx { Env = env.ToImmutable(), Top = true };
        ctx.Env = ctx.Env.SetItem(TitleName, new CodeVal(TitleName, new Code("null", ctx.Env, Head, _comp.Line)));
        var ret = List(Stmts, ctx, out _);
        Collect(ret);
        CheckHooks();
    }

    private void Collect(Ret r)
    {
        switch (r)
        {
            case RetRegion rr: rr.Region.Tree = rr.Tree; break;
            case RetIf i: Collect(i.Then); Collect(i.Else); break;
            case RetSeq s: Collect(s.First); Collect(s.Then); break;
        }
    }

    /// <summary>An island starts with its call()s and context()s: they can't come after the return that makes it.</summary>
    private void CheckHooks()
    {
        foreach (var e in Exits)
        {
            if (!e.Island) continue;
            var missing = _comp.ContextVars.Select(c => (Name: c.Name, Hook: "context")).Concat(_comp.CallSpecs.Select(c => (Name: c.VarName, Hook: "call")))
                .FirstOrDefault(h => !e.Hooks.Contains(h.Name));
            if (missing.Name is null) continue;
            // Markup with nothing for the browser to do doesn't need them (a "not found" before the page's own)
            if (IsStill(e)) { e.Island = false; continue; }
            throw Error($"This return has code for the browser, but `{missing.Name} = {missing.Hook}(...)` comes after it. Declare {missing.Hook}() before the first return", e.Stmt.Line);
        }
        foreach (var e in Exits)
            if (e.Island && e.Hooks.Count < Hooks && IsStill(e)) e.Island = false;
    }

    private int Hooks => _comp.StateVars.Count + _comp.ContextVars.Count + _comp.LiveVars.Count + _comp.CallSpecs.Count;

    /// <summary>Whether nothing in what e returns, and in its page's title, is the browser's.</summary>
    private bool IsStill(Exit e) =>
        e.Region is null && e.Title.Level < Level.Path && LevelOf(e.Code.Text, e.Code.Env) < Level.Permission && !HasEvents(e.Code.Text, e.Code.Env);

    // ---------------------------------------------------------------------------------------------------------
    // What code depends on

    /// <param name="jsx">The code in its JSX counts too (but for its handlers, which run later)</param>
    public Level LevelOf(string code, ImmutableDictionary<string, Val> env, bool jsx = true)
    {
        var level = Level.None;
        var nodes = new List<int>();
        foreach (var n in CSharpScan.FreeNames(code, nodes))
            if (env.TryGetValue(n.Text, out var v) && v.Level > level) level = v.Level;
        if (level < Level.Path && (code.Contains("Page.path", StringComparison.Ordinal) || code.Contains("Page.Path", StringComparison.Ordinal))) level = Level.Path;
        if (level < Level.Permission && (code.Contains("isAllowed(", StringComparison.Ordinal) || code.Contains("is_allowed(", StringComparison.Ordinal)
            || code.Contains("Permissions.Allowed(", StringComparison.Ordinal))) level = Level.Permission;
        if (jsx && level < Level.State)
            foreach (int k in nodes)
                foreach (string c in NodeCode(_jsx[k], false))
                {
                    var l = LevelOf(c, env);
                    if (l > level) level = l;
                }
        return level;
    }

    public bool HasEvents(string code, ImmutableDictionary<string, Val> env)
    {
        var nodes = new List<int>();
        foreach (var n in CSharpScan.FreeNames(code, nodes))
            if (env.TryGetValue(n.Text, out var v) && v.Events) return true;
        return nodes.Any(k => NodeHasEvents(_jsx[k]) || NodeCode(_jsx[k], false).Any(c => HasEvents(c, env)));
    }

    private static bool NodeHasEvents(JsxNode n) => n switch
    {
        JsxElement el => el.Attrs.Any(a => IsEvent(a.Name)) || el.Children.Any(NodeHasEvents),
        JsxComponent cp => cp.Attrs.Any(a => IsEvent(a.Name)) || cp.Children.Any(NodeHasEvents),
        JsxFragment fr => fr.Children.Any(NodeHasEvents),
        _ => false
    };

    /// <summary>Whether code has event handlers the server's markup can't keep: in a list's items, or in a variable's JSX.</summary>
    public bool HasEventsElsewhere(string code, ImmutableDictionary<string, Val> env)
    {
        foreach (var n in CSharpScan.FreeNames(code))
            if (env.TryGetValue(n.Text, out var v) && v.Events) return true;
        return CSharpScan.JsxInLambdas(code).Any(k => NodeHasEvents(_jsx[k]) || NodeCode(_jsx[k], false).Any(c => HasEvents(c, env)));
    }

    public bool HasComponent(string code, ImmutableDictionary<string, Val> env)
    {
        var nodes = new List<int>();
        foreach (var n in CSharpScan.FreeNames(code, nodes))
            if (env.TryGetValue(n.Text, out var v) && v.Markup && HasComponent(v)) return true;
        return nodes.Any(k => NodeHasComponent(_jsx[k], env));
    }

    private readonly Dictionary<object, bool> _withComponent = new(ReferenceEqualityComparer.Instance);

    private bool HasComponent(Val v)
    {
        if (_withComponent.TryGetValue(v, out bool has)) return has;
        return _withComponent[v] = v switch
        {
            CodeVal c => HasComponent(c.Code.Text, c.Code.Env),
            ChoiceVal c => HasComponent(c.Then) || HasComponent(c.Else),
            _ => false
        };
    }

    private bool NodeHasComponent(JsxNode n, ImmutableDictionary<string, Val> env) => n switch
    {
        JsxComponent => true,
        JsxElement el => el.Children.Any(c => NodeHasComponent(c, env)),
        JsxFragment fr => fr.Children.Any(c => NodeHasComponent(c, env)),
        JsxExpr ex => HasComponent(ex.Code, env),
        _ => false
    };

    internal static bool IsEvent(string name) => name.Length > 2 && name[0] == 'o' && name[1] == 'n' && name[2] is >= 'A' and <= 'Z';

    /// <summary>The C# in a JSX node: {expressions} and attribute values.</summary>
    private static IEnumerable<string> NodeCode(JsxNode node, bool events = true)
    {
        IEnumerable<string> Attrs(List<JsxAttr> attrs) => attrs.Where(a => a.Kind == "expr" && (events || !IsEvent(a.Name))).Select(a => a.Value);
        return node switch
        {
            JsxElement el => Attrs(el.Attrs).Concat(el.Children.SelectMany(c => NodeCode(c, events))),
            JsxComponent cp => Attrs(cp.Attrs).Concat(cp.Children.SelectMany(c => NodeCode(c, events))),
            JsxFragment fr => fr.Children.SelectMany(c => NodeCode(c, events)),
            JsxExpr ex => new[] { ex.Code },
            _ => Array.Empty<string>()
        };
    }

    public static bool IsMarkup(string code, ImmutableDictionary<string, Val> env)
    {
        var nodes = new List<int>();
        bool found = false;
        foreach (var n in CSharpScan.FreeNames(code, nodes))
            if (env.TryGetValue(n.Text, out var v) && v.Markup) found = true;
        return found || nodes.Count > 0;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Statements

    /// <summary>Runs statements from ctx (which then holds what is so after them); falls: whether they can go on.</summary>
    private Ret List(List<BodyStmt> stmts, Ctx ctx, out bool falls)
    {
        Ret ret = RetNext.It;
        falls = true;
        foreach (var s in stmts)
        {
            if (!falls) break; // never runs: the C# compiler says so
            if (s.Word != "case") s.Before = NewSlot(); // (a switch's later cases are part of its statement)
            var r = Statement(s, ctx, out falls);
            if (r is RetNext) continue;
            ret = Then(ret, r);
            if (falls) ctx.Path = new List<Step>(ctx.Path) { new(null, true, r) };
        }
        return ret;
    }

    private static int Nexts(Ret r) => r switch
    {
        RetNext => 1,
        RetIf i => Nexts(i.Then) + Nexts(i.Else),
        RetSeq s => Nexts(s.Then),
        RetRegion g => Nexts(g.Tree),
        _ => 0
    };

    private static Ret Then(Ret first, Ret then)
    {
        if (first is RetNext) return then;
        if (first is RetRegion g) return new RetRegion(g.Region, Then(g.Tree, then is RetRegion inner ? inner.Tree : then));
        if (Nexts(first) == 0) return first;
        if (first is RetSeq q) return new RetSeq(q.First, Then(q.Then, then));
        if (first is RetIf i && Nexts(i.Else) == 0) return new RetIf(i.Cond, Then(i.Then, then), i.Else);
        if (first is RetIf j && Nexts(j.Then) == 0) return new RetIf(j.Cond, j.Then, Then(j.Else, then));
        return new RetSeq(first, then);
    }

    private Ret Statement(BodyStmt s, Ctx ctx, out bool falls)
    {
        falls = true;
        var anchor = ctx.Hoist ?? s.Before!;
        switch (s.Kind)
        {
            case StmtKind.Block:
            {
                if (s.Header.Length > 0) Simple(s, s.Header, ctx, anchor);
                var inner = ctx.Copy();
                inner.Top = false;
                var outer = ctx.Env;
                var r = List(s.Bodies.Count > 0 ? s.Bodies[0].Stmts : s.Body, inner, out falls);
                ctx.Env = Keep(inner.Env, outer);
                ctx.Path = inner.Path;
                ctx.Hoist = inner.Hoist;
                ctx.Region = inner.Region;
                return r;
            }
            case StmtKind.If: return If(s, ctx, anchor, out falls);
            case StmtKind.Return:
                falls = false;
                return Return(s, ctx, anchor);
            case StmtKind.Throw:
                falls = false;
                return RetThrow.It;
            case StmtKind.Opaque: return Opaque(s, ctx, anchor);
            case StmtKind.LocalFunction:
                _closureChanges[s.Word] = CSharpScan.Changes(s.Text).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
                return RetNext.It;
            case StmtKind.Jump: return RetNext.It;
            default:
                Simple(s, s.Text, ctx, anchor);
                return RetNext.It;
        }
    }

    /// <summary>inner's values of the variables outer had: the ones declared inside are gone.</summary>
    private static ImmutableDictionary<string, Val> Keep(ImmutableDictionary<string, Val> inner, ImmutableDictionary<string, Val> outer)
    {
        var env = outer;
        foreach (var kv in inner)
            if (outer.TryGetValue(kv.Key, out var o) && !ReferenceEquals(o, kv.Value)) env = env.SetItem(kv.Key, kv.Value);
        return env;
    }

    private Ret Return(BodyStmt s, Ctx ctx, BodyStmt.Slot anchor)
    {
        string text = s.Text.Length == 0 ? "null" : s.Text;
        var code = new Code(text, ctx.Env, anchor, s.Line);
        if (ctx.Inside is not null && (ctx.Hoist is not null || ctx.Region is not null))
            throw Error($"What this component returns depends on state, so the browser renders it again, but this return is inside {ctx.Inside}, which the browser can't follow. Choose what to return with if/else or ?:", s.Line);
        var exit = new Exit { Id = Exits.Count + 1, Stmt = s, Code = code, Title = ctx.Env[TitleName] };
        exit.Hooks = ctx.Env.Values.OfType<StateVal>().Select(v => v.Name).ToList();
        s.Exit = exit;
        Exits.Add(exit);
        if (ctx.Region is null && LevelOf(text, ctx.Env, false) >= Level.Path && !IsElement(text))
        {
            // return n > 0 ? <a/> : <b/>;
            ctx.Region = NewRegion(anchor);
            exit.Region = ctx.Region;
            exit.Scope = ctx.Region.Scope;
            return new RetRegion(ctx.Region, new RetLeaf(exit));
        }
        exit.Region = ctx.Region;
        exit.Scope = ctx.Region?.Scope ?? new Scope { Exit = exit };
        return new RetLeaf(exit);
    }

    internal static bool IsElement(string code)
    {
        var t = CSharpScan.Tokens(CSharpScan.StripParens(code));
        return t.Count == 1 && t[0].Kind == CSharpScan.Kind.Jsx;
    }

    private Region NewRegion(BodyStmt.Slot anchor)
    {
        var r = new Region { Anchor = anchor, Scope = new Scope(), Id = Regions.Count + 1 };
        Regions.Add(r);
        return r;
    }

    private Ret If(BodyStmt s, Ctx ctx, BodyStmt.Slot anchor, out bool falls)
    {
        var entry = ctx.Copy();
        int exits = Exits.Count, regions = Regions.Count, effects = Effects.Count;
        var r = If(s, ctx, anchor, out falls, out bool split);
        if (split)
        {
            // The server decides this if, but after it the return depends on state in some branch: the browser
            // follows the whole of it
            Exits.RemoveRange(exits, Exits.Count - exits);
            Regions.RemoveRange(regions, Regions.Count - regions);
            Effects.RemoveRange(effects, Effects.Count - effects);
            ctx.Env = entry.Env;
            ctx.Path = entry.Path;
            ctx.Region = NewRegion(anchor);
            ctx.Hoist = anchor;
            r = new RetRegion(ctx.Region, If(s, ctx, anchor, out falls, out _));
        }
        return r;
    }

    /// <param name="split">The server decides this if, but state decides whether a branch goes on after it</param>
    private Ret If(BodyStmt s, Ctx ctx, BodyStmt.Slot anchor, out bool falls, out bool split)
    {
        split = false;
        if (s.Else is { Stmts: [{ Word: "case" } next] }) next.Before = s.Before;
        var code = new Code(s.Cond, ctx.Env, anchor, s.Line);
        bool hasReturn = s.HasReturn;
        var level = LevelOf(s.Cond, ctx.Env, false);
        // Which return Page.path chooses is the server's decision (it answers each page), unless state does too
        bool live = level == Level.State || (level == Level.Path && (!hasReturn || ctx.Hoist is not null));
        ApplyChanges(s.Cond, ctx, anchor, s.Line);
        Declare(s.Cond, ctx, live || ctx.Hoist is not null, s.Line);

        ServerCond? recorded = null;
        if (!live && ctx.Hoist is null)
        {
            recorded = NewCond();
            recorded.Before = s.Before;
            recorded.Then = s.Then!.Start = NewSlot();
        }
        var cond = new Cond(code, recorded);

        Region? region = null;
        if (live && hasReturn && ctx.Region is null)
        {
            if (ctx.Inside is not null) ThrowInside(s, ctx.Inside);
            region = NewRegion(anchor);
        }

        Ctx Run(BodyStmt.Branch? b, bool want, out Ret ret, out bool goesOn)
        {
            var c = ctx.Copy();
            c.Top = false;
            c.Path = new List<Step>(ctx.Path) { new(cond, want, null) };
            if (region is not null) c.Region = region;
            if (live) { c.Hoist ??= anchor; c.Branch = true; }
            ret = RetNext.It;
            goesOn = true;
            if (b is not null) ret = List(b.Stmts, c, out goesOn);
            return c;
        }
        var then = Run(s.Then, true, out var thenRet, out bool thenFalls);
        var other = Run(s.Else, false, out var elseRet, out bool elseFalls);
        falls = thenFalls || elseFalls;

        ctx.Env = !thenFalls ? Keep(other.Env, ctx.Env) : !elseFalls ? Keep(then.Env, ctx.Env) : Merge(ctx.Env, cond, then.Env, other.Env, live, ctx);
        if (region is not null) { ctx.Region = region; ctx.Hoist = anchor; }
        else if (ctx.Region is null)
        {
            if (thenFalls && elseFalls) split = then.Region is not null || other.Region is not null;
            else if (falls && (thenFalls ? then : other) is { Region: not null } on) { ctx.Region = on.Region; ctx.Hoist = on.Hoist; }
        }

        // A throw that only some state leads to: the server answers with its error page for it, the browser goes on
        if (live && thenRet is RetThrow) thenRet = RetNext.It;
        if (live && elseRet is RetThrow) elseRet = RetNext.It;
        if (thenRet is RetNext && elseRet is RetNext) return RetNext.It;
        Ret ret = new RetIf(cond, thenRet, elseRet);
        return region is not null ? new RetRegion(region, ret) : ret;
    }

    private void ThrowInside(BodyStmt s, string inside)
    {
        int line = s.Line;
        s.Any(x => { if (x.Kind == StmtKind.Return) { line = x.Line; return true; } return false; });
        throw Error($"What this component returns depends on state, so the browser renders it again, but this return is inside {inside}, which the browser can't follow. Choose what to return with if/else or ?:", line);
    }

    private ImmutableDictionary<string, Val> Merge(
        ImmutableDictionary<string, Val> env, Cond cond, ImmutableDictionary<string, Val> then, ImmutableDictionary<string, Val> other, bool live, Ctx ctx)
    {
        foreach (string name in env.Keys.ToList())
        {
            Val a = then[name], b = other[name];
            if (ReferenceEquals(a, b)) { env = env.SetItem(name, a); continue; }
            if (cond.Recorded is not null && a is ServerVal && b is ServerVal && !IsNode(env[name].Type))
            {
                env = env.SetItem(name, Server(name, env[name].Type, a.Line));
                continue;
            }
            var lost = a as LostVal ?? b as LostVal;
            if (lost is not null) { env = env.SetItem(name, lost); continue; }
            a = Repeatable(a, cond.Code);
            b = Repeatable(b, cond.Code);
            var level = (Level)Math.Max((int)a.Level, (int)b.Level);
            if (live) level = (Level)Math.Max((int)level, (int)LevelOf(cond.Code.Text, cond.Code.Env, false));
            env = env.SetItem(name, new ChoiceVal(name, cond, a, b)
            {
                Level = level, OnServer = ctx.Hoist is null, Path = ctx.Path, Markup = a.Markup || b.Markup, Events = a.Events || b.Events, Type = env[name].Type, Line = a.Line
            });
        }
        return env;
    }

    /// <summary>Whether a C# type is the server's rendered markup, which the browser can't take as a value.</summary>
    internal static bool IsNode(string type) => type.TrimEnd('?').EndsWith("LynNode", StringComparison.Ordinal);

    /// <summary>A literal goes into the browser's code as it is, rather than as a value the server sends.</summary>
    private static Val Repeatable(Val v, Code at) =>
        v is ServerVal { Literal: not null } s ? new CodeVal(s.Name, new Code(s.Literal, at.Env, at.Anchor, s.Line)) { Type = s.Type, Line = s.Line, OnServer = s.OnServer } : v;

    private ServerVal Server(string name, string type, int line, string? literal = null) =>
        new(name) { Type = type, Line = line, Literal = literal, Id = ++_valSeq };

    private void Declare(string code, Ctx ctx, bool lost, int line)
    {
        foreach (string name in CSharpScan.Declared(code))
        {
            ctx.Env = ctx.Env.SetItem(name, lost
                ? new LostVal(name, $"`{name}` is declared in code that only runs for some state, so the browser has no value for it. Compute it in a statement of its own, before the first `if` that reads state") { Level = Level.State, Line = line }
                : Server(name, "", line));
        }
    }

    private void Simple(BodyStmt s, string text, Ctx ctx, BodyStmt.Slot anchor)
    {
        var page = PageCallRe.Match(text);
        if (page.Success && CSharpScan.Tokens(text) is var pt && CSharpScan.Close(pt, pt.FindIndex(t => t.Is("("))) == pt.Count - 1)
        {
            PageCall(page.Groups[1].Value.ToLowerInvariant(), page.Groups[2].Value, s, ctx, anchor);
            return;
        }

        if (CSharpToJs.TryParseDecl(text, out var decls, out string type))
        {
            foreach (var (rawName, init) in decls)
            {
                string name = rawName.TrimStart('@');
                if (init is null)
                {
                    ctx.Env = ctx.Env.SetItem(name, Server(name, type, s.Line, "null"));
                    continue;
                }
                var hook = HookRe.Match(init);
                if (hook.Success && Analyzer.IsCallNamed(init, hook.Groups[1].Value))
                {
                    string h = hook.Groups[1].Value;
                    if (!ctx.Top) throw Error($"{h}() can only be used at the top level of a component, not inside an if, a loop or a block. Declare `{name}` before it", s.Line);
                    if (ctx.Hoist is not null) throw Error($"`{name} = {h}(...)` comes after a return that depends on state, so it has no value when the browser switches to what follows. Declare it before the first `if` that returns", s.Line);
                    if (h == "call") Calls[name] = new Code(init, ctx.Env, anchor, s.Line);
                    ctx.Env = ctx.Env.SetItem(name, new StateVal(name, h) { Level = Level.State, Type = type, Line = s.Line });
                    continue;
                }
                var closure = CSharpToJs.FindLambdaArrow(init) >= 0 ? CSharpScan.Changes(init) : new();
                if (closure.Count > 0) _closureChanges[name] = closure.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
                else ApplyChanges(init, ctx, anchor, s.Line);
                Declare(init, ctx, ctx.Hoist is not null || LevelOf(init, ctx.Env, false) >= Level.Path, s.Line);
                ctx.Env = ctx.Env.SetItem(name, Assigned(name, type, init, ctx, anchor, s.Line));
            }
            return;
        }

        var count = CountRe.Match(text);
        var assign = count.Success ? Match.Empty : AssignRe.Match(text);
        if (count.Success || assign.Success)
        {
            string name = count.Success ? (count.Groups[1].Success ? count.Groups[1].Value : count.Groups[4].Value) : assign.Groups[1].Value;
            if (ctx.Env.TryGetValue(name, out var cur))
            {
                string rhs = assign.Success ? assign.Groups[3].Value.Trim() : "1";
                string op = assign.Success ? assign.Groups[2].Value : (count.Groups[2].Success ? count.Groups[2].Value : count.Groups[3].Value)[..1] + "=";
                if (op != "=") rhs = $"{name} {op[..^1]} ({rhs})";
                if (assign.Success) ApplyChanges(assign.Groups[3].Value, ctx, anchor, s.Line);
                Declare(rhs, ctx, ctx.Hoist is not null || LevelOf(rhs, ctx.Env, false) >= Level.Path, s.Line);
                if (cur is StateVal)
                {
                    if (ctx.Hoist is not null || LevelOf(rhs, ctx.Env, false) >= Level.Path) throw StateChanged(name, s.Line);
                    return; // another initial value: the server's
                }
                if (cur is ServerVal { Param: true }) ChangedParams.Add(name);
                ctx.Env = ctx.Env.SetItem(name, Assigned(name, cur.Type, rhs, ctx, anchor, s.Line));
                return;
            }
        }
        ApplyChanges(text, ctx, anchor, s.Line);
        Declare(text, ctx, ctx.Hoist is not null || LevelOf(text, ctx.Env, false) >= Level.Path, s.Line);
    }

    private LynErrors.CompileError StateChanged(string name, int line) =>
        Error($"`{name}` is state, and this change to it depends on state: the component's body runs on the server, once, so the browser would never make it. Change state in event handlers, or compute another variable from it", line);

    private Val Assigned(string name, string type, string text, Ctx ctx, BodyStmt.Slot anchor, int line)
    {
        var level = LevelOf(text, ctx.Env);
        bool markup = IsMarkup(text, ctx.Env);
        if (ctx.Hoist is null && level == Level.None && !markup)
            return Server(name, type, line, CSharpScan.IsLiteral(text) ? text : null);
        return new CodeVal(name, new Code(text, ctx.Env, anchor, line))
        {
            Path = ctx.Path,
            Level = level, Markup = markup, Events = HasEvents(text, ctx.Env), OnServer = ctx.Hoist is null, Type = type, Line = line,
            Late = ctx.Region is not null && !ctx.Branch
        };
    }

    /// <summary>What code changes besides what it is assigned to: items.Add(x), out x, a call of a local function that assigns.</summary>
    private void ApplyChanges(string code, Ctx ctx, BodyStmt.Slot anchor, int line)
    {
        var changes = Changes(code, ctx.Env);
        if (changes.Count == 0) return;
        bool live = ctx.Hoist is not null || LevelOf(code, ctx.Env, false) >= Level.Path;
        foreach (var (name, whole) in changes) Change(name, whole, live, ctx, line, null);
    }

    private List<(string Name, bool Whole)> Changes(string code, ImmutableDictionary<string, Val> env)
    {
        var list = CSharpScan.Changes(code).Where(c => env.ContainsKey(c.Name)).Select(c => (c.Name, c.Whole)).ToList();
        if (_closureChanges.Count > 0)
            foreach (var n in CSharpScan.FreeNames(code))
                if (_closureChanges.TryGetValue(n.Text, out var names))
                    list.AddRange(names.Where(env.ContainsKey).Select(x => (x, true)));
        return list.Distinct().ToList();
    }

    private void Change(string name, bool whole, bool live, Ctx ctx, int line, string? inside)
    {
        var cur = ctx.Env[name];
        if (whole && cur is ServerVal { Param: true }) ChangedParams.Add(name);
        if (cur is LostVal) return;
        if (cur is StateVal)
        {
            if (live && whole) throw StateChanged(name, line);
            return;
        }
        if (live || cur.Level >= Level.Path || cur is CodeVal { OnServer: false } or ChoiceVal { OnServer: false })
        {
            string how = inside is not null ? $"is changed inside {inside}" : "is changed in place";
            ctx.Env = ctx.Env.SetItem(name, new LostVal(name,
                $"`{name}` depends on state and {how}, which the browser can't repeat. Assign it with = in if/else, or compute it in one expression (map, filter, sum, ?:)") { Level = Level.State, Line = line, Type = cur.Type });
            return;
        }
        if (whole || cur is not ServerVal) ctx.Env = ctx.Env.SetItem(name, Server(name, cur.Type, line));
    }

    // ---------------------------------------------------------------------------------------------------------
    // Loops, try, and switches on anything but constants

    private static string Describe(BodyStmt s) => s.Word switch { "try" => "a try", "switch" => "a switch the browser can't follow (cases that aren't constants, or a break in the middle)", _ => "a loop" };

    private Ret Opaque(BodyStmt s, Ctx ctx, BodyStmt.Slot anchor)
    {
        string inside = Describe(s);
        // Which variables it changes, and whether that depends on state: until nothing more does
        var env = ctx.Env;
        var changed = new Dictionary<string, (bool Whole, int Line)>(StringComparer.Ordinal);
        var live = new HashSet<string>(StringComparer.Ordinal);
        for (int before = -1; before != live.Count;)
        {
            before = live.Count;
            Taint(s, env, ctx.Hoist is not null, changed, live);
            foreach (string n in live)
                env = env.SetItem(n, new LostVal(n, "") { Level = Level.State });
        }

        // Its bodies run with what it changes unknown (a loop's second time), only for the returns in them
        bool head = ctx.Hoist is not null || s.Heads.Any(h => LevelOf(h, env, false) >= Level.Path);
        var outer = ctx.Copy();
        foreach (var (name, c) in changed) if (ctx.Env.ContainsKey(name)) Change(name, c.Whole, live.Contains(name), outer, c.Line, inside);
        var after = outer.Env;
        foreach (string h in s.Heads) DeclareHead(s, h, outer, head);
        foreach (var b in s.Bodies)
        {
            var c = outer.Copy();
            c.Inside = inside;
            c.Top = false;
            if (head) c.Hoist ??= anchor;
            List(b.Stmts, c, out _);
        }
        ctx.Env = after;
        if (!s.HasReturn) return RetNext.It;
        if (ctx.Region is not null || head) ThrowInside(s, inside);
        // It may have returned: the server records that it didn't
        var passed = NewCond();
        passed.Before = s.Before;
        passed.Then = s.After = NewSlot();
        ctx.Path = new List<Step>(ctx.Path) { new(new Cond(new Code("true", ctx.Env, anchor, s.Line), passed), true, null) };
        return RetNext.It;
    }

    private void DeclareHead(BodyStmt s, string head, Ctx ctx, bool live)
    {
        var names = new List<string>(CSharpScan.Declared(head));
        var t = CSharpScan.Tokens(head);
        int inAt = t.FindIndex(x => x.IsWord("in"));
        if (s.Word == "foreach" && inAt > 0 && t[inAt - 1].Kind == CSharpScan.Kind.Ident) names.Add(t[inAt - 1].Text);
        else if (s.Word == "for" && t.FindIndex(x => x.Is(";")) is > 0 and int semi && CSharpToJs.TryParseDecl(head[..t[semi].Start], out var decls, out _)) names.AddRange(decls.Select(d => d.Name));
        else if (s.Word == "try" && t.Count > 1 && t[^1].Kind == CSharpScan.Kind.Ident) names.Add(t[^1].Text);
        foreach (string n in names)
            ctx.Env = ctx.Env.SetItem(n, live ? new LostVal(n, $"`{n}` is a variable of {Describe(s)} that depends on state") { Level = Level.State, Line = s.Line } : Server(n, "", s.Line));
    }

    private void Taint(BodyStmt s, ImmutableDictionary<string, Val> env, bool live, Dictionary<string, (bool Whole, int Line)> changed, HashSet<string> tainted)
    {
        void Note(string code, int line)
        {
            var list = Changes(code, env);
            bool dep = live || (list.Count > 0 && LevelOf(code, env, false) >= Level.Path);
            foreach (var (name, whole) in list)
            {
                if (!changed.TryGetValue(name, out var c) || (whole && !c.Whole)) changed[name] = (whole, c.Line > 0 ? c.Line : line);
                if (dep) tainted.Add(name);
            }
            if (live || LevelOf(code, env, false) >= Level.Path) foreach (string n in CSharpScan.Declared(code)) tainted.Add(n);
        }
        switch (s.Kind)
        {
            case StmtKind.Simple:
                Note(s.Text, s.Line);
                if (CSharpToJs.TryParseDecl(s.Text, out var decls, out _) && (live || LevelOf(s.Text, env, false) >= Level.Path)) foreach (var d in decls) tainted.Add(d.Name);
                return;
            case StmtKind.If:
                Note(s.Cond, s.Line);
                live = live || LevelOf(s.Cond, env, false) >= Level.Path;
                break;
            case StmtKind.Opaque:
                foreach (string h in s.Heads) Note(h, s.Line);
                if (s.Heads.Any(h => LevelOf(h, env, false) >= Level.Path))
                {
                    live = true;
                    var c = new Ctx { Env = env };
                    DeclareHead(s, s.Heads[0], c, true);
                    foreach (var kv in c.Env) if (kv.Value is LostVal && !ReferenceEquals(env.GetValueOrDefault(kv.Key), kv.Value)) tainted.Add(kv.Key);
                }
                break;
            case StmtKind.Block:
                if (s.Header.Length > 0) Note(s.Header, s.Line);
                break;
            case StmtKind.LocalFunction or StmtKind.Jump: return;
            case StmtKind.Return or StmtKind.Throw: Note(s.Text, s.Line); return;
        }
        foreach (var x in s.Body) Taint(x, env, live, changed, tainted);
        // (a followed switch's chain, whose else holds the next case)
        foreach (var b in s.Kind == StmtKind.If ? new[] { s.Then, s.Else } : s.Bodies.ToArray())
            if (b is not null) foreach (var x in b.Stmts) Taint(x, env, live, changed, tainted);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Page.title(), Page.head(), Page.redirect()

    private void PageCall(string kind, string args, BodyStmt s, Ctx ctx, BodyStmt.Slot anchor)
    {
        var list = Analyzer.SplitArgs(args);
        string arg = list.Count == 0 ? "null" : list[0];
        bool markup = IsMarkup(arg, ctx.Env);
        bool live = ctx.Hoist is not null || LevelOf(arg, ctx.Env) >= Level.Path;
        if (live && markup)
            throw Error($"This Page.{kind}() depends on state, and the browser can only give it a string, not JSX. Write it as one: Page.{(kind == "head" ? "head($\"<meta ...>\")" : kind + "($\"...\")")}", s.Line);
        if (live && ctx.Inside is not null)
            throw Error($"This Page.{kind}() depends on state, but it is inside {ctx.Inside}, which the browser can't follow. Compute its value first, and call Page.{kind}() in the component's body or in an if/else", s.Line);
        var code = new Code(arg, ctx.Env, anchor, s.Line);
        if (kind == "title")
        {
            Val title = live ? new CodeVal(TitleName, code) { Path = ctx.Path, Level = LevelOf(arg, ctx.Env, false), OnServer = ctx.Hoist is null, Line = s.Line, Late = ctx.Region is not null && !ctx.Branch }
                : new ServerVal(TitleName) { Read = "Lyn.Runtime.Page.State?.Title", Literal = CSharpScan.IsLiteral(arg) ? arg : null, Line = s.Line, Id = ++_valSeq };
            ctx.Env = ctx.Env.SetItem(TitleName, title);
            return;
        }
        if (live) Effects.Add(new Effect(kind, code, ctx.Path));
    }
}
