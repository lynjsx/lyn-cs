# Realtime `live()` Subscriptions (`LiveHub`)

Lyn C# gives any component real-time, server-pushed data updates with one line of C# — no WebSocket boilerplate, no Redux stores, and zero manual wiring.

---

## 1. Two Ways to Use `live()`

### A) Explicit Channel Name

```csharp
public List<Dict> listTasks() => LynDb.Table("tasks").OrderBy("id", "DESC").Get();

public Dict createTask(string title) {
    LynDb.Table("tasks").Insert(dict("title", title, "col", "todo"));
    liveNotify("tasks"); // broadcasts update to every subscribed client
    return dict("ok", true);
}

public LynNode Board() {
    var tasks = live("tasks", listTasks());
    return <ul>{map(tasks, t => <li key={get(t, "id")}>{get(t, "title")}</li>)}</ul>;
}
```

### B) Zero-Channel Auto-Tracking (`live(listTasks())`)

Omit the channel string completely and let Lyn auto-track every `LynDb` table and row ID queried during SSR:

```csharp
public LynNode TaskDetail(int id) {
    // Automatically subscribes to "tasks" and "tasks:{id}" via LiveHub.CaptureTrackedChannels!
    var task = live(getTask(id));
    return <h1>{get(task, "title")}</h1>;
}
```

Whenever `LynDb.Model` (with `.LiveChannel(...)`) or your server function calls `liveNotify("tasks")` or `liveNotify($"tasks:{id}")`, every subscribed browser re-fetches cleanly and patches only the changed DOM bindings.

---

## 2. Channel Allowlists & Per-User Authorization (Deny-by-Default)

Configure `LiveHub` on startup to control which channels clients may subscribe to and enforce authorization per user:

```csharp
var hub = app.Project.LiveHub;

// Allow static channels or prefix wildcards ("orders:*", "tasks.*")
hub.Allow("tasks", "announcements");

// Pattern-matched channel with custom per-user guard
hub.Channel("orders:*", (channel, user) =>
{
    if (user is not Dictionary<string, object?> u) return false;
    return u.GetValueOrDefault("role")?.ToString() == "admin"
        || channel == $"orders:{u.GetValueOrDefault("id")}";
});

// Optional global authorizer hook
hub.Authorize((channel, user) => channel != "internal" || user is not null);
```

> **Reserved channel:** `"jobs"` is reserved internally for `LynQueue` live progress (`job.Progress()` -> `jobProgress(jobId)`).

---

## 3. Transport Protocols: ETag `304`, Native SSE, Redis & Mercure

- **Single-node HTTP polling with ETag `304`**: `GET /_lyn/live?channels=tasks&cursor=12` computes an exact `ETag` per channel set and returns `304 Not Modified` with zero body bytes when unchanged.
- **Native Server-Sent Events (SSE)**: `GET /_lyn/live?stream=1&channels=tasks` opens a long-lived `text/event-stream` connection pushing live events instantaneously as `event: live`.
- **Multi-node Scale-Out with Redis (pure-C# TCP RESP2, zero NuGet deps)**:
  ```csharp
  app.Project.LiveHub.UseRedis(
      host: LynEnv.Get("REDIS_HOST", "127.0.0.1"),
      port: 6379,
      password: LynEnv.Get("REDIS_PASSWORD"),
      prefix: "lyn:live:"
  );
  ```
- **Multi-node Scale-Out with Mercure Hub (HTTP JWT)**:
  ```csharp
  app.Project.LiveHub.UseMercure(
      hubUrl: "https://mercure.example.com/.well-known/mercure",
      publisherJwt: LynEnv.Get("MERCURE_PUBLISHER_JWT", "")
  );
  ```
