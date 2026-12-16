using System.Security.Cryptography;
using System.Text;
using Lyn.Json;
using Lyn.Runtime;

namespace Lyn.Queue;

/// <summary>
/// Durable zero-dependency Job Queue with priority, delayed jobs, uniqueKey deduplication,
/// exponential backoff retries, dead-letter failed tracking, and live UI progress broadcasting.
/// </summary>
public static class LynQueue
{
    private static readonly string[] ProgressKeys = { "id", "name", "status", "percent", "message", "attempts", "error", "result" };

    public sealed class JobContext
    {
        private readonly Manager _mgr;
        public string Id { get; }
        public string Name { get; }
        public Dictionary<string, object?> Payload { get; }
        public int Attempts { get; }

        internal JobContext(Manager mgr, Dictionary<string, object?> rec)
        {
            _mgr = mgr;
            Id = rec.GetValueOrDefault("id")?.ToString() ?? "";
            Name = rec.GetValueOrDefault("name")?.ToString() ?? "";
            Payload = rec.GetValueOrDefault("payload") as Dictionary<string, object?> ?? new Dictionary<string, object?>();
            Attempts = Convert.ToInt32(rec.GetValueOrDefault("attempts") ?? 0);
        }

        public void Progress(int percent, string message, object? result = null)
        {
            int pct = Math.Clamp(percent, 0, 100);
            _mgr.UpdateProgress(Id, pct, message, pct >= 100 ? "completed" : "running", result);
        }
    }

    private sealed record HandlerSpec(Func<Dictionary<string, object?>, JobContext, object?> Handler, int MaxAttempts);

    public sealed class Manager
    {
        private readonly object _lock = new();
        private readonly string? _storageDir;
        private readonly Dictionary<string, HandlerSpec> _handlers = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, object?>> _jobs = new(StringComparer.Ordinal);
        private readonly List<string> _order = new();

        public Manager(string? storageDir = null)
        {
            _storageDir = storageDir;
            if (!string.IsNullOrEmpty(_storageDir))
            {
                Lyn.Util.PrivateFiles.EnsureDir(_storageDir); // 0700: job payloads may be private
                LoadPersisted();
            }
        }

        public void Define(string name, int maxAttempts, Func<Dictionary<string, object?>, JobContext, object?> handler)
        {
            lock (_lock) _handlers[name] = new HandlerSpec(handler, Math.Max(1, maxAttempts));
        }

        public string Dispatch(string name, Dictionary<string, object?>? payload = null, long delaySeconds = 0, int priority = 0, string? uniqueKey = null)
        {
            lock (_lock)
            {
                if (!string.IsNullOrEmpty(uniqueKey))
                {
                    foreach (var existing in _jobs.Values)
                    {
                        string st = existing.GetValueOrDefault("status")?.ToString() ?? "";
                        if (st is "queued" or "running" && string.Equals(existing.GetValueOrDefault("unique_key")?.ToString(), uniqueKey, StringComparison.Ordinal))
                            return existing["id"]!.ToString()!;
                    }
                }

                string id = "job_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                _handlers.TryGetValue(name, out var spec);
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var rec = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = id,
                    ["name"] = name,
                    ["payload"] = payload ?? new Dictionary<string, object?>(),
                    ["priority"] = priority,
                    ["unique_key"] = uniqueKey,
                    ["status"] = "queued",
                    ["percent"] = 0,
                    ["message"] = "Queued",
                    ["attempts"] = 0,
                    ["max_attempts"] = spec?.MaxAttempts ?? 3,
                    ["available_at"] = now + delaySeconds * 1000L,
                    ["created_at"] = now,
                    ["error"] = null,
                    ["result"] = null
                };
                _jobs[id] = rec;
                _order.Add(id);
                Persist(rec);
                Publish(rec);
                return id;
            }
        }

        public void UpdateProgress(string id, int percent, string? message, string? status, object? result = null)
        {
            lock (_lock)
            {
                if (!_jobs.TryGetValue(id, out var rec)) return;
                rec["percent"] = percent;
                if (message is not null) rec["message"] = message;
                if (status is not null) rec["status"] = status;
                if (result is not null) rec["result"] = result;
                Persist(rec);
                Publish(rec);
            }
        }

        public Dictionary<string, object?>? Progress(string id)
        {
            lock (_lock)
            {
                if (!_jobs.TryGetValue(id, out var rec)) return null;
                var outMap = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (string k in ProgressKeys) outMap[k] = rec.GetValueOrDefault(k);
                return outMap;
            }
        }

        public Dictionary<string, object?>? WorkNext(long? nowMs = null)
        {
            long now = nowMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Dictionary<string, object?>? rec = null;
            HandlerSpec? spec = null;

            lock (_lock)
            {
                var ready = _order
                    .Select(id => _jobs.GetValueOrDefault(id))
                    .Where(j => j is not null && j.GetValueOrDefault("status")?.ToString() == "queued"
                        && Convert.ToInt64(j.GetValueOrDefault("available_at") ?? 0) <= now)
                    .OrderByDescending(j => Convert.ToInt32(j!.GetValueOrDefault("priority") ?? 0))
                    .FirstOrDefault();

                if (ready is null) return null;
                rec = ready;
                string name = rec["name"]?.ToString() ?? "";
                _handlers.TryGetValue(name, out spec);
                rec["status"] = "running";
                rec["attempts"] = Convert.ToInt32(rec["attempts"] ?? 0) + 1;
                rec["message"] = "Running";
                Persist(rec);
                Publish(rec);
            }

            try
            {
                if (spec is null) throw new InvalidOperationException($"No queue handler registered for '{rec["name"]}'");
                var ctx = new JobContext(this, rec);
                object? result = spec.Handler(ctx.Payload, ctx);
                lock (_lock)
                {
                    rec["status"] = "completed";
                    rec["percent"] = 100;
                    rec["message"] = "Completed";
                    rec["result"] = result;
                    rec["error"] = null;
                    Persist(rec);
                    Publish(rec);
                    return Progress(rec["id"]!.ToString()!);
                }
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    int attempts = Convert.ToInt32(rec["attempts"] ?? 1);
                    int maxAttempts = Convert.ToInt32(rec["max_attempts"] ?? 3);
                    rec["error"] = ex.Message;
                    if (attempts < maxAttempts)
                    {
                        long backoffMs = (long)Math.Pow(2, attempts) * 1000L;
                        rec["status"] = "queued";
                        rec["available_at"] = now + backoffMs;
                        rec["message"] = $"Retrying ({attempts}/{maxAttempts})";
                    }
                    else
                    {
                        rec["status"] = "failed";
                        rec["message"] = "Failed: " + ex.Message;
                    }
                    Persist(rec);
                    Publish(rec);
                    return Progress(rec["id"]!.ToString()!);
                }
            }
        }

        public int WorkAll(long? nowMs = null)
        {
            int count = 0;
            while (WorkNext(nowMs) is not null) count++;
            return count;
        }

        public List<Dictionary<string, object?>> Failed()
        {
            lock (_lock)
                return _jobs.Values.Where(j => j.GetValueOrDefault("status")?.ToString() == "failed")
                    .Select(j => Progress(j["id"]!.ToString()!)!).ToList();
        }

        public bool Retry(string id)
        {
            lock (_lock)
            {
                if (!_jobs.TryGetValue(id, out var rec)) return false;
                rec["status"] = "queued";
                rec["attempts"] = 0;
                rec["error"] = null;
                rec["percent"] = 0;
                rec["message"] = "Re-queued";
                rec["available_at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                Persist(rec);
                Publish(rec);
                return true;
            }
        }

        public Dictionary<string, object?> Stats()
        {
            lock (_lock)
            {
                int queued = 0, running = 0, completed = 0, failed = 0;
                foreach (var j in _jobs.Values)
                {
                    switch (j.GetValueOrDefault("status")?.ToString())
                    {
                        case "queued": queued++; break;
                        case "running": running++; break;
                        case "completed": completed++; break;
                        case "failed": failed++; break;
                    }
                }
                var recent = _order.TakeLast(25).Reverse().Select(id => Progress(id)).Where(p => p is not null).ToList();
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["queued"] = queued,
                    ["running"] = running,
                    ["completed"] = completed,
                    ["failed"] = failed,
                    ["total"] = _jobs.Count,
                    ["jobs"] = recent
                };
            }
        }

        private void Persist(Dictionary<string, object?> rec)
        {
            if (string.IsNullOrEmpty(_storageDir)) return;
            try
            {
                string file = Path.Combine(_storageDir, rec["id"] + ".json");
                Lyn.Util.PrivateFiles.WriteAllText(file, LynJson.Stringify(rec));
            }
            catch { /* ignore */ }
        }

        private void LoadPersisted()
        {
            if (string.IsNullOrEmpty(_storageDir) || !Directory.Exists(_storageDir)) return;
            foreach (string f in Directory.EnumerateFiles(_storageDir, "job_*.json").OrderBy(x => x, StringComparer.Ordinal))
            {
                try
                {
                    var rec = LynJson.ParseObject(File.ReadAllText(f, Encoding.UTF8));
                    string? id = rec.GetValueOrDefault("id")?.ToString();
                    if (!string.IsNullOrEmpty(id))
                    {
                        _jobs[id] = rec;
                        _order.Add(id);
                    }
                }
                catch { /* ignore */ }
            }
        }

        private static void Publish(Dictionary<string, object?> rec)
        {
            string id = rec.GetValueOrDefault("id")?.ToString() ?? "";
            var snap = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (string k in ProgressKeys) snap[k] = rec.GetValueOrDefault(k);
            LiveHub.Global.Notify("job:" + id, snap);
            LiveHub.Global.Notify("jobs", snap);
        }
    }

    private static Manager _default = new();

    public static Manager Default => _default;
    public static void Configure(string? storageDir) => _default = new Manager(storageDir);
    public static void Reset() => _default = new Manager();

    public static void Define(string name, int maxAttempts, Func<Dictionary<string, object?>, JobContext, object?> handler) =>
        _default.Define(name, maxAttempts, handler);
    public static void Register(string name, Func<Dictionary<string, object?>, JobContext, object?> handler, int maxAttempts = 3) =>
        _default.Define(name, maxAttempts, handler);
    public static string Dispatch(string name, Dictionary<string, object?>? payload = null, long delaySeconds = 0, int priority = 0, string? uniqueKey = null) =>
        _default.Dispatch(name, payload, delaySeconds, priority, uniqueKey);
    public static Dictionary<string, object?>? Progress(string id) => _default.Progress(id);
    public static Dictionary<string, object?>? WorkNext(long? nowMs = null) => _default.WorkNext(nowMs);
    public static int WorkAll(long? nowMs = null) => _default.WorkAll(nowMs);
    public static List<Dictionary<string, object?>> Failed() => _default.Failed();
    public static bool Retry(string id) => _default.Retry(id);
    public static Dictionary<string, object?> Stats() => _default.Stats();
}
