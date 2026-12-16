using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Lyn.Db;
using Lyn.Env;
using Lyn.Json;
using Lyn.Runtime;

namespace Lyn.Auth;

public interface ITokenRevocations
{
    void Revoke(string jti, long expiresAtUnix);
    bool IsRevoked(string jti);
}

public sealed class FileTokenRevocations : ITokenRevocations
{
    private readonly string _path;
    private readonly object _lock = new();

    public FileTokenRevocations(string filePath)
    {
        _path = Path.GetFullPath(filePath);
        string? dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Lyn.Util.PrivateFiles.EnsureDir(dir);
    }

    public void Revoke(string jti, long expiresAtUnix)
    {
        lock (_lock)
        {
            var map = ReadAll();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var k in map.Where(kv => kv.Value < now).Select(kv => kv.Key).ToList()) map.Remove(k);
            map[jti] = expiresAtUnix;
            Lyn.Util.PrivateFiles.WriteAllText(_path, LynJson.Stringify(map));
        }
    }

    public bool IsRevoked(string jti)
    {
        lock (_lock)
        {
            var map = ReadAll();
            return map.TryGetValue(jti, out long exp) && exp >= DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }
    }

    private Dictionary<string, long> ReadAll()
    {
        var outMap = new Dictionary<string, long>(StringComparer.Ordinal);
        if (!File.Exists(_path)) return outMap;
        try
        {
            var raw = LynJson.ParseObject(File.ReadAllText(_path, Encoding.UTF8));
            foreach (var kv in raw)
                if (kv.Value is not null) outMap[kv.Key] = Convert.ToInt64(kv.Value);
        }
        catch { /* ignore */ }
        return outMap;
    }
}

/// <summary>
/// Zero-dependency .NET cryptography &amp; auth primitives: PBKDF2-HMAC-SHA256 (600,000 iterations),
/// HMAC-SHA256 signed stateless sessions, constant-time CSRF, revocable Bearer tokens,
/// authorization gates (delegating to Permissions), and OAuth 2.0 PKCE S256.
/// </summary>
public static class LynAuth
{
    public const int DefaultIterations = 600_000;
    private const int MinIterations = 1_000;
    private const int MaxIterations = 10_000_000;

    public sealed record PkcePair(string Verifier, string Challenge, string Method);
    public sealed record OAuthProvider(string Name, string AuthorizeUrl, string TokenUrl, string UserInfoUrl, string ClientId, string ClientSecret, string RedirectUri, string Scope);

    private static string? _secret;
    private static string? _devSecret;
    private static readonly object SecretLock = new();
    private static bool _warnedDefault;
    private static bool _warnedShort;

    public static string TableName { get; set; } = "users";
    public static string IdColumn { get; set; } = "id";
    public static string PasswordColumn { get; set; } = "password";
    public static string LoginRedirect { get; set; } = "/login";

    private static Func<object?>? _currentUserResolver;
    private static Func<List<Dictionary<string, object?>>>? _accountsResolver;
    private static readonly ConcurrentDictionary<string, Func<object, bool>> Gates = new(StringComparer.Ordinal);
    private static readonly List<Dictionary<string, object?>> RegisteredUsers = new();
    private static readonly object UsersLock = new();
    private static readonly ConcurrentDictionary<string, long> MemRevocations = new(StringComparer.Ordinal);
    private static ITokenRevocations? _tokenRevocations;

    private static readonly AsyncLocal<object?> CurrentUserOverride = new();
    private static readonly AsyncLocal<bool> HasOverride = new();

    public static void Configure(
        string? table = null, string? idCol = null, string? pwCol = null,
        string? loginRedirect = null, Func<object?>? userResolver = null,
        Func<List<Dictionary<string, object?>>>? accounts = null)
    {
        if (!string.IsNullOrWhiteSpace(table)) TableName = table.Trim();
        if (!string.IsNullOrWhiteSpace(idCol)) IdColumn = idCol.Trim();
        if (!string.IsNullOrWhiteSpace(pwCol)) PasswordColumn = pwCol.Trim();
        if (!string.IsNullOrWhiteSpace(loginRedirect)) LoginRedirect = loginRedirect.Trim();
        if (userResolver is not null) _currentUserResolver = userResolver;
        if (accounts is not null) _accountsResolver = accounts;
        Permissions.ClearCache();
    }

    public static void SetCurrentUserResolver(Func<object?>? resolver) { _currentUserResolver = resolver; Permissions.ClearCache(); }
    public static void SetAccountsResolver(Func<List<Dictionary<string, object?>>>? resolver) => _accountsResolver = resolver;
    public static void SetTokenRevocations(ITokenRevocations? store) => _tokenRevocations = store;
    public static void SetSecret(string? secret) => _secret = secret;

    public static void RegisterUsers(IEnumerable<Dictionary<string, object?>> users)
    {
        lock (UsersLock)
        {
            RegisteredUsers.Clear();
            foreach (var u in users) RegisteredUsers.Add(new Dictionary<string, object?>(u, StringComparer.Ordinal));
        }
    }

    public static List<Dictionary<string, object?>> RegisteredUsersRaw()
    {
        lock (UsersLock)
            return RegisteredUsers.Select(u => new Dictionary<string, object?>(u, StringComparer.Ordinal)).ToList();
    }

    public static void Login(object? user)
    {
        CurrentUserOverride.Value = user;
        HasOverride.Value = true;
        Permissions.ClearCache();
    }

    public static void Logout()
    {
        CurrentUserOverride.Value = null;
        HasOverride.Value = false;
        Permissions.ClearCache();
    }

    public static void Impersonate(object user) => Login(user);

    public static T WithUser<T>(object? user, Func<T> action)
    {
        var prevUser = CurrentUserOverride.Value;
        bool prevHas = HasOverride.Value;
        CurrentUserOverride.Value = user;
        HasOverride.Value = true;
        try { return action(); }
        finally
        {
            CurrentUserOverride.Value = prevUser;
            HasOverride.Value = prevHas;
        }
    }

    public static object? User()
    {
        if (HasOverride.Value) return CurrentUserOverride.Value;
        var ctx = ComponentContext.Current;
        if (ctx?.User is not null) return ctx.User;
        return _currentUserResolver?.Invoke();
    }

    public static bool Check() => User() is not null;
    public static bool Guest() => User() is null;

    public static Dictionary<string, object?>? Attempt(string identifier, string password, string identifierCol = "email")
    {
        Dictionary<string, object?>? found = null;
        if (LynDb.HasConnection() && LynDb.HasTable(TableName))
        {
            found = LynDb.Table(TableName).Where(identifierCol, identifier).First();
        }
        if (found is null)
        {
            found = RegisteredUsersRaw().FirstOrDefault(u =>
                u.TryGetValue(identifierCol, out var v) && string.Equals(v?.ToString(), identifier, StringComparison.OrdinalIgnoreCase));
        }
        string? stored = found?.GetValueOrDefault(PasswordColumn)?.ToString()
            ?? found?.GetValueOrDefault("password_hash")?.ToString();
        if (found is null || string.IsNullOrEmpty(stored))
        {
            // Same work as a real check, so the time taken doesn't tell which accounts exist
            DummyVerify(password);
            return null;
        }
        if (!VerifyPassword(password, stored)) return null;
        if (NeedsRehash(stored)) RehashStored(found, password);
        var clean = StripPassword(found);
        Login(clean);
        return clean;
    }

    private static readonly Lazy<string> DummyHashValue = new(() => HashPassword("lyn-dummy-timing-password"));

    /// <summary>Runs a password check against a dummy hash at the default cost (for unknown accounts).</summary>
    public static void DummyVerify(string? password) => VerifyPassword(password ?? "", DummyHashValue.Value);

    // Login with a hash made at a lower cost (or the old format): store a hash at today's cost
    private static void RehashStored(Dictionary<string, object?> found, string password)
    {
        try
        {
            object? id = found.GetValueOrDefault(IdColumn);
            if (id is null) return;
            string col = found.ContainsKey(PasswordColumn) ? PasswordColumn : "password_hash";
            string fresh = HashPassword(password);
            if (LynDb.HasConnection() && LynDb.HasTable(TableName))
            {
                LynDb.Table(TableName).Where(IdColumn, id).Update(new Dictionary<string, object?> { [col] = fresh });
                return;
            }
            // Users registered in memory (RegisterUsers) are upgraded in place
            lock (UsersLock)
            {
                foreach (var u in RegisteredUsers)
                    if (string.Equals(u.GetValueOrDefault(IdColumn)?.ToString(), id.ToString(), StringComparison.Ordinal))
                        u[col] = fresh;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[lyn] password rehash failed: " + ex.Message);
        }
    }

    public static void DefineGate(string ability, Func<object, bool>? gate)
    {
        if (string.IsNullOrWhiteSpace(ability)) throw new ArgumentException("Gate ability cannot be empty");
        if (gate is null) Gates.TryRemove(ability.Trim(), out _);
        else Gates[ability.Trim()] = gate;
    }

    public static bool HasGate(string ability) => !string.IsNullOrWhiteSpace(ability) && Gates.ContainsKey(ability.Trim());

    public static bool Can(string ability) => Can(ability, User());

    public static bool Can(string ability, object? targetUser)
    {
        if (string.IsNullOrWhiteSpace(ability) || targetUser is null) return false;
        if (Gates.TryGetValue(ability.Trim(), out var gate)) return gate(targetUser);
        return Permissions.Allowed(ability, targetUser);
    }

    public static void Authorize(string? ability = null)
    {
        var u = User();
        if (u is null) throw new LynErrors.HttpError("Unauthenticated", 401);
        if (!string.IsNullOrWhiteSpace(ability) && !Can(ability, u))
            throw new LynErrors.HttpError("Forbidden", 403);
    }

    public static List<Dictionary<string, object?>> ImpersonatableAccounts(int limit = 50)
    {
        int cap = limit <= 0 ? 50 : limit;
        List<Dictionary<string, object?>>? raw = null;
        if (_accountsResolver is not null) raw = _accountsResolver();
        else if (LynDb.HasConnection() && LynDb.HasTable(TableName))
        {
            try { raw = LynDb.Table(TableName).Limit(cap).Get(); } catch { /* ignore */ }
        }
        if ((raw is null || raw.Count == 0) && RegisteredUsers.Count > 0)
            raw = RegisteredUsersRaw();
        if (raw is null) return new List<Dictionary<string, object?>>();
        return raw.Take(cap).Select(StripPassword).ToList();
    }

    public static Dictionary<string, object?> StripPassword(Dictionary<string, object?>? row)
    {
        var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (row is null) return copy;
        foreach (var kv in row)
        {
            if (kv.Key.Equals(PasswordColumn, StringComparison.OrdinalIgnoreCase)
                || kv.Key.Equals("password", StringComparison.OrdinalIgnoreCase)
                || kv.Key.Equals("password_hash", StringComparison.OrdinalIgnoreCase))
                continue;
            copy[kv.Key] = kv.Value;
        }
        return copy;
    }

    public static string Secret()
    {
        string? s = _secret;
        if (string.IsNullOrEmpty(s)) s = LynEnv.Get("LYN_APP_SECRET");
        if (!string.IsNullOrEmpty(s))
        {
            if (Encoding.UTF8.GetByteCount(s) < 32)
            {
                // A short key can be guessed offline from any signed token: refuse it where it matters
                if (LynConfig.IsProductionEnv())
                    throw new InvalidOperationException("LYN_APP_SECRET must be at least 32 bytes in production: refusing to sign or verify with a short key");
                if (!_warnedShort)
                {
                    _warnedShort = true;
                    Console.Error.WriteLine("[lyn] WARNING: LYN_APP_SECRET is shorter than 32 bytes; use a long random value.");
                }
            }
            return s;
        }
        if (LynConfig.IsProductionEnv())
            throw new InvalidOperationException("LYN_APP_SECRET must be set in production: refusing to sign or verify sessions without it");

        lock (SecretLock)
        {
            _devSecret ??= Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            if (!_warnedDefault)
            {
                _warnedDefault = true;
                Console.Error.WriteLine("[lyn] WARNING: LYN_APP_SECRET is not set; using a random per-process key (sessions end on restart).");
            }
            return _devSecret;
        }
    }

    public static string HashPassword(string password, int iterations = DefaultIterations)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        string saltHex = Convert.ToHexString(salt).ToLowerInvariant();
        string dkHex = Pbkdf2Hex(password, saltHex, iterations);
        return $"pbkdf2${iterations}${saltHex}${dkHex}";
    }

    public static bool NeedsRehash(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return true;
        string[] parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2") return true;
        return !int.TryParse(parts[1], out int iters) || iters < DefaultIterations;
    }

    public static bool VerifyPassword(string? password, string? stored)
    {
        if (password is null || string.IsNullOrEmpty(stored)) return false;
        string[] parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2") return false;
        if (!int.TryParse(parts[1], out int iters) || iters < MinIterations || iters > MaxIterations) return false;
        try
        {
            string dk = Pbkdf2Hex(password, parts[2], iters);
            return SecureCompare(dk, parts[3]);
        }
        catch { return false; }
    }

    private static string Pbkdf2Hex(string password, string saltHex, int iterations)
    {
        byte[] dk = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            Encoding.UTF8.GetBytes(saltHex),
            iterations,
            HashAlgorithmName.SHA256,
            32);
        return Convert.ToHexString(dk).ToLowerInvariant();
    }

    // --- Stateless HMAC-SHA256 tokens with a purpose: sessions, Bearer tokens, the Admin cookie ---

    /// <summary>Purpose of app session tokens (EncodeSession / DecodeSession).</summary>
    public const string SessionPurpose = "session";
    /// <summary>Purpose of Bearer API tokens (IssueToken / VerifyToken).</summary>
    public const string ApiPurpose = "api";
    /// <summary>Purpose of the Lyn Admin session cookie.</summary>
    public const string AdminPurpose = "admin";

    private static readonly HashSet<string> ReservedClaims = new(StringComparer.Ordinal) { "_exp", "_aud", "_jti" };

    /// <summary>
    /// Signs claims for one purpose ("session", "api", "admin", "password-reset", ...). The token carries the
    /// purpose, an expiry and a random id, so it can be revoked, and a token minted for one purpose is refused
    /// for every other.
    /// </summary>
    public static string SignToken(string purpose, Dictionary<string, object?> claims, long ttlSeconds)
    {
        if (string.IsNullOrWhiteSpace(purpose)) throw new ArgumentException("Token purpose is required", nameof(purpose));
        var data = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var kv in claims) if (!ReservedClaims.Contains(kv.Key)) data[kv.Key] = kv.Value;
        data["_aud"] = purpose.Trim();
        data["_jti"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        data["_exp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Math.Max(1, ttlSeconds);
        string b64 = Base64UrlEncode(Encoding.UTF8.GetBytes(LynJson.Stringify(data)));
        string sig = HmacHex(b64, Secret());
        return $"{b64}.{sig}";
    }

    /// <summary>The claims of a valid, unexpired, unrevoked token minted for <paramref name="purpose"/>, else null.</summary>
    public static Dictionary<string, object?>? VerifyToken(string purpose, string? token)
    {
        var parsed = DecodeSigned(token);
        if (parsed is null) return null;
        if (parsed.GetValueOrDefault("_aud") as string != purpose) return null;
        string? jti = parsed.GetValueOrDefault("_jti") as string;
        if (string.IsNullOrEmpty(jti) || IsRevoked(jti)) return null;
        foreach (string k in ReservedClaims) parsed.Remove(k);
        return parsed;
    }

    // Signature and expiry only: callers check the purpose and revocation
    private static Dictionary<string, object?>? DecodeSigned(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 16_384) return null;
        int dot = token.IndexOf('.');
        if (dot <= 0 || dot == token.Length - 1) return null;
        string b64 = token[..dot];
        string sig = token[(dot + 1)..];
        if (!SecureCompare(sig, HmacHex(b64, Secret()))) return null;
        try
        {
            string json = Encoding.UTF8.GetString(Base64UrlDecode(b64));
            var parsed = LynJson.ParseObject(json);
            if (!parsed.TryGetValue("_exp", out var expObj) || expObj is null) return null;
            long exp = Convert.ToInt64(expObj);
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > exp) return null;
            return parsed;
        }
        catch { return null; }
    }

    private static bool IsRevoked(string jti)
    {
        if (_tokenRevocations is not null && _tokenRevocations.IsRevoked(jti)) return true;
        return MemRevocations.TryGetValue(jti, out long exp) && exp >= DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }

    /// <summary>An app session token (purpose "session"), revocable with RevokeToken (logout).</summary>
    public static string EncodeSession(Dictionary<string, object?> payload, long ttlSeconds = 8 * 3600) =>
        SignToken(SessionPurpose, payload, ttlSeconds);

    /// <summary>The claims of a valid app session token; Bearer, Admin and other tokens are refused.</summary>
    public static Dictionary<string, object?>? DecodeSession(string? token) => VerifyToken(SessionPurpose, token);

    /// <summary>A Bearer API token (purpose "api"); its claims also carry its id as "jti".</summary>
    public static string IssueToken(Dictionary<string, object?> claims, long ttlSeconds = 24 * 3600) =>
        SignToken(ApiPurpose, claims, ttlSeconds);

    /// <summary>The claims of a valid Bearer API token (session and Admin tokens are refused).</summary>
    public static Dictionary<string, object?>? VerifyToken(string? token) => VerifyToken(ApiPurpose, token);

    /// <summary>Revokes any token this app signed (session, Bearer, Admin) until it would have expired.</summary>
    public static void RevokeToken(string? token)
    {
        var claims = DecodeSigned(token);
        string? jti = claims?.GetValueOrDefault("_jti") as string;
        if (string.IsNullOrEmpty(jti)) return;
        long exp = Convert.ToInt64(claims!["_exp"]);
        if (_tokenRevocations is not null) _tokenRevocations.Revoke(jti, exp);
        else
        {
            MemRevocations[jti] = exp;
            PruneRevocations();
        }
    }

    private static void PruneRevocations()
    {
        if (MemRevocations.Count < 10_000) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var kv in MemRevocations)
            if (kv.Value < now) MemRevocations.TryRemove(kv.Key, out _);
    }

    // --- CSRF & OAuth 2.0 PKCE S256 ---

    public static string GenerateCsrfToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    public static bool VerifyCsrfToken(string? expected, string? provided) =>
        !string.IsNullOrEmpty(expected) && !string.IsNullOrEmpty(provided) && SecureCompare(expected, provided);

    public static PkcePair GeneratePkce()
    {
        string verifier = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        string challenge = Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return new PkcePair(verifier, challenge, "S256");
    }

    public static string OAuthAuthorizeUrl(OAuthProvider provider, string state, PkcePair pkce)
    {
        var q = new List<string>
        {
            "response_type=code",
            "client_id=" + Uri.EscapeDataString(provider.ClientId),
            "redirect_uri=" + Uri.EscapeDataString(provider.RedirectUri),
            "scope=" + Uri.EscapeDataString(provider.Scope),
            "state=" + Uri.EscapeDataString(state),
            "code_challenge=" + Uri.EscapeDataString(pkce.Challenge),
            "code_challenge_method=" + Uri.EscapeDataString(pkce.Method)
        };
        string sep = provider.AuthorizeUrl.Contains('?') ? "&" : "?";
        return provider.AuthorizeUrl + sep + string.Join("&", q);
    }

    public static OAuthProvider GitHub(string clientId, string clientSecret, string redirectUri, string scope = "read:user user:email") =>
        new("github", "https://github.com/login/oauth/authorize", "https://github.com/login/oauth/access_token", "https://api.github.com/user", clientId, clientSecret, redirectUri, scope);

    public static OAuthProvider Google(string clientId, string clientSecret, string redirectUri, string scope = "openid email profile") =>
        new("google", "https://accounts.google.com/o/oauth2/v2/auth", "https://oauth2.googleapis.com/token", "https://openidconnect.googleapis.com/v1/userinfo", clientId, clientSecret, redirectUri, scope);

    public static OAuthProvider Discord(string clientId, string clientSecret, string redirectUri, string scope = "identify email") =>
        new("discord", "https://discord.com/api/oauth2/authorize", "https://discord.com/api/oauth2/token", "https://discord.com/api/users/@me", clientId, clientSecret, redirectUri, scope);

    public static OAuthProvider Microsoft(string clientId, string clientSecret, string redirectUri, string tenant = "common", string scope = "openid email profile") =>
        new("microsoft", $"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/authorize", $"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/token", "https://graph.microsoft.com/oidc/userinfo", clientId, clientSecret, redirectUri, scope);

    // --- Crypto Helpers ---

    public static string HmacHex(string data, string secret)
    {
        byte[] mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(data));
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    public static bool SecureCompare(string? a, string? b)
    {
        if (a is null || b is null) return false;
        byte[] ba = Encoding.UTF8.GetBytes(a);
        byte[] bb = Encoding.UTF8.GetBytes(b);
        return CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    public static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Base64UrlDecode(string s)
    {
        string padded = s.Replace('-', '+').Replace('_', '/');
        int mod = padded.Length % 4;
        if (mod > 0) padded += new string('=', 4 - mod);
        return Convert.FromBase64String(padded);
    }

    public static void Reset()
    {
        TableName = "users";
        IdColumn = "id";
        PasswordColumn = "password";
        LoginRedirect = "/login";
        _currentUserResolver = null;
        _accountsResolver = null;
        _tokenRevocations = null;
        Gates.Clear();
        MemRevocations.Clear();
        lock (UsersLock) RegisteredUsers.Clear();
        CurrentUserOverride.Value = null;
        HasOverride.Value = false;
        Permissions.ClearCache();
    }
}
