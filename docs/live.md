# Realtime `live()` Subscriptions (`LiveHub`)

**What You'll Learn:** How to make any `.lyncs` component update automatically across every open browser tab when data changes on the server — using a single line of C# (`live(...)`), with zero WebSocket boilerplate, built-in deny-by-default channel authorization, ETag `304` + native Server-Sent Events (SSE), and what happens with more than one server.

---

## Plain-English Mental Model

In a normal web app, if Alice creates a task on a shared board, Bob does not see it until he hits Refresh. Building real-time sync manually usually means managing WebSocket servers, reconnect loops, auth tokens, and client cache invalidation.

With Lyn C#, you replace `state(...)` with **`live(...)`**:
1. During SSR, Lyn renders the initial data immediately and records the current `LiveHub` cursor plus which channel(s) the component watches.
2. In the browser, `live.js` listens to `GET /_lyn/live` (via native SSE streaming or efficient ETag `304 Not Modified` polling).
3. Whenever any server action mutates data and triggers `liveNotify(...)` (or writes through `LynDb`), `LiveHub` advances its cursor and pushes an update. Writes inside `LynDb.Transaction(...)` notify only after the transaction commits, and not at all if it rolls back, so browsers never show a row that was undone.
4. Every subscribed browser re-fetches the fresh data via RPC and patches only the changed DOM nodes.

---

## 1. Two Ways to Use `live()`

### Option A: Explicit Channel Name (`live("channel", fn())`)

Best when your data comes from an in-memory store, external API, or custom grouping (like `"chat:room-4"` or `"tasks"`):

```csharp
// ui/pages/live_board.lyncs

public List<Dict> listTasks() =>
    LynDb.Table("tasks").OrderBy("id", "DESC").Get();

public Dict addTask(string title) {
    var clean = validate(dict("title", trim(title)), stringMap("title", "required|min:2|max:120"));
    long id = LynDb.Table("tasks").Insert(dict("title", clean["title"], "col", "todo"));
    liveNotify("tasks", dict("action", "create", "id", id));
    return dict("ok", true, "id", id);
}

public LynNode LiveBoard() {
    Page.title("Live Sprint Board");
    var tasks = live("tasks", listTasks());
    string draft = state("");

    return (
        <section class="card">
            <h1>Live Tasks ({size(tasks)})</h1>
            <form onSubmit={e => {
                e.preventDefault();
                if (size(trim(draft)) > 0) {
                    addTask(draft);
                    draft = "";
                }
            }}>
                <input value={draft} placeholder="Add a live task..." onInput={e => { draft = e.target.value; }} />
                <button type="submit">Add</button>
            </form>
            <ul>
                {map(tasks, t => <li key={get(t, "id")}>{get(t, "title")} ({get(t, "col")})</li>)}
            </ul>
        </section>
    );
}
```

### Option B: Zero-Channel Auto-Tracking (`live(fn())`)

When your loader queries `LynDb`, omit the channel name completely! During SSR, Lyn wraps `getTask(id)` inside `LiveHub.CaptureTrackedChannels(...)`:
- Every `LynDb.Table("tasks").Get()` / `Count()` automatically subscribes to `"table:tasks"`.
- Every `LynDb.Table("tasks").Where("id", id).First()` (or `.Find(id)`) automatically subscribes to **both** `"table:tasks"` and `"table:tasks:{id}"`.
- Every `LynDb.Table("tasks").Insert(...)`, `.Update(...)`, and `.Delete()` automatically notifies `"table:tasks"` (and `"table:tasks:{id}"` when filtering by `id`)!

```csharp
// ui/pages/tasks/[id].lyncs

public Dict? getTask(int id) => LynDb.Table("tasks").Find(id);

public LynNode TaskDetail(int id) {
    // Automatically subscribes to "table:tasks" and "table:tasks:{id}"!
    var task = live(getTask(id));
    if (task is null) {
        Page.notFound();
        return rawHtml("");
    }
    Page.title(str(get(task, "title")));

    return (
        <article class="card">
            <h1>{get(task, "title")}</h1>
            <p>Status: <strong>{get(task, "status")}</strong></p>
        </article>
    );
}
```

### Where Does Each Line Run?

| Line | Runs On | What Happens |
| --- | --- | --- |
| `var tasks = live("tasks", listTasks());` | Server SSR -> Browser | Runs `listTasks()` on server; embeds initial JSON + `{ channels, rpc: "listTasks", args, cursor }` |
| `liveNotify("tasks", ...)` | Server RPC / Endpoint | Increments `LiveHub.Cursor`, appends event to ring buffer (500 events), publishes to Redis/Mercure if enabled |
| Browser receives cursor change | Browser (`live.js` + `server.js`) | Calls `POST /_lyn/rpc` for `listTasks` and patches reactive bindings cleanly |

---

## 2. Channel Allowlists & Per-User Authorization

In development, `LiveHub` permits non-reserved channels by default for fast prototyping. In production — or whenever your app has private per-user channels — lock down subscriptions with `Allow`, `Channel`, and `Authorize`. Calling `Allow(...)` or `Channel(...)` switches the hub to **deny-by-default** mode:

```csharp
using Lyn.Runtime;

var hub = app.Project.LiveHub;

// 1. Allow public broadcast channels (switches hub to deny-by-default!)
hub.Allow("tasks", "table:tasks", "announcements");

// 2. Pattern-matched channel with per-user authorization guard ("orders" or "orders:*")
hub.Channel("orders:*", (channel, user) => {
    if (user is not Dictionary<string, object?> u) return false;
    string? role = u.GetValueOrDefault("role")?.ToString();
    string? uid = u.GetValueOrDefault("id")?.ToString();
    return role == "admin" || channel == $"orders:{uid}";
});

// 3. Optional global authorizer checked for channels without a specific guard
hub.Authorize((channel, user) => {
    if (channel.StartsWith("internal:", StringComparison.Ordinal)) return user is not null;
    return true;
});
```

> **Security & Reserved Channels:**
> - `"jobs"` is in `LiveHub.Reserved` (used by `LynQueue` live progress). Even before calling `Allow(...)`, `"jobs"` is **denied by default** until you explicitly register `hub.Allow("jobs")` or `hub.Channel("jobs", (ch, user) => user != null)`.
> - Clients may subscribe to at most **50 channels** per `/_lyn/live` request (otherwise HTTP `400`).
> - Unauthorized channel subscriptions return HTTP `403 Channel '...' not allowed`.

---

## 3. Protocols & Several Servers (ETag `304`, SSE, Redis & Mercure)

### Single-Node Modes (Built-In)

1. **ETag `304 Not Modified` Polling**:
   `GET /_lyn/live?channels=tasks&since=12` returns `{ "cursor": 12, "events": [...] }` with a deterministic `ETag` header. When the client sends `If-None-Match` and nothing changed, Lyn returns `304 Not Modified` with `0` body bytes.
2. **Native Server-Sent Events (SSE)**:
   `GET /_lyn/live?stream=1&channels=tasks` (or sending `Accept: text/event-stream`) streams live `event: init` and `event: update` frames over HTTP/1.1 (`Content-Type: text/event-stream; charset=utf-8`, `X-Accel-Buffering: no`). Add `&oneshot=1` in tests to read the initial SSE frame without blocking.

### Multi-Node Scale-Out Transports (Zero NuGet Packages)

An event reaches the browsers that are connected to the server process that sent it. Browsers on another process don't get it, not even with Redis or Mercure: these two transports only **send** every event on, for other programs to read, and Lyn receives nothing from them. With more than one server process, keep a browser on one server (sticky sessions), run the pages that use `live()` in a single process, or write a transport that also receives (below). A page that is loaded again always shows what the database has.

```csharp
using Lyn.Env;

// Option 1: Pure-C# TCP RESP2 Redis PUBLISH transport
app.Project.LiveHub.UseRedis(
    host: LynEnv.Get("REDIS_HOST", "127.0.0.1")!,
    port: LynEnv.GetInt("REDIS_PORT", 6379),
    password: LynEnv.Get("REDIS_PASSWORD"),
    prefix: "lyn:live:"
);

// Option 2: Pure-C# HTTP Mercure Hub JWT transport (publishes to topic "lyn/<channel>")
app.Project.LiveHub.UseMercure(
    hubUrl: LynEnv.Require("MERCURE_HUB_URL"),
    publisherJwt: LynEnv.Require("MERCURE_PUBLISHER_JWT")
);
```

In development, Lyn Studio (`/_lyn/studio` → **Activity** → **Live Hub**) shows the channels and the latest events of this server process, and sends one.

To receive the events of other servers too, implement `ILiveTransport` and give it to `UseTransport(...)`. `Publish` sends an event on. Receive in the background, and keep the last few hundred events. `Poll(afterCursor, channels)` returns those of the other servers with a higher `id`, as dictionaries with `id`, `channel`, `payload` and `ts`. It is called for every browser that asks, so it answers from memory. `id` is a number of this server, not one from the sender: the time in milliseconds at which it received the event, or one more than the last `id` and the hub's `Cursor` when that is higher. A browser that already heard something newer never asks for an older number again.

---

## `LiveHub` API Reference

| Method | Behavior |
| --- | --- |
| `live(loaderCall)` / `live("ch", loaderCall)` | Reactive `.lyncs` subscription (1-arg auto-tracks `LynDb` tables/rows; 2-arg uses explicit channel) |
| `liveNotify(channel, payload = null)` | Broadcasts an event to `channel` from `.lyncs` (`LiveHub.Notify`) |
| `hub.Allow(params string[] channels)` | Enables deny-by-default mode and allows the named channels or `prefix:*` |
| `hub.Channel(pattern, guard)` | Allows `pattern` (`"orders"` or `"orders:*"`) and attaches a `(channel, user) => bool` guard |
| `hub.Authorize(check)` | Sets fallback global `(channel, user) => bool` authorizer |
| `hub.UseRedis(...)` / `hub.UseMercure(...)` / `hub.UseTransport(...)` | Sends every event on to other programs; only a transport of your own can also receive |
| `hub.Stats()` | Returns `{ cursor, channels, events }` |

---

## Common Mistakes & Troubleshooting

**`HTTP 403 Channel 'table:tasks' not allowed` after calling `hub.Allow("tasks")`**
Remember that 1-argument `live(listTasks())` auto-tracks `LynDb` tables under the `"table:<name>"` channel prefix (`"table:tasks"` and `"table:tasks:42"`). When using `Allow(...)`, include `"table:tasks"` (which also permits `"table:tasks:*"` row channels automatically!).

**`live("jobs", jobProgress(id))` gets HTTP `403`**
`"jobs"` is reserved in `LiveHub.Reserved`. Explicitly allow it with `app.Project.LiveHub.Channel("jobs", (_, user) => user is not null);` (or `Allow("jobs")` in dev).

**My UI updates for me, but not for another open browser tab**
If your server method updates an in-memory `List<Dict>` instead of `LynDb`, call `liveNotify("tasks")` after mutating the list so `LiveHub` knows to wake up other tabs.

**Behind Nginx, SSE updates arrive all at once after 25 seconds**
Ensure Nginx respects `X-Accel-Buffering: no` (which Lyn sends automatically) or set `proxy_buffering off;` on the `/_lyn/live` location block.

---

## Practice Exercise (Try It Yourself)

1. Open `examples/taskboard` in two browser windows side by side (`./bin/lyncs serve --dir examples/taskboard --port 8080`).
2. Add or drag a task in Window 1 and watch Window 2 update automatically.
3. Open **Lyn Studio** (`/_lyn/studio`) -> **Profiler** and look at a `moveTask` request: the server function that wakes the other window.

---

## Next Steps

- [Durable Job Queue & Live Progress](queue.md) — stream background job progress bars over `LiveHub`.
- [Database, Migrations & ORM](database.md) — pair `LynDb.Model.LiveChannel(...)` with `live()`.
- [Microservices, `--split` Mode & Events](microservices.md) — combine live updates with domain events.
