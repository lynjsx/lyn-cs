# Caching (`LynCache`)

**What You'll Learn:** Why caching speeds up database-heavy pages, how to use `LynCache` (`Get`, `Put`, `Remember`, `Increment`, `Forget`, `Flush`), how to switch seamlessly between `MemoryStore`, `FileStore`, and pure-C# TCP RESP2 `RedisStore` without changing a single line of page code, and how to avoid stale-cache bugs.

---

## Mental Model: What Caching Solves

Imagine a homepage that runs 4 database `COUNT(*)` and `SUM(...)` queries on every page load. If 500 visitors load the page in one minute, your database runs 2,000 identical queries!

A **cache** saves the computed result under a string key (for example `"dashboard:stats"`) with a **TTL (Time-To-Live)** in seconds (for example `60`). For the next 60 seconds, all 500 visitors read the answer in microseconds — and the database only runs once.

---

## 1. The 3 Built-In Cache Backends

`Lyn.Cache.LynCache` ships three zero-NuGet-dependency stores implementing `LynCache.IStore`:

| Backend | Persistence | Multi-Server Shared? | Best Use Case |
| --- | --- | --- | --- |
| `MemoryStore` *(default)* | In-process RAM (clears on restart) | No | Local development, single-instance fast caching, unit tests |
| `FileStore` | JSON files on disk (`*.cache`) | Single host (shared disk) | Small single-server deployments where cache should survive restarts |
| `RedisStore` | Redis server (pure-C# TCP RESP2) | **Yes** | Multi-node production deployments and shared counters/rate limits |

---

## 2. Core Operations (`LynCache`)

Every cache operation works identically across all three stores:

```csharp
using Lyn.Cache;
using Lyn.Db;

// 1. Store a value for 5 minutes (300 seconds)
LynCache.Put("pricing:tiers", new List<object?> { "Starter", "Pro", "Enterprise" }, ttlSeconds: 300);

// 2. Read it back (returns null if missing or expired)
var tiers = LynCache.Get("pricing:tiers");

// 3. Read-through pattern: compute ONLY on cache miss, then store for 60s
var stats = LynCache.Remember("dashboard:stats", ttlSeconds: 60, () => {
    return new Dictionary<string, object?> {
        ["users"] = LynDb.Table("users").Count(),
        ["openTasks"] = LynDb.Table("tasks").Where("status", "todo").Count()
    };
});

// 4. Atomic counter (great for page views, download counters, custom throttling)
long views = LynCache.Increment("views:home", by: 1, ttlSeconds: 3600);

// 5. Invalidate a single key when underlying data changes
LynCache.Forget("dashboard:stats");

// 6. Clear the entire cache store
LynCache.Flush();
```

### Complete `LynCache` API Reference

| Method | Signature | Description |
| --- | --- | --- |
| `LynCache.Get(key)` | `object?` | Returns cached value, or `null` if missing or expired |
| `LynCache.Put(key, value, ttlSeconds = null)` | `object?` | Stores `value` (optional TTL in seconds) and returns `value` |
| `LynCache.Remember(key, ttlSeconds, loader)` | `object?` | Returns cached value if present; otherwise executes `loader()`, caches it, and returns it |
| `LynCache.Increment(key, by = 1, ttlSeconds = null)` | `long` | Atomically adds `by` (can be negative to decrement) and returns the new total |
| `LynCache.Forget(key)` | `void` | Removes one key immediately |
| `LynCache.Flush()` | `void` | Clears all entries in the active store |
| `LynCache.Use(store)` | `void` | Switches the active `IStore` backend globally |
| `LynCache.Reset()` | `void` | Resets back to a fresh `MemoryStore` (handy in tests) |

---

## 3. Using `LynCache` Inside a `.lyncs` Page

Because `Lyn.Cache` is automatically imported in every `.lyncs` file, you can call `LynCache.Remember` and `LynCache.Forget` directly in your pages and server functions:

```csharp
// ui/pages/stats.lyncs

public Dict loadStats() {
    return (Dict)LynCache.Remember("site:stats", ttlSeconds: 60, () => dict(
        "users", LynDb.Table("users").Count(),
        "tasks", LynDb.Table("tasks").Count(),
        "generatedAt", DateTime.UtcNow.ToString("HH:mm:ss 'UTC'")
    ))!;
}

public Dict refreshStats() {
    LynCache.Forget("site:stats");
    return loadStats();
}

public LynNode StatsPage() {
    Page.title("Cached Metrics");
    var stats = state(loadStats());

    return (
        <section class="card">
            <h1>Workspace Metrics (60s Cache)</h1>
            <p>Users: <strong>{get(stats, "users")}</strong></p>
            <p>Tasks: <strong>{get(stats, "tasks")}</strong></p>
            <p>Cached at: <code>{get(stats, "generatedAt")}</code></p>
            <button onClick={() => { stats = refreshStats(); }}>Invalidate &amp; Reload</button>
        </section>
    );
}
```

---

## 4. Configuring `FileStore` & Pure-C# `RedisStore`

Configure your backend once at startup based on environment variables:

```csharp
using Lyn.Cache;
using Lyn.Env;

string driver = LynEnv.Get("CACHE_DRIVER", "memory")!;

if (driver == "redis") {
    LynCache.Use(new LynCache.RedisStore(
        host: LynEnv.Get("REDIS_HOST", "127.0.0.1")!,
        port: LynEnv.GetInt("REDIS_PORT", 6379),
        password: LynEnv.Get("REDIS_PASSWORD"),
        prefix: LynEnv.Get("REDIS_PREFIX", "myapp:")!
    ));
} else if (driver == "file") {
    LynCache.Use(new LynCache.FileStore(".lyn-cache/store"));
} else {
    LynCache.Use(new LynCache.MemoryStore());
}
```

`RedisStore` speaks the Redis RESP2 protocol directly over .NET's built-in `TcpClient` (`AUTH`, `GET`, `SET`, `SETEX`, `INCRBY`, `EXPIRE`, `DEL`, `FLUSHDB`) with 2-second socket timeouts, a 10-second connect timeout, and zero external packages.

`FileStore` creates its folder so that only your app's user can read it (folder `0700`, files `0600` on Linux/macOS), because cached values can be private. A folder that already exists keeps its permissions: tighten it yourself if needed (`chmod 700 .lyn-cache/store`). Several processes on one machine can share the folder: `Increment` doesn't lose counts, and expired entries are removed as the store is written to.

With `FileStore` or `RedisStore` configured, `[RateLimit]`, the Admin login limits and the replay check of signed service calls also use the store, so they hold across processes. If it can't be reached, rate limits count per process again and signed service calls are refused.

---

## Common Mistakes & Troubleshooting

**Storing custom non-JSON C# objects in `FileStore` or `RedisStore`**
`FileStore` and `RedisStore` serialize values with `LynJson`. Always cache JSON-friendly types (`Dict`, `List<object?>`, `string`, numbers, `bool`) so your code works identically when moving from `MemoryStore` to `RedisStore`.

**Forgetting to call `LynCache.Forget(...)` after a write**
If you cache `"users:list"` for 5 minutes and a user signs up, the list will look outdated until the TTL expires unless your `createUser` function calls `LynCache.Forget("users:list")`.

**Calling `LynCache.Flush()` on a shared Redis database**
`RedisStore.Flush()` sends `FLUSHDB`, which clears **all** keys in that Redis logical DB — not just keys matching your prefix. In shared Redis environments, prefer targeted `LynCache.Forget(key)` calls or assign a dedicated Redis database.

**Passing milliseconds instead of seconds to `ttlSeconds`**
`ttlSeconds` is always in **seconds** (`60` = 1 minute, `3600` = 1 hour). Passing `60000` caches the entry for 16 hours!

---

## Practice Exercise (Try It Yourself)

1. Build a `ui/pages/hits.lyncs` page that increments `"hits:page"` with `LynCache.Increment("hits:page", 1)` on every server render and displays the total visit count.
2. Switch the backend to `new LynCache.FileStore(".lyn-cache/store")`, restart the server, and verify the counter survives the restart.

---

## Next Steps

- [Database, Migrations & ORM](database.md) — pair `LynCache.Remember` with `LynDb` queries.
- [Realtime `live()` Subscriptions](live.md) — live events, which stay in the server process that sent them (Redis passes them on to other programs only).
- [Durable Job Queue & Live Progress](queue.md) — warm caches asynchronously in background jobs.
