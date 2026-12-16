using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Lyn.Http;

/// <summary>
/// Zero-dependency cross-platform HTTP/1.1 server built on TcpListener with SSE streaming support.
/// Works identically on macOS, Linux, and Windows without requiring HttpListener URLACL privileges.
/// </summary>
public sealed class DevServer : IDisposable
{
    private readonly LynApp _app;
    private readonly string _host;
    private readonly int _requestedPort;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;

    public int Port { get; private set; }
    public string BaseUrl => $"http://{(_host == "0.0.0.0" ? "127.0.0.1" : _host)}:{Port}";

    public DevServer(LynApp app, string host = "127.0.0.1", int port = 8085)
    {
        _app = app;
        _host = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host.Trim();
        _requestedPort = port;
    }

    public void Start()
    {
        IPAddress ip = _host is "localhost" or "127.0.0.1" ? IPAddress.Loopback
            : (_host == "0.0.0.0" ? IPAddress.Any : IPAddress.Parse(_host));
        _listener = new TcpListener(ip, _requestedPort);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _cts = new CancellationTokenSource();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _listener?.Stop(); } catch { /* ignore */ }
        _listener = null;
    }

    public void Dispose() => Stop();

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        var listener = _listener;
        if (listener is null) return;
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch { break; }
            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 15_000;
                client.SendTimeout = 30_000;
                using var stream = client.GetStream();
                string remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "127.0.0.1";

                var req = await ReadHttpRequestAsync(stream, remoteIp, _app.Config, ct);
                if (req is null) return;

                if (req.DeclaredBodyTooLarge)
                {
                    var tooLarge = LynResponse.Json(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "Request body too large" }, 413);
                    await WriteHttpResponseAsync(stream, false, tooLarge, ct);
                    // Close politely: stop sending, then discard what the client is still sending for a moment, so
                    // closing with unread data doesn't reset the connection before the client reads the 413
                    client.Client.Shutdown(SocketShutdown.Send);
                    using var drain = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    drain.CancelAfter(2000);
                    var sink = new byte[16384];
                    try { while (await stream.ReadAsync(sink, drain.Token) > 0) { } } catch (Exception) { }
                    return;
                }
                var res = _app.Handle(req);
                await WriteHttpResponseAsync(stream, req.Method == "HEAD", res, ct);
            }
            catch { /* client disconnected or malformed request */ }
        }
    }

    internal static async Task<LynRequest?> ReadHttpRequestAsync(Stream stream, string remoteIp, LynConfig config, CancellationToken ct)
    {
        var headerBuf = new MemoryStream();
        byte[] tmp = new byte[4096];
        int headerEnd = -1;
        while (headerBuf.Length < 65536)
        {
            int n = await stream.ReadAsync(tmp, ct);
            if (n <= 0) return null;
            headerBuf.Write(tmp, 0, n);
            headerEnd = FindCrlfCrlf(headerBuf.GetBuffer(), (int)headerBuf.Length);
            if (headerEnd >= 0) break;
        }
        if (headerEnd < 0) return null;

        byte[] all = headerBuf.GetBuffer();
        string headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
        string[] lines = headerText.Split("\r\n");
        if (lines.Length == 0) return null;

        string[] reqLine = lines[0].Split(' ');
        if (reqLine.Length < 2) return null;
        string method = reqLine[0].Trim().ToUpperInvariant();
        string rawTarget = reqLine[1].Trim();

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            string k = lines[i][..colon].Trim();
            string v = lines[i][(colon + 1)..].Trim();
            headers[k] = headers.TryGetValue(k, out var existing) ? existing + "; " + v : v;
        }

        int bodyStart = headerEnd + 4;
        int alreadyRead = (int)headerBuf.Length - bodyStart;
        long contentLength = 0;
        if (headers.TryGetValue("content-length", out var clStr))
            long.TryParse(clStr.Trim(), out contentLength);

        // A body declared larger than the route's limit (1 MiB for JSON/RPC, MaxBodyBytes otherwise) is not read
        // at all: the caller answers 413 at once. Otherwise never more than the limit plus one byte is buffered.
        string targetPath = rawTarget.Split('?', 2)[0];
        headers.TryGetValue("content-type", out var ctype);
        long limit = config.BodyLimitFor(targetPath, ctype);
        if (limit > 0 && contentLength > limit)
            return new LynRequest(method, rawTarget, null, headers, Array.Empty<byte>(), remoteIp) { DeclaredBodyTooLarge = true };
        long cap = limit > 0 ? limit + 1 : 20L * 1024L * 1024L;
        byte[] bodyBytes;
        if (contentLength > 0)
        {
            long toRead = Math.Min(contentLength, cap);
            using var bodyMs = new MemoryStream((int)Math.Min(toRead, 1_048_576));
            if (alreadyRead > 0) bodyMs.Write(all, bodyStart, (int)Math.Min(alreadyRead, toRead));
            while (bodyMs.Length < toRead)
            {
                int want = (int)Math.Min(tmp.Length, toRead - bodyMs.Length);
                int n = await stream.ReadAsync(tmp.AsMemory(0, want), ct);
                if (n <= 0) break;
                bodyMs.Write(tmp, 0, n);
            }
            bodyBytes = bodyMs.ToArray();
        }
        else
        {
            bodyBytes = Array.Empty<byte>();
        }

        return new LynRequest(method, rawTarget, null, headers, bodyBytes, remoteIp);
    }

    private static async Task WriteHttpResponseAsync(NetworkStream stream, bool isHead, LynResponse res, CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {res.Status} {ReasonPhrase(res.Status)}\r\n");
        foreach (var kv in res.Headers)
        {
            if (kv.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
                || kv.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)) continue;
            sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
        }
        foreach (string cookie in res.SetCookies)
            sb.Append("Set-Cookie: ").Append(cookie).Append("\r\n");

        if (res.StreamHandler is not null && !isHead)
        {
            sb.Append("Connection: close\r\n\r\n");
            byte[] hBytes = Encoding.ASCII.GetBytes(sb.ToString());
            await stream.WriteAsync(hBytes, ct);
            await stream.FlushAsync(ct);
            await res.StreamHandler(stream, ct);
            return;
        }

        sb.Append($"Content-Length: {res.BodyBytes.Length}\r\n");
        sb.Append("Connection: close\r\n\r\n");
        byte[] hdrBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(hdrBytes, ct);
        if (!isHead && res.BodyBytes.Length > 0)
            await stream.WriteAsync(res.BodyBytes, ct);
        await stream.FlushAsync(ct);
    }

    private static int FindCrlfCrlf(byte[] buf, int len)
    {
        for (int i = 0; i <= len - 4; i++)
            if (buf[i] == 13 && buf[i + 1] == 10 && buf[i + 2] == 13 && buf[i + 3] == 10)
                return i;
        return -1;
    }

    private static string ReasonPhrase(int status) => status switch
    {
        200 => "OK",
        201 => "Created",
        204 => "No Content",
        301 => "Moved Permanently",
        302 => "Found",
        304 => "Not Modified",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        413 => "Payload Too Large",
        415 => "Unsupported Media Type",
        422 => "Unprocessable Entity",
        429 => "Too Many Requests",
        500 => "Internal Server Error",
        503 => "Service Unavailable",
        _ => "OK"
    };
}
