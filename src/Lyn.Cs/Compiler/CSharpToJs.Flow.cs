using System.Collections.Immutable;
using Lyn.Json;

namespace Lyn.Compiler;

/// <summary>
/// The part of CSharpToJs that reads a component's variables (see BodyFlow): which value a name has where the code
/// stands, and what the server sends for it. A condition that reads no state is decided by the server, and a value
/// that only the branch it rules out needs is not sent.
/// </summary>
public sealed partial class CSharpToJs
{
    private BodyFlow? _flow;
    private ImmutableDictionary<string, Val>? _env;
    private BodyStmt.Slot _anchor = null!;
    private BodyFlow.Scope _scope = null!;
    /// <summary>The code is an event handler's own, which runs later: its ifs decide nothing about what is sent.</summary>
    private bool _handlerText;
    /// <summary>The variable being computed that comes after a return that depends on state.</summary>
    private string? _late;
    /// <summary>The variables the code declares itself (x is string s): only code after that has them.</summary>
    private List<string> _patterns = new();
    private readonly Dictionary<object, int> _ids = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, long> _costs = new();
    private readonly Dictionary<(int Val, int Scope, string When), string> _read = new();
    internal Truths Truths { get; } = new();
    private readonly Dictionary<(int Val, int Anchor, int When), int> _truth = new();
    private readonly Dictionary<(string Code, int Env, int Inits, int Anchor, string Names, int When), int> _truthOfCode = new();
    private readonly Dictionary<(int Leaf, int Val, int Anchor, int When), int> _each = new();
    /// <summary>The last conditions looked at hold a call that only runs where its guards allow it.</summary>
    private bool _guardedCall;
    private readonly Dictionary<(int Anchor, int Guard), string> _bound = new();
    /// <summary>Long values, each a function of its own that the places reading it call: const __v1 = (s, p) => ...;</summary>
    internal List<string> Shared { get; } = new();
    private int _sharedSeq;
    private readonly Dictionary<int, string> _keys = new();
    private readonly HashSet<string> _keyNames = new(StringComparer.Ordinal);
    private readonly List<Decided> _decided = new();
    private readonly HashSet<(int, string)> _snapped = new();
    private List<ServerGuard> _guards = new();

    /// <summary>What must be so for the browser to come to the code being written, as far as the server can tell (C#).</summary>
    private sealed class ServerGuard
    {
        public BodyStmt.Slot? Anchor;
        public Func<int> Make = null!;
        public int? Made;
    }

    private sealed record Decided(string Text, BodyStmt.Slot Anchor, ImmutableDictionary<string, Val> Env, int Guard, ServerCond Cond);

    internal void UseFlow(BodyFlow flow) => _flow = flow;

    /// <summary>Writes JavaScript for code of the component, which runs with what scope's island gets.</summary>
    internal T At<T>(Code code, BodyFlow.Scope scope, Func<T> write)
    {
        var (env, anchor, sc, guards, handler, patterns) = (_env, _anchor, _scope, _guards, _handlerText, _patterns);
        (_env, _anchor, _scope, _guards, _handlerText, _patterns) = (code.Env, code.Anchor, scope, new List<ServerGuard>(), false, CSharpScan.Declared(code.Text));
        try { return write(); }
        catch (UnsupportedCodeException u) when (u.Line == 0) { u.Line = code.Line; throw; }
        finally { (_env, _anchor, _scope, _guards, _handlerText, _patterns) = (env, anchor, sc, guards, handler, patterns); }
    }

    /// <summary>As At, for code a name or a condition stands for: in the same island, under the same guards.</summary>
    private T In<T>(Code code, Func<T> write)
    {
        var (env, anchor, handler, patterns) = (_env, _anchor, _handlerText, _patterns);
        var scope = SaveScope();
        (_env, _anchor, _handlerText, _patterns) = (code.Env, code.Anchor, false, CSharpScan.Declared(code.Text));
        var (inits, deferred) = (_inits, _deferred);
        (_inits, _deferred) = (ImmutableDictionary<string, string>.Empty, new(StringComparer.Ordinal));
        _locals.Clear();
        _localRename.Clear();
        try { return write(); }
        catch (UnsupportedCodeException u) when (u.Line == 0) { u.Line = code.Line; throw; }
        finally
        {
            RestoreScope(scope);
            (_inits, _deferred) = (inits, deferred);
            (_env, _anchor, _handlerText, _patterns) = (env, anchor, handler, patterns);
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // Guards

    /// <summary>Writes what only runs when guard (worked out if something in it is sent) allows it.</summary>
    internal string Guarded(Func<int> guard, Func<string> write, bool recorded = false)
    {
        if (_flow is null || _handlerText) return write();
        // The guard is worked out as from here, whenever that is
        var (env, anchor, handler, patterns, count) = (_env, _anchor, _handlerText, _patterns, _guards.Count);
        var (locals, renames) = SaveScope();
        var inits = _inits;
        int Make()
        {
            var now = (_env, _anchor, _handlerText, _patterns, _guards);
            var initsNow = _inits;
            _inits = inits;
            var scope = SaveScope();
            (_env, _anchor, _handlerText, _patterns, _guards) = (env, anchor, handler, patterns, _guards.Take(count).ToList());
            RestoreScope((locals, renames));
            try { return guard(); }
            finally
            {
                RestoreScope(scope);
                _inits = initsNow;
                (_env, _anchor, _handlerText, _patterns, _guards) = now;
            }
        }
        _guards.Add(new ServerGuard { Anchor = recorded ? null : anchor, Make = Make });
        try { return write(); }
        finally { _guards.RemoveAt(_guards.Count - 1); }
    }

    private static int Made(ServerGuard g) => g.Made ??= g.Make();

    private int GuardNow() => Truths.And(_guards.ToList().Select(Made));

    /// <summary>The guards the server has decided where the code being written stands (and not only in its statement).</summary>
    private int GuardHere() => Truths.And(_guards.ToList().Where(g => ReferenceEquals(g.Anchor, _anchor)).Select(Made));

    /// <summary>C# for whether guard can hold, where the code being written stands.</summary>
    private string GuardText(int guard)
    {
        guard = Truths.Possible(guard);
        var anchor = _anchor;
        var written = _bound.Where(b => b.Key.Anchor == anchor.Id).ToDictionary(b => b.Key.Guard, b => b.Value);
        return Truths.Text(guard, new[] { guard }, written, (part, text) =>
        {
            string name = $"__lynW{_bound.Count + 1}";
            _flow!.Head.Code += $"bool {name} = false; ";
            anchor.Code += $"{name} = {text}; ";
            return _bound[(anchor.Id, part)] = name;
        });
    }

    private int IdOf(object x)
    {
        if (!_ids.TryGetValue(x, out int id)) _ids[x] = id = _ids.Count + 1;
        return id;
    }

    /// <summary>Whether the server can decide code here: it reads variables, but no state, path, or a lambda's own.</summary>
    private bool IsServers(string code)
    {
        var jsx = new List<int>();
        bool any = false;
        foreach (var n in CSharpScan.FreeNames(code, jsx))
        {
            if (n.Text == Unknown || _locals.Contains(n.Text) || (_patterns.Contains(n.Text) && !CSharpScan.Declared(code).Contains(n.Text))) return false;
            if (n.Text is not ("true" or "false" or "null" or "is" or "not" or "and" or "or")) any = true;
        }
        return any && jsx.Count == 0 && _flow!.LevelOf(code, _env!, false) < Level.Path;
    }

    /// <summary>The operands of code, where one that declares a variable (x is string s) stays with the ones that read it.</summary>
    private static List<string>? Operands(string code, string op)
    {
        if (CSharpScan.Operands(code, op) is not { } parts) return null;
        var list = parts.ToList();
        for (int i = 0; i < list.Count - 1; i++)
        {
            var names = CSharpScan.Declared(list[i]);
            int last = names.Count == 0 ? -1 : list.FindLastIndex(x => CSharpScan.FreeNames(x).Any(n => names.Contains(n.Text)));
            if (last <= i) continue;
            list[i] = string.Join($" {op} ", list.Skip(i).Take(last - i + 1));
            list.RemoveRange(i + 1, last - i);
        }
        return list.Count > 1 ? list : null;
    }

    private bool IsPermission(string code) => _flow!.LevelOf(code, _env!, false) == Level.Permission;

    /// <summary>The server's decision on code: computed before the statement the code is in.</summary>
    private ServerCond Decide(string code)
    {
        string text = CSharpScan.OneLine(code);
        // Only values are looked at: it can be decided whether the browser may come here or not. A call has to wait
        // for that (a guard from another statement says nothing yet where this one is computed)
        bool call = HasCall(code);
        int guard = call ? GuardHere() : Truths.True;
        _guardedCall |= call;
        foreach (var d in _decided)
            if (d.Text == text && ReferenceEquals(d.Anchor, _anchor) && Truths.And(guard, Truths.Not(d.Guard)) == Truths.False && SameValues(text, d.Env, _env!)) return d.Cond;
        string cs = ServerText(code);
        string when = GuardText(guard);
        var cond = _flow!.NewCond();
        Declare(cond);
        _anchor.Code += (when == "true" ? "" : $"if ({when}) ") + $"{cond.Var} = _decide(() => {cs}); ";
        _decided.Add(new Decided(text, _anchor, _env!, guard, cond));
        return cond;
    }

    /// <summary>Whether running code can do more than read: it calls something, or makes or changes something.</summary>
    private bool HasCall(string code)
    {
        var t = CSharpScan.Tokens(code);
        for (int k = 0; k < t.Count; k++)
        {
            if (t[k].Is("++") || t[k].Is("--") || t[k].IsWord("new") || t[k].IsWord("await")) return true;
            if (k > 0 && t[k].Is("(") && (t[k - 1].Kind == CSharpScan.Kind.Ident && t[k - 1].Text is not ("is" or "not" or "and" or "or") || t[k - 1].Is(">"))) return true;
        }
        return CSharpScan.Changes(code).Count > 0
            || CSharpScan.FreeNames(code).Any(n => !_locals.Contains(n.Text) && _env!.TryGetValue(n.Text, out var v) && !v.OnServer && HasCall(v));
    }

    private bool HasCall(Val v) => v switch
    {
        CodeVal c => In(c.Code, () => HasCall(c.Code.Text)),
        ChoiceVal ch => (ch.Cond.Recorded is null && In(ch.Cond.Code, () => HasCall(ch.Cond.Code.Text))) || HasCall(ch.Then) || HasCall(ch.Else),
        _ => false
    };

    private static bool SameValues(string code, ImmutableDictionary<string, Val> a, ImmutableDictionary<string, Val> b) =>
        ReferenceEquals(a, b) || CSharpScan.FreeNames(code).All(n => ReferenceEquals(a.GetValueOrDefault(n.Text), b.GetValueOrDefault(n.Text)));

    private void Declare(ServerCond c)
    {
        if (c.Declared) return;
        c.Declared = true;
        _flow!.Head.Code += $"bool? {c.Var} = null; ";
        if (c.Before is null) return;
        c.Before.Code += $"{c.Var} = false; ";
        c.Then!.Code += $" {c.Var} = true; ";
    }

    /// <summary>The C# of code where its statement's values are still to be computed: the ones it reads are put in.</summary>
    private string ServerText(string code) => CSharpScan.OneLine(CSharpScan.Replace(code, name =>
        !_locals.Contains(name) && _env!.TryGetValue(name, out var v) && !v.OnServer ? ServerValue(v) : null));

    private string ServerValue(Val v)
    {
        if (v.OnServer) return v.Name;
        Limit(v, 2000);
        string cast = v.Type is "" or "var" ? "" : $"({v.Type})";
        switch (v)
        {
            case CodeVal c: return $"({cast}({In(c.Code, () => ServerText(c.Code.Text))}))";
            case ChoiceVal ch: return $"({cast}({GuardText(Truth(ch.Cond))} ? {ServerValue(ch.Then)} : {ServerValue(ch.Else)}))";
            default: throw Lost((LostVal)v);
        }
    }

    private int Truth(ServerCond c)
    {
        Declare(c);
        return Truths.Server($"{c.Var} == true", $"{c.Var} == false");
    }

    /// <summary>When code is true: the parts that read state, and those the server decides.</summary>
    private int Truth(string code)
    {
        if (code is "true" or "false") return code == "true" ? Truths.True : Truths.False;
        string names = _locals.Count + _patterns.Count == 0 ? "" : $"{string.Join(",", _locals.Order(StringComparer.Ordinal))} {string.Join(",", _patterns)}";
        return Once(_truthOfCode, when => (code, IdOf(_env!), IdOf(_inits), _anchor.Id, names, when), () => TruthOf(code));
    }

    /// <summary>What was worked out before, unless it holds a call and the guards are others now.</summary>
    private int Once<TKey>(Dictionary<TKey, int> known, Func<int, TKey> key, Func<int> work) where TKey : notnull
    {
        if (known.TryGetValue(key(-1), out int found)) return found;
        int guard = GuardHere();
        if (known.TryGetValue(key(guard), out found))
        {
            _guardedCall = true;
            return found;
        }
        bool outer = _guardedCall;
        _guardedCall = false;
        int truth = work();
        known[key(_guardedCall ? guard : -1)] = truth;
        _guardedCall |= outer;
        return truth;
    }

    /// <summary>work's result, where guard holds.</summary>
    private int Under(int guard, Func<int> work)
    {
        if (guard == Truths.False) return Truths.False;
        _guards.Add(new ServerGuard { Anchor = _anchor, Made = guard });
        try { return work(); }
        finally { _guards.RemoveAt(_guards.Count - 1); }
    }

    private int All(List<string> parts, bool want)
    {
        int so = Truths.True;
        foreach (string part in parts)
            so = Truths.And(so, Under(so, () => want ? Truth(part) : Truths.Not(Truth(part))));
        return so;
    }

    private int Either(int cond, Func<int> then, Func<int> otherwise) =>
        Truths.Ite(cond, Under(cond, then), Truths.Not(cond) is var not && not == Truths.False ? Truths.False : Under(not, otherwise));

    private int TruthOf(string code)
    {
        code = CSharpScan.ShortCircuited(code);
        if (code is "true" or "false") return Truth(code);
        if (code == "null") return Truths.False; // a bool? is neither
        if (Cast(code) is { Type: "bool" or "bool?" } cast1) return Truth(cast1.Code);
        if (_locals.Contains(code) && _inits.TryGetValue(code, out string? held)) return Truth(held);
        if (CSharpScan.Negated(code) is string not) return Truths.Not(Truth(not));
        if (Put(code) is var put && IsServers(put)) return Truth(Decide(put));
        if (Operands(code, "||") is { } any) return Truths.Not(All(any, false));
        if (Operands(code, "&&") is { } all) return All(all, true);
        if (CSharpScan.Ternary(code) is { } t) return Either(Truth(t[0]), () => Truth(t[1]), () => Truth(t[2]));
        if (CSharpScan.Unequal(code) is string equal) return Truths.Not(Truth(equal));
        // (a bool? that is null is neither true nor false: see below)
        if (CSharpScan.ComparedToBool(code) is { } compared && (compared.Is || !CanBeNull(compared.Code)))
            return compared.Is ? Truth(compared.Code) : Truths.Not(Truth(compared.Code));
        if (!_locals.Contains(code) && _env!.TryGetValue(code, out var v)) return Truth(v);

        return Expand(code, Constant) ?? Truths.Browser(KeyOf(code));
    }

    /// <summary>
    /// level > 0, where level is 0 or n as the branches go: with() for each thing it can be, its code in place. Null
    /// when nothing in code is picked like that.
    /// </summary>
    private int? Expand(string code, Func<string, int> with)
    {
        foreach (var n in CSharpScan.FreeNames(code))
        {
            bool local = _locals.Contains(n.Text);
            string? init = null;
            Val? val = null;
            if (local ? !_inits.TryGetValue(n.Text, out init) || !IsChosen(init) : !_env!.TryGetValue(n.Text, out val) || !IsChosen(val)) continue;
            string cast = val?.Type is null or "" or "var" ? "" : $"({val.Type})";
            var cases = Here(literal => with(CSharpScan.Replace(code, x => x == n.Text ? $"({cast}({literal}))" : null)), OwnKey(code, n.Text));
            return local ? Each(init!, cases) : Each(val!, cases);
        }
        // The same in the code itself: (admin ? n : 0) > 0
        foreach (var (start, end) in CSharpScan.Groups(code))
            if (IsChoice(code[start..end]))
                return Each(code[start..end], Here(literal => with(code[..start] + literal + code[end..]), OwnKey(code, start.ToString())));
        return null;
    }

    /// <summary>What makes a condition on state the same as another: its code, and the values of the names in it.</summary>
    private string? KeyOf(string code)
    {
        code = CSharpScan.OneLine(Put(code));
        if (ChangingRe.IsMatch(code)) return null;
        var sb = new System.Text.StringBuilder(code);
        foreach (var n in CSharpScan.FreeNames(code))
        {
            if (n.Text == Unknown || (_locals.Contains(n.Text) && !_fixed.Contains(n.Text))) return null;
            if (!_locals.Contains(n.Text) && _env!.TryGetValue(n.Text, out var v)) sb.Append('\0').Append(n.Text).Append(IdOf(v));
        }
        return sb.ToString();
    }

    private string? OwnKey(string code, string part) => KeyOf(code) is string key ? $"{key}\0@{part}" : null;

    /// <summary>Calls that give something else each time.</summary>
    private static readonly System.Text.RegularExpressions.Regex ChangingRe = new(@"rand|now|time|date|guid|uuid|uniq|shuffle|next|random|pop|shift|\+\+|--",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private bool CanBeNull(string code)
    {
        code = Put(code);
        return CSharpScan.Tokens(code).Any(t => t.IsWord("null")) || CSharpScan.FreeNames(code).Any(n => _env!.TryGetValue(n.Text, out var v) && v.Type.EndsWith('?'));
    }

    private bool IsBool(string code)
    {
        code = CSharpScan.StripParens(code);
        if (CSharpScan.IsTruthValue(code) || (CSharpScan.BitOperands(code) is { } bits && bits.Any(IsBool))) return true;
        if (_locals.Contains(code)) return _types.GetValueOrDefault(code) == "bool" || (_inits.TryGetValue(code, out string? init) && CSharpScan.IsTruthValue(init));
        return _env is not null && _env.TryGetValue(code, out var v) && (v.Type.TrimEnd('?') == "bool" || (v is CodeVal c && c.Code.Text != code && In(c.Code, () => IsBool(c.Code.Text))));
    }

    private static bool IsChoice(string code)
    {
        code = CSharpScan.StripParens(code);
        return FindLambdaArrow(code) < 0 && CSharpScan.Operands(code, ",") is null && (CSharpScan.Ternary(code) is not null || CSharpScan.Negated(code) is not null
            || Operands(code, "||") is not null || Operands(code, "&&") is not null);
    }

    /// <summary>Whether a value is picked somewhere in its code (a ?:, or true or false), so that each thing it can be says more.</summary>
    private bool IsChosen(Val v)
    {
        if (v is ChoiceVal or ServerVal { Literal: not null }) return true;
        if (v is not CodeVal c) return false;
        if (_chosen.TryGetValue(v, out bool known)) return known;
        return _chosen[v] = In(c.Code, () => IsChosen(c.Code.Text));
    }

    private readonly Dictionary<Val, bool> _chosen = new(ReferenceEqualityComparer.Instance);

    private bool IsChosen(string code)
    {
        code = CSharpScan.ShortCircuited(code);
        if (Cast(code) is { } cast) return IsChosen(cast.Code);
        if (CSharpScan.IsLiteral(code) || IsChoice(code)) return true;
        if (CSharpScan.FreeNames(code).Any(n => _locals.Contains(n.Text)
            ? _inits.TryGetValue(n.Text, out string? init) && init != code && IsChosen(init)
            : _env!.TryGetValue(n.Text, out var v) && IsChosen(v))) return true;
        return CSharpScan.Groups(code).Any(g => IsChoice(code[g.Start..g.End]));
    }

    /// <summary>As Truth, for code that may have nothing but literals left.</summary>
    private int Constant(string code) =>
        CSharpScan.StripParens(code) is not ("true" or "false") && !CSharpScan.FreeNames(code).Any(n => n.Text == Unknown || _locals.Contains(n.Text) || _env!.ContainsKey(n.Text))
            ? Truth(Decide(code)) : Truth(code);

    /// <summary>What a condition is for one thing that a name in it can be.</summary>
    private sealed class Cases
    {
        /// <summary>For a literal.</summary>
        public Func<string, int> Literal = null!;
        /// <summary>For a value only the browser knows; the same key is the same value (null: like no other).</summary>
        public Func<string?, int> Other = null!;
        /// <summary>How many more things it looks at: the rest counts as known to the browser only.</summary>
        public int[] Left = { 500 };
    }

    /// <summary>literal, to call from anywhere: it runs with the names and values of this place.</summary>
    private Cases Here(Func<string, int> literal, string? own)
    {
        var at = (_env, _anchor, _patterns, _inits);
        var names = SaveScope();
        return new Cases
        {
            Literal = x =>
            {
                var now = (_env, _anchor, _patterns, _inits);
                var scope = SaveScope();
                (_env, _anchor, _patterns, _inits) = at;
                RestoreScope(names);
                try { return literal(x); }
                finally
                {
                    RestoreScope(scope);
                    (_env, _anchor, _patterns, _inits) = now;
                }
            },
            Other = key => Truths.Browser(own is null || key is null ? null : own + "\0=" + key)
        };
    }

    private int Each(Val v, Cases cases) => v switch
    {
        ServerVal { Literal: string l } => cases.Literal(l),
        CodeVal c => Once(_each, when => (IdOf(cases), IdOf(v), _anchor.Id, when), () => In(c.Code, () => Each(c.Code.Text, cases))),
        ChoiceVal ch => Once(_each, when => (IdOf(cases), IdOf(v), _anchor.Id, when), () => Either(Truth(ch.Cond), () => Each(ch.Then, cases), () => Each(ch.Else, cases))),
        _ => cases.Other("#" + IdOf(v))
    };

    /// <summary>(type)(code), as Known() writes it.</summary>
    private static (string Type, string Code)? Cast(string code)
    {
        var t = CSharpScan.Tokens(code);
        if (t.Count < 6 || !t[0].Is("(")) return null;
        int type = CSharpScan.Close(t, 0);
        if (type < 2 || type + 1 >= t.Count || !t[type + 1].Is("(") || CSharpScan.Close(t, type + 1) != t.Count - 1) return null;
        string name = code[t[0].End..t[type].Start];
        return name.All(c => char.IsLetterOrDigit(c) || c is '_' or '.' or '<' or '>' or '?') ? (name, code[t[type + 1].End..t[^1].Start]) : null;
    }

    private int Each(string code, Cases cases)
    {
        code = CSharpScan.ShortCircuited(code);
        if (CSharpScan.IsLiteral(code)) return cases.Literal(code);
        if (Cast(code) is { } cast) return Each(cast.Code, new Cases { Literal = literal => cases.Literal($"({cast.Type})({literal})"), Other = cases.Other, Left = cases.Left });
        if (_locals.Contains(code)) return _inits.TryGetValue(code, out string? init) ? Each(init, cases) : cases.Other(KeyOf(code));
        if (_env!.TryGetValue(code, out var v)) return Each(v, cases);
        if (CSharpScan.Ternary(code) is { } t) return Either(Truth(t[0]), () => Each(t[1], cases), () => Each(t[2], cases));
        if (CSharpScan.Negated(code) is not null || Operands(code, "||") is not null || Operands(code, "&&") is not null)
            return Either(Truth(code), () => cases.Literal("true"), () => cases.Literal("false"));
        // A value made of picked ones: 1 + (admin ? 2 : 0)
        if (--cases.Left[0] < 0 || code.Length > 400) return cases.Other(null);
        if (Expand(code, x => Each(x, cases)) is int truth) return truth;
        bool known = !HasCall(code) && !CSharpScan.FreeNames(code).Any(n => n.Text == Unknown || _locals.Contains(n.Text) || _env!.ContainsKey(n.Text)) && !HasJsx(code);
        return known ? cases.Literal(code) : cases.Other(KeyOf(code));
    }

    private int Truth(Val v) => v switch
    {
        ServerVal { Literal: string l } => Truth(l),
        CodeVal c => Once(_truth, when => (IdOf(v), _anchor.Id, when), () => In(c.Code, () => Truth(c.Code.Text))),
        ChoiceVal ch => Once(_truth, when => (IdOf(v), _anchor.Id, when), () => Either(Truth(ch.Cond), () => Truth(ch.Then), () => Truth(ch.Else))),
        _ => Truths.Browser("#" + IdOf(v))
    };

    private int Truth(Cond c) => c.Recorded is null ? In(c.Code, () => Truth(c.Code.Text)) : Truth(c.Recorded);

    /// <summary>Whether part of code is the server's to decide (so that the rest is guarded by it).</summary>
    private bool HasServerPart(string code)
    {
        code = CSharpScan.StripParens(Put(code));
        if (CSharpScan.Negated(code) is string not) return HasServerPart(not);
        if (IsServers(code)) return true;
        var parts = Operands(code, "||") ?? Operands(code, "&&");
        if (parts is not null) return parts.Any(HasServerPart);
        return CSharpScan.FreeNames(code).Any(n => !_locals.Contains(n.Text) && _env!.TryGetValue(n.Text, out var v) && v switch
        {
            CodeVal c => In(c.Code, () => HasServerPart(c.Code.Text)),
            ChoiceVal => true,
            _ => false
        });
    }

    // ---------------------------------------------------------------------------------------------------------
    // JavaScript

    /// <summary>A ?:, &amp;&amp; or || of code that isn't a handler's; null for anything else.</summary>
    private string? FlowExpr(string code)
    {
        if (SplitTernary(code) is { } t)
        {
            string c = CondJs(t[0]);
            string a = Guarded(() => Truth(t[0]), () => Expr(t[1]));
            string b = Guarded(() => Truths.Not(Truth(t[0])), () => Expr(t[2]));
            return $"({c} ? ({a}) : ({b}))";
        }
        return HasServerPart(code) ? Logic(code) : null;
    }

    private string? Logic(string code)
    {
        foreach (string op in new[] { "||", "&&" })
        {
            if (Operands(code, op) is not { } parts) continue;
            string Rest(int k)
            {
                string js = CondJs(parts[k]);
                return k == parts.Count - 1 ? js : $"{js} {op} {Guarded(() => op == "&&" ? Truth(parts[k]) : Truths.Not(Truth(parts[k])), () => Rest(k + 1))}";
            }
            return $"({Rest(0)})";
        }
        return null;
    }

    private string CondJs(string code, bool statement = false)
    {
        code = CSharpScan.ShortCircuited(code);
        if (IsServers(code) && (statement || !IsPermission(code)))
        {
            var d = Decide(code);
            _scope.Add(d.Key, d.Var, true, Truths, GuardNow());
            // Not sent: the server couldn't tell (the condition failed there, as it would have for this state)
            return $"(p.{d.Key} ?? (() => {{ throw new Error({LynJson.Quote($"`{CSharpScan.OneLine(code)}` failed on the server")}); }})())";
        }
        if (HasServerPart(code))
        {
            if (CSharpScan.Negated(code) is string not) return $"!{CondJs(not)}";
            if (Logic(code) is string js) return js;
        }
        return Truthy(code);
    }

    private string CondJs(Cond c)
    {
        if (c.Recorded is null) return In(c.Code, () => CondJs(StripComments(c.Code.Text), true));
        Declare(c.Recorded);
        _scope.Add(c.Recorded.Key, c.Recorded.Var, true, Truths, GuardNow());
        return "p." + c.Recorded.Key;
    }

    private string Choose(Cond c, Func<string> then, Func<string> otherwise)
    {
        string cond = CondJs(c);
        string a = Guarded(() => Truth(c), then, c.Recorded is not null);
        string b = Guarded(() => Truths.Not(Truth(c)), otherwise, c.Recorded is not null);
        return $"({cond} ? {a} : {b})";
    }

    private static UnsupportedCodeException Lost(LostVal v) => new(v.Message, v.Name) { Line = v.Line, AtLine = true };

    /// <summary>What a variable of the component is in the browser; null for one that only exists on the server.</summary>
    private string? Read(Val v)
    {
        switch (v)
        {
            case StateVal s: return s.Hook == "call" ? null : "s." + s.Name;
            case LostVal l: throw Lost(l);
            case ServerVal s: return ReadServer(s);
        }
        return Where(v, () => ReadComputed(v));
    }

    /// <summary>Writes what reads v: the browser only comes to that where v's assignment ran.</summary>
    private string Where(Val v, Func<string> write, int from = 0)
    {
        if (from == v.Path.Count) return write();
        var step = v.Path[from];
        return Guarded(() => Holds(step), () => Where(v, write, from + 1), step.Cond?.Recorded is not null);
    }

    private int Holds(Step s) => s.Cond is null ? CanGoOn(s.WentOn!) : s.Want ? Truth(s.Cond) : Truths.Not(Truth(s.Cond));

    private string ReadComputed(Val v)
    {
        Limit(v);
        var key = (IdOf(v), IdOf(_scope), $"{_inHandler} {_lambdaDepth > 0} {_late is not null} {GuardNow()}");
        if (_read.TryGetValue(key, out string? js)) return js;
        js = v is ChoiceVal ch ? Choose(ch.Cond, () => Before(ch.Cond, ch.Then), () => Before(ch.Cond, ch.Else)) : ReadCode((CodeVal)v);
        if (js.Length > 200 && !js.Contains("await ", StringComparison.Ordinal))
        {
            string name = $"__v{++_sharedSeq}";
            Shared.Add($"const {name} = (s, p) => {js};");
            js = $"{name}(s, p)";
        }
        return _read[key] = js;
    }

    /// <summary>
    /// A branch's value. What the server computed is from before an if on state (its branches only have code), and is
    /// read there: the if may have changed the variable when the server ran it.
    /// </summary>
    private string Before(Cond cond, Val v)
    {
        var anchor = _anchor;
        if (cond.Recorded is null) _anchor = cond.Code.Anchor;
        try { return Read(v) ?? "null"; }
        finally { _anchor = anchor; }
    }

    /// <summary>The browser computes a value each time it is read: one built from too many others would take too long.</summary>
    private void Limit(Val v, long most = 200_000)
    {
        if (Cost(v) > most)
            throw new UnsupportedCodeException($"`{v.Name}` is built up in too many ifs that depend on state, one after the other: the browser would compute every combination. Use one if/else if chain, or a list that join() puts together", v.Name) { Line = v.Line, AtLine = true };
    }

    private long Cost(Val v)
    {
        if (v is not (CodeVal or ChoiceVal)) return 1;
        int id = IdOf(v);
        if (_costs.TryGetValue(id, out long cost)) return cost;
        cost = v is ChoiceVal c ? Cost(c.Cond.Code) + Cost(c.Then) + Cost(c.Else) : Cost(((CodeVal)v).Code);
        return _costs[id] = Math.Min(cost + 1, 1_000_000_000);
    }

    private long Cost(Code code) =>
        CSharpScan.FreeNames(code.Text).Sum(n => code.Env.TryGetValue(n.Text, out var v) ? Cost(v) : 0);

    private string ReadCode(CodeVal code)
    {
        if (!code.Late) return $"({In(code.Code, () => EmitExpr(code.Code.Text))})";
        string? late = _late;
        _late = code.Name;
        try { return $"({In(code.Code, () => EmitExpr(code.Code.Text))})"; }
        catch (UnsupportedCodeException u) when (!u.AtLine)
        {
            string what = code.Name == BodyFlow.TitleName ? "The value of this Page.title()" : $"`{code.Name}`";
            throw new UnsupportedCodeException($"{what} is computed after a return that depends on state, so the browser has to compute it when it switches to what follows, and it can't: {u.Message} Compute it before the first `if` that returns", code.Name) { Line = code.Line, AtLine = true };
        }
        finally { _late = late; }
    }

    private string? ReadServer(ServerVal v)
    {
        if (CSharpEmitter.IsRequestType(v.Type)) return null;
        if (v.Literal == "null" && BodyFlow.IsNode(v.Type)) return "null";
        if (BodyFlow.IsNode(v.Type) || (v.Param && v.Name == "children"))
            throw new UnsupportedCodeException(
                $"`{v.Name}` is markup the server rendered, and here the browser renders again what shows it (it depends on state). Keep {{{v.Name}}} in markup that stays, and hide it with an attribute: <div hidden={{...}}>{{{v.Name}}}</div>", v.Name);
        if (v.Name == BodyFlow.TitleName && v.Literal is not null) return Expr(v.Literal);
        if (!_keys.TryGetValue(v.Id, out string? key))
        {
            key = v.Name;
            for (int n = 2; !_keyNames.Add(key); n++) key = $"{v.Name}${n}";
            _keys[v.Id] = key;
        }
        string value;
        if (v.Param && !_flow!.ChangedParams.Contains(v.Name)) value = v.Name;
        else if (_scope.Exit is { } e && ReferenceEquals(e.Code.Env.GetValueOrDefault(v.Name), v)) value = v.Read;
        else
        {
            if (_snapped.Add((_anchor.Id, key)))
            {
                if (_snapped.Count == 1) _flow!.Head.Code += "var __lynSnap = new Dictionary<string, object?>(StringComparer.Ordinal); ";
                _anchor.Code += $"__lynSnap[{LynJson.Quote(key)}] = {v.Read}; ";
            }
            value = $"__lynSnap.GetValueOrDefault({LynJson.Quote(key)})";
        }
        _scope.Add(key, value, false, Truths, GuardNow());
        return "p." + key;
    }

    /// <summary>Code can only give a new value to state and to what the server sent: not to a value computed from state.</summary>
    private void CheckAssignable(string code, bool assigned = false)
    {
        if (_env is null) return;
        var t = CSharpScan.Tokens(code);
        bool counts = t.Count == 2 && (t[0].Is("++") || t[0].Is("--") || t[1].Is("++") || t[1].Is("--"));
        if (t.Count == 0 || (t.Count > 1 && !counts)) return;
        var name = t.FirstOrDefault(x => x.Kind == CSharpScan.Kind.Ident)?.Text;
        if (name is null || _locals.Contains(name) || !_env.TryGetValue(name, out var v) || v is not (CodeVal or ChoiceVal or LostVal)) return;
        if (counts || assigned) throw new UnsupportedCodeException($"`{name}` is computed from state, so assigning it here does nothing: change the state it is computed from", name);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Statements in a lambda's body: map(items, x => { if (!admin) return <i/>; return <b>{secret}</b>; })

    /// <summary>What the lambda's own variables hold, as code of the component's, where that is known.</summary>
    private ImmutableDictionary<string, string> _inits = ImmutableDictionary<string, string>.Empty;
    /// <summary>Variables whose value is written after the code that reads them: under which guards that is.</summary>
    private Dictionary<string, List<int>> _deferred = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _types = new(StringComparer.Ordinal);
    private Func<int>? _goesOn;

    private bool Follows => _flow is not null && _env is not null && !_handlerText;

    /// <summary>code with the lambda's variables replaced by what they hold.</summary>
    private string Put(string code) => _inits.IsEmpty ? code
        : CSharpScan.Replace(code, name => _locals.Contains(name) && _inits.TryGetValue(name, out string? init) ? $"({init})" : null);

    /// <summary>In what Keep() gives: a variable of the lambda whose value the server doesn't know.</summary>
    private const string Unknown = "__lynUnknown";

    /// <summary>code as it is now, whatever its variables get later.</summary>
    private string Keep(string code) => CSharpScan.OneLine(CSharpScan.Replace(code, name =>
        !_locals.Contains(name) ? null : _inits.TryGetValue(name, out string? init) ? $"({init})" : _fixed.Contains(name) ? null : Unknown));
    /// <summary>The parameters of lambdas that nothing in them changes.</summary>
    private readonly HashSet<string> _fixed = new(StringComparer.Ordinal);

    private void Forget(string code)
    {
        if (!_inits.IsEmpty) _inits = _inits.RemoveRange(CSharpScan.Changes(code).Select(c => c.Name));
    }

    private static string? Known(string code, string type) =>
        code.Length > 2000 || code.StartsWith('{') || FindLambdaArrow(code) >= 0 || CSharpScan.Declared(code).Count > 0 || CSharpScan.Changes(code).Count > 0 || HasJsx(code) ? null
            : type is "" or "var" or "bool" ? code : $"({type})({code})";

    private static bool HasJsx(string code)
    {
        var nodes = new List<int>();
        CSharpScan.FreeNames(code, nodes);
        return nodes.Count > 0;
    }

    /// <summary>A statement that says something about the ones after it; null for one that doesn't. rest: they are written too.</summary>
    private string? Followed(List<string> stmts, int at, bool returnLast, out bool rest)
    {
        rest = false;
        bool last = at == stmts.Count - 1;
        string st = stmts[at].Trim();
        string code = st.EndsWith(';') ? st[..^1].Trim() : st;
        if (LeadingWord(code) is "if" or "switch")
        {
            string js = Stmt(code, returnLast && last);
            if (_goesOn is not { } goesOn || last) return js;
            rest = true;
            return $"{js} {Guarded(goesOn, () => Statements(stmts, at + 1, returnLast))}";
        }
        if (TryParseDecl(code, out var decls, out string type))
        {
            if (!last && decls is [{ Init: string init }] && CanDefer(decls[0].Name, init, stmts.Skip(at + 1)))
            {
                rest = true;
                return Deferred(decls[0].Name, type, init, () => Statements(stmts, at + 1, returnLast));
            }
            string js = Stmt(code, returnLast && last);
            foreach (var d in decls) Holds(d.Name, type, d.Init);
            return js;
        }
        if (LeadingWord(code) is "" or "return" || code[0] == '{') return null;
        var assign = AssignedRe.Match(code);
        if (assign.Success && _locals.Contains(assign.Groups[1].Value))
        {
            string name = assign.Groups[1].Value, op = assign.Groups[2].Value;
            string js = Stmt(code, returnLast && last);
            string value = Keep(op.Length == 1 ? assign.Groups[3].Value : $"{name} {op[..^1]} ({assign.Groups[3].Value})");
            _inits = Known(value, _types.GetValueOrDefault(name, "")) is string known ? _inits.SetItem(name, known) : _inits.Remove(name);
            return js;
        }
        // A loop, a try, a call: what it changes is not known any more, in it and after it
        if (LeadingWord(code) == "do") return null;
        Forget(code);
        string other = Stmt(code, returnLast && last);
        Forget(code);
        return other;
    }

    private static readonly System.Text.RegularExpressions.Regex AssignedRe = new(
        @"\A@?([A-Za-z_][A-Za-z0-9_]*)\s*(\?\?=|[-+*/%&|^]=|=(?![=>]))\s*(.*)\z", System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.Compiled);

    private void Holds(string name, string type, string? init)
    {
        name = name.TrimStart('@');
        _types[name] = type;
        // (read only once it has a value: until then, as good as any)
        init ??= type.TrimEnd('?') switch { "bool" => "false", "string" => "null", "int" or "long" or "double" or "decimal" => "0", _ => null };
        _inits = init is not null && Known(Keep(init), type) is string known ? _inits.SetItem(name, known) : _inits.Remove(name);
    }

    /// <summary>Whether a variable's value can be computed where it is read: neither it nor what it is made of changes.</summary>
    private bool CanDefer(string name, string init, IEnumerable<string> after)
    {
        if (FindLambdaArrow(init) == 0 || CSharpScan.Changes(init).Count > 0 || CSharpScan.Declared(init).Count > 0) return false;
        var nodes = new List<int>();
        var names = CSharpScan.FreeNames(init, nodes).Select(n => n.Text).ToHashSet(StringComparer.Ordinal);
        if (nodes.Count == 0 && !names.Any(n => _locals.Contains(n) ? _deferred.ContainsKey(n) : _env!.TryGetValue(n, out var v) && v is not StateVal)) return false;
        var changed = CSharpScan.Changes(string.Join("\n", after)).Select(c => c.Name).ToList();
        return !changed.Any(c => c == name.TrimStart('@') || (nodes.Count > 0 ? _locals.Contains(c) : names.Contains(c)));
    }

    /// <summary>A variable whose value is only sent where the code after it reads it.</summary>
    private string Deferred(string name, string type, string init, Func<string> after)
    {
        var before = SaveScope();
        var inits = _inits;
        string js = DeclareLocal(name);
        name = name.TrimStart('@');
        Holds(name, type, init);
        string mark = $"\u0005{js}\u0005";
        _localRename[name] = mark;
        var reads = _deferred[name] = new List<int>();
        string rest = after();
        _deferred.Remove(name);
        _localRename.Remove(name);
        if (js != name) _localRename[name] = js;

        var (scope, initsAfter) = (SaveScope(), _inits);
        RestoreScope(before);
        _inits = inits;
        int now = GuardNow(), read = Truths.Or(reads);
        bool always = reads.Count == 0 || read == now;
        if (!always) _guards.Add(new ServerGuard { Made = read });
        string value;
        try { value = Expr(init); }
        finally { if (!always) _guards.RemoveAt(_guards.Count - 1); }
        RestoreScope(scope);
        _inits = initsAfter;
        if (always) return $"let {js} = {value}; {rest.Replace(mark, js)}";
        return $"const {js} = () => ({value}); {rest.Replace(mark, js + "()")}";
    }

    /// <summary>The branches of an if or a switch in a lambda.</summary>
    private sealed class Chain
    {
        private readonly CSharpToJs _js;
        private readonly ImmutableDictionary<string, string> _before;
        private readonly List<string> _not = new();
        private readonly List<(Func<int> When, string Cond, bool Leaves, ImmutableDictionary<string, string> Inits)> _branches = new();
        private bool _else;

        public Chain(CSharpToJs js) => (_js, _before) = (js, js._inits);

        public string Test(string cond) =>
            _js.Guarded(When(_not.ToList(), "true"), () => CSharpScan.Declared(cond).Count > 0 ? _js.Truthy(cond) : _js.CondJs(cond));

        private Func<int> When(List<string> not, string cond) => () => _js.Truths.And(_js.All(not, false), _js.Truth(cond));

        /// <param name="cond">null for else</param>
        public string Branch(string? cond, string body, Func<string> write)
        {
            _js._inits = _before;
            string c = cond is null ? "true" : _js.Keep(cond);
            string js = Write(When(_not.ToList(), c), c, body, write);
            if (cond is null) _else = true;
            _not.Add(c);
            return js;
        }

        public string Section(string cond, string body, Func<string> write)
        {
            _js._inits = _before;
            string c = _js.Keep(cond);
            return Write(When(new(), c), c, body, write);
        }

        /// <summary>A switch without a default may match nothing.</summary>
        public void None(string any)
        {
            _js._inits = _before;
            string c = any.Length == 0 ? "true" : $"!({_js.Keep(any)})";
            _branches.Add((When(new(), c), c, false, _before));
        }

        private string Write(Func<int> when, string cond, string body, Func<string> write)
        {
            string js = _js.Guarded(when, write);
            _branches.Add((when, cond, Leaves(body), _js._inits));
            return js;
        }

        /// <summary>What is so after an if: which branches go on, and what the variables hold.</summary>
        public void End()
        {
            if (!_else) _branches.Add((When(_not.ToList(), "true"), "true", false, _before));
            Merge();
        }

        private void Merge()
        {
            var after = _before;
            foreach (string name in _before.Keys)
            {
                string? value = null;
                bool known = true;
                foreach (var b in Enumerable.Reverse(_branches))
                {
                    if (b.Leaves) continue;
                    if (!b.Inits.TryGetValue(name, out string? v)) { known = false; break; }
                    if (value is null || value == v) value = v;
                    else if (CSharpScan.Declared(b.Cond).Count > 0) { known = false; break; }
                    else value = $"({b.Cond}) ? ({v}) : ({value})";
                }
                if (!known || value is null || value.Length > 2000) after = after.Remove(name);
                else after = after.SetItem(name, value);
            }
            GoesOn(after);
        }

        /// <summary>What is so after a switch.</summary>
        /// <param name="whole">Each section runs to its end: no break but its last statement</param>
        public void End(string code, bool whole)
        {
            if (whole)
            {
                Merge();
                return;
            }
            _js._inits = _before;
            _js.Forget(code);
            GoesOn(_js._inits);
        }

        private void GoesOn(ImmutableDictionary<string, string> after)
        {
            _js._inits = after;
            var on = _branches.Where(b => !b.Leaves).Select(b => b.When).ToList();
            _js._goesOn = on.Count == _branches.Count ? null : () => _js.Truths.Or(on.Select(w => w()));
        }

        /// <summary>Whether body never goes on to what follows the if or switch it is in.</summary>
        private static bool Leaves(string body)
        {
            body = body.Trim();
            while (body.StartsWith('{') && Analyzer.FindMatchingBrace(body, 0) == body.Length - 1) body = body[1..^1].Trim();
            var stmts = Analyzer.SplitTopStatements(body);
            if (stmts.Count == 0 || CSharpScan.Tokens(body).Any(t => t.IsWord("break"))) return false;
            string last = stmts[^1].Trim();
            if (LeadingWord(last) is "return" or "throw" or "continue") return true;
            if (LeadingWord(last) != "if") return false;
            for (int pos = 0; ;)
            {
                int open = Analyzer.SkipWsAndComments(last, Analyzer.SkipWsAndComments(last, pos) + 2);
                if (open >= last.Length || last[open] != '(') return false;
                Analyzer.ReadParens(last, open, out int end);
                var (then, next) = ReadBody(last, end);
                if (!Leaves(then)) return false;
                pos = Analyzer.SkipWsAndComments(last, next);
                if (pos >= last.Length || LeadingWord(last[pos..]) != "else") return false;
                pos = Analyzer.SkipWsAndComments(last, pos + 4);
                if (LeadingWord(last[pos..]) != "if") return Leaves(ReadBody(last, pos).Body);
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // Returns

    /// <summary>What a region returns: leaf gives the value of one return.</summary>
    internal string Tree(Ret r, Func<BodyFlow.Exit, string> leaf) => r switch
    {
        RetLeaf l => leaf(l.Exit),
        RetIf i => Choose(i.Cond, () => Tree(i.Then, leaf), () => Tree(i.Else, leaf)),
        RetSeq s => $"({WentOn(s.First)} ? {Guarded(() => CanGoOn(s.First), () => Tree(s.Then, leaf))} : {Tree(s.First, leaf)})",
        RetRegion g => Tree(g.Tree, leaf),
        _ => "null"
    };

    internal string Leaf(BodyFlow.Exit e) => In(e.Code, () => EmitExpr(e.Code.Text));

    internal string TitleOf(BodyFlow.Exit e) => In(e.Code, () => Read(e.Title) ?? "null");

    /// <summary>Whether the statements r stands for went on to the next ones.</summary>
    private string WentOn(Ret r)
    {
        switch (r)
        {
            case RetNext: return "true";
            case RetRegion g: return WentOn(g.Tree);
            case RetSeq s: return $"({WentOn(s.First)} && {Guarded(() => CanGoOn(s.First), () => WentOn(s.Then))})";
            case RetIf { Then: RetNext, Else: RetLeaf or RetThrow } i: return CondJs(i.Cond);
            case RetIf { Then: RetLeaf or RetThrow, Else: RetNext } i: return $"!{CondJs(i.Cond)}";
            case RetIf i: return Choose(i.Cond, () => WentOn(i.Then), () => WentOn(i.Else));
            default: return "false";
        }
    }

    private int CanGoOn(Ret r) => r switch
    {
        RetNext => Truths.True,
        RetRegion g => CanGoOn(g.Tree),
        RetSeq s => Truths.And(CanGoOn(s.First), CanGoOn(s.Then)),
        RetIf i => Either(Truth(i.Cond), () => CanGoOn(i.Then), () => CanGoOn(i.Else)),
        _ => Truths.False
    };

    /// <summary>write's value while every step of path is so, null otherwise.</summary>
    internal string Along(List<Step> path, int from, Func<string> write)
    {
        if (from == path.Count) return write();
        var s = path[from];
        string cond = s.Cond is not null ? CondJs(s.Cond) : WentOn(s.WentOn!);
        string rest = Guarded(() => Holds(s), () => Along(path, from + 1, write), s.Cond?.Recorded is not null);
        return s.Want ? $"({cond} ? {rest} : null)" : $"({cond} ? null : {rest})";
    }

    /// <summary>The code of a binding in a return the server chose: what it reads is sent when the server rendered its place.</summary>
    internal T Bound<T>(Code code, BodyFlow.Exit exit, string mark, Func<T> write) => At(code, exit.Scope, () =>
    {
        _guards.Add(new ServerGuard { Anchor = code.Anchor, Made = Truths.Server($"__lynSeen.Contains({LynJson.Quote(mark)})", $"!__lynSeen.Contains({LynJson.Quote(mark)})") });
        return write();
    });
}
