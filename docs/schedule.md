# Scheduled Tasks & Cron Runner (`LynSchedule`)

**What You'll Learn:** How 5-field cron expressions work in plain English, how to schedule recurring C# callbacks, `LynQueue` background jobs, and shell commands with `Lyn.Schedule.LynSchedule`, how `.PreventOverlap()` prevents pile-ups when a task runs longer than a minute, which time zone tasks run in (and what happens when the clocks change for daylight-saving time), and how to trigger due tasks from `crontab`, systemd, Kubernetes, or an in-process timer.

---

## Plain-English Mental Model: How Cron Works

Every web app eventually needs tasks that run on a clock rather than on a button click: pruning expired sessions every hour, backing up SQLite at 2:30 AM, or emailing a weekly digest every Monday morning.

A **5-field cron expression** specifies *when* a task is due using five space-separated slots:

```text
┌───────────── minute (0 - 59)
│ ┌───────────── hour (0 - 23)
│ │ ┌───────────── day of month (1 - 31)
│ │ │ ┌───────────── month (1 - 12)
│ │ │ │ ┌───────────── day of week (0 - 6, where 0 = Sunday, 1 = Monday, ..., 6 = Saturday; 7 also means Sunday)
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

// 5. Run an external CLI command (no shell; killed after timeoutSeconds, default 3600)
LynSchedule.Command(
    name: "vacuum-sqlite",
    expression: "0 4 * * 0",
    fileName: "sqlite3",
    arguments: "storage/app.sqlite VACUUM;",
    timeoutSeconds: 600
).PreventOverlap();
```

A `Command` task **fails** when the program is missing, exits with a non-zero code, or runs past `timeoutSeconds` (Lyn then kills it and everything it started). The error names the task and includes the first part of the program's error output. When the program itself ends but leaves another one running in the background, the task has ended too: Lyn doesn't wait for that one, and doesn't stop it.

`fileName` is looked up on `PATH`; a program that isn't there is looked for in the folder the app runs in.

> **Best Practice:** For tasks that take more than a few seconds or talk to external APIs (sending emails, generating reports, calling webhooks), use `LynSchedule.Job(...)` to enqueue a durable `LynQueue` job instead of blocking the scheduler loop. That way you automatically get retries, exponential backoff, and dead-letter visibility!

---

## 2. Evaluating & Running Due Tasks

### Programmatically (and in Tests)

Pass an explicit `DateTimeOffset` to `IsDue`, `DueTasks`, and `RunDue` so you can unit-test any schedule deterministically without waiting for wall-clock time. `DueTasks` and `RunDue` read the time in `LynSchedule.TimeZone` (your machine's zone unless you set one), so fix the zone in tests to get the same answer on every machine:

```csharp
LynSchedule.TimeZone = TimeZoneInfo.Utc;   // tests: same result on a laptop and in CI

var mondayMorning = new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

bool due = LynSchedule.IsDue("0 9 * * 1", mondayMorning);     // true (read in LynSchedule.TimeZone)
bool match = LynSchedule.Matches("0 9 * * 1", mondayMorning); // true (plain fields, no zone or DST rules)
List<LynSchedule.ScheduledTask> dueTasks = LynSchedule.DueTasks(mondayMorning);
List<string> ranNames = LynSchedule.RunDue(mondayMorning);
IReadOnlyList<string> failed = LynSchedule.LastFailures;      // tasks that threw in that RunDue
```

`RunDue` keeps going when one task throws or has a time that can't be read: it logs the error to stderr, runs the remaining tasks, and lists the failed names in `LynSchedule.LastFailures`. It returns only the names of tasks that finished.

---

## Time Zones & Daylight-Saving Time

A cron entry like `30 2 * * *` means "02:30 on the clock", so Lyn has to know **which** clock. It uses, in this order:

1. `LynSchedule.UseTimeZone("Europe/Berlin")` or `LynSchedule.TimeZone = ...` in your startup code,
2. the `LYN_SCHEDULE_TZ` environment variable (for example `LYN_SCHEDULE_TZ=America/New_York`; IANA or Windows zone ids),
3. otherwise the machine's local time zone.

With a zone that doesn't exist, no task runs, because it would run at another hour than you asked for. The app itself starts and goes on: each `RunDue` reports every task as failed with `unknown time zone '...'`, and Studio's **Schedules** and `lyncs schedule:list` show it at each task. Reading `LynSchedule.TimeZone` throws an `InvalidOperationException` then.

```csharp
// Startup: run "02:30" and "09:00" entries on New York time, wherever the server is
LynSchedule.UseTimeZone("America/New_York");
```

Twice a year, many zones change their clocks. Lyn follows the same rules as classic Unix cron:

| Clock change | Example (New York) | What happens |
| --- | --- | --- |
| **Clocks go back** (an hour happens twice) | 1 Nov 2026: 01:00-01:59 happens twice | An entry with a fixed minute and hour (`30 1 * * *`) runs **once**, in the first pass, not again in the repeated hour |
| **Clocks go forward** (an hour is skipped) | 8 Mar 2026: 02:00-02:59 never happens | An entry whose time was skipped (`30 2 * * *`) runs **late**, in the first minute after the jump (03:00), instead of not at all that day |
| Entries with `*` in the minute or hour | `*/15 * * * *` | Run on every real minute or hour, as usual (4 times in each pass of a repeated hour) |

`LynSchedule.IsDue(expression, instant, zone)` applies these rules (`DueTasks`, `RunDue` and `lyncs schedule:run` use it). `LynSchedule.Matches(expression, time)` only compares the fields of the time you pass, with no zone or DST rules.

> **Tip:** If your team is spread over several countries, consider `LYN_SCHEDULE_TZ=UTC`: UTC never changes its clocks, so no task is ever skipped or moved.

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
./bin/lyncs schedule:list my-app   # the tasks LynStartup registers
./bin/lyncs schedule:run my-app    # run what is due this minute (from crontab)
./bin/lyncs schedule:work my-app   # or: a foreground loop that runs due tasks every minute
```

Each command loads the app first (`LynStartup.Configure` runs), so it sees the tasks the app defines.

`schedule:run` prints `Ran: ...` for tasks that finished and `Failed: ...` for tasks that threw, and **exits with code `1` when any task failed**, so your cron log, systemd unit or Kubernetes `CronJob` shows the failure.

Example Linux/macOS `crontab` entry:

```cron
* * * * * cd /srv/my-app && /usr/local/bin/lyncs schedule:run . >> /var/log/lyncs-cron.log 2>&1
```

---

**Lyn Studio** (`/_lyn/studio` → **Activity** → **Schedules**) lists the tasks with their next and last run, and **Run now** runs one, in a process of its own under `lyncs serve`: see [Activity](studio-lsp-testing.md#activity-live-events-scheduled-tasks-and-mail).

---

## `LynSchedule` API Reference

| Method | Behavior |
| --- | --- |
| `Cron(name, expr, action)` / `Call(...)` | Registers a 5-field cron callback |
| `Job(name, expr, jobName, payload?)` | Registers a cron task that dispatches a `LynQueue` job |
| `Command(name, expr, fileName, args = "", timeoutSeconds = 3600)` | Registers a cron task running an external OS process (no shell); a missing program, non-zero exit code, or timeout fails the task |
| `EveryMinute` / `EveryFiveMinutes` / `Hourly` / `DailyAt` / `Weekly` | Readable preset helpers |
| `.PreventOverlap()` | Chains onto any `ScheduledTask` to acquire an atomic lock in this process. Two `schedule:run` processes at once don't know of each other: keep one scheduler |
| `IsDue(expr, instant, zone = null)` | Returns `true` if the entry should run in the minute containing `instant`, read in `zone` (default `TimeZone`) with the DST rules above |
| `Matches(expr, time)` | Returns `true` if the fields of `time` satisfy the 5-field expression (no zone or DST rules) |
| `DueTasks(time?)` / `RunDue(time?)` | Returns or executes all tasks due at `time` (defaults to now), using `IsDue` |
| `LastFailures` | Names of the tasks that failed in the last `RunDue`: they threw, or their expression can't be read |
| `TimeZone` / `UseTimeZone(id)` | Gets or sets the zone entries are read in (else `LYN_SCHEDULE_TZ`, else the machine's zone) |
| `Tasks()` / `Reset()` | Lists registered tasks / clears tasks, locks, the zone set in code, and `LastFailures` (for tests) |

---

## Common Mistakes & Troubleshooting

**My `Weekly` task ran on Tuesday instead of Monday**
`DayOfWeek` in .NET and standard cron starts at `0 = Sunday`, so `1 = Monday`, `2 = Tuesday`, ..., `6 = Saturday`.

**`DailyAt("backup", "2:30 PM", ...)` never runs**
`DailyAt` and `Weekly` expect 24-hour `"HH:mm"` strings (for example `"14:30"` or `"02:30"`). With anything else the task never runs, and it is reported like an expression that can't be read (see below).

**`the scheduled task '...' never runs` on stderr**
`LynSchedule` uses standard 5-field Unix cron (`minute hour day month dow`), in numbers. An expression that can't be read (6 fields, `0 25 * * *`, `MON`) matches no time: its task never runs, `RunDue` and `lyncs schedule:run` report it as failed, and Studio's **Schedules** says what is wrong with it. The other tasks run.

**My `02:30` backup ran at `03:00` one Sunday in March**
That was the night the clocks went forward: 02:30 did not exist, so Lyn ran the task in the first minute after the jump rather than skipping it. Use `LYN_SCHEDULE_TZ=UTC` if you'd rather never have that.

**My task ran at the wrong hour on the server**
The server's time zone is probably UTC while you meant local time. Set `LYN_SCHEDULE_TZ` (for example `Asia/Manila`) or call `LynSchedule.UseTimeZone(...)` at startup.

**`lyncs schedule:run` exits with code 1**
A task threw, a `Command` exited non-zero or timed out, or an expression can't be read. The `Failed: ...` line and the `[lyn] scheduled task '...' failed: ...` line on stderr name it.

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
