using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Lyn.Compiler;

/// <summary>
/// Analyzes parsed .lyncs files into components, server functions, endpoints, admin functions,
/// reactive state, context, live(), call(), derived values, Page bindings, and attributes.
/// </summary>
public sealed class Analyzer
{
    public sealed record RouteAnn(string Path, List<string> Methods);
    public sealed record AuthAnn(string? Ability);
    public sealed record RateLimitAnn(int Max, int PerSeconds);
    public sealed record ServiceAnn(string Name);
    public sealed record MiddlewareAnn(string TypeName);

    public sealed class PermissionAnn
    {
        public string Key { get; }
        public string Label { get; }
        public string Group { get; }
        public string Description { get; }
        public string Fallback { get; }
        public bool Enforce { get; }

        public PermissionAnn(string key, string label, string group, string description, string fallback, bool enforce)
        {
            string clean = (key ?? "").Trim();
            if (clean.Length == 0) throw new ArgumentException("[Permission] key cannot be empty");
            Key = clean;
            Label = (label ?? "").Trim();
            Group = (group ?? "").Trim();
            Description = (description ?? "").Trim();
            Fallback = fallback ?? "";
            Enforce = enforce;
        }
    }

    public sealed record Param(string Type, string Name, string? DefaultExpr);
    public sealed record StateVar(string Name, string InitCode);
    public sealed record ContextVar(string Name, string KeyCode, string DefaultCode);
    public sealed record LiveVar(string Name, string? ChannelCode, string InitCode);
    public sealed record CallSpec(string VarName, string TargetCode, Dictionary<string, string> Options, bool IsCallback);
    public sealed record DerivedVar(string Name, string ExprCode);
    public sealed record PageBinding(string Kind, string ExprCode);

    public sealed class CompDef
    {
        public string Name { get; }
        public List<Param> Params { get; }
        public string Body { get; }
        public List<string> Stmts { get; }
        public List<int> StmtLines { get; set; } = new();
        public int Line { get; }
        public RouteAnn? Route { get; }
        public AuthAnn? Auth { get; }
        public RateLimitAnn? RateLimit { get; }
        public List<PermissionAnn> Permissions { get; }
        public List<MiddlewareAnn> Middlewares { get; }
        public List<StateVar> StateVars { get; } = new();
        public List<ContextVar> ContextVars { get; } = new();
        public List<LiveVar> LiveVars { get; } = new();
        public List<CallSpec> CallSpecs { get; } = new();
        public List<DerivedVar> DerivedVars { get; } = new();
        public List<string> ServerLocals { get; } = new();
        public List<PageBinding> PageBindings { get; } = new();
        public bool UsesPagePath { get; set; }
        public bool UsesNav { get; set; }
        public bool IsInteractive { get; set; }
        public bool UsesServer { get; set; }

        public CompDef(
            string name, List<Param> parameters, string body, List<string> stmts, int line,
            RouteAnn? route, AuthAnn? auth, RateLimitAnn? rateLimit,
            List<PermissionAnn> permissions, List<MiddlewareAnn> middlewares)
        {
            Name = name;
            Params = parameters;
            Body = body;
            Stmts = stmts;
            Line = line;
            Route = route;
            Auth = auth;
            RateLimit = rateLimit;
            Permissions = new List<PermissionAnn>(permissions);
            Middlewares = new List<MiddlewareAnn>(middlewares);
        }
    }

    public sealed class FnDef
    {
        public string ReturnType { get; }
        public string Name { get; }
        public List<Param> Params { get; }
        public string Body { get; }
        public int Line { get; }
        public int BodyLine { get; set; }
        public RouteAnn? Route { get; }
        public AuthAnn? Auth { get; }
        public RateLimitAnn? RateLimit { get; }
        public ServiceAnn? Service { get; }
        public List<PermissionAnn> Permissions { get; }
        public List<MiddlewareAnn> Middlewares { get; }
        public AdminMeta? Admin { get; }
        public string DocSummary { get; }
        public bool CalledFromHandlers { get; set; }
        public bool IsPrivate { get; set; }
        public bool IsAsync { get; set; }

        public FnDef(
            string returnType, string name, List<Param> parameters, string body, int line,
            RouteAnn? route, AuthAnn? auth, RateLimitAnn? rateLimit, ServiceAnn? service,
            List<PermissionAnn> permissions, List<MiddlewareAnn> middlewares,
            AdminMeta? admin, string docSummary)
        {
            ReturnType = returnType;
            Name = name;
            Params = parameters;
            Body = body;
            Line = line;
            Route = route;
            Auth = auth;
            RateLimit = rateLimit;
            Service = service;
            Permissions = new List<PermissionAnn>(permissions);
            Middlewares = new List<MiddlewareAnn>(middlewares);
            Admin = admin;
            DocSummary = docSummary ?? "";
        }
    }

    public sealed record Analysis(
        string File,
        string RawSource,
        string CSharpSource,
        List<JsxNode> JsxNodes,
        List<string> Usings,
        List<string> Fields,
        List<CompDef> Components,
        List<FnDef> Functions);

    private static readonly Regex MethodHeadRe = new(
        @"\A(?:(?:public|private|protected|internal)\s+)?(?:static\s+)?(?:(async)\s+)?([A-Za-z_][A-Za-z0-9_.<>?,\[\]\s]*?)\s+([A-Za-z_][A-Za-z0-9_]*)\s*\(",
        RegexOptions.Compiled);
    private static readonly Regex PrivateHeadRe = new(@"\A(?:private|protected|internal)\b", RegexOptions.Compiled);
    private static readonly Regex JsxRefRe = new(@"__lyn_jsx__\((\d+)\)", RegexOptions.Compiled);
    private static readonly Regex CallRe = new(@"\b([a-z_][A-Za-z0-9_]*)\s*\(", RegexOptions.Compiled);
    private static readonly Regex IdentRe = new(@"\b([A-Za-z_][A-Za-z0-9_]*)\b", RegexOptions.Compiled);
    private static readonly Regex VarDeclRe = new(
        @"\A(?:var|[A-Za-z_][A-Za-z0-9_.<>?,\[\]\s]*?)\s+([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.+)\z",
        RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex PageCallRe = new(
        @"\APage\.(title|Title|head|Head|redirect|Redirect)\s*\((.*)\)\z",
        RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex EventAttrRe = new(@"\Aon[A-Z].*\z", RegexOptions.Compiled);

    private readonly string _raw;
    private readonly string _file;

    public Analyzer(string? source, string? file = "<eval>")
    {
        _raw = source ?? "";
        _file = string.IsNullOrEmpty(file) ? "<eval>" : file;
    }

    public Analysis Analyze()
    {
        var parsed = new JsxParser(_raw, _file).Parse();
        string src = parsed.CSharpSource;
        var jsx = parsed.Nodes;

        var usings = new List<string>();
        var fields = new List<string>();
        var components = new List<CompDef>();
        var functions = new List<FnDef>();

        RouteAnn? pendingRoute = null;
        AuthAnn? pendingAuth = null;
        RateLimitAnn? pendingRate = null;
        ServiceAnn? pendingService = null;
        AdminMeta? pendingAdmin = null;
        var pendingAdminFields = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        var pendingPerms = new List<PermissionAnn>();
        var pendingMws = new List<MiddlewareAnn>();
        string pendingDoc = "";

        int pos = 0;
        int len = src.Length;
        while (pos < len)
        {
            int beforeSkip = pos;
            pos = SkipWsAndComments(src, pos);
            string docFound = ExtractLastDocSummary(src, beforeSkip, pos);
            if (docFound.Length > 0) pendingDoc = docFound;
            if (pos >= len) break;

            int line = LineAt(src, pos);
            string rest = src[pos..];

            if (rest.StartsWith("using ", StringComparison.Ordinal) || rest.StartsWith("using\t", StringComparison.Ordinal))
            {
                string stmt = ReadStatement(src, pos, out int end).Trim();
                usings.Add(stmt);
                pendingDoc = "";
                pos = end;
                continue;
            }

            // C# Attribute block `[Route(...)]` or `[Admin(...), Auth("admin")]`
            if (src[pos] == '[')
            {
                int closeBracket = FindMatchingBracket(src, pos);
                if (closeBracket > pos)
                {
                    string attrInner = src.Substring(pos + 1, closeBracket - pos - 1).Trim();
                    bool consumed = false;
                    string? unknown = null;
                    foreach (string singleAttr in SplitArgs(attrInner))
                    {
                        string t = singleAttr.Trim();
                        if (t.Length == 0) continue;
                        int pIdx = t.IndexOf('(');
                        string aName = (pIdx >= 0 ? t[..pIdx] : t).Trim();
                        if (aName.EndsWith("Attribute", StringComparison.Ordinal))
                            aName = aName[..^9];
                        string argsInner = "";
                        if (pIdx >= 0)
                        {
                            argsInner = ReadParens(t, pIdx, out _);
                        }
                        try
                        {
                            switch (aName)
                            {
                                case "Route":
                                    pendingRoute = ParseRouteAnn(argsInner);
                                    consumed = true;
                                    break;
                                case "Auth":
                                    pendingAuth = ParseAuthAnn(argsInner);
                                    consumed = true;
                                    break;
                                case "RateLimit":
                                    pendingRate = ParseRateAnn(argsInner);
                                    consumed = true;
                                    break;
                                case "Service":
                                    pendingService = new ServiceAnn(Unquote(argsInner));
                                    consumed = true;
                                    break;
                                case "Permission":
                                    pendingPerms.Add(ParsePermissionAnn(argsInner));
                                    consumed = true;
                                    break;
                                case "Admin":
                                    pendingAdmin = ParseAdminAnn(argsInner, pendingAdminFields);
                                    consumed = true;
                                    break;
                                case "AdminField":
                                    ParseAdminFieldSpec(argsInner, pendingAdminFields);
                                    if (pendingAdmin is not null)
                                    {
                                        foreach (var kv in pendingAdminFields)
                                            pendingAdmin.Fields[kv.Key] = kv.Value;
                                    }
                                    consumed = true;
                                    break;
                                case "Middleware":
                                    pendingMws.Add(ParseMiddlewareAnn(argsInner));
                                    consumed = true;
                                    break;
                                default:
                                    unknown ??= aName;
                                    break;
                            }
                        }
                        catch (ArgumentException ae)
                        {
                            throw new LynErrors.CompileError(ae.Message, _file, line, 1);
                        }
                    }
                    if (consumed)
                    {
                        // Dropping it would leave the target public when it is a misspelled guard
                        if (unknown is not null)
                            throw new LynErrors.CompileError($"Unknown attribute [{unknown}] next to a Lyn attribute (Route, Auth, Permission, RateLimit, Middleware, Service, Admin, AdminField)", _file, line, 1);
                        pos = closeBracket + 1;
                        continue;
                    }
                }
            }

            var m = MethodHeadRe.Match(rest);
            if (m.Success)
            {
                bool isAsync = !string.IsNullOrEmpty(m.Groups[1].Value);
                string retType = m.Groups[2].Value.Trim();
                string name = m.Groups[3].Value.Trim();
                int pOpen = pos + m.Length - 1;
                string rawParams = ReadParens(src, pOpen, out int pEnd);
                int cur = SkipWsAndComments(src, pEnd);
                bool isExprBody = cur + 1 < len && src[cur] == '=' && src[cur + 1] == '>';
                if ((cur < len && src[cur] == '{') || isExprBody)
                {
                    string body;
                    int nextAfterMethod;
                    int bodyLine = LineAt(src, cur);
                    if (isExprBody)
                    {
                        string exprStmt = ReadStatement(src, cur + 2, out nextAfterMethod, stopAtBrace: false).Trim();
                        string cleanExpr = exprStmt.EndsWith(';') ? exprStmt[..^1].Trim() : exprStmt;
                        body = retType == "void" ? cleanExpr + ";" : "return " + cleanExpr + ";";
                    }
                    else
                    {
                        int bEnd = FindMatchingBrace(src, cur);
                        if (bEnd < 0)
                            throw new LynErrors.CompileError($"Unclosed method block for {name}", _file, line, 1);
                        body = src.Substring(cur + 1, bEnd - cur - 1);
                        nextAfterMethod = bEnd + 1;
                    }
                    var parameters = ParseParams(rawParams);

                    if (pendingAdmin is not null && pendingAdminFields.Count > 0)
                    {
                        foreach (var kv in pendingAdminFields)
                            pendingAdmin.Fields[kv.Key] = kv.Value;
                    }

                    if (char.IsUpper(name[0]))
                    {
                        var cd = AnalyzeComponent(name, parameters, body, line, pendingRoute, pendingAuth, pendingRate, pendingPerms, pendingMws, jsx);
                        cd.StmtLines = StatementLines(body, bodyLine);
                        components.Add(cd);
                    }
                    else
                    {
                        var fd = new FnDef(retType, name, parameters, body, line, pendingRoute, pendingAuth, pendingRate,
                            pendingService, pendingPerms, pendingMws, pendingAdmin, pendingDoc)
                        {
                            BodyLine = bodyLine,
                            IsPrivate = PrivateHeadRe.IsMatch(rest),
                            IsAsync = isAsync
                        };
                        functions.Add(fd);
                    }

                    pendingRoute = null;
                    pendingAuth = null;
                    pendingRate = null;
                    pendingService = null;
                    pendingAdmin = null;
                    pendingAdminFields = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
                    pendingPerms = new List<PermissionAnn>();
                    pendingMws = new List<MiddlewareAnn>();
                    pendingDoc = "";
                    pos = nextAfterMethod;
                    continue;
                }
            }

            CheckGuardsHaveTarget(pendingAuth, pendingRate, pendingPerms, pendingMws, line);
            pendingRoute = null;
            pendingAuth = null;
            pendingRate = null;
            pendingService = null;
            pendingAdmin = null;
            pendingAdminFields = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
            pendingPerms = new List<PermissionAnn>();
            pendingMws = new List<MiddlewareAnn>();
            pendingDoc = "";

            string fieldStmt = ReadStatement(src, pos, out int fEnd).Trim();
            if (fieldStmt.Length > 0) fields.Add(fieldStmt);
            pos = fEnd > pos ? fEnd : pos + 1;
        }

        CheckGuardsHaveTarget(pendingAuth, pendingRate, pendingPerms, pendingMws, LineAt(src, len));

        var fnByName = new Dictionary<string, FnDef>(StringComparer.Ordinal);
        foreach (var fn in functions) fnByName[fn.Name] = fn;
        foreach (var comp in components) MarkServerCalls(comp, fnByName, jsx);

        return new Analysis(_file, _raw, src, jsx, usings, fields, components, functions);
    }

    private void CheckGuardsHaveTarget(AuthAnn? auth, RateLimitAnn? rate, List<PermissionAnn> perms, List<MiddlewareAnn> mws, int line)
    {
        string? guard = auth is not null ? "Auth" : rate is not null ? "RateLimit" : perms.Count > 0 ? "Permission" : mws.Count > 0 ? "Middleware" : null;
        if (guard is not null)
            throw new LynErrors.CompileError($"[{guard}] guards nothing here: put it directly above a function or component (other attributes may follow only if they are Lyn's)", _file, line, 1);
    }

    private CompDef AnalyzeComponent(
        string name, List<Param> parameters, string body, int line,
        RouteAnn? route, AuthAnn? auth, RateLimitAnn? rate,
        List<PermissionAnn> perms, List<MiddlewareAnn> mws, List<JsxNode> jsx)
    {
        var stmts = SplitTopStatements(body);
        var cd = new CompDef(name, parameters, body, stmts, line, route, auth, rate, perms, mws);
        var reactive = new HashSet<string>(StringComparer.Ordinal);

        foreach (string rawStmt in stmts)
        {
            string s = rawStmt.Trim();
            if (s.EndsWith(';')) s = s[..^1].Trim();
            if (s.Length == 0 || s.StartsWith("return ", StringComparison.Ordinal) || s.StartsWith("return(", StringComparison.Ordinal))
                continue;

            var pm = PageCallRe.Match(s);
            if (pm.Success)
            {
                string kind = pm.Groups[1].Value.ToLowerInvariant();
                string expr = pm.Groups[2].Value.Trim();
                if (ReadsAny(expr, reactive) || expr.Contains("Page.path", StringComparison.Ordinal) || expr.Contains("Page.Path", StringComparison.Ordinal))
                {
                    cd.PageBindings.Add(new PageBinding(kind, expr));
                }
                continue;
            }

            var vm = VarDeclRe.Match(s);
            if (!vm.Success) continue;
            string vName = vm.Groups[1].Value;
            string rhs = vm.Groups[2].Value.Trim();

            if (IsCallNamed(rhs, "state"))
            {
                string inner = ExtractCallArgs(rhs);
                cd.StateVars.Add(new StateVar(vName, inner.Length == 0 ? "null" : inner));
                reactive.Add(vName);
            }
            else if (IsCallNamed(rhs, "context"))
            {
                var args = SplitArgs(ExtractCallArgs(rhs));
                if (args.Count == 0)
                    throw new LynErrors.CompileError("context() requires a key", _file, line, 1);
                cd.ContextVars.Add(new ContextVar(vName, args[0], args.Count > 1 ? args[1] : "null"));
                reactive.Add(vName);
            }
            else if (IsCallNamed(rhs, "live"))
            {
                var args = SplitArgs(ExtractCallArgs(rhs));
                if (args.Count == 0)
                    throw new LynErrors.CompileError("live() requires at least 1 argument", _file, line, 1);
                if (args.Count >= 2) cd.LiveVars.Add(new LiveVar(vName, args[0], args[1]));
                else cd.LiveVars.Add(new LiveVar(vName, null, args[0]));
                reactive.Add(vName);
            }
            else if (IsCallNamed(rhs, "call"))
            {
                var args = SplitArgs(ExtractCallArgs(rhs));
                if (args.Count == 0)
                    throw new LynErrors.CompileError("call() requires a URL or callback", _file, line, 1);
                string target = args[0];
                var opts = new Dictionary<string, string>(StringComparer.Ordinal);
                if (args.Count >= 2)
                {
                    string optArg = args[1].Trim();
                    if (optArg.StartsWith("dict(", StringComparison.Ordinal) || optArg.StartsWith("mapOf(", StringComparison.Ordinal))
                    {
                        var kv = SplitArgs(ExtractCallArgs(optArg));
                        for (int k = 0; k + 1 < kv.Count; k += 2)
                            opts[Unquote(kv[k])] = kv[k + 1];
                    }
                }
                bool isCb = target.Contains("=>", StringComparison.Ordinal);
                cd.CallSpecs.Add(new CallSpec(vName, target, opts, isCb));
                reactive.Add(vName);
            }
            else if (ReadsAny(rhs, reactive)
                || rhs.Contains("Page.path", StringComparison.Ordinal)
                || rhs.Contains("Page.Path", StringComparison.Ordinal)
                || rhs.Contains("isAllowed(", StringComparison.Ordinal)
                || rhs.Contains("is_allowed(", StringComparison.Ordinal)
                || rhs.Contains("Permissions.Allowed(", StringComparison.Ordinal))
            {
                cd.DerivedVars.Add(new DerivedVar(vName, rhs));
                reactive.Add(vName);
            }
            else if (!cd.ServerLocals.Contains(vName))
            {
                cd.ServerLocals.Add(vName);
            }
        }

        // In the body or in its JSX ({Page.path}, class={eq(Page.path, "/a") ? ...}): the island then re-renders on navigation
        static bool ReadsPath(string code) => code.Contains("Page.path", StringComparison.Ordinal) || code.Contains("Page.Path", StringComparison.Ordinal);
        cd.UsesPagePath = ReadsPath(body) || BodyMentions(body, jsx, ReadsPath);
        cd.UsesNav = cd.UsesPagePath || body.Contains("navigate(", StringComparison.Ordinal)
            || BodyMentions(body, jsx, c => c.Contains("navigate(", StringComparison.Ordinal));
        bool hasEvents = BodyHasEvents(body, jsx);
        cd.IsInteractive = cd.StateVars.Count > 0 || cd.ContextVars.Count > 0 || cd.LiveVars.Count > 0
            || cd.CallSpecs.Count > 0 || cd.PageBindings.Count > 0 || hasEvents || cd.UsesPagePath;
        return cd;
    }

    private static bool IsCallNamed(string rhs, string fn)
    {
        if (!rhs.StartsWith(fn, StringComparison.Ordinal) || !rhs.EndsWith(')')) return false;
        int i = fn.Length;
        while (i < rhs.Length && char.IsWhiteSpace(rhs[i])) i++;
        if (i >= rhs.Length || rhs[i] != '(') return false;
        ReadParens(rhs, i, out int end);
        return end == rhs.Length;
    }

    /// <summary>Whether the code of a JSX node in code ({expressions}, attribute values) passes test.</summary>
    private static bool BodyMentions(string code, List<JsxNode> jsx, Func<string, bool> test)
    {
        foreach (Match m in JsxRefRe.Matches(code))
            if (JsxMentions(jsx[int.Parse(m.Groups[1].Value)], jsx, test)) return true;
        return false;
    }

    private static bool JsxMentions(JsxNode node, List<JsxNode> jsx, Func<string, bool> test) => node switch
    {
        JsxElement el => el.Attrs.Any(a => a.Kind == "expr" && (test(a.Value) || BodyMentions(a.Value, jsx, test)))
            || el.Children.Any(c => JsxMentions(c, jsx, test)),
        JsxComponent cp => cp.Attrs.Any(a => a.Kind == "expr" && (test(a.Value) || BodyMentions(a.Value, jsx, test)))
            || cp.Children.Any(c => JsxMentions(c, jsx, test)),
        JsxFragment fr => fr.Children.Any(c => JsxMentions(c, jsx, test)),
        JsxExpr ex => test(ex.Code) || BodyMentions(ex.Code, jsx, test),
        _ => false
    };

    private bool BodyHasEvents(string code, List<JsxNode> jsx)
    {
        foreach (Match m in JsxRefRe.Matches(code))
        {
            if (JsxHasEvents(jsx[int.Parse(m.Groups[1].Value)], jsx)) return true;
        }
        return false;
    }

    private bool JsxHasEvents(JsxNode node, List<JsxNode> jsx) => node switch
    {
        JsxElement el => el.Attrs.Any(a => EventAttrRe.IsMatch(a.Name)) || el.Children.Any(c => JsxHasEvents(c, jsx)),
        JsxComponent cp => cp.Attrs.Any(a => EventAttrRe.IsMatch(a.Name)) || cp.Children.Any(c => JsxHasEvents(c, jsx)),
        JsxFragment fr => fr.Children.Any(c => JsxHasEvents(c, jsx)),
        JsxExpr ex => BodyHasEvents(ex.Code, jsx),
        _ => false
    };

    private void MarkServerCalls(CompDef comp, Dictionary<string, FnDef> fnByName, List<JsxNode> jsx)
    {
        foreach (var lv in comp.LiveVars) ScanServerCalls(lv.InitCode, comp, fnByName);
        foreach (var cs in comp.CallSpecs) if (cs.IsCallback) ScanServerCalls(cs.TargetCode, comp, fnByName);
        foreach (Match m in JsxRefRe.Matches(comp.Body))
            WalkJsxServerCalls(jsx[int.Parse(m.Groups[1].Value)], comp, fnByName, jsx);
    }

    private void WalkJsxServerCalls(JsxNode node, CompDef comp, Dictionary<string, FnDef> fnByName, List<JsxNode> jsx)
    {
        switch (node)
        {
            case JsxElement el:
                foreach (var a in el.Attrs)
                {
                    CheckUnsafeAttr(el, a, comp);
                    if (EventAttrRe.IsMatch(a.Name) && a.Kind == "expr") ScanServerCalls(a.Value, comp, fnByName);
                }
                foreach (var c in el.Children) WalkJsxServerCalls(c, comp, fnByName, jsx);
                break;
            case JsxComponent cp:
                foreach (var a in cp.Attrs)
                    if (EventAttrRe.IsMatch(a.Name) && a.Kind == "expr") ScanServerCalls(a.Value, comp, fnByName);
                foreach (var c in cp.Children) WalkJsxServerCalls(c, comp, fnByName, jsx);
                break;
            case JsxFragment fr:
                foreach (var c in fr.Children) WalkJsxServerCalls(c, comp, fnByName, jsx);
                break;
            case JsxExpr ex:
                foreach (Match m in JsxRefRe.Matches(ex.Code))
                    WalkJsxServerCalls(jsx[int.Parse(m.Groups[1].Value)], comp, fnByName, jsx);
                break;
        }
    }

    private void CheckUnsafeAttr(JsxElement el, JsxAttr a, CompDef comp)
    {
        if (a.Kind != "expr") return;
        string lower = a.Name.ToLowerInvariant();
        if (lower.StartsWith("on", StringComparison.Ordinal) && !EventAttrRe.IsMatch(a.Name))
        {
            string suggested = a.Name.Length > 2
                ? "on" + char.ToUpperInvariant(a.Name[2]) + a.Name[3..]
                : "onClick";
            throw new LynErrors.CompileError(
                $"<{el.Tag} {a.Name}={{...}}> in <{comp.Name}> would put data into an inline script; use the camelCase event prop ({suggested}={{...}}) for a handler",
                _file, el.Line > 0 ? el.Line : comp.Line, 1);
        }
        if (lower == "srcdoc")
        {
            throw new LynErrors.CompileError(
                $"<{el.Tag} srcdoc={{...}}> in <{comp.Name}> would render data as a same-origin document; use a literal srcdoc=\"...\" or a sandboxed src URL",
                _file, el.Line > 0 ? el.Line : comp.Line, 1);
        }
    }

    private void ScanServerCalls(string code, CompDef comp, Dictionary<string, FnDef> fnByName)
    {
        foreach (Match m in CallRe.Matches(code))
        {
            if (fnByName.TryGetValue(m.Groups[1].Value, out var fn))
            {
                if (fn.IsPrivate)
                {
                    throw new LynErrors.CompileError(
                        $"Server function {fn.Name}() is private and cannot be called from browser code in <{comp.Name}>; make it public (it becomes a /_lyn/rpc endpoint) or call it from a public function",
                        _file, comp.Line, 1);
                }
                fn.CalledFromHandlers = true;
                comp.UsesServer = true;
            }
        }
    }

    private static RouteAnn ParseRouteAnn(string inner)
    {
        var parts = SplitArgs(inner);
        string path = "/";
        var methods = new List<string>();
        foreach (string p in parts)
        {
            string t = NamedArg(p);
            int eq = FindTopLevelChar(t, '=');
            if (eq < 0)
            {
                string u = Unquote(t);
                if (path == "/" && u.StartsWith('/')) path = u;
                else if (u.Length > 0) methods.Add(u.ToUpperInvariant());
            }
            else
            {
                string k = t[..eq].Trim();
                string v = t[(eq + 1)..].Trim();
                if (k.Equals("Path", StringComparison.OrdinalIgnoreCase) || k.Equals("Value", StringComparison.OrdinalIgnoreCase))
                {
                    path = Unquote(v);
                }
                else if (k.Equals("Methods", StringComparison.OrdinalIgnoreCase) || k.Equals("Method", StringComparison.OrdinalIgnoreCase))
                {
                    methods.AddRange(ParseStringArray(v).Select(x => x.ToUpperInvariant()));
                }
                else throw new ArgumentException($"[Route] has no option '{k}' (Path, Methods)");
            }
        }
        if (methods.Count == 0) methods.Add("GET");
        return new RouteAnn(path, methods);
    }

    private static AuthAnn ParseAuthAnn(string inner)
    {
        if (string.IsNullOrWhiteSpace(inner)) return new AuthAnn(null);
        var args = SplitArgs(inner);
        string t = NamedArg(args[0]);
        int eq = FindTopLevelChar(t, '=');
        if (args.Count > 1 || (eq >= 0 && !t[..eq].Trim().Equals("Ability", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("[Auth] takes one ability: [Auth] or [Auth(\"admin\")]. Use [Permission(...)] for more rules");
        string a = Unquote(t[(eq + 1)..]).Trim();
        return new AuthAnn(a.Length == 0 || a == "null" ? null : a);
    }

    // `max: 5` (a C# named argument) reads as `max = 5`
    private static string NamedArg(string arg)
    {
        string t = arg.Trim();
        var m = NamedArgRe.Match(t);
        return m.Success ? m.Groups[1].Value + " = " + t[m.Length..] : t;
    }

    private static readonly Regex NamedArgRe = new(@"\A([A-Za-z_][A-Za-z0-9_]*)\s*:(?!:)\s*", RegexOptions.Compiled);

    private static int RateNumber(string text)
    {
        if (int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > 0) return n;
        throw new ArgumentException($"[RateLimit] needs whole numbers above 0, not '{text.Trim()}': [RateLimit(Max = 30, Per = 60)]");
    }

    private static RateLimitAnn ParseRateAnn(string inner)
    {
        int max = 60, per = 60;
        var args = SplitArgs(inner);
        int posIdx = 0;
        foreach (string p in args)
        {
            string t = NamedArg(p);
            int eq = FindTopLevelChar(t, '=');
            if (eq < 0)
            {
                if (posIdx == 0) max = RateNumber(t);
                else if (posIdx == 1) per = RateNumber(t);
                else throw new ArgumentException("[RateLimit] takes a maximum and a number of seconds");
                posIdx++;
            }
            else
            {
                string k = t[..eq].Trim();
                string v = t[(eq + 1)..].Trim();
                if (k.Equals("Max", StringComparison.OrdinalIgnoreCase)) max = RateNumber(v);
                else if (k.ToLowerInvariant() is "per" or "window" or "windowseconds" or "decayseconds") per = RateNumber(v);
                else throw new ArgumentException($"[RateLimit] has no option '{k}' (Max, Per)");
            }
        }
        return new RateLimitAnn(max, per);
    }

    private static readonly Regex MiddlewareTypeRe = new(@"\A[A-Za-z_][A-Za-z0-9_.:<>, ]*\z", RegexOptions.Compiled);

    private static MiddlewareAnn ParseMiddlewareAnn(string inner)
    {
        string t = inner.Trim();
        if (t.StartsWith("typeof(", StringComparison.Ordinal) && t.EndsWith(')'))
            t = t[7..^1].Trim();
        t = Unquote(t);
        if (!MiddlewareTypeRe.IsMatch(t)) throw new ArgumentException("[Middleware] needs a class: [Middleware(typeof(AuditMiddleware))]");
        return new MiddlewareAnn(t);
    }

    private static PermissionAnn ParsePermissionAnn(string inner)
    {
        string key = "", label = "", group = "", desc = "", fallback = "";
        bool enforce = true;
        foreach (string p in SplitArgs(inner))
        {
            string t = NamedArg(p);
            int eq = FindTopLevelChar(t, '=');
            if (eq < 0)
            {
                if (key.Length > 0) throw new ArgumentException($"[Permission] takes one key; use a second [Permission(...)] for {t}");
                key = Unquote(t);
            }
            else
            {
                string k = t[..eq].Trim();
                string v = t[(eq + 1)..].Trim();
                switch (k.ToLowerInvariant())
                {
                    case "key":
                    case "value": key = Unquote(v); break;
                    case "label": label = Unquote(v); break;
                    case "group":
                    case "category": group = Unquote(v); break;
                    case "description": desc = Unquote(v); break;
                    case "fallback": fallback = Unquote(v); break;
                    case "enforce": enforce = !Unquote(v).Equals("false", StringComparison.OrdinalIgnoreCase); break;
                    default: throw new ArgumentException($"[Permission] has no option '{k}' (Key, Label, Group, Description, Fallback, Enforce)");
                }
            }
        }
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("[Permission] needs a key: [Permission(\"tasks.edit\")]");
        return new PermissionAnn(key, label, group, desc, fallback, enforce);
    }

    private static AdminMeta ParseAdminAnn(string inner, Dictionary<string, Dictionary<string, object?>> fields)
    {
        var meta = new AdminMeta();
        foreach (var kv in fields) meta.Fields[kv.Key] = kv.Value;

        foreach (string p in SplitArgs(inner))
        {
            string t = p.Trim();
            int eq = FindTopLevelChar(t, '=');
            if (eq < 0) continue;
            string k = t[..eq].Trim();
            string v = t[(eq + 1)..].Trim();
            switch (k.ToLowerInvariant())
            {
                case "group": meta.Group = Unquote(v); break;
                case "type": meta.Type = ResolveAdminTypeExpr(v); break;
                case "title": meta.Title = Unquote(v); break;
                case "description": meta.Description = Unquote(v); break;
                case "icon": meta.Icon = Unquote(v); break;
                case "order": if (int.TryParse(Unquote(v), out int o)) meta.Order = o; break;
                case "grouporder": if (int.TryParse(Unquote(v), out int go)) meta.GroupOrder = go; break;
                case "ability": meta.Ability = Unquote(v); break;
                case "confirm": meta.Confirm = Unquote(v); break;
                case "danger": meta.Danger = Unquote(v).Equals("true", StringComparison.OrdinalIgnoreCase); break;
                case "hidden": meta.Hidden = Unquote(v).Equals("true", StringComparison.OrdinalIgnoreCase); break;
                case "submitlabel": meta.SubmitLabel = Unquote(v); break;
                case "autoload":
                    string uv = Unquote(v);
                    if (uv.Equals("true", StringComparison.OrdinalIgnoreCase)) meta.AutoLoad = true;
                    else if (uv.Equals("false", StringComparison.OrdinalIgnoreCase)) meta.AutoLoad = false;
                    break;
                case "columns":
                    meta.Columns = ParseStringArray(v);
                    break;
                default: throw new ArgumentException($"[Admin] has no option '{k}'");
            }
        }
        return meta;
    }

    private static string ResolveAdminTypeExpr(string raw)
    {
        string t = raw.Trim();
        if (t.StartsWith('"') || t.StartsWith('\'')) return Unquote(t).ToLowerInvariant();
        int dot = t.LastIndexOf('.');
        string c = (dot >= 0 ? t[(dot + 1)..] : t).Trim().ToLowerInvariant();
        return c switch
        {
            "table" => AdminType.Table,
            "stats" => AdminType.Stats,
            "form" => AdminType.Form,
            "action" => AdminType.Action,
            "log" => AdminType.Log,
            "detail" => AdminType.Detail,
            "chart" => AdminType.Chart,
            "import" => AdminType.Import,
            "custom" => AdminType.Custom,
            _ => Unquote(t).ToLowerInvariant()
        };
    }

    private static void ParseAdminFieldSpec(string inner, Dictionary<string, Dictionary<string, object?>> outMap)
    {
        string? name = null;
        var spec = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (string arg in SplitArgs(inner))
        {
            string t = arg.Trim();
            int eq = FindTopLevelChar(t, '=');
            if (eq < 0)
            {
                name ??= Unquote(t);
                continue;
            }
            string k = t[..eq].Trim();
            string v = t[(eq + 1)..].Trim();
            switch (k.ToLowerInvariant())
            {
                case "name": name = Unquote(v); break;
                case "type": spec["type"] = Unquote(v); break;
                case "label": spec["label"] = Unquote(v); break;
                case "placeholder": spec["placeholder"] = Unquote(v); break;
                case "help": spec["help"] = Unquote(v); break;
                case "defaultvalue":
                case "default":
                    if (v == "true") spec["default"] = true;
                    else if (v == "false") spec["default"] = false;
                    else spec["default"] = Unquote(v);
                    break;
                case "required":
                    string ur = Unquote(v);
                    if (ur.Equals("true", StringComparison.OrdinalIgnoreCase)) spec["required"] = true;
                    else if (ur.Equals("false", StringComparison.OrdinalIgnoreCase)) spec["required"] = false;
                    break;
                case "min": spec["min"] = Unquote(v); break;
                case "max": spec["max"] = Unquote(v); break;
                case "step": spec["step"] = Unquote(v); break;
                case "rows": if (int.TryParse(Unquote(v), out int r)) spec["rows"] = r; break;
                case "options":
                    var opts = new List<Dictionary<string, object?>>();
                    foreach (string o in ParseStringArray(v))
                    {
                        int ep = o.IndexOf('=');
                        if (ep > 0) opts.Add(new Dictionary<string, object?> { ["value"] = o[..ep], ["label"] = o[(ep + 1)..] });
                        else opts.Add(new Dictionary<string, object?> { ["value"] = o, ["label"] = o });
                    }
                    spec["options"] = opts;
                    break;
            }
        }
        if (!string.IsNullOrEmpty(name)) outMap[name] = spec;
    }

    private static List<string> ParseStringArray(string v)
    {
        string body = v.Trim();
        int braceOpen = body.IndexOf('{');
        int braceClose = body.LastIndexOf('}');
        if (braceOpen >= 0 && braceClose > braceOpen)
            body = body.Substring(braceOpen + 1, braceClose - braceOpen - 1);
        else if (body.StartsWith('[') && body.EndsWith(']'))
            body = body[1..^1];
        var outList = new List<string>();
        foreach (string item in SplitArgs(body))
        {
            string u = Unquote(item).Trim();
            if (u.Length > 0) outList.Add(u);
        }
        return outList;
    }

    private static string ExtractLastDocSummary(string src, int from, int to)
    {
        if (to <= from) return "";
        string chunk = src.Substring(from, to - from);
        // Check XML /// <summary> first
        int sumStart = chunk.LastIndexOf("<summary>", StringComparison.OrdinalIgnoreCase);
        if (sumStart >= 0)
        {
            int sumEnd = chunk.IndexOf("</summary>", sumStart + 9, StringComparison.OrdinalIgnoreCase);
            if (sumEnd > sumStart)
            {
                string rawSum = chunk.Substring(sumStart + 9, sumEnd - sumStart - 9);
                var lines = rawSum.Split('\n').Select(l => l.Trim().TrimStart('/').Trim()).Where(l => l.Length > 0);
                string joined = string.Join(" ", lines);
                if (joined.Length > 0) return joined;
            }
        }
        // Fallback /** ... */ doc comment
        int start = chunk.LastIndexOf("/**", StringComparison.Ordinal);
        if (start >= 0)
        {
            int end = chunk.IndexOf("*/", start + 3, StringComparison.Ordinal);
            if (end > start)
            {
                string body = chunk.Substring(start + 3, end - start - 3);
                foreach (string line in body.Split('\n'))
                {
                    string clean = line.Trim().TrimStart('*').Trim();
                    if (clean.Length == 0 || clean.StartsWith('@')) continue;
                    return clean;
                }
            }
        }
        return "";
    }

    private static List<Param> ParseParams(string raw)
    {
        var outList = new List<Param>();
        if (string.IsNullOrWhiteSpace(raw)) return outList;
        foreach (string part in SplitArgs(raw))
        {
            string p = part.Trim();
            if (p.Length == 0) continue;
            string? defExpr = null;
            int eq = FindTopLevelChar(p, '=');
            if (eq >= 0)
            {
                defExpr = p[(eq + 1)..].Trim();
                p = p[..eq].Trim();
            }
            if (p.StartsWith("params ", StringComparison.Ordinal)) p = p[7..].Trim();
            int lastSp = p.LastIndexOf(' ');
            if (lastSp > 0)
            {
                string type = p[..lastSp].Trim();
                string name = p[(lastSp + 1)..].Trim();
                outList.Add(new Param(type, name, defExpr));
            }
            else
            {
                outList.Add(new Param("object?", p, defExpr));
            }
        }
        return outList;
    }

    // --- Shared Static Lexing/Splitting Utilities ---

    public static bool ReadsAny(string? expr, HashSet<string> names)
    {
        if (names.Count == 0 || string.IsNullOrEmpty(expr)) return false;
        foreach (Match m in IdentRe.Matches(expr))
        {
            if (names.Contains(m.Groups[1].Value)) return true;
        }
        return false;
    }

    public static string ExtractCallArgs(string callExpr)
    {
        int open = callExpr.IndexOf('(');
        if (open < 0) return "";
        return ReadParens(callExpr, open, out _).Trim();
    }

    public static string Unquote(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        string t = s.Trim();
        if (t.Length >= 2 && ((t[0] == '"' && t[^1] == '"') || (t[0] == '\'' && t[^1] == '\'')))
            return t[1..^1];
        return t;
    }

    public static int LineAt(string s, int pos)
    {
        int line = 1;
        int limit = Math.Min(pos, s.Length);
        for (int i = 0; i < limit; i++)
            if (s[i] == '\n') line++;
        return line;
    }

    public static int SkipWsAndComments(string s, int pos)
    {
        int len = s.Length;
        while (pos < len)
        {
            while (pos < len && char.IsWhiteSpace(s[pos])) pos++;
            if (pos + 1 < len && s[pos] == '/' && s[pos + 1] == '/')
            {
                while (pos < len && s[pos] != '\n') pos++;
                continue;
            }
            if (pos + 1 < len && s[pos] == '/' && s[pos + 1] == '*')
            {
                pos += 2;
                while (pos + 1 < len && !(s[pos] == '*' && s[pos + 1] == '/')) pos++;
                pos = Math.Min(len, pos + 2);
                continue;
            }
            break;
        }
        return pos;
    }

    public static string ReadParens(string s, int openPos, out int endOut)
    {
        int depth = 0, i = openPos, len = s.Length;
        while (i < len)
        {
            char c = s[i];
            if (SkipString(s, ref i)) continue;
            if (c == '(') depth++;
            else if (c == ')')
            {
                depth--;
                if (depth == 0)
                {
                    endOut = i + 1;
                    return s.Substring(openPos + 1, i - openPos - 1);
                }
            }
            i++;
        }
        endOut = len;
        return openPos + 1 < len ? s[(openPos + 1)..] : "";
    }

    public static int FindMatchingBrace(string s, int openPos)
    {
        int depth = 0, i = openPos, len = s.Length;
        while (i < len)
        {
            char c = s[i];
            if (c == '/' && i + 1 < len && s[i + 1] == '/') { while (i < len && s[i] != '\n') i++; continue; }
            if (c == '/' && i + 1 < len && s[i + 1] == '*') { i += 2; while (i + 1 < len && !(s[i] == '*' && s[i + 1] == '/')) i++; i += 2; continue; }
            if (SkipString(s, ref i)) continue;
            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
            i++;
        }
        return -1;
    }

    /// <summary>The index of the ')' that closes the '(' at openPos, or -1.</summary>
    public static int FindMatchingParen(string s, int openPos)
    {
        if (openPos >= s.Length || s[openPos] != '(') return -1;
        ReadParens(s, openPos, out int end);
        return end <= s.Length && end > openPos && s[end - 1] == ')' ? end - 1 : -1;
    }

    public static int FindMatchingBracket(string s, int openPos)
    {
        int depth = 0, i = openPos, len = s.Length;
        while (i < len)
        {
            char c = s[i];
            if (SkipString(s, ref i)) continue;
            if (c == '[') depth++;
            else if (c == ']')
            {
                depth--;
                if (depth == 0) return i;
            }
            i++;
        }
        return -1;
    }

    public static string ReadStatement(string s, int start, out int endOut, bool stopAtBrace = true)
    {
        int i = start, len = s.Length, pd = 0, bd = 0, sd = 0;
        while (i < len)
        {
            char c = s[i];
            if (c == '/' && i + 1 < len && s[i + 1] == '/') { while (i < len && s[i] != '\n') i++; continue; }
            if (c == '/' && i + 1 < len && s[i + 1] == '*') { i += 2; while (i + 1 < len && !(s[i] == '*' && s[i + 1] == '/')) i++; i += 2; continue; }
            if (SkipString(s, ref i)) continue;
            if (c == '(') pd++;
            else if (c == ')') pd--;
            else if (c == '{') bd++;
            else if (c == '}')
            {
                bd--;
                if (stopAtBrace && pd == 0 && bd == 0 && sd == 0)
                {
                    int j = i + 1;
                    while (j < len && char.IsWhiteSpace(s[j])) j++;
                    if (j < len && s[j] == ';')
                    {
                        endOut = j + 1;
                        return s.Substring(start, j - start + 1);
                    }
                    if (j < len && (s[j] == '.' || s[j] == '?' || s[j] == '[' || s[j] == ','
                        || (s[j] == '=' && (j + 1 >= len || s[j + 1] != '='))))
                    {
                        i++;
                        continue;
                    }
                    endOut = i + 1;
                    return s.Substring(start, i - start + 1);
                }
            }
            else if (c == '[') sd++;
            else if (c == ']') sd--;
            else if (c == ';' && pd == 0 && bd == 0 && sd == 0)
            {
                endOut = i + 1;
                return s.Substring(start, i - start + 1);
            }
            i++;
        }
        endOut = len;
        return s[start..];
    }

    public static List<string> SplitTopStatements(string body)
    {
        var outList = new List<string>();
        int pos = 0, len = body.Length;
        while (pos < len)
        {
            pos = SkipWsAndComments(body, pos);
            if (pos >= len) break;
            string stmt = ReadStatement(body, pos, out int end).Trim();
            if (stmt.Length > 0)
            {
                // Merge trailing else / catch / finally onto previous statement
                if (outList.Count > 0 && (stmt.StartsWith("else", StringComparison.Ordinal)
                    || stmt.StartsWith("catch", StringComparison.Ordinal)
                    || stmt.StartsWith("finally", StringComparison.Ordinal)))
                {
                    outList[^1] = outList[^1] + " " + stmt;
                }
                else
                {
                    outList.Add(stmt);
                }
            }
            pos = end > pos ? end : pos + 1;
        }
        return outList;
    }

    public static List<int> StatementLines(string body, int bodyStartLine)
    {
        var lines = new List<int>();
        int pos = 0, len = body.Length;
        while (pos < len)
        {
            pos = SkipWsAndComments(body, pos);
            if (pos >= len) break;
            int ln = bodyStartLine + CountNewlines(body, 0, pos);
            string stmt = ReadStatement(body, pos, out int end).Trim();
            if (stmt.Length > 0)
            {
                if (!(lines.Count > 0 && (stmt.StartsWith("else", StringComparison.Ordinal)
                    || stmt.StartsWith("catch", StringComparison.Ordinal)
                    || stmt.StartsWith("finally", StringComparison.Ordinal))))
                {
                    lines.Add(ln);
                }
            }
            pos = end > pos ? end : pos + 1;
        }
        return lines;
    }

    private static int CountNewlines(string s, int from, int to)
    {
        int n = 0;
        for (int i = from; i < to && i < s.Length; i++) if (s[i] == '\n') n++;
        return n;
    }

    public static List<string> SplitArgs(string raw)
    {
        var outList = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) return outList;
        int pd = 0, bd = 0, sd = 0, ad = 0, start = 0, i = 0, len = raw.Length;
        while (i < len)
        {
            char c = raw[i];
            if (SkipString(raw, ref i)) continue;
            if (c == '(') pd++;
            else if (c == ')') pd--;
            else if (c == '{') bd++;
            else if (c == '}') bd--;
            else if (c == '[') sd++;
            else if (c == ']') sd--;
            else if (c == '<') ad++;
            else if (c == '>' && ad > 0 && !(i > 0 && raw[i - 1] == '=')) ad--;
            else if (c == ',' && pd == 0 && bd == 0 && sd == 0 && ad == 0)
            {
                string part = raw.Substring(start, i - start).Trim();
                if (part.Length > 0) outList.Add(part);
                start = i + 1;
            }
            i++;
        }
        string tail = raw[start..].Trim();
        if (tail.Length > 0) outList.Add(tail);
        return outList;
    }

    public static int FindTopLevelChar(string s, char target)
    {
        int pd = 0, bd = 0, sd = 0, i = 0, len = s.Length;
        while (i < len)
        {
            char c = s[i];
            if (SkipString(s, ref i)) continue;
            if (c == '(') pd++;
            else if (c == ')') pd--;
            else if (c == '{') bd++;
            else if (c == '}') bd--;
            else if (c == '[') sd++;
            else if (c == ']') sd--;
            else if (c == target && pd == 0 && bd == 0 && sd == 0)
            {
                if (target == '=' && i + 1 < len && (s[i + 1] == '=' || s[i + 1] == '>')) { i += 2; continue; }
                return i;
            }
            i++;
        }
        return -1;
    }

    public static bool SkipString(string s, ref int i)
    {
        int len = s.Length;
        char c = s[i];
        if (c == '@' && i + 1 < len && s[i + 1] == '"')
        {
            i += 2;
            while (i < len)
            {
                if (s[i] == '"')
                {
                    if (i + 1 < len && s[i + 1] == '"') { i += 2; continue; }
                    i++;
                    break;
                }
                i++;
            }
            return true;
        }
        if (c == '$' && i + 1 < len && s[i + 1] == '"')
        {
            i += 2;
            int interp = 0;
            while (i < len)
            {
                char cc = s[i++];
                if (cc == '\\' && i < len) { i++; continue; }
                if (cc == '{') { if (i < len && s[i] == '{') i++; else interp++; }
                else if (cc == '}' && interp > 0) interp--;
                else if (cc == '"' && interp == 0) break;
            }
            return true;
        }
        if (c is '"' or '\'')
        {
            i++;
            while (i < len)
            {
                char cc = s[i++];
                if (cc == '\\' && i < len) { i++; continue; }
                if (cc == c) break;
            }
            return true;
        }
        return false;
    }
}
