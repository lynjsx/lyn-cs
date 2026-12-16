using System.Text;
using Lyn.Json;

namespace Lyn.Http;

/// <summary>
/// Framework-agnostic HTTP response with JSON/HTML/Text/Redirect helpers, multi-Set-Cookie support, and CRLF header sanitization.
/// </summary>
public sealed class LynResponse
{
    public int Status { get; set; }
    public Dictionary<string, string> Headers { get; }
    public List<string> SetCookies { get; } = new();
    public byte[] BodyBytes { get; set; }
    public Func<Stream, CancellationToken, Task>? StreamHandler { get; set; }

    public LynResponse(int status, Dictionary<string, string>? headers, byte[]? bodyBytes)
    {
        Status = status;
        Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (headers is not null)
        {
            foreach (var kv in headers) Headers[kv.Key] = kv.Value;
        }
        BodyBytes = bodyBytes ?? Array.Empty<byte>();
    }

    public string Body() => Encoding.UTF8.GetString(BodyBytes);

    public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;

    public LynResponse WithHeader(string name, string value)
    {
        Headers[name] = SanitizeHeaderValue(value);
        return this;
    }

    public LynResponse HeaderIfAbsent(string name, string value)
    {
        if (!Headers.ContainsKey(name)) Headers[name] = SanitizeHeaderValue(value);
        return this;
    }

    public LynResponse WithCookie(string name, string value, int? maxAgeSeconds = null, string path = "/", bool httpOnly = true, bool secure = false, string sameSite = "Lax")
    {
        var sb = new StringBuilder();
        sb.Append(SanitizeHeaderValue(name)).Append('=').Append(SanitizeHeaderValue(value));
        sb.Append("; Path=").Append(SanitizeHeaderValue(path));
        if (maxAgeSeconds.HasValue) sb.Append("; Max-Age=").Append(maxAgeSeconds.Value);
        if (httpOnly) sb.Append("; HttpOnly");
        if (secure) sb.Append("; Secure");
        if (!string.IsNullOrEmpty(sameSite)) sb.Append("; SameSite=").Append(SanitizeHeaderValue(sameSite));
        SetCookies.Add(sb.ToString());
        return this;
    }

    /// <summary>
    /// Sets an app session cookie the safe way: HttpOnly, SameSite=Lax, a bounded lifetime, and Secure in
    /// production or when the request came over HTTPS. Pair with LynAuth.EncodeSession, and revoke the token
    /// with LynAuth.RevokeToken on logout.
    /// </summary>
    public LynResponse WithSessionCookie(string name, string token, int maxAgeSeconds = 8 * 3600, LynRequest? req = null) =>
        WithCookie(name, token, Math.Max(0, maxAgeSeconds), "/", httpOnly: true, secure: SecureCookieFor(req), sameSite: "Lax");

    /// <summary>Whether a cookie should carry Secure: always in production, and on any HTTPS request.</summary>
    public static bool SecureCookieFor(LynRequest? req) => LynConfig.IsProductionEnv() || req?.IsHttps == true;

    public LynResponse SanitizeHeaders()
    {
        var keys = Headers.Keys.ToList();
        foreach (var k in keys) Headers[k] = SanitizeHeaderValue(Headers[k]);
        for (int i = 0; i < SetCookies.Count; i++) SetCookies[i] = SanitizeHeaderValue(SetCookies[i]);
        return this;
    }

    public static string SanitizeHeaderValue(string? value) =>
        (value ?? "").Replace("\r", "").Replace("\n", "").Replace("\0", "");

    public static LynResponse Html(string html, int status = 200, Dictionary<string, string>? extraHeaders = null)
    {
        var hdrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = "text/html; charset=utf-8"
        };
        if (extraHeaders is not null) foreach (var kv in extraHeaders) hdrs[kv.Key] = kv.Value;
        return new LynResponse(status, hdrs, Encoding.UTF8.GetBytes(html ?? ""));
    }

    public static LynResponse Json(object? data, int status = 200, Dictionary<string, string>? extraHeaders = null)
    {
        var hdrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = "application/json; charset=utf-8"
        };
        if (extraHeaders is not null) foreach (var kv in extraHeaders) hdrs[kv.Key] = kv.Value;
        return new LynResponse(status, hdrs, Encoding.UTF8.GetBytes(LynJson.Stringify(data)));
    }

    public static LynResponse Text(string text, int status = 200, Dictionary<string, string>? extraHeaders = null)
    {
        var hdrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = "text/plain; charset=utf-8"
        };
        if (extraHeaders is not null) foreach (var kv in extraHeaders) hdrs[kv.Key] = kv.Value;
        return new LynResponse(status, hdrs, Encoding.UTF8.GetBytes(text ?? ""));
    }

    public static LynResponse Redirect(string location, int status = 302)
    {
        return new LynResponse(status, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Location"] = SanitizeHeaderValue(location)
        }, Array.Empty<byte>());
    }

    public static LynResponse Bytes(byte[] content, string contentType, int status = 200, Dictionary<string, string>? extraHeaders = null)
    {
        var hdrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = contentType
        };
        if (extraHeaders is not null) foreach (var kv in extraHeaders) hdrs[kv.Key] = kv.Value;
        return new LynResponse(status, hdrs, content);
    }

    public static LynResponse Stream(string contentType, Func<Stream, CancellationToken, Task> writer, int status = 200, Dictionary<string, string>? extraHeaders = null)
    {
        var res = new LynResponse(status, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = contentType
        }, Array.Empty<byte>())
        {
            StreamHandler = writer
        };
        if (extraHeaders is not null) foreach (var kv in extraHeaders) res.Headers[kv.Key] = kv.Value;
        return res;
    }
}
