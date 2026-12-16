# Scheduled Tasks & Cron Runner (`LynSchedule`)

**What You'll Learn:** How 5-field cron expressions work in plain English, how to schedule recurring C# callbacks, `LynQueue` background jobs, and shell commands with `Lyn.Schedule.LynSchedule`, how `.PreventOverlap()` prevents pile-ups when a task runs longer than a minute, and how to trigger due tasks from `crontab`, systemd, Kubernetes, or an in-process timer.

---

## Plain-English Mental Model: How Cron Works

Every web app eventually needs tasks that run on a clock rather than on a button click: pruning expired sessions every hour, backing up SQLite at 2:30 AM, or emailing a weekly digest every Monday morning.

A **5-field cron expression** specifies *when* a task is due using five space-separated slots:

```text
┌───────────── minute (0 - 59)
│ ┌───────────── hour (0 - 23)
│ │ ┌───────────── day of month (1 - 31)
│ │ │ ┌───────────── month (1 - 12)
│ │ │ │ ┌───────────── day of week (0 - 6, where 0 = Sunday, 1 = Monday, ..., 6 = Saturday)
│ │ │ │ │
* * * * *
```

### Supported Cron Syntax & Common Examples

`LynSchedule.Matches(expression, time)` supports `*` (any), `*/n` (every `n`), `a-b` (inclusive range), and `a,b` (comma-separated list):

| Expression | Meaning | Fluent Equivalent |
| --- | --- | --- |
| `* * * * *` | Every minute | `LynSchedule.EveryMinute(...)` |
| `*/5 * * * *` | Every 5 minutes (00, 05, 10, ...) | `LynSchedule.EveryFiveMinutes(...)` |
| `15 * * * *` | Hourly at `:15` past the hour | `LynSchedule.Hourly(..., minute: 15, ...)` |
| `30 2 * * *` | Daily at 02:30 | `LynSchedule.DailyAt(..., "02:30", ...)` |
| `0 9 * * 1` | Weekly on Mondays at 09:00 | `LynSchedule.Weekly(..., dayOfWeek: 1, "09:00", ...)` |
| `*/15 8-18 * * 1-5` | Every 15 minutes during weekday business hours (08:00–18:59, Mon–Fri) | `LynSchedule.Cron(...)` |
| `0 6 1 * *` | First day of every month at 06:00 | `LynSchedule.Cron(...)` |

---

## 1. Registering Scheduled Tasks

Register all your recurring tasks once during application startup:

```csharp
using Lyn.Cache;
using Lyn.Schedule;

// 1. Fluent time presets
LynSchedule.EveryMinute("heartbeat", () => {
    LynCache.Put("health:heartbeat", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
});

// 2. Overlap lock: skips if the previous run is still executing
LynSchedule.EveryFiveMinutes("warm-metrics", () => {
    LynCache.Forget("dashboard:stats");
}).PreventOverlap();

LynSchedule.Hourly("prune-temp-files", minute: 15, () => {
    // delete expired temporary files
});

LynSchedule.DailyAt("nightly-digest", "02:30", () => {
    // run nightly cleanup
}).PreventOverlap();

// DayOfWeek: 0 = Sunday, 1 = Monday, ..., 6 = Saturday
LynSchedule.Weekly("monday-summary", dayOfWeek: 1, "09:00", () => {
    // send weekly team report
});

// 3. Custom 5-field cron expression (Cron and Call are aliases)
LynSchedule.Cron("business-hours-sync", "*/15 8-18 * * 1-5", () => {
    // sync inventory during weekday business hours
});

// 4. Dispatch a durable LynQueue job automatically when due (recommended for slow work!)
LynSchedule.Job(
    name: "monthly-invoices",
    expression: "0 6 1 * *",
    jobName: "generate_invoices",
    payload: new Dictionary<string, object?> { ["batch"] = true }
);

// 5. Run an external CLI command
LynSchedule.Command(
    name: "vacuum-sqlite",
    expression: "0 4 * * 0",
    fileName: "sqlite3",
    arguments: "storage/app.sqlite VACUUM;"
).PreventOverlap();
```

> **Best Practice:** For tasks that take more than a few seconds or talk to external APIs (sending emails, generating reports, calling webhooks), use `LynSchedule.Job(...)` to enqueue a durable `LynQueue` job instead of blocking the scheduler loop. That way you automatically get retries, exponential backoff, and dead-letter visibility!

---

## 2. Evaluating & Running Due Tasks

### Programmatically (and in Tests)

Pass an explicit `DateTimeOffset` to `Matches`, `DueTasks`, and `RunDue` so you can unit-test any schedule deterministically without waiting for wall-clock time:

```csharp
var mondayMorning = new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

bool match = LynSchedule.Matches("0 9 * * 1", mondayMorning); // true
List<LynSchedule.ScheduledTask> due = LynSchedule.DueTasks(mondayMorning);
List<string> ranNames = LynSchedule.RunDue(mondayMorning);
```

### Running in Production

**Option A: In-process .NET background loop** (inside `Program.cs` alongside `DevServer` or ASP.NET Core):

```csharp
using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
_ = Task.Run(async () => {
    while (await timer.WaitForNextTickAsync()) {
        LynSchedule.RunDue();
    }
});
```

**Option B: System `crontab`, systemd timer, or Kubernetes `CronJob`** calling `./bin/lyncs schedule:run` once per minute:

```bash
# Inspect registered schedules
./bin/lyncs schedule:list

# Execute all tasks due for the current minute
./bin/lyncs schedule:run
```

Example Linux/macOS `crontab` entry:

```cron
* * * * * cd /srv/my-app && /usr/local/bin/lyncs schedule:run >> /var/log/lyncs-cron.log 2>&1
```

---

## `LynSchedule` API Reference

| Method | Behavior |
| --- | --- |
| `Cron(name, expr, action)` / `Call(...)` | Registers a 5-field cron callback |
| `Job(name, expr, jobName, payload?)` | Registers a cron task that dispatches a `LynQueue` job |
| `Command(name, expr, fileName, args = "")` | Registers a cron task running an external OS process |
| `EveryMinute` / `EveryFiveMinutes` / `Hourly` / `DailyAt` / `Weekly` | Readable preset helpers |
| `.PreventOverlap()` | Chains onto any `ScheduledTask` to acquire an atomic in-process lock |
| `Matches(expr, time)` | Returns `true` if `time` satisfies the 5-field expression |
| `DueTasks(time?)` / `RunDue(time?)` | Returns or executes all tasks matching `time` (defaults to `DateTimeOffset.Now`) |
| `Tasks()` / `Reset()` | Lists registered tasks / clears tasks and locks (for tests) |

---

## Common Mistakes & Troubleshooting

**My `Weekly` task ran on Tuesday instead of Monday**
`DayOfWeek` in .NET and standard cron starts at `0 = Sunday`, so `1 = Monday`, `2 = Tuesday`, ..., `6 = Saturday`.

**`DailyAt("backup", "2:30 PM", ...)` throws `FormatException`**
`DailyAt` and `Weekly` expect 24-hour `"HH:mm"` strings (for example `"14:30"` or `"02:30"`).

**A 6-field cron expression (with seconds) never triggers**
`LynSchedule` uses standard 5-field Unix cron (`minute hour day month dow`). Passing 6 fields returns `false` from `Matches(...)`.

**Slow scheduled task runs twice at the same time**
Chain `.PreventOverlap()` on any long-running task (or dispatch it via `LynSchedule.Job` with a `uniqueKey` in `LynQueue`).

---

## Practice Exercise (Try It Yourself)

1. Register a task `"weekday-standup"` with `LynSchedule.Cron("weekday-standup", "30 9 * * 1-5", () => ran++)`.
2. Test `LynSchedule.Matches("30 9 * * 1-5", ...)` against a Monday at `09:30` (expect `true`) and a Sunday at `09:30` (expect `false`).

---

## Next Steps

- [Durable Job Queue & Live Progress](queue.md) — offload scheduled work to durable retryable jobs.
- [Mail & Notifications](mail.md) — send scheduled digest emails.
- [CLI & Scaffolding (`lyncs`)](cli.md) — review `schedule:list` and `schedule:run`.
