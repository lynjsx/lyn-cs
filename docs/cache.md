# Caching (`LynCache`)

`Lyn.Cache.LynCache` provides a unified, zero-dependency cache facade with three built-in backends:

1. **`MemoryStore`** *(default)* — thread-safe in-process `ConcurrentDictionary` with TTL expiration.
2. **`FileStore`** — disk-backed JSON cache persisted across process restarts.
3. **`RedisStore`** — pure-C# TCP RESP2 Redis client (`AUTH`, `GET`, `SET`, `SETEX`, `INCRBY`, `EXPIRE`, `DEL`, `FLUSHDB`) with zero NuGet packages.

---

## 1. Basic Usage

```csharp
using Lyn.Cache;

// Store for 5 minutes (300 seconds)
LynCache.Put("pricing:tiers", tiers, ttlSeconds: 300);

// Retrieve (returns null if missing or expired)
var cached = LynCache.Get("pricing:tiers");

// Read-through cache
var stats = LynCache.Remember("dashboard:stats", ttlSeconds: 60, () =>
{
    return new Dictionary<string, object?>
    {
        ["users"] = LynDb.Table("users").Count(),
        ["tasks"] = LynDb.Table("tasks").Count()
    };
});

// Atomic counter (great for rate limits and metrics)
long hits = LynCache.Increment("views:home", by: 1, ttlSeconds: 3600);

// Evict one key or clear store
LynCache.Forget("pricing:tiers");
LynCache.Flush();
```

---

## 2. Switching Backends

```csharp
// File-backed cache (survives restarts)
LynCache.Use(new LynCache.FileStore(".lyn-cache/store"));

// Pure-C# TCP Redis cache (multi-node horizontal scaling)
LynCache.Use(new LynCache.RedisStore(
    host: LynEnv.Get("REDIS_HOST", "127.0.0.1"),
    port: int.Parse(LynEnv.Get("REDIS_PORT", "6379")),
    password: LynEnv.Get("REDIS_PASSWORD"),
    prefix: "myapp:"
));
```
