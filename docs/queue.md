# Durable Job Queue & Live Progress (`LynQueue`)

`Lyn.Queue.LynQueue` provides a disk-durable background job queue with priority ordering, delayed execution, `uniqueKey` deduplication, exponential retry backoff, dead-letter recovery, and **real-time UI progress streaming** through `LiveHub`.

---

## 1. Configuring & Defining Job Handlers

```csharp
using Lyn.Queue;

// Optional: persist jobs to a directory (survives restarts)
LynQueue.Configure("storage/queue");

// Define a handler (name, maxAttempts, callback)
LynQueue.Default().Define("generate_report", maxAttempts: 3, (payload, job) =>
{
    job.Progress(10, "Fetching records");
    var rows = LynDb.Table("orders").Get();

    job.Progress(60, $"Formatting {rows.Count} orders");
    // ... build CSV / PDF ...

    job.Progress(100, "Complete", new Dictionary<string, object?> { ["rows"] = rows.Count });
    return new Dictionary<string, object?> { ["rows"] = rows.Count };
});
```

---

## 2. Dispatching Jobs (Priority, Delay & Deduplication)

From C# startup code or directly inside any `.lyncs` server function (via `dispatch(...)`):

```csharp
// Basic dispatch (returns job ID)
string id = LynQueue.Dispatch("generate_report", new Dictionary<string, object?> { ["month"] = "2026-12" });

// Delayed, high-priority, deduplicated dispatch
string id2 = LynQueue.Default().Dispatch(
    name: "sync_billing",
    payload: new Dictionary<string, object?> { ["tenantId"] = 7 },
    delaySeconds: 30,
    priority: 10,
    uniqueKey: "sync_billing:tenant:7" // prevents duplicate pending jobs
);
```

---

## 3. Streaming Live Job Progress to `.lyncs` UI

Every `job.Progress(percent, message, result)` call automatically notifies `LiveHub`'s reserved `"jobs"` channel. Any component calling `live("jobs", jobProgress(jobId))` updates automatically in the browser:

```csharp
public string startReport() => dispatch("generate_report", dict("month", "2026-12"));

public LynNode ReportRunner() {
    string jobId = state("");
    var prog = live("jobs", jobProgress(jobId));

    return (
        <section>
            <button onClick={() => { jobId = startReport(); }}>Generate Report</button>
            {truthy(jobId) ? (
                <div>
                    <progress value={toInt(get(prog, "percent", 0))} max="100" />
                    <span>{get(prog, "percent", 0)}% — {get(prog, "message", "Queued")}</span>
                </div>
            ) : null}
        </section>
    );
}
```

---

## 4. Running Workers & Dead-Letter Recovery

Programmatically:

```csharp
LynQueue.Default().WorkNext();     // process one due job
int ran = LynQueue.WorkAll();      // drain all due jobs
var stats = LynQueue.Stats();      // queued, running, completed, failed
var failed = LynQueue.Default().Failed();
LynQueue.Default().Retry(jobId);   // re-queue a dead-letter job
```

Via the `lyncs` CLI:

```bash
./bin/lyncs queue:work --once
./bin/lyncs queue:status
./bin/lyncs queue:failed
./bin/lyncs queue:retry <job-id|all>
```
