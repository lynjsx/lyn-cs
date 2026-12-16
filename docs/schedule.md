# Scheduled Tasks & Cron Runner (`LynSchedule`)

`Lyn.Schedule.LynSchedule` lets you define recurring jobs, callbacks, and shell commands using standard 5-field cron expressions (`minute hour day-of-month month day-of-week`) with built-in overlap protection.

---

## 1. Registering Scheduled Tasks

```csharp
using Lyn.Schedule;

// Fluent presets
LynSchedule.EveryMinute("heartbeat", () => { /* ping metrics */ });

LynSchedule.EveryFiveMinutes("sync-cache", () => { /* warm cache */ })
    .PreventOverlap(); // skips run if previous invocation is still executing

LynSchedule.Hourly("cleanup-sessions", minute: 15, () => { /* prune expired tokens */ });

LynSchedule.DailyAt("nightly-backup", "02:30", () => { /* run backup */ })
    .PreventOverlap();

LynSchedule.Weekly("weekly-digest", dayOfWeek: 1, "09:00", () => { /* Mondays 09:00 */ });

// Raw 5-field cron expression (supports *, */n, a-b, a,b)
LynSchedule.Cron("quarter-hour", "*/15 8-18 * * 1-5", () => { /* weekday business hours */ });

// Dispatch a durable LynQueue job on a schedule
LynSchedule.Job("monthly-invoices", "0 6 1 * *", "generate_invoices",
    new Dictionary<string, object?> { ["batch"] = true });

// Run an external command
LynSchedule.Command("vacuum-db", "0 4 * * 0", "sqlite3", "storage/app.sqlite VACUUM;");
```

---

## 2. Evaluating & Running Due Tasks

Programmatically:

```csharp
bool isMatch = LynSchedule.Matches("*/5 * * * *", DateTimeOffset.UtcNow);
var due = LynSchedule.DueTasks();
List<string> ranNames = LynSchedule.RunDue();
```

Via CLI (invoke from system `crontab` every minute, Kubernetes CronJob, or systemd timer):

```bash
./bin/lyncs schedule:list
./bin/lyncs schedule:run
```

Example crontab entry:

```cron
* * * * * cd /srv/my-app && /usr/local/bin/lyncs schedule:run >> /var/log/lyncs-cron.log 2>&1
```
