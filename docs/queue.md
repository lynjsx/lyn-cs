# Durable Job Queue & Live Progress (`LynQueue`)

**What You'll Learn:** Why slow work belongs in a background job queue instead of an HTTP request, how to configure disk-durable jobs in `LynQueue`, how priority, delays, `uniqueKey` deduplication, and exponential retry backoff work, how to stream real-time `0–100%` job progress directly into a `.lyncs` progress bar via `LiveHub`, and how to inspect and retry failed jobs from the CLI or Lyn Studio.

---

## Plain-English Mental Model

Suppose a user clicks **Export 50,000 Orders to CSV**. If your server tries to run that query and write the file inside the HTTP request, the browser spins for 20 seconds or times out completely.

With a **background job queue**:
1. Your server function calls `dispatch("export_orders", dict("month", "2026-12"))` and **immediately** returns a unique `jobId` (e.g. `"job_8f3a..."`) in under 2 milliseconds.
2. `LynQueue` saves the job to disk (as `job_<id>.json`) so it survives crashes or server restarts.
3. A worker picks up the job, executes your handler, reports progress (`job.Progress(40, "Writing CSV")`), and retries with exponential backoff (`2s`, `4s`, `8s`...) if a temporary error occurs.
4. If all attempts fail, the job moves to the **dead-letter failed list** so you can inspect the error and re-queue it later with `Retry`.

---

## 1. Configuring Persistence & Defining Job Handlers

Configure an optional storage directory (for crash/restart durability) and register your job handlers at startup using `LynQueue.Define` or `LynQueue.Register`:

```csharp
using Lyn.Db;
using Lyn.Queue;
using Lyn.Storage;

// Persist jobs as JSON files inside storage/queue/ (survives restarts!)
LynQueue.Configure("storage/queue");

// Define a handler: (name, maxAttempts, (payload, job) => result)
LynQueue.Define("generate_report", maxAttempts: 3, (payload, job) => {
    string month = payload.GetValueOrDefault("month")?.ToString() ?? "2026-12";

    job.Progress(10, $"Fetching orders for {month}");
    var rows = LynDb.Table("orders").Get();

    job.Progress(60, $"Formatting {rows.Count} orders");
    string csv = "id,total\n" + string.Join("\n", rows.Select(r => $"{r["id"]},{r["total"]}"));
    LynStorage.Disk("local").Put($"reports/orders-{month}.csv", csv);

    var summary = new Dictionary<string, object?> {
        ["month"] = month,
        ["rows"] = rows.Count,
        ["file"] = $"reports/orders-{month}.csv"
    };
    job.Progress(100, "Report ready", summary);
    return summary;
});
```

`LynQueue.Register("send_welcome", (payload, job) => ..., maxAttempts: 3)` is an equivalent overload with `maxAttempts` defaulting to `3`.

---

## 2. Dispatching Jobs (Priority, Delay & Deduplication)

Dispatch jobs from C# startup code via `LynQueue.Dispatch(...)` or directly inside `.lyncs` server functions using the built-in `dispatch(...)` helper:

```csharp
// Basic dispatch -> returns "job_<32-hex-chars>"
string id1 = LynQueue.Dispatch(
    name: "generate_report",
    payload: new Dictionary<string, object?> { ["month"] = "2026-12" }
);

// Advanced dispatch: delay 30s, higher priority (runs ahead of priority 0), deduplicated by uniqueKey
string id2 = LynQueue.Dispatch(
    name: "sync_billing",
    payload: new Dictionary<string, object?> { ["tenantId"] = 7 },
    delaySeconds: 30,
    priority: 10,
    uniqueKey: "sync_billing:tenant:7"
);
```

- **Priority**: Ready jobs run highest `priority` first (`OrderByDescending`). Default is `0`.
- **Delayed execution**: Setting `delaySeconds: 30` sets `available_at` 30 seconds in the future; workers skip it until due.
- **`uniqueKey` deduplication**: If another `"queued"` or `"running"` job already holds the same `uniqueKey`, `Dispatch` returns the **existing** job ID instead of enqueueing a duplicate!

---

## 3. Streaming Live Progress Bars to `.lyncs` Components

Every time a job transitions state or calls `job.Progress(percent, message, result)`, `LynQueue` publishes a progress snapshot (`id`, `name`, `status`, `percent`, `message`, `attempts`, `error`, `result`) to **both** `"job:<id>"` and `"jobs"` on `LiveHub.Global`.

Remember to allow `"jobs"` on `LiveHub` at startup (since `"jobs"` is reserved by default):

```csharp
app.Project.LiveHub.Channel("jobs", (_, user) => user is not null);
```

Then build a live progress UI in `.lyncs`:

```csharp
// ui/pages/reports.lyncs

[Auth]
public string startMonthlyReport(string month = "2026-12") {
    return dispatch("generate_report", dict("month", month));
}

public Dict? pollJob(string id) => truthy(id) ? jobProgress(id) : null;

public LynNode ReportRunner() {
    Page.title("Monthly Reports");
    string jobId = state("");
    var prog = live("jobs", pollJob(jobId));

    int pct = toInt(get(prog, "percent", 0));
    string msg = str(get(prog, "message", "Queued"));
    string status = str(get(prog, "status", ""));

    return (
        <section class="card">
            <h1>Monthly Order Report</h1>
            <button onClick={() => { jobId = startMonthlyReport("2026-12"); }}>
                Generate December Report
            </button>
            {truthy(jobId) ? (
                <div style="margin-top:16px">
                    <progress value={pct} max="100" style="width:100%"></progress>
                    <p><strong>{pct}%</strong> — {msg} ({status})</p>
                </div>
            ) : null}
        </section>
    );
}
```

---

## 4. Running Workers, Retries & Dead-Letter Recovery

### Retry & Backoff Behavior

When a job handler throws an exception:
- If `attempts < max_attempts`, `LynQueue` keeps `status = "queued"`, sets `available_at = now + (2^attempts) seconds` (`2s`, `4s`, `8s`...), and records `"Retrying (1/3)"`.
- Once `attempts >= max_attempts`, `status` becomes `"failed"` (dead-letter state) with the exception message stored in `error`.
- `Progress`, `Stats` and live updates say only `"The job failed"`, in development too, because exception texts often contain paths or SQL. A text you write for visitors passes: `throw new LynErrors.HttpError("The file has no rows", 422)`. `LynQueue.Failed()`, Lyn Studio and the server log have the real reason.

### Several Workers on One Queue Folder

Several processes may share one queue folder on the same machine. They claim jobs under a file lock, so each job runs once, see each other's new jobs, and share `uniqueKey`s. If a job can't be marked as running on disk, it isn't run. The newest 1,000 completed jobs are kept.

```csharp
LynQueue.LeaseSeconds = 120;   // default 60; or: lyncs queue:work --lease=120
```

A claimed job is reserved for the lease, which its worker renews while the job runs. When a worker is killed the lease runs out and another worker takes the job again (it runs a second time, so make handlers safe to repeat); `LynQueue.Retry(id, force: true)` takes it back at once.

### Programmatic Worker & Inspection API

```csharp
// Process one due job (returns final progress snapshot or null if none due)
Dictionary<string, object?>? one = LynQueue.WorkNext();

// Drain all currently due jobs
int processedCount = LynQueue.WorkAll();

// Inspect one job or overall queue stats { queued, running, completed, failed, total, jobs }
Dictionary<string, object?>? snap = LynQueue.Progress(id1);
Dictionary<string, object?> stats = LynQueue.Stats();

// Inspect dead-letter failures and retry one
List<Dictionary<string, object?>> failed = LynQueue.Failed();
foreach (var f in failed) {
    LynQueue.Retry(f["id"]!.ToString()!);
}
```

### CLI & Lyn Studio Operations

```bash
./bin/lyncs queue:work my-app                    # a worker: runs jobs as they come, until Ctrl+C
./bin/lyncs queue:work my-app --stop-when-empty  # drain what is due, then exit (cron, CI)
./bin/lyncs queue:work my-app --once             # one job
./bin/lyncs queue:status my-app                  # JSON stats
./bin/lyncs queue:failed my-app                  # failed dead-letter jobs
./bin/lyncs queue:retry job_abc my-app           # re-queue one failed job (--force: one left running)
./bin/lyncs queue:retry all my-app
./bin/lyncs serve my-app --worker                # or work the queue inside the web process
```

The commands load the app first, as `serve` does (`LynStartup.Configure` runs), so they see the queue folder, job handlers and connections it sets up. Run them from the folder `serve` runs from, so relative paths such as `"storage/queue"` mean the same folder.

You can also work the queue, and retry or remove failed jobs, inside **Lyn Studio -> Database -> Queue** (`/_lyn/studio`).

---

## `LynQueue` API Reference

| Member | Behavior |
| --- | --- |
| `LynQueue.Configure(storageDir)` | Replaces default manager with disk-persisted manager at `storageDir` |
| `LynQueue.Define(name, maxAttempts, handler)` | Registers a job handler |
| `LynQueue.Register(name, handler, maxAttempts = 3)` | Convenience overload with default `maxAttempts: 3` |
| `LynQueue.Dispatch(name, payload, delaySeconds, priority, uniqueKey)` | Enqueues a job and returns its `job_...` ID |
| `LynQueue.Progress(id)` | Returns progress snapshot dictionary or `null` |
| `LynQueue.WorkNext(nowMs?)` / `LynQueue.WorkAll(nowMs?)` | Processes 1 or all due jobs (accepts `nowMs` override for deterministic tests!) |
| `LynQueue.Failed()` / `LynQueue.Retry(id)` | Lists dead-letter failed jobs / resets a failed job back to `"queued"`. Returns `false` for a job that hasn't failed; `Retry(id, force: true)` also takes one left `"running"` by a killed worker |
| `LynQueue.Stats()` | Returns counts and the 25 most recent job snapshots |
| `LynQueue.Default` | Property exposing the active `LynQueue.Manager` instance |
| `LynQueue.Reset()` | Resets to a fresh in-memory manager (for tests) |

---

## Common Mistakes & Troubleshooting

**`LynQueue.Default()` fails to compile (`Non-invocable member`)**
`LynQueue.Default` is a **property**, not a method! Either call the static shortcuts directly (`LynQueue.Define(...)`, `LynQueue.Dispatch(...)`, `LynQueue.Failed()`, `LynQueue.Retry(...)`) or write `LynQueue.Default.Define(...)` without parentheses.

**Queued jobs vanished when I restarted the server**
By default `LynQueue` runs in memory. Call `LynQueue.Configure("storage/queue")` at startup so every job is written to disk and reloaded automatically on restart. Job files can hold private data, so Lyn creates a new queue folder readable by your app's user only (`0700`, files `0600` on Linux/macOS); an existing folder keeps its permissions.

**`No queue handler registered for 'generate_report'`**
Make sure `LynQueue.Define("generate_report", ...)` runs before `WorkNext()` / `WorkAll()` processes the job, and check exact casing of the job name.

**A retried job did not run immediately in my unit test**
Failed jobs get exponential backoff (`2^attempts` seconds). In tests, pass a future timestamp to `LynQueue.WorkNext(nowMs: DateTimeOffset.UtcNow.AddSeconds(10).ToUnixTimeMilliseconds())` instead of calling `Thread.Sleep`!

---

## Practice Exercise (Try It Yourself)

1. Register a `"resize_photo"` handler with `maxAttempts: 2` that fails on `job.Attempts == 1` (throwing `new Exception("Transient timeout")`) and succeeds on `job.Attempts == 2` reporting `job.Progress(100, "Resized")`.
2. Dispatch it, call `LynQueue.WorkNext()`, verify status is `"queued"` with `"Retrying (1/2)"`, then call `LynQueue.WorkNext(DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeMilliseconds())` and verify status is `"completed"`.

---

## Next Steps

- [Scheduled Tasks & Cron](schedule.md) — dispatch recurring `LynQueue` jobs on a 5-field cron schedule.
- [Mail & Notifications](mail.md) — see how `LynMail.Queue(...)` uses `LynQueue` under the hood.
- [Realtime `live()` Subscriptions](live.md) — customize `LiveHub` guards for the `"jobs"` channel.
