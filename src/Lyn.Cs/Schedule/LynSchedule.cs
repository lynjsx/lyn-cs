using System.Collections.Concurrent;
using System.Diagnostics;
using Lyn.Queue;
using Lyn.Util;
using Lyn.Env;

namespace Lyn.Schedule;

/// <summary>
/// Zero-dependency 5-field Cron Task Scheduler (`lyncs schedule:list|run|work`) with overlap locks.
/// Entries are read as wall-clock time in <see cref="TimeZone"/> (the machine's zone unless set). Around a
/// daylight-saving change an entry whose minute and hour are both fixed (e.g. `30 1 * * *`) runs once: not a
/// second time in the hour the clocks repeat, and late (in the first minute after the jump) rather than never
/// when its time was skipped. Entries with `*` in the minute or hour run on every real minute or hour.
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
    private static TimeZoneInfo? _timeZone;

    /// <summary>
    /// The zone cron entries are read in: UseTimeZone / TimeZone if set, else LYN_SCHEDULE_TZ (an IANA or Windows
    /// zone id), else the machine's local zone.
    /// </summary>
    public static TimeZoneInfo TimeZone
    {
        get => _timeZone ?? EnvZone() ?? TimeZoneInfo.Local;
        set => _timeZone = value;
    }

    private static TimeZoneInfo? EnvZone()
    {
        string? id = LynEnv.Get("LYN_SCHEDULE_TZ");
        if (string.IsNullOrWhiteSpace(id)) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id.Trim()); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new InvalidOperationException($"LYN_SCHEDULE_TZ: unknown time zone '{id.Trim()}'");
        }
    }

    /// <summary>Reads entries in an IANA or Windows zone id, e.g. "America/New_York".</summary>
    public static void UseTimeZone(string id) => _timeZone = TimeZoneInfo.FindSystemTimeZoneById(id);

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

    /// <summary>
    /// Runs a command (no shell). A missing or non-executable binary, a non-zero exit code and a run longer than
    /// <paramref name="timeoutSeconds"/> (the process tree is then killed) all fail the task with an error naming it.
    /// </summary>
    public static ScheduledTask Command(string name, string expression, string fileName, string arguments = "", int timeoutSeconds = 3600) =>
        Cron(name, expression, () =>
        {
            ChildProcess.Result r;
            try
            {
                r = ChildProcess.Run(new ProcessStartInfo(fileName, arguments), null, TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)));
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
            {
                throw new InvalidOperationException($"Scheduled command '{name}' failed: {ex.Message}", ex);
            }
            if (r.ExitCode != 0)
            {
                string err = r.Stderr.Trim();
                throw new InvalidOperationException(
                    $"Scheduled command '{name}' ({fileName}) exited with code {r.ExitCode}" + (err.Length > 0 ? ": " + err[..Math.Min(err.Length, 300)] : ""));
            }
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

    /// <summary>Plain wall-clock match of the fields of <paramref name="time"/> as given (no DST rules).</summary>
    public static bool Matches(string expression, DateTimeOffset time)
    {
        string[] fields = Fields(expression);
        if (fields.Length != 5) return false;
        return MatchesWallClock(fields, time.Minute, time.Hour, time.Day, time.Month, (int)time.DayOfWeek);
    }

    /// <summary>
    /// True if the entry should run in the minute containing the instant <paramref name="at"/>, read as wall-clock
    /// time in <paramref name="zone"/> (default <see cref="TimeZone"/>), with the daylight-saving rules above.
    /// </summary>
    public static bool IsDue(string expression, DateTimeOffset at, TimeZoneInfo? zone = null)
    {
        string[] fields = Fields(expression);
        if (fields.Length != 5) return false;
        var tz = zone ?? TimeZone;
        var local = TimeZoneInfo.ConvertTime(at, tz);
        bool fixedTime = !fields[0].StartsWith('*') && !fields[1].StartsWith('*');
        if (MatchesWallClock(fields, local.Minute, local.Hour, local.Day, local.Month, (int)local.DayOfWeek))
        {
            // The second pass through a repeated hour: a fixed-time entry already ran in the first one
            return !(fixedTime && InRepeatedHour(at, tz));
        }
        return fixedTime && MatchesSkippedTime(fields, at, tz);
    }

    public static List<ScheduledTask> DueTasks(DateTimeOffset? time = null)
    {
        var now = time ?? DateTimeOffset.UtcNow;
        return Tasks().Where(t => IsDue(t.Expression, now)).ToList();
    }

    /// <summary>Names of the tasks that threw (a Command's non-zero exit, a timeout...) in the last RunDue.</summary>
    public static IReadOnlyList<string> LastFailures { get; private set; } = Array.Empty<string>();

    /// <summary>
    /// Runs the tasks due now and returns the names of those that completed. A task that throws is logged to
    /// stderr and listed in <see cref="LastFailures"/>; the others still run.
    /// </summary>
    public static List<string> RunDue(DateTimeOffset? time = null)
    {
        var ran = new List<string>();
        var failed = new List<string>();
        foreach (var t in DueTasks(time))
        {
            if (t.WithoutOverlapping && !RunningLocks.TryAdd(t.Name, true)) continue;
            try
            {
                t.Action();
                ran.Add(t.Name);
            }
            catch (Exception e)
            {
                failed.Add(t.Name);
                Console.Error.WriteLine($"[lyn] scheduled task '{t.Name}' failed: {Lyn.Http.LynResponse.LogBlock(e.Message)}");
            }
            finally
            {
                if (t.WithoutOverlapping) RunningLocks.TryRemove(t.Name, out _);
            }
        }
        LastFailures = failed;
        return ran;
    }

    public static void Reset()
    {
        lock (LockObj) TaskList.Clear();
        RunningLocks.Clear();
        _timeZone = null;
        LastFailures = Array.Empty<string>();
    }

    private static string[] Fields(string expression) =>
        expression.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static bool MatchesWallClock(string[] f, int minute, int hour, int day, int month, int dow) =>
        FieldMatches(f[0], minute) && FieldMatches(f[1], hour) && FieldMatches(f[2], day)
        && FieldMatches(f[3], month) && (FieldMatches(f[4], dow) || (dow == 0 && FieldMatches(f[4], 7)));

    /// <summary>The clocks went back within the last 3 hours and <paramref name="at"/> is in the stretch they
    /// repeat: the same wall-clock time already happened once with the earlier offset.</summary>
    private static bool InRepeatedHour(DateTimeOffset at, TimeZoneInfo tz)
    {
        var tr = TransitionBefore(at, tz);
        if (tr is null) return false;
        var (instant, delta, _) = tr.Value;
        return delta < TimeSpan.Zero && at >= instant && at < instant - delta;
    }

    /// <summary>In the first minute after the clocks went forward: true if the entry's time fell in the wall-clock
    /// minutes that were skipped, so it runs late rather than not at all that day.</summary>
    private static bool MatchesSkippedTime(string[] fields, DateTimeOffset at, TimeZoneInfo tz)
    {
        var tr = TransitionBefore(at, tz);
        if (tr is null) return false;
        var (instant, delta, offsetBefore) = tr.Value;
        if (delta <= TimeSpan.Zero || at < instant || at >= instant.AddMinutes(1)) return false;
        // The skipped wall-clock minutes: (instant + old offset) up to the jump, read as plain fields
        var wall = instant.UtcDateTime + offsetBefore;
        var end = wall + delta;
        for (; wall < end; wall = wall.AddMinutes(1))
        {
            if (MatchesWallClock(fields, wall.Minute, wall.Hour, wall.Day, wall.Month, (int)wall.DayOfWeek))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The offset change of <paramref name="tz"/> in the 3 hours up to <paramref name="at"/> (the window Vixie cron
    /// uses), found by comparing the UTC offset at instants rather than reading transition tables, which some
    /// tz databases don't list for future years. Returns (first instant with the new offset, change, old offset).
    /// </summary>
    private static (DateTimeOffset Instant, TimeSpan Delta, TimeSpan OffsetBefore)? TransitionBefore(DateTimeOffset at, TimeZoneInfo tz)
    {
        long ts = at.ToUnixTimeSeconds();
        long lo = ts - 10800;
        TimeSpan OffsetAt(long t) => tz.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(t));
        var before = OffsetAt(lo);
        var after = OffsetAt(ts);
        if (before == after) return null;
        long hi = ts;
        while (hi - lo > 1)
        {
            long mid = lo + (hi - lo) / 2;
            if (OffsetAt(mid) == before) lo = mid;
            else hi = mid;
        }
        return (DateTimeOffset.FromUnixTimeSeconds(hi), after - before, before);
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
