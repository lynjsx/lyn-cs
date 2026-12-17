using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Lyn.Compiler;
using Lyn.Json;

namespace Lyn.Cache;

/// <summary>
/// Zero-dependency Cache supporting MemoryStore, FileStore, and pure-C# TCP RESP2 RedisStore.
/// </summary>
public static class LynCache
{
    public interface IStore
    {
        object? Get(string key);
        object? Put(string key, object? value, int? ttlSeconds = null);
        object? Remember(string key, int? ttlSeconds, Func<object?> loader)
        {
            object? v = Get(key);
            return v is not null ? v : Put(key, loader(), ttlSeconds);
        }
        long Increment(string key, long by = 1, int? ttlSeconds = null);
        void Forget(string key);
        void Flush();
    }

    private static IStore _store = new MemoryStore();

    public static IStore Store => _store;
    public static void Use(IStore custom) => _store = custom;
    public static void Reset() => _store = new MemoryStore();

    public static object? Get(string key) => _store.Get(key);
    public static object? Put(string key, object? value, int? ttlSeconds = null) => _store.Put(key, value, ttlSeconds);
    public static object? Remember(string key, int? ttlSeconds, Func<object?> loader) => _store.Remember(key, ttlSeconds, loader);
    public static long Increment(string key, long by = 1, int? ttlSeconds = null) => _store.Increment(key, by, ttlSeconds);
    public static void Forget(string key) => _store.Forget(key);
    public static void Flush() => _store.Flush();

    public sealed class MemoryStore : IStore
    {
        private sealed record Entry(object? Value, long? ExpMs);
        private readonly ConcurrentDictionary<string, Entry> _map = new(StringComparer.Ordinal);
        private readonly object _incLock = new();
        private long _lastSweep = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        public object? Get(string key)
        {
            if (!_map.TryGetValue(key, out var e)) return null;
            if (e.ExpMs.HasValue && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() > e.ExpMs.Value)
            {
                _map.TryRemove(key, out _);
                return null;
            }
            return e.Value;
        }

        public object? Put(string key, object? value, int? ttlSeconds = null)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long? exp = ttlSeconds.HasValue ? now + ttlSeconds.Value * 1000L : null;
            // An entry nobody asks for again would otherwise stay for good (keys often contain a user or address)
            long last = Interlocked.Read(ref _lastSweep);
            if (now - last > 60_000 && Interlocked.CompareExchange(ref _lastSweep, now, last) == last)
                foreach (var kv in _map)
                    if (kv.Value.ExpMs < now) _map.TryRemove(kv);
            _map[key] = new Entry(value, exp);
            return value;
        }

        public long Increment(string key, long by = 1, int? ttlSeconds = null)
        {
            lock (_incLock)
            {
                object? cur = Get(key);
                long next = (cur is int or long or double ? Convert.ToInt64(cur) : 0L) + by;
                Put(key, next, ttlSeconds);
                return next;
            }
        }

        public void Forget(string key) => _map.TryRemove(key, out _);
        public void Flush() => _map.Clear();
    }

    public sealed class FileStore : IStore
    {
        private readonly string _dir;
        private readonly object _lock = new();

        public FileStore(string dir)
        {
            _dir = Path.GetFullPath(dir);
            Lyn.Util.PrivateFiles.EnsureDir(_dir); // 0700: cached values may be private
        }

        private string FileFor(string key) => Path.Combine(_dir, FileCompiler.Sha1Hex(key) + ".cache");

        public object? Get(string key)
        {
            string p = FileFor(key);
            if (!File.Exists(p)) return null;
            try
            {
                var m = LynJson.ParseObject(File.ReadAllText(p, Encoding.UTF8));
                if (m.TryGetValue("exp", out var exp) && exp is not null
                    && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() > Convert.ToInt64(exp))
                {
                    File.Delete(p);
                    return null;
                }
                return m.GetValueOrDefault("val");
            }
            catch { return null; }
        }

        public object? Put(string key, object? value, int? ttlSeconds = null)
        {
            long? exp = ttlSeconds.HasValue ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + ttlSeconds.Value * 1000L : null;
            string json = LynJson.Stringify(new Dictionary<string, object?> { ["val"] = value, ["exp"] = exp });
            Lyn.Util.PrivateFiles.ReplaceAllText(FileFor(key), json);
            Sweep();
            return value;
        }

        private static readonly Regex ExpRe = new("\"exp\":([0-9]{1,18})\\}$", RegexOptions.CultureInvariant);
        private long _lastSweep;

        // Expired entries nobody asks for again would otherwise fill the disk: some are removed every minute
        private void Sweep()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long last = Interlocked.Read(ref _lastSweep);
            if (now - last < 60_000 || Interlocked.CompareExchange(ref _lastSweep, now, last) != last) return;
            Span<byte> tail = stackalloc byte[32];
            int left = 5_000;
            foreach (string f in Directory.EnumerateFiles(_dir, "*.cache"))
            {
                if (left-- == 0) return;
                try
                {
                    int n;
                    using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        s.Seek(-Math.Min(tail.Length, s.Length), SeekOrigin.End);
                        n = s.ReadAtLeast(tail, tail.Length, throwOnEndOfStream: false);
                    }
                    var m = ExpRe.Match(Encoding.ASCII.GetString(tail[..n]));
                    if (m.Success && long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) < now) File.Delete(f);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* another process has it */ }
            }
        }

        public long Increment(string key, long by = 1, int? ttlSeconds = null)
        {
            lock (_lock)
            {
                // Other processes count in the same files
                using var held = Lyn.Util.PrivateFiles.Lock(Path.Combine(_dir, ".lock"), TimeSpan.FromSeconds(10));
                object? cur = Get(key);
                long next = (cur is int or long or double ? Convert.ToInt64(cur) : 0L) + by;
                Put(key, next, ttlSeconds);
                return next;
            }
        }

        public void Forget(string key) { try { File.Delete(FileFor(key)); } catch { /* ignore */ } }

        public void Flush()
        {
            if (!Directory.Exists(_dir)) return;
            foreach (string f in Directory.EnumerateFiles(_dir, "*.cache"))
                try { File.Delete(f); } catch { /* ignore */ }
        }
    }

    /// <summary>Pure-C# TCP RESP2 Redis client (zero NuGet packages).</summary>
    public sealed class RedisStore : IStore
    {
        private readonly string _host;
        private readonly int _port;
        private readonly string? _password;
        private readonly string _prefix;

        public RedisStore(string host = "127.0.0.1", int port = 6379, string? password = null, string prefix = "lyn:")
        {
            _host = host;
            _port = port;
            _password = password;
            _prefix = prefix ?? "lyn:";
        }

        public object? Get(string key)
        {
            object? raw = Command("GET", _prefix + key);
            return raw is string s ? LynJson.Parse(s) : null;
        }

        public object? Put(string key, object? value, int? ttlSeconds = null)
        {
            string json = LynJson.Stringify(value);
            if (ttlSeconds.HasValue)
                Command("SETEX", _prefix + key, ttlSeconds.Value.ToString(), json);
            else
                Command("SET", _prefix + key, json);
            return value;
        }

        public long Increment(string key, long by = 1, int? ttlSeconds = null)
        {
            object? res = Command("INCRBY", _prefix + key, by.ToString());
            if (ttlSeconds.HasValue) Command("EXPIRE", _prefix + key, ttlSeconds.Value.ToString());
            return res is long l ? l : 0;
        }

        public void Forget(string key) => Command("DEL", _prefix + key);
        public void Flush() => Command("FLUSHDB");

        private object? Command(params string[] args)
        {
            using var client = Lyn.Util.OutboundHttp.ConnectTcp(_host, _port);
            client.ReceiveTimeout = 2000;
            client.SendTimeout = 2000;
            using var stream = client.GetStream();
            if (!string.IsNullOrEmpty(_password))
            {
                WriteResp(stream, "AUTH", _password);
                ReadResp(stream);
            }
            WriteResp(stream, args);
            return ReadResp(stream);
        }

        private static void WriteResp(NetworkStream stream, params string[] args)
        {
            var sb = new StringBuilder();
            sb.Append('*').Append(args.Length).Append("\r\n");
            foreach (string a in args)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(a);
                sb.Append('$').Append(bytes.Length).Append("\r\n").Append(a).Append("\r\n");
            }
            byte[] packet = Encoding.UTF8.GetBytes(sb.ToString());
            stream.Write(packet, 0, packet.Length);
            stream.Flush();
        }

        private static object? ReadResp(NetworkStream stream)
        {
            int prefix = stream.ReadByte();
            if (prefix < 0) return null;
            string line = ReadLine(stream);
            switch ((char)prefix)
            {
                case '+': return line;
                case '-': throw new InvalidOperationException("Redis error: " + line);
                case ':': return long.Parse(line);
                case '$':
                {
                    int len = int.Parse(line);
                    if (len < 0) return null;
                    byte[] buf = new byte[len];
                    int read = 0;
                    while (read < len)
                    {
                        int n = stream.Read(buf, read, len - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    stream.ReadByte();
                    stream.ReadByte();
                    return Encoding.UTF8.GetString(buf);
                }
                default: return line;
            }
        }

        private static string ReadLine(NetworkStream stream)
        {
            var bytes = new List<byte>();
            int b;
            while ((b = stream.ReadByte()) >= 0)
            {
                if (b == '\n') break;
                if (b != '\r') bytes.Add((byte)b);
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }
    }
}
