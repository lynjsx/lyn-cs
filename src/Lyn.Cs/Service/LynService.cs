using System.Collections.Concurrent;
using System.Text;
using Lyn.Auth;
using Lyn.Env;
using Lyn.Http;
using Lyn.Json;

namespace Lyn.Service;

/// <summary>
/// Microservices RPC mesh client &amp; verifier supporting HMAC-SHA256 V2 signatures with replay protection,
/// multi-replica round-robin load balancing, automatic failover, and LYN_SERVICE / LYN_SPLIT_SERVICES wiring.
/// </summary>
public static class LynService
{
    public sealed class Target
    {
        public List<string> BaseUrls { get; }
        public string? Secret { get; }
        public string RpcPath { get; }
        private int _rr;

        public Target(List<string> baseUrls, string? secret, string rpcPath)
        {
            BaseUrls = baseUrls;
            Secret = secret;
            RpcPath = rpcPath;
        }

        public List<string> OrderedUrls()
        {
            if (BaseUrls.Count <= 1) return BaseUrls;
            int start = Math.Abs(Interlocked.Increment(ref _rr)) % BaseUrls.Count;
            var ordered = new List<string>(BaseUrls.Count);
            for (int i = 0; i < BaseUrls.Count; i++)
                ordered.Add(BaseUrls[(start + i) % BaseUrls.Count]);
            return ordered;
        }
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly ConcurrentDictionary<string, Target> Registry = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, long> Seen = new(StringComparer.Ordinal);
    private const int MaxSeen = 100_000;

    public static void RegisterService(string name, string baseUrlOrCsv, string? secret = null, string rpcPath = "/_lyn/rpc")
    {
        var urls = baseUrlOrCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(u => u.TrimEnd('/'))
            .ToList();
        Registry[name] = new Target(urls, secret ?? ServiceSecret(), rpcPath);
    }

    public static bool HasService(string name) => Registry.ContainsKey(name);

    public static bool IsLocalService(string name)
    {
        string? local = LynEnv.Get("LYN_SERVICE");
        return !string.IsNullOrEmpty(local) && local.Equals(name, StringComparison.OrdinalIgnoreCase);
    }

    public static string? ServiceSecret()
    {
        string? s = LynEnv.Get("LYN_SERVICE_SECRET");
        return string.IsNullOrEmpty(s) ? null : s;
    }

    public static Dictionary<string, string> Services() =>
        Registry.ToDictionary(kv => kv.Key, kv => string.Join(",", kv.Value.BaseUrls), StringComparer.Ordinal);

    public static string Sign(string body, string secret) => LynAuth.HmacHex(body, secret);

    public static bool VerifySignature(string body, string? providedSig, string? secret) =>
        !string.IsNullOrEmpty(providedSig) && !string.IsNullOrEmpty(secret)
        && LynAuth.SecureCompare(providedSig, Sign(body, secret));

    public static string SignV2(string timestamp, string body, string secret) =>
        LynAuth.HmacHex($"{timestamp}.{body}", secret);

    public static bool VerifyRequest(LynRequest? req, string? secret, long maxSkewSeconds = 300)
    {
        if (req is null || string.IsNullOrEmpty(secret)) return false;
        if (req.ServiceVerified.HasValue) return req.ServiceVerified.Value;
        bool ok = CheckV2(req, secret, maxSkewSeconds);
        req.ServiceVerified = ok;
        return ok;
    }

    private static bool CheckV2(LynRequest req, string secret, long maxSkewSeconds)
    {
        string? ts = req.Header("x-lyn-service-ts");
        string? sig = req.Header("x-lyn-service-sig-v2");
        if (string.IsNullOrEmpty(ts) || string.IsNullOrEmpty(sig)) return false;
        if (!long.TryParse(ts.Trim(), out long t)) return false;

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long skew = Math.Max(1, maxSkewSeconds);
        if (Math.Abs(now - t) > skew) return false;
        if (!LynAuth.SecureCompare(sig, SignV2(ts.Trim(), req.RawBody(), secret))) return false;

        if (Seen.Count > MaxSeen)
        {
            foreach (var kv in Seen)
                if (kv.Value < now) Seen.TryRemove(kv.Key, out _);
        }
        if (Seen.Count > MaxSeen) return false;
        return Seen.TryAdd(sig.ToLowerInvariant(), t + skew);
    }

    public static object? Call(string serviceName, string fnName, List<object?>? args = null)
    {
        if (!Registry.TryGetValue(serviceName, out var target) || target.BaseUrls.Count == 0)
            throw new ArgumentException($"Unknown Lyn service '{serviceName}'");

        string body = LynJson.Stringify(new Dictionary<string, object?>
        {
            ["fn"] = fnName,
            ["args"] = args ?? new List<object?>()
        });

        Exception? lastError = null;
        foreach (string baseUrl in target.OrderedUrls())
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + target.RpcPath);
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                req.Headers.TryAddWithoutValidation("X-Lyn-Rpc", "1");
                if (!string.IsNullOrEmpty(target.Secret))
                {
                    string ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
                    req.Headers.TryAddWithoutValidation("X-Lyn-Service-Sig", Sign(body, target.Secret));
                    req.Headers.TryAddWithoutValidation("X-Lyn-Service-Ts", ts);
                    req.Headers.TryAddWithoutValidation("X-Lyn-Service-Sig-V2", SignV2(ts, body, target.Secret));
                }
                req.Content = new StringContent(body, Encoding.UTF8, "application/json");

                using var res = Http.Send(req);
                string resText = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                var parsed = LynJson.ParseObject(resText);
                if (!res.IsSuccessStatusCode || Equals(parsed.GetValueOrDefault("ok"), false))
                {
                    string err = parsed.GetValueOrDefault("error")?.ToString() ?? $"Service RPC failed ({(int)res.StatusCode})";
                    throw new LynErrors.HttpError(err, (int)res.StatusCode);
                }
                return parsed.GetValueOrDefault("result");
            }
            catch (LynErrors.HttpError) { throw; }
            catch (Exception ex) { lastError = ex; }
        }
        throw new LynErrors.HttpError($"Service '{serviceName}' unavailable: {lastError?.Message}", 503);
    }

    public static void Reset()
    {
        Registry.Clear();
        Seen.Clear();
    }
}
