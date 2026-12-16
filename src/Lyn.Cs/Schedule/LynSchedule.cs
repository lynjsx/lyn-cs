using System.Collections.Concurrent;
using System.Diagnostics;
using Lyn.Queue;

namespace Lyn.Schedule;

/// <summary>
/// Zero-dependency 5-field Cron Task Scheduler (`lyncs schedule:list|run|work`) with overlap locks.
/// </summary>
public static class LynSchedule
{
    public sealed class ScheduledTask
    {
        public string Name { get; }
        public string Expression { get; }
        public Action Action { get; }
        public bool WithoutOverlapping { get; private set; }

        public ScheduledTask(string name, string expression, Action action)
        {
            Name = name;
            Expression = expression;
            Action = action;
        }

        public ScheduledTask PreventOverlap() { WithoutOverlapping = true; return this; }
    }

    private static readonly List<ScheduledTask> TaskList = new();
    private static readonly object LockObj = new();
    private static readonly ConcurrentDictionary<string, bool> RunningLocks = new(StringComparer.Ordinal);

    public static List<ScheduledTask> Tasks() { lock (LockObj) return new List<ScheduledTask>(TaskList); }

    public static ScheduledTask Cron(string name, string expression, Action action)
    {
        var t = new ScheduledTask(name, expression, action);
        lock (LockObj) TaskList.Add(t);
        return t;
    }

    public static ScheduledTask Call(string name, string expression, Action action) => Cron(name, expression, action);

    public static ScheduledTask Job(string name, string expression, string jobName, Dictionary<string, object?>? payload = null) =>
        Cron(name, expression, () => LynQueue.Dispatch(jobName, payload));

    public static ScheduledTask Command(string name, string expression, string fileName, string arguments = "") =>
        Cron(name, expression, () =>
        {
            using var p = Process.Start(new ProcessStartInfo(fileName, arguments) { UseShellExecute = false });
            p?.WaitForExit();
        });

    public static ScheduledTask EveryMinute(string name, Action action) => Cron(name, "* * * * *", action);
    public static ScheduledTask EveryFiveMinutes(string name, Action action) => Cron(name, "*/5 * * * *", action);
    public static ScheduledTask Hourly(string name, int minute, Action action) => Cron(name, $"{minute} * * * *", action);

    public static ScheduledTask DailyAt(string name, string hhmm, Action action)
    {
        string[] p = hhmm.Split(':', 2);
        return Cron(name, $"{int.Parse(p[1])} {int.Parse(p[0])} * * *", action);
    }

    public static ScheduledTask Weekly(string name, int dayOfWeek, string hhmm, Action action)
    {
        string[] p = hhmm.Split(':', 2);
        return Cron(name, $"{int.Parse(p[1])} {int.Parse(p[0])} * * {dayOfWeek}", action);
    }

    public static bool Matches(string expression, DateTimeOffset time)
    {
        string[] fields = expression.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5) return false;
        int dow = (int)time.DayOfWeek; // Sunday = 0 .. Saturday = 6
        int[] vals = { time.Minute, time.Hour, time.Day, time.Month, dow };
        for (int i = 0; i < 5; i++)
            if (!FieldMatches(fields[i], vals[i])) return false;
        return true;
    }

    public static List<ScheduledTask> DueTasks(DateTimeOffset? time = null)
    {
        var now = time ?? DateTimeOffset.Now;
        return Tasks().Where(t => Matches(t.Expression, now)).ToList();
    }

    public static List<string> RunDue(DateTimeOffset? time = null)
    {
        var ran = new List<string>();
        foreach (var t in DueTasks(time))
        {
            if (t.WithoutOverlapping && !RunningLocks.TryAdd(t.Name, true)) continue;
            try
            {
                t.Action();
                ran.Add(t.Name);
            }
            finally
            {
                if (t.WithoutOverlapping) RunningLocks.TryRemove(t.Name, out _);
            }
        }
        return ran;
    }

    public static void Reset()
    {
        lock (LockObj) TaskList.Clear();
        RunningLocks.Clear();
    }

    private static bool FieldMatches(string expr, int val)
    {
        foreach (string part in expr.Split(','))
        {
            if (part == "*") return true;
            if (part.StartsWith("*/", StringComparison.Ordinal))
            {
                int step = int.Parse(part[2..]);
                if (step > 0 && val % step == 0) return true;
            }
            else if (part.Contains('-'))
            {
                string[] r = part.Split('-', 2);
                if (val >= int.Parse(r[0]) && val <= int.Parse(r[1])) return true;
            }
            else if (int.Parse(part) == val) return true;
        }
        return false;
    }
}
