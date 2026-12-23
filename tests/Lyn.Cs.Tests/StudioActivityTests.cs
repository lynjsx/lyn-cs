using System.Diagnostics;
using System.Globalization;
using Lyn;
using Lyn.Auth;
using Lyn.Db;
using Lyn.Env;
using Lyn.Http;
using Lyn.Json;
using Lyn.Mail;
using Lyn.Runtime;
using Lyn.Schedule;
using Lyn.Studio;
using Lyn.Testing;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.TestRunner;
using Activity = Lyn.Studio.Activity;
using Fields = System.Collections.Generic.Dictionary<string, object?>;

namespace Lyn.Cs.Tests;

/// <summary>Studio's Activity tab: the live channels, scheduled tasks with Run now, sent mail (docs/studio-api.md, checklist 8).</summary>
public static class StudioActivityTests
{
    private const string Dots = "••••••••", Home = "public LynNode Home() { return (<h1>Home</h1>); }";

    public static void Run() => Suite("Studio: activity", () =>
    {
        ATest("cron: what can't be read, and which days and minutes match", Cron);
        ATest("cron: the next run, across changes of the clocks and leap years", NextRuns);
        ATest("a task that can't be read, one that fails and one of the same name stop no other", DueTasks);
        ATest("live: channels, events and sending one", Live);
        ATest("live: what a hub besides this process says, without its password", LiveTransports);
        ATest("live: who may listen to a channel, and events that come from another server", LiveGuards);
        ATest("live: a page's values and events that come while it is made", LivePage);
        ATest("live: a transport that receives what other servers sent", LiveFromOtherServers);
        ATest("live: an event of one database doesn't wait for a transaction on another", LiveOfTwoDatabases);
        ATest("live: the open streams of a real server are counted", LiveStreams);
        ATest("schedules: the tasks, their next and last run, here and in other processes", Schedules);
        ATest("Run now, in a process of its own", RunNow);
        ATest("Run now, in this process", RunHere);
        ATest("what the process of Run now does", RunOne);
        ATest("sent mail: the list, one message, clearing it, production", Mail);
        ATest("a server that starts anew still has the mails and the runs; one without Studio keeps nothing", ServerRestarts);
        ATest("diagnostics: every file that was checked", Checked);
    });

    private static void ATest(string name, Action body) => Test(name, () =>
    {
        LynReset.All();
        try { body(); }
        finally
        {
            LynReset.All();
            LynMail.Reset();
        }
    });

    private static void InApp(string dir, Action<LynApp> test)
    {
        var app = StudioContractTests.Open(dir);
        try { test(app); }
        finally { app.Project.Dispose(); }
    }

    private static Fields Get(LynApp app, string action) => StudioContractTests.Get(app, action);
    private static Fields Post(LynApp app, string action, params (string, object?)[] body) => StudioContractTests.Post(app, action, body);

    internal static void Refused(LynApp app, int status, string why, string action, params (string, object?)[]? body)
    {
        var headers = new Dictionary<string, string> { ["Host"] = "localhost:8080", ["X-Lyn-Studio"] = "1", ["Content-Type"] = "application/json" };
        var res = StudioContractTests.Ask(app, body is null ? "GET" : "POST", action, headers, body: body is null ? null : Map(body));
        AssertEqual($"{status} {why}", $"{res.Status} {LynJson.ParseObject(res.Body())["error"]}", $"{action} {Canonical(body is null ? null : Map(body))}: {res.Status} {res.Body()}");
    }

    /// <summary>What is written to stderr (or stdout) meanwhile.</summary>
    internal static string Said(Action action, bool stdout = false)
    {
        var was = stdout ? Console.Out : Console.Error;
        var said = new StringWriter();
        var all = TextWriter.Synchronized(said);
        if (stdout) Console.SetOut(all); else Console.SetError(all);
        try { action(); }
        finally { if (stdout) Console.SetOut(was); else Console.SetError(was); }
        return said.ToString();
    }

    private static void Until(Func<bool> so, string what)
    {
        for (var clock = Stopwatch.StartNew(); !so(); Thread.Sleep(20))
            if (clock.Elapsed > TimeSpan.FromSeconds(30)) throw new InvalidOperationException("After 30 seconds still not: " + what);
        Assertions++;
    }

    // -------------------------------------------------------------------------------------------------- Schedules

    private static DateTimeOffset At(string time) => DateTimeOffset.Parse(time, CultureInfo.InvariantCulture);

    private static void Cron()
    {
        const string fields = " isn't five fields (minute, hour, day of the month, month, day of the week)";
        foreach (var (expression, why) in new[]
        {
            ("not a cron", "\"not a cron\"" + fields), ("", "\"\"" + fields), ("@daily", "\"@daily\"" + fields), ("* * * * MON", "the day of the week \"MON\" can't be read"),
            ("* * * * 1,", "the day of the week \"\" can't be read"), ("x * * * *", "the minute \"x\" can't be read"), ("1/5 * * * *", "the minute \"1/5\" can't be read"),
            ("-1 * * * *", "the minute \"-1\" can't be read"), ("60 * * * *", "the minute 60 isn't between 0 and 59"), ("0 24 * * *", "the hour 24 isn't between 0 and 23"),
            ("0 0 0 * *", "the day of the month 0 isn't between 1 and 31"), ("0 0 1-32 * *", "the day of the month 32 isn't between 1 and 31"),
            ("0 0 * 13 *", "the month 13 isn't between 1 and 12"), ("0 0 * * 8", "the day of the week 8 isn't between 0 and 7"),
            ("0 0 * * 5-1", "the day of the week 5-1 ends before it starts"), ("*/0 * * * *", "the minute */0 has the step 0"), ("99999999999 * * * *", "the minute \"99999999999\" can't be read"),
            ("١ * * * *", "the minute \"١\" can't be read")
        })
        {
            LynSchedule.Reset();
            LynSchedule.ScheduledTask? task = null;
            AssertContains(Said(() => task = LynSchedule.Cron("t", expression, () => { })), "never runs: " + why, "it is said when the task is registered: " + expression);
            AssertEqual(why, task!.Problem, "what is wrong with " + expression);
            AssertFalse(LynSchedule.Matches(expression, At("2026-01-05T00:00Z")), "and it never matches: " + expression);
            AssertEqual(null, task.NextRun(At("2026-01-05T00:00Z")), "nor runs next: " + expression);
        }
        foreach (string good in new[] { "* * * * *", " 0  3 * * * ", "*/10 8-18/2 1,15 1-6 0,7", "0 0 31 2 *", "59 23 31 12 7" })
            AssertEqual("", Said(() => AssertEqual<string?>(null, LynSchedule.Cron("t", good, () => { }).Problem, good)), "nothing is wrong with " + good);

        const string sunday = "2026-01-04T10:00Z", monday = "2026-01-05T10:00Z", saturday = "2026-01-03T10:00Z", friday = "2026-01-02T10:00Z";
        foreach (var (day, on) in new[] { ("7", sunday), ("0", sunday), ("5-7", friday), ("5-7", saturday), ("5-7", sunday), ("0-1", sunday), ("0-1", monday), ("*/2", sunday), ("*/7", sunday) })
            AssertTrue(LynSchedule.Matches("* * * * " + day, At(on)), $"{day} is on {At(on).DayOfWeek}");
        foreach (var (day, on) in new[] { ("7", monday), ("7", saturday), ("5-7", monday), ("1-6", sunday), ("*/2", monday) })
            AssertFalse(LynSchedule.Matches("* * * * " + day, At(on)), $"{day} isn't on {At(on).DayOfWeek}");
        AssertTrue(LynSchedule.Matches("5-20/5 * * * *", At("2026-01-05T10:15Z")) && !LynSchedule.Matches("5-20/5 * * * *", At("2026-01-05T10:16Z"))
            && !LynSchedule.Matches("5-20/5 * * * *", At("2026-01-05T10:25Z")) && LynSchedule.Matches("3-20/5 * * * *", At("2026-01-05T10:08Z")), "steps in a range, counted from its start");

        LynSchedule.Reset();
        LynEnv.Set("LYN_SCHEDULE_TZ", "Mars/Base");
        var zoned = LynSchedule.EveryMinute("t", () => { });
        AssertEqual("LYN_SCHEDULE_TZ: unknown time zone 'Mars/Base'", zoned.Problem, "a zone that can't be read");
        AssertEqual(null, zoned.NextRun(DateTimeOffset.UtcNow));
    }

    private static void NextRuns()
    {
        foreach (var (expression, now, next, zone) in new[]
        {
            ("* * * * *", "2026-01-05T10:00:30Z", "2026-01-05T10:01Z", "UTC"), ("* * * * *", "2026-01-05T10:00Z", "2026-01-05T10:01Z", "UTC"),
            ("0 3 * * *", "2026-01-05T03:00Z", "2026-01-06T03:00Z", "UTC"), ("0 3 * * 7", "2026-01-05T03:00Z", "2026-01-11T03:00Z", "UTC"),
            ("30 9 1 1 *", "2026-01-05T03:00Z", "2027-01-01T09:30Z", "UTC"), ("0 0 29 2 *", "2028-02-29T00:00Z", "2032-02-29T00:00Z", "UTC"),
            ("0 0 29 2 *", "2026-01-05T03:00Z", "2028-02-29T00:00Z", "UTC"), ("59 23 31 12 *", "2026-12-31T23:59Z", "2027-12-31T23:59Z", "UTC"),
            // New York: 02:00 to 03:00 is skipped on 8 March 2026, 01:00 to 02:00 comes twice on 1 November
            ("30 2 * * *", "2026-03-08T00:00-05:00", "2026-03-08T03:00-04:00", "America/New_York"), ("30 2 8 3 *", "2026-03-08T00:00-05:00", "2026-03-08T03:00-04:00", "America/New_York"),
            ("30 1 * * *", "2026-11-01T01:30-04:00", "2026-11-02T01:30-05:00", "America/New_York"),
            // Havana: the clocks go forward at midnight, so the first minute of the day is 01:00
            ("15 0 * * *", "2026-03-07T12:00-05:00", "2026-03-08T01:00-04:00", "America/Havana"),
            // Samoa had no 30 December 2011: the first minute after it
            ("0 12 30 12 *", "2011-12-29T12:00-10:00", "2011-12-31T00:00+14:00", "Pacific/Apia")
        })
        {
            LynSchedule.Reset();
            LynSchedule.UseTimeZone(zone);
            var task = LynSchedule.Cron("t", expression, () => { });
            AssertEqual((DateTimeOffset?)At(next), task.NextRun(At(now)), $"{expression} after {now} in {zone}: {task.NextRun(At(now))}");
            AssertTrue(LynSchedule.IsDue(expression, At(next)), "the scheduler's own rule agrees");
        }
        // The first minute in which the scheduler says yes, on the nights the clocks change too (Lord Howe's move by 30 minutes)
        foreach (var (zone, night) in new[] { ("America/New_York", "2026-03-08T04:00Z"), ("America/New_York", "2026-11-01T03:00Z"), ("Australia/Lord_Howe", "2026-04-04T12:00Z"), ("Australia/Lord_Howe", "2026-10-03T12:30Z"), ("America/Santiago", "2026-09-06T02:00Z") })
            foreach (string line in new[] { "0 0 * * *", "45 1 * * *", "30 2 * * *", "*/7 * * * *", "15 */2 * * *", "10-20 1,2 * * 0" })
            {
                LynSchedule.Reset();
                LynSchedule.UseTimeZone(zone);
                var task = LynSchedule.Cron("t", line, () => { });
                for (var now = At(night).AddSeconds(17); now < At(night).AddHours(5); now = now.AddMinutes(41))
                {
                    var want = now.AddSeconds(43);
                    while (!LynSchedule.IsDue(line, want)) want = want.AddMinutes(1);
                    AssertEqual((DateTimeOffset?)want, task.NextRun(now), $"{line} after {now} in {zone}");
                }
            }
        LynSchedule.UseTimeZone("UTC");
        var clock = Stopwatch.StartNew();
        AssertEqual(null, LynSchedule.Cron("t", "0 0 31 2 *", () => { }).NextRun(At("2026-01-05T03:00Z")), "31 February never comes");
        AssertEqual(null, LynSchedule.Cron("t", "0 0 29 2 *", () => { }).NextRun(At("2096-03-01T00:00Z")), "2100 has no 29 February: none within four years");
        AssertTrue(clock.ElapsedMilliseconds < 2000, "and finding that out takes no time");
    }

    private static void DueTasks()
    {
        LynSchedule.UseTimeZone("UTC");
        var ran = new List<string>();
        AssertContains(Said(() => LynSchedule.Cron("typo\nx", "* * * * MON", () => ran.Add("typo"))), "never runs: the day of the week \"MON\" can't be read");
        LynSchedule.EveryMinute("fails", () => throw new InvalidOperationException("first"));
        LynSchedule.EveryMinute("same", () => ran.Add("a")).PreventOverlap();
        LynSchedule.EveryMinute("same", () => ran.Add("b")).PreventOverlap();
        AssertContains(Said(() => LynSchedule.RunDue(At("2026-01-05T10:00Z"))), "' failed: the day of the week \"MON\" can't be read");
        Same(List("a", "b"), ran, "the others run");
        Same(List("typo\nx", "fails"), LynSchedule.LastFailures, "and what failed is said, also the one whose time can't be told");
        // Two tasks of one name don't share the lock against overlapping
        var first = LynSchedule.Tasks()[2];
        AssertTrue(first.Lock(), "it is free");
        Said(() => LynSchedule.RunDue(At("2026-01-05T10:01Z")));
        Same(List("a", "b", "b"), ran, "only the one that still runs is skipped");
        AssertFalse(LynSchedule.RunNow(first), "Run now asks for the lock too");
        first.Unlock();
        AssertTrue(LynSchedule.RunNow(first), "and gives it back");
        AssertTrue(LynSchedule.RunNow(first), "each time");

        // Whoever sees that a run has ended may start the next one at once: the lock is back by then, whatever the task did
        LynSchedule.Reset();
        string cache = MakeTempDir();
        Activity.KeepIn(cache);
        new Activity(cache).Renew(); // (Studio is in use)
        try
        {
            var task = LynSchedule.EveryMinute("locked", () => throw new InvalidOperationException("x")).PreventOverlap();
            var released = new List<string>();
            AssertThrows<InvalidOperationException>(() => LynSchedule.RunNow(task, null, () =>
            {
                released.Add($"{task.IsRunning} {task.Last is null} {Activity.Keeping()!.Runs().Values.Single().Running} {task.Lock()}");
                AssertFalse(task.Lock(), "somebody else has it now");
            }));
            Same(List("True True True True"), released, "still running, and free to lock");
            AssertFalse(task.Lock(), "the lock of whoever took it meanwhile stays");
            task.Unlock();
            AssertThrows<InvalidOperationException>(() => LynSchedule.RunNow(task, () => throw new InvalidOperationException("can't start")));
            AssertTrue(task.Lock(), "one that couldn't start gives it back too");
        }
        finally { Activity.KeepIn(null); }

        // Times and zones that don't exist are each task's problem: the app starts, and what can run does
        LynSchedule.Reset();
        LynSchedule.UseTimeZone("UTC");
        ran.Clear();
        foreach (var (time, why) in new[]
        {
            ("noon", "\"noon\" isn't a time of day like 09:30"), ("12:xx", "\"12:xx\" isn't a time of day like 09:30"), ("2:30 PM", "\"2:30 PM\" isn't a time of day like 09:30"),
            ("", "\"\" isn't a time of day like 09:30"), ("9", "\"9\" isn't a time of day like 09:30"), ("25:00", "the hour 25 isn't between 0 and 23"), ("23:60", "the minute 60 isn't between 0 and 59")
        })
        {
            string said = Said(() => LynSchedule.DailyAt("daily " + time, time, () => ran.Add(time))) + Said(() => LynSchedule.Weekly("weekly " + time, 1, time, () => ran.Add(time)));
            AssertEqual(2, said.Split("never runs: " + why).Length - 1, said);
            AssertEqual(why, LynSchedule.Tasks()[^1].Problem);
            if (!why.Contains("between")) AssertEqual(time, LynSchedule.Tasks()[^1].Expression, "as the app wrote it");
        }
        LynSchedule.DailyAt("early", " 9:5", () => ran.Add("early"));
        LynSchedule.Weekly("monday", 1, "09:05", () => ran.Add("monday"));
        AssertEqual("5 9 * * * 5 9 * * 1", $"{LynSchedule.Tasks()[^2].Expression} {LynSchedule.Tasks()[^1].Expression}");
        Said(() => LynSchedule.RunDue(At("2026-01-05T09:05Z")));
        Same(List("early", "monday"), ran, "what can be read runs");
        AssertEqual(14, LynSchedule.LastFailures.Count, "the others are said to have failed");

        LynSchedule.Reset();
        LynSchedule.EveryMinute("t", () => ran.Add("t"));
        AssertContains(Said(() => LynSchedule.UseTimeZone("Mars/Phobos")), "the scheduled tasks never run: unknown time zone 'Mars/Phobos'");
        AssertEqual("unknown time zone 'Mars/Phobos'", LynSchedule.Tasks()[0].Problem);
        AssertEqual(0, LynSchedule.DueTasks(At("2026-01-05T09:05Z")).Count);
        AssertContains(Said(() => LynSchedule.RunDue()), "scheduled task 't' failed: unknown time zone 'Mars/Phobos'");
        Same(List("t"), LynSchedule.LastFailures, "nothing runs at a wrong hour");
        LynSchedule.TimeZone = TimeZoneInfo.Utc;
        Same(List("t"), LynSchedule.RunDue(), "a zone that exists sets it right");
        LynSchedule.Reset();
        LynEnv.Set("LYN_SCHEDULE_TZ", "Mars/Base");
        LynSchedule.EveryMinute("t", () => ran.Add("t"));
        LynSchedule.EveryMinute("u", () => ran.Add("u"));
        AssertContains(Said(() => LynSchedule.RunDue()), "scheduled task 'u' failed: LYN_SCHEDULE_TZ: unknown time zone 'Mars/Base'");
        Same(List("t", "u"), LynSchedule.LastFailures, "each task");
        LynEnv.Set("LYN_SCHEDULE_TZ", "UTC");
        LynSchedule.Reset();

        // A command that leaves a program running in the background, with its output open
        if (!OperatingSystem.IsWindows())
        {
            string pid = Path.Combine(MakeTempDir(), "pid");
            LynSchedule.Command("starts", "* * * * *", "sh", $"-c \"sleep 60 & echo $! > '{pid}'; echo started\"", 30);
            var took = Stopwatch.StartNew();
            Same(List("starts"), LynSchedule.RunDue(), "it ran");
            AssertTrue(took.Elapsed < TimeSpan.FromSeconds(20), "without waiting for the other one: " + took.Elapsed);
            using var left = Process.GetProcessById(int.Parse(File.ReadAllText(pid)));
            left.Kill();
            var r = Util.ChildProcess.Run(new ProcessStartInfo("sh", $"-c \"sleep 60 & echo $! > '{pid}'; echo started; echo why >&2\""));
            AssertEqual("0 started\n why\n", $"{r.ExitCode} {r.Stdout} {r.Stderr}", "what it wrote is there");
            using var second = Process.GetProcessById(int.Parse(File.ReadAllText(pid)));
            second.Kill();
            // One that never reads what it is given ends at its time limit too
            var e = AssertThrows<TimeoutException>(() => Util.ChildProcess.Run(new ProcessStartInfo("sleep", "60"), new string('x', 1_000_000), TimeSpan.FromSeconds(1)));
            AssertContains(e.Message, "did not finish within 1s");
        }

        // A transaction that a task left open is rolled back, one of its caller's isn't
        LynDb.Connect(Path.Combine(MakeTempDir(), "app.sqlite"));
        var db = LynDb.Connection();
        db.Execute("CREATE TABLE t (id INTEGER)");
        LynSchedule.Reset();
        LynSchedule.EveryMinute("leaves", () => { db.Execute("BEGIN;"); db.Execute("INSERT INTO t VALUES (1)"); });
        LynSchedule.RunNow(LynSchedule.Tasks()[0]);
        AssertFalse(db.InTransaction, "ended");
        AssertEqual(0L, Convert.ToInt64(db.QueryRows("SELECT COUNT(*) AS n FROM t")[0]["n"]), "undone");
    }

    // --------------------------------------------------------------------------------------------------- Live Hub

    private static void Live() => InApp(Project("ui/pages/index.lyncs", Home), app =>
    {
        Same(Map(("transport", "memory"), ("scope", "process"), ("history", "all"), ("payloads", true), ("error", null), ("channels", List()), ("events", List())), Get(app, "live"), "nothing yet");
        var hub = app.Project.LiveHub;
        Same(Map(("ok", true), ("registered", true)), Post(app, "live/send", ("channel", " orders "), ("payload", "{\"b\": 9007199254740993, \"a\": \"</script>\"}")), "sent; any channel can be followed");
        AssertEqual("{\"b\":9007199254740993,\"a\":\"</script>\"}", LynJson.Stringify(hub.Since(0, new() { "orders" })[0]["payload"]), "an open page gets it, the number exact, in its order");
        hub.Allow("orders", "orders:*", "a:b:*");
        hub.Notify("job:17");
        hub.Notify("orders:5", new string('é', 5000));
        var l = Get(app, "live");
        AssertEqual("orders False, orders:* True, a:b:* False, orders:5 False, job:17 False",
            string.Join(", ", Items(l, "channels").Select(c => $"{Value(c, "name")} {Value(c, "pattern")}")), "the registered ones as registered, then those with an event, the latest first");
        var events = Items(l, "events");
        AssertEqual("orders:5 job:17 orders", string.Join(' ', events.Select(e => Value(e, "channel"))), "newest first");
        string big = (string)Value(events[0], "payload")!;
        AssertTrue(big.EndsWith("é…") && System.Text.Encoding.UTF8.GetByteCount(big) == 8192 - 1 + 3, "9 KiB are cut at 8, between two characters: " + System.Text.Encoding.UTF8.GetByteCount(big));
        AssertEqual("null", Value(events[1], "payload"), "no payload is JSON's null");
        AssertEqual("{\"b\":9007199254740993,\"a\":\"</script>\"}", Value(events[2], "payload"), "as it was sent");
        AssertTrue(Math.Abs(Convert.ToInt64(Value(events[2], "createdAt")) - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) < 30, "in seconds");

        foreach (object? none in new object?[] { "", " \n", "null", null })
        {
            hub.Notify("orders", 1);
            Post(app, "live/send", ("channel", "orders"), ("payload", none));
            AssertEqual("null", Value(Get(app, "live"), "events", 0, "payload"), "nothing is null");
        }
        Post(app, "live/send", ("channel", "orders"), ("payload", "\"tab \\u0000 \\\\\\\\\""));
        AssertEqual("\"tab \\u0000 \\\\\\\\\"", Value(Get(app, "live"), "events", 0, "payload"), "a NUL in a text");
        Same(false, Post(app, "live/send", ("channel", "other"))["registered"], "a channel no page can follow");
        Same(true, Post(app, "live/send", ("channel", "orders:9"))["registered"], "one of a pattern");
        int before = Items(Get(app, "live"), "events").Count;
        Refused(app, 400, "A channel is required", "live/send", Array.Empty<(string, object?)>());
        Refused(app, 400, "A channel is required", "live/send", ("channel", "  "), ("payload", "{"));
        Refused(app, 422, "\"channel\" must be text", "live/send", ("channel", List("x")));
        Refused(app, 422, "\"payload\" must be text", "live/send", ("channel", "orders"), ("payload", Map(("a", 1))));
        Refused(app, 422, "\"orders:*\" stands for many channels: write the name of one", "live/send", ("channel", "orders:*"));
        Refused(app, 422, $"\"{new string('x', 100)}…\" stands for many channels: write the name of one", "live/send", ("channel", new string('x', 200) + ":*"));
        foreach (string bad in new[] { "{", "nope", "{'a':1}", "01", "1.", ".5", "+1", "1e400", "-1e400", "[1e400]", "{\"a\":1e400}", "[1,]", "{\"a\":1,}", "\"\\x\"", "\"a\nb\"", "\"open", "\"\\", "[1] 2", "\u00a0", "\0", "tru",
            new string('[', 301) + new string(']', 301), "NaN", "// x", "/* */ 1" })
            Refused(app, 422, "\"payload\" isn't valid JSON", "live/send", ("channel", "orders"), ("payload", bad));
        Refused(app, 422, "\"payload\" is longer than 64 KiB", "live/send", ("channel", "orders"), ("payload", $"\"{new string('x', 65535)}\""));
        Refused(app, 422, "\"payload\" is longer than 64 KiB", "live/send", ("channel", "orders"), ("payload", new string('é', 32769)));
        AssertEqual(before, Items(Get(app, "live"), "events").Count, "nothing of that was sent");
        Post(app, "live/send", ("channel", "orders"), ("payload", $"\"{new string('x', 65534)}\""));
        AssertEqual(65534, ((string)hub.Recent(1)[0].Payload!).Length, "64 KiB are, uncut");

        for (int i = 0; i < 300; i++) hub.Notify("c" + i, i);
        l = Get(app, "live");
        AssertEqual("50 299 250", $"{Items(l, "events").Count} {Value(l, "events", 0, "payload")} {Value(l, "events", 49, "payload")}", "the newest 50 events");
        AssertEqual("200 orders c299", $"{Items(l, "channels").Count} {Value(l, "channels", 0, "name")} {Value(l, "channels", 3, "name")}", "and 200 channels, the registered ones first");
    });

    private sealed class Down : ILiveTransport
    {
        public void Publish(string channel, object? payload) => throw new InvalidOperationException("can't reach redis://app:S3cr/et@1@cache.internal:6379/0");
        public List<Fields> Poll(long afterCursor, List<string> channels) => new();
    }

    private static void LiveTransports() => InApp(Project("ui/pages/index.lyncs", Home), app =>
    {
        var hub = app.Project.LiveHub;
        hub.UseTransport(new Down());
        AssertEqual("Down", Get(app, "live")["transport"], "one of the app's own has its name");
        Refused(app, 500, $"The event wasn't published: can't reach redis://{Dots}@cache.internal:6379/0", "live/send", ("channel", "orders"), ("payload", "1"));
        AssertEqual(0, hub.Recent(9).Count, "and nobody got it");
        hub.Notify("orders", 1);
        AssertEqual(1, hub.Recent(9).Count, "the app's own notify goes on in this process");

        // Servers that say no: Redis with an error, Mercure with a status
        hub.UseRedis("127.0.0.1", Answering("-NOAUTH Authentication required for redis://app:S3cr/et@1@h\r\n"));
        AssertEqual("redis", Get(app, "live")["transport"]);
        var redis = StudioContractTests.Refused(500, app, "live/send", ("channel", "orders"), ("payload", "1"));
        AssertTrue(redis.StartsWith("The event wasn't published: ") && redis.Contains("NOAUTH") && !redis.Contains("S3cr"), redis);
        hub.UseRedis("127.0.0.1", Answering(":3\r\n"));
        Same(true, Post(app, "live/send", ("channel", "orders"), ("payload", "1"))["ok"], "one that takes it");
        hub.UseMercure($"http://127.0.0.1:{Answering("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")}/hub", "jwt-S3cret");
        AssertEqual("mercure", Get(app, "live")["transport"]);
        var mercure = StudioContractTests.Refused(500, app, "live/send", ("channel", "orders"), ("payload", "1"));
        AssertTrue(mercure.Contains("403") && !mercure.Contains("jwt-S3cret"), mercure);
        hub.UseTransport(null);
    });

    /// <summary>The port of a server that says this to whoever comes, once.</summary>
    private static int Answering(string answer)
    {
        var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        server.Start();
        new Thread(() =>
        {
            try
            {
                using var c = server.AcceptTcpClient();
                using var s = c.GetStream();
                s.ReadTimeout = 5000;
                _ = s.Read(new byte[4096]);
                s.Write(System.Text.Encoding.ASCII.GetBytes(answer));
                try { while (s.Read(new byte[4096]) > 0) { } } catch (IOException) { /* gone */ }
            }
            catch (Exception e) when (e is System.Net.Sockets.SocketException or IOException) { /* the test is over */ }
            finally { server.Stop(); }
        }) { IsBackground = true }.Start();
        return ((System.Net.IPEndPoint)server.LocalEndpoint).Port;
    }

    private static void LiveGuards() => InApp(Project("ui/pages/index.lyncs", Home), app =>
    {
        var hub = app.Project.LiveHub;
        hub.Channel("orders:*", (channel, user) => user is Fields u && channel == $"orders:{u["id"]}").Channel(" jobs ", (_, user) => user is not null).Allow("news", "notes").Authorize((channel, _) => channel != "notes");
        string Asks(string channel, object? user = null)
        {
            LynResponse res = null!;
            LynAuth.WithUser(user, () => { res = Call(app, "GET", "/_lyn/live?channels=" + channel); return 0; });
            return res.Status.ToString();
        }
        var ann = Map(("id", 7));
        AssertEqual("200 403 403 403", $"{Asks("orders:7", ann)} {Asks("orders:8", ann)} {Asks("orders:7")} {Asks("orders:7,orders:8", ann)}", "one's own orders");
        AssertEqual("200 403", $"{Asks("jobs", ann)} {Asks("jobs")}", "a reserved one, with a guard");
        AssertEqual("200 403 403", $"{Asks("news")} {Asks("notes")} {Asks("secrets", ann)}", "one for everybody, one that Authorize refuses, one that isn't there");
        Same(List("orders:*", "jobs", "news", "notes"), Items(Get(app, "live"), "channels").Select(c => ((Fields)c!)["name"]), "Studio lists them as they were allowed");

        hub.Notify("news", Map(("n", 1)));
        long first = hub.Cursor;
        Same(List(true, List("news"), 1), List(Math.Abs(first - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) < 60_000 && first.Equals(hub.Stats()["cursor"]), hub.Stats()["channels"], ((System.Collections.ICollection)hub.Stats()["events"]!).Count), "what the hub counts");
        // A browser asks with the number it had before a restart: it is given what there is, and no number comes twice
        Same(List(Map(("n", 1))), hub.Since(first + 1_000_000, new() { "news" }).Select(e => e["payload"]), "a number ahead of all (the clock was put back)");
        for (int i = 0; i < 50; i++) hub.Notify("notes");
        long last = hub.Cursor;
        while (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() <= last) Thread.Sleep(1);
        var restarted = new LiveHub();
        restarted.Notify("news", "after the restart");
        Same(List("after the restart"), restarted.Since(last, new() { "news" }).Select(e => e["payload"]), "the numbers of a new process go on from those of the one before");
        // What comes while the answer is put together is sent the next time: the number to ask with was taken before
        var meanwhile = new Meanwhile(restarted);
        restarted.UseTransport(meanwhile);
        long asked = restarted.Cursor;
        AssertEqual(asked, restarted.Read(asked, new() { "news" }).Cursor, "the number from before the event");
        restarted.UseTransport(null);
        Same(List("meanwhile"), restarted.Since(asked, new() { "news" }).Select(e => e["payload"]), "so that the next one has it");

        hub.UseTransport(new Elsewhere());
        Same(List("from elsewhere"), hub.Since(first, new() { "news" }).Select(e => e["payload"]), "nothing new here: the transport is asked");
        Same(List(Map(("n", 1))), hub.Since(0, new() { "news" }).Select(e => e["payload"]), "what is here comes first");
        Same(List(), hub.Since(1, new() { "down" }), "one that doesn't answer has nothing");
    });

    /// <summary>A transport that receives too, as docs/live.md describes it: a browser hears each event once, whichever server sent it.</summary>
    private static void LiveFromOtherServers() => InApp(Project("ui/pages/index.lyncs", Home), app =>
    {
        var hub = app.Project.LiveHub;
        hub.Allow("orders", "news");
        var others = new Others(hub);
        hub.UseTransport(others);
        long since = 0;
        string tag = "";
        string Hears(string channels = "orders,news")
        {
            var res = Call(app, "GET", $"/_lyn/live?channels={channels}&since={since}", tag == "" ? null : new() { ["If-None-Match"] = tag });
            if (res.Status == 304) return "304";
            tag = res.Headers["ETag"];
            var data = LynJson.Parse(res.Body());
            since = Math.Max(since, Convert.ToInt64(Value(data, "cursor"))); // (as runtime/live.js does)
            return string.Join(' ', Items(data, "events").Select(e => Value(e, "payload")));
        }
        AssertEqual("", Hears());
        AssertEqual("304", Hears(), "nothing new");
        others.Receive("orders", "there");
        AssertEqual("there", Hears(), "also with the tag of an answer from before");
        AssertEqual("304", Hears(), "once");
        // Both have something: neither hides the other's
        others.Receive("orders", "there2");
        Thread.Sleep(2); // (so that the order is known)
        hub.Notify("news", "here");
        AssertEqual("there2 here", Hears());
        // Its clock is ahead: what this server sends next is heard too
        others.Receive("orders", "ahead", 5000);
        AssertEqual("ahead", Hears());
        hub.Notify("news", "here2");
        AssertEqual("here2", Hears());
        AssertEqual("304", Hears());
        AssertContains(Call(app, "GET", "/_lyn/live?channels=orders&stream=1&oneshot=1").Body(), $"id: {hub.Cursor}\nevent: init");
    });

    private static void LiveOfTwoDatabases() => InApp(Project("ui/pages/index.lyncs", Home), app =>
    {
        foreach (string name in new[] { "default", "second" })
            LynDb.Connect(Path.Combine(app.Config.Root, name + ".sqlite"), name: name).Execute("CREATE TABLE t (id INTEGER PRIMARY KEY, v TEXT)");
        int Sent() => LiveHub.Global.Recent(100).Count;
        foreach (string open in new[] { "default", "second" })
            foreach (string written in new[] { "default", "second" })
            {
                int before = Sent();
                LynDb.Connection(open).Transaction(_ =>
                {
                    LynDb.Connection(written).Table("t").Insert(Map(("v", "x")));
                    AssertEqual(open != written, Sent() > before, $"a transaction on {open}, a write on {written}: at once only when it is kept already");
                    return 0;
                });
                AssertTrue(Sent() > before, $"after it: {open}, {written}");
            }
    });

    private sealed class Others(LiveHub hub) : ILiveTransport
    {
        private readonly List<Fields> _received = new();
        private long _last;
        public void Receive(string channel, object? payload, long ahead = 0)
        {
            _last = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + ahead, Math.Max(_last, hub.Cursor) + 1);
            _received.Add(Map(("id", _last), ("channel", channel), ("payload", payload), ("ts", 0L)));
        }
        public void Publish(string channel, object? payload) { }
        public List<Fields> Poll(long afterCursor, List<string> channels) => _received.Where(e => (long)e["id"]! > afterCursor && channels.Contains((string)e["channel"]!)).ToList();
    }

    private sealed class Meanwhile(LiveHub hub) : ILiveTransport
    {
        public void Publish(string channel, object? payload) { }
        public List<Fields> Poll(long afterCursor, List<string> channels)
        {
            hub.UseTransport(null);
            hub.Notify("news", "meanwhile");
            return new();
        }
    }

    /// <summary>A page's live value is as old as the page's first line: what changes while it is made is asked for again.</summary>
    private static void LivePage() => InApp(Project("ui/pages/index.lyncs", """
        public string latest() => "rows";
        public LynNode Home() {
            liveNotify("rows", 1);
            string rows = live(latest());
            return <p>{rows}</p>;
        }
        """), app =>
    {
        app.Project.LiveHub.Notify("rows", 0);
        long before = app.Project.LiveHub.Cursor;
        string html = Call(app, "GET", "/").Body();
        AssertContains(html, $"\"cursor\":{before}", html);
    });

    private sealed class Elsewhere : ILiveTransport
    {
        public void Publish(string channel, object? payload) { }
        public List<Fields> Poll(long afterCursor, List<string> channels) =>
            channels.Contains("down") ? throw new IOException("no answer") : new() { Map(("id", afterCursor + 1), ("channel", channels[0]), ("payload", "from elsewhere")) };
    }

    private static void LiveStreams()
    {
        var app = StudioContractTests.Open(Project("ui/pages/index.lyncs", Home));
        app.Project.LiveHub.Allow("orders:*", "news");
        using var server = new DevServer(app, "127.0.0.1", 0);
        server.Start();
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            string Counts() => string.Join(' ', Items(Get(app, "live"), "channels").Select(c => $"{Value(c, "name")}={Value(c, "subscribers")}"));
            AssertEqual("orders:*=0 news=0", Counts(), "nobody");
            var streams = new List<HttpResponseMessage>();
            foreach (string channels in new[] { "orders:1,news", "orders:1", "orders:2" })
                streams.Add(http.GetAsync($"{server.BaseUrl}/_lyn/live?channels={channels}&stream=1", HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult());
            AssertTrue(streams.All(s => s.Content.Headers.ContentType?.MediaType == "text/event-stream"), "they are streams: " + streams[0].Content.Headers.ContentType);
            Until(() => Counts() == "orders:*=3 news=1 orders:1=2 orders:2=1", "the open streams are counted: " + Counts());
            // An event that comes while they are open reaches them
            using (var lines = new StreamReader(streams[0].Content.ReadAsStream()))
            {
                app.Project.LiveHub.Notify("news", "hello");
                string? line;
                do line = lines.ReadLine(); while (line is not null && !line.Contains("hello"));
                AssertTrue(line is not null, "it comes through");
            }
            foreach (var s in streams) s.Dispose();
            Until(() => { app.Project.LiveHub.Notify("news", 1); return Counts().StartsWith("orders:*=0 news=0"); }, "and those that closed aren't");
        }
        finally { app.Project.Dispose(); }
    }

    // ------------------------------------------------------------------------------------------------- Schedules

    /// <summary>An app whose tasks write what they do to files; it is loaded here and, for Run now, by processes of their own.</summary>
    private static string Scheduled() => Project("lyn.json", """{"name":"Shop"}""", "ui/pages/index.lyncs", Home, "app/LynStartup.cs", """
        using System;
        using System.IO;
        using System.Threading;
        using Lyn.Auth;
        using Lyn.Http;
        using Lyn.Mail;
        using Lyn.Schedule;
        public static class LynStartup
        {
            public static void Configure(LynApp app)
            {
                string dir = app.Config.Root;
                LynSchedule.DailyAt("clean-up", "03:00", () => Note(dir, "clean-up"));
                LynSchedule.Hourly("fails", 5, () => throw new InvalidOperationException("no route to redis://app:S3cr/et@1@cache.internal"));
                LynSchedule.Hourly("exits", 5, () => { Note(dir, "exits"); Environment.Exit(3); });
                LynSchedule.Hourly("prints", 5, () => { Console.WriteLine("printed by the task"); Console.Error.WriteLine("to stderr"); });
                LynSchedule.Hourly("slow", 5, () => { Note(dir, "slow"); while (!File.Exists(Path.Combine(dir, "go"))) Thread.Sleep(20); });
                LynSchedule.Cron("bad", "* * * * MON", () => Note(dir, "bad"));
                LynSchedule.Cron("never", "0 0 31 2 *", () => Note(dir, "never"));
                LynSchedule.Hourly("clean-up", 7, () => Note(dir, "second clean-up"));
                LynSchedule.Hourly("who", 7, () => Note(dir, "who " + (LynAuth.User() ?? "nobody") + " " + AppContext.GetData("lyn.test.option") + " " + Environment.GetEnvironmentVariable("LYN_ENV")));
                LynSchedule.Hourly("mails", 7, () => LynMail.Send("ann@x.example", "From a task", null, "x"));
                LynSchedule.Hourly("exits alone", 7, () => { Note(dir, "exits alone"); Environment.Exit(5); }).PreventOverlap();
                LynSchedule.Hourly("two at once", 7, () => { Note(dir, "two at once"); Thread.Sleep(1500); });
            }
            // (two processes may write at once, and an append of .NET's writes where the file ended when it was opened)
            static void Note(string dir, string what) {
                for (int i = 0; ; i++)
                    try { using var f = new FileStream(Path.Combine(dir, "ran.txt"), FileMode.Append, FileAccess.Write, FileShare.None); f.Write(System.Text.Encoding.UTF8.GetBytes(what + "\n")); return; }
                    catch (IOException) when (i < 500) { Thread.Sleep(10); }
            }
        }
        """);

    private static Fields Task_(LynApp app, string id) => By(Get(app, "schedules"), "tasks", "id", id);

    private static List<string> Ran(string dir) => File.Exists(Path.Combine(dir, "ran.txt")) ? File.ReadAllLines(Path.Combine(dir, "ran.txt")).ToList() : new();

    private static void Schedules()
    {
        InApp(Project("ui/pages/index.lyncs", Home), none => Same(Map(("scope", "process"), ("tasks", List())), Get(none, "schedules"), "no tasks"));
        InApp(Scheduled(), app =>
        {
            LynSchedule.UseTimeZone("Asia/Tokyo");
            var tasks = Items(Get(app, "schedules"), "tasks");
            AssertEqual(12, tasks.Count, "as registered, one that can't be read among them");
            var first = (Fields)tasks[0]!;
            var next = DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(first["nextRun"])).ToOffset(TimeSpan.FromHours(9));
            AssertTrue(next > DateTimeOffset.UtcNow && next < DateTimeOffset.UtcNow.AddDays(1).AddMinutes(1) && next.Hour == 3 && next.Minute == 0, "when it runs next: " + next);
            first.Remove("nextRun");
            Same(Map(("id", "0:clean-up"), ("name", "clean-up"), ("description", null), ("expression", "0 3 * * *"), ("timezone", "Asia/Tokyo"), ("problem", null), ("running", false), ("lastRun", null)), first, "a task");
            AssertEqual(" the day of the week \"MON\" can't be read", $"{Value(tasks, 5, "nextRun")} {Value(tasks, 5, "problem")}", "one that can't be read says why");
            AssertEqual(" ", $"{Value(tasks, 6, "nextRun")} {Value(tasks, 6, "problem")}", "one that never comes");
            AssertEqual("7:clean-up", Value(tasks, 7, "id"), "two of one name");

            // Without the store the runs of this process are known
            LynSchedule.RunNow(LynSchedule.Tasks()[0]);
            var s = Get(app, "schedules");
            AssertEqual("process ran", s["scope"] + " " + Value(s, "tasks", 0, "lastRun", "status"), "a run of this process");
            // With it also those of others
            Activity.KeepIn(app.Config.CacheDir);
            var keys = LynSchedule.Keys(LynSchedule.Tasks());
            var going = Activity.Keeping()!.RunStarted(keys[7])!;
            s = Get(app, "schedules");
            AssertEqual("shared False True", $"{s["scope"]} {Value(s, "tasks", 0, "running")} {Value(s, "tasks", 7, "running")}", "the second clean-up runs somewhere");
            going.Ended(Activity.LastRun.Ended(Activity.Now(), TimeSpan.FromMilliseconds(1), new InvalidOperationException("late")), keys);
            AssertEqual("late", Value(Task_(app, "7:clean-up"), "lastRun", "error"), "and failed there");
            AssertEqual("ran", Value(Task_(app, "0:clean-up"), "lastRun", "status"), "which isn't the first one's");
            var own = LynSchedule.Tasks()[7];
            own.Last = Activity.LastRun.Ended(Activity.Now() - 3_600_000_000L, TimeSpan.FromMilliseconds(1), null);
            AssertEqual("late", Value(Task_(app, "7:clean-up"), "lastRun", "error"), "this process's own run was before that one");
            own.Last = Activity.LastRun.Ended(Activity.Now() + 60_000_000L, TimeSpan.FromMilliseconds(1), null);
            AssertEqual("ran", Value(Task_(app, "7:clean-up"), "lastRun", "status"), "and this one after it");

            using ManualResetEventSlim running = new(), end = new();
            LynSchedule.EveryMinute("here", () => { running.Set(); end.Wait(); });
            var t = new Thread(() => LynSchedule.RunNow(LynSchedule.Tasks()[12]));
            t.Start();
            running.Wait();
            Activity.KeepIn(null);
            Same(true, Task_(app, "12:here")["running"], "a run in this process is known without the store too");
            end.Set();
            t.Join();
            var over = Task_(app, "12:here");
            AssertEqual("False ran", $"{over["running"]} {Value(over, "lastRun", "status")}", "and its end");

            LynSchedule.Reset();
            LynEnv.Set("LYN_SCHEDULE_TZ", "Mars/Base");
            LynSchedule.EveryMinute("t", () => { });
            Same(Map(("timezone", null), ("problem", "LYN_SCHEDULE_TZ: unknown time zone 'Mars/Base'"), ("nextRun", null)), Pick(Task_(app, "0:t"), "timezone", "problem", "nextRun"), "a zone that can't be read");
        });
    }

    /// <summary>A folder of a server that was killed while a task ran goes away at the next Run now; that of one that runs stays.</summary>
    private static void OldFolders()
    {
        string dead = Path.Combine(Path.GetTempPath(), "lyn-run-now-dead" + Guid.NewGuid().ToString("N")[..8]), old = dead + "old", fresh = dead + "new", used = dead + "used";
        foreach (string d in new[] { dead, old, fresh, used })
        {
            Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, "run.json"), "{}");
        }
        try
        {
            File.WriteAllText(Path.Combine(dead, "server.lock"), "");
            Directory.SetCreationTimeUtc(old, DateTime.UtcNow.AddDays(-3));
            using (new FileStream(Path.Combine(used, "server.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                StudioActivity.RemoveOldFolders();
                Same(List(false, false, true, true), new[] { dead, old, fresh, used }.Select(Directory.Exists), "dead, old, just made, in use");
            }
            StudioActivity.RemoveOldFolders();
            AssertFalse(Directory.Exists(used), "its server has gone");
        }
        finally
        {
            foreach (string d in new[] { dead, old, fresh, used }) if (Directory.Exists(d)) Directory.Delete(d, true);
        }
    }

    private static void RunNow()
    {
        OldFolders();
        string dir = Scheduled();
        string? cli = Environment.GetEnvironmentVariable("LYN_CLI");
        Environment.SetEnvironmentVariable("LYN_CLI", Path.Combine(AppContext.BaseDirectory, "lyncs.dll"));
        var wait = StudioActivity.RunNowWait;
        try
        {
            InApp(dir, app =>
            {
                Get(app, "schedules"); // (Studio is in use)
                Activity.KeepIn(app.Config.CacheDir);
                foreach (var body in new[] { Array.Empty<(string, object?)>(), new (string, object?)[] { ("id", "") }, new (string, object?)[] { ("id", null) } }) Refused(app, 400, "An id is required", "schedules/run", body);
                Refused(app, 422, "\"id\" must be text", "schedules/run", ("id", List("0:clean-up")));
                foreach (object id in new object[] { "clean-up", "1:clean-up", "0:clean-up ", 0, "12:clean-up", "../../x" }) Refused(app, 404, "No task has this id", "schedules/run", ("id", id));
                Same(List(), Ran(dir), "nothing ran");

                Fields Run_(string id) => Post(app, "schedules/run", ("id", id));
                AppContext.SetData("lyn.test.option", "of the server only");
                string errors = "", log = Said(() => errors = Said(() => LynAuth.WithUser(Map(("id", 7), ("name", "Ann")), () =>
                {
                    // The same one twice at once, and another one beside them
                    Fields a = null!, b = null!, c = null!;
                    Parallel.Invoke(() => a = Run_("11:two at once"), () => b = Run_("11:two at once"), () => c = Run_("7:clean-up"));
                    Same(List("ran", "skipped"), new[] { (string)a["status"]!, (string)b["status"]! }.Order(), "one ran, one was skipped");
                    Same(Map(("ok", false), ("status", "skipped"), ("durationMs", null), ("error", "Not run: it is still running")), "skipped".Equals(a["status"]) ? a : b, "it says why");
                    AssertEqual("ran", c["status"], "the other one ran");
                    Same(List("second clean-up", "two at once"), Ran(dir).Order(StringComparer.Ordinal), "each once");

                    Fields fails = null!, exits = null!, prints = null!;
                    Parallel.Invoke(() => fails = Run_("1:fails"), () => exits = Run_("2:exits"), () => prints = Run_("3:prints"));
                    AssertEqual($"False failed no route to redis://{Dots}@cache.internal", $"{fails["ok"]} {fails["status"]} {fails["error"]}", "one that throws");
                    AssertTrue(fails["durationMs"] is not null, "how long it took");
                    Same(Map(("ok", false), ("status", "failed"), ("durationMs", null), ("error", "The task ended its process (exit code 3)")), exits, "one that ends its process");
                    AssertEqual("ran", prints["status"], "one that prints");
                    AssertNotContains(Canonical(prints), "printed", "not into the answer");
                    Fields bad = null!, who = null!, mails = null!;
                    Parallel.Invoke(() => bad = Run_("5:bad"), () => who = Run_("8:who"), () => mails = Run_("9:mails"));
                    AssertEqual("ran ran ran", $"{bad["status"]} {who["status"]} {mails["status"]}", "one the scheduler can't run still runs when asked to: " + Canonical(bad) + Canonical(who) + Canonical(mails));
                    return 0;
                })), stdout: true);
                AssertTrue(log.Contains("printed by the task") && errors.Contains("to stderr"), "what it prints is in the server's log: " + log + errors);
                AssertTrue(Ran(dir).Contains("who nobody  "), "nobody is signed in there: " + string.Join(',', Ran(dir)));
                AssertEqual("The task's process ended before it finished", Value(Task_(app, "2:exits"), "lastRun", "error"), "its last run failed");
                AssertEqual("ran", Value(Task_(app, "3:prints"), "lastRun", "status"), "a last run");
                AssertEqual("From a task", Value(Get(app, "mail"), "messages", 0, "subject"), "mail of another process is listed");

                // Started by `serve --prod`, which says so to its own process only, the task's process is in production too
                LynConfig.MarkProduction();
                try { AssertEqual("ran", new StudioActivity(app.Project).Run(Map(("id", "8:who")))["status"], "in production"); }
                finally { LynConfig.ResetProduction(); }
                AssertTrue(Ran(dir).Contains("who nobody  production"), "it knows: " + string.Join(',', Ran(dir)));

                // One that ended its process gives back the lock against overlapping: the next run needs it
                for (int i = 1; i <= 2; i++)
                {
                    AssertEqual("The task ended its process (exit code 5)", Run_("10:exits alone")["error"], "run " + i);
                    AssertEqual(i, Ran(dir).Count(r => r == "exits alone"), "it did run");
                }
                var alone = LynSchedule.Tasks()[10];
                AssertTrue(alone.Lock(), "the scheduler of this server runs it");
                AssertEqual("skipped", Run_("10:exits alone")["status"], "then it isn't run");
                AssertFalse(alone.Lock(), "and the scheduler's lock stays");
                alone.Unlock();
                // Nor does it keep the lock when it couldn't start
                string? temp = Environment.GetEnvironmentVariable("TMPDIR");
                Environment.SetEnvironmentVariable("TMPDIR", Path.Combine(dir, "gone"));
                try { AssertEqual("failed", Run_("10:exits alone")["status"], "no temporary folder"); }
                finally { Environment.SetEnvironmentVariable("TMPDIR", temp); }
                if (!OperatingSystem.IsWindows()) AssertTrue(alone.Lock(), "the scheduler can run it");
                alone.Unlock();

                // Longer than Studio waits: it goes on
                StudioActivity.RunNowWait = TimeSpan.Zero;
                Same(Map(("ok", true), ("status", "running"), ("durationMs", null), ("error", null)), Run_("4:slow"), "the task goes on");
                AssertEqual("skipped", Run_("4:slow")["status"], "and isn't started again");
                Same(true, Task_(app, "4:slow")["running"], "the list says that it runs");
                Until(() => Ran(dir).Contains("slow"), "it runs, though its app started slower than Studio waited");
                StudioActivity.RunNowWait = wait;
                using (var restarted = StudioContractTests.Open(dir).Project)
                {
                    // (this process's LynSchedule now has the tasks twice; the ids of the first ones are the same)
                    var again = new StudioActivity(restarted);
                    AssertEqual("skipped", again.Run(Map(("id", "4:slow")))["status"], "a server that was started anew doesn't run it twice either");
                }
                File.WriteAllText(Path.Combine(dir, "go"), "");
                Until(() => Task_(app, "4:slow")["running"] is false, "it ends");
                AssertEqual("ran", Value(Task_(app, "4:slow"), "lastRun", "status"), "its end is noted, though nobody waited");
                AssertEqual(1, Ran(dir).Count(r => r == "slow"), "it ran once");

                // An app that doesn't start
                string setup = Path.Combine(dir, "app", "LynStartup.cs"), good = File.ReadAllText(setup);
                void Starts(string with) => Write(dir, "app/LynStartup.cs", good.Replace("string dir = app.Config.Root;", "string dir = app.Config.Root; " + with));
                Said(() =>
                {
                    Starts("if (dir.Length > 0) throw new InvalidOperationException(\"no password=S3cret here\");");
                    var broken = Run_("0:clean-up");
                    AssertTrue(broken["status"] is "failed" && ((string)broken["error"]!).Contains("no password=" + Dots), "says why: " + Canonical(broken));
                    Starts("if (dir.Length > 0) Environment.Exit(4);");
                    AssertEqual("The app ended before it ran the task (exit code 4): the server's log may say why", Run_("0:clean-up")["error"], "one that ends at once");
                    Write(dir, "app/LynStartup.cs", good.Replace("\"clean-up\"", "\"tidy\""));
                    AssertEqual("`lyncs schedule:run` doesn't know this task: register it in app/LynStartup.cs", Run_("0:clean-up")["error"], "one that doesn't have the task");
                });
                AssertEqual(0, Ran(dir).Count(r => r == "clean-up"), "none of these ran it");
                Write(dir, "app/LynStartup.cs", good);
            });
        }
        finally
        {
            StudioActivity.RunNowWait = wait;
            AppContext.SetData("lyn.test.option", null);
            Environment.SetEnvironmentVariable("LYN_CLI", cli);
        }
    }

    /// <summary>An app that its own program serves (UseLyn): there is no command that could run its tasks.</summary>
    private static void RunHere()
    {
        string? cli = Environment.GetEnvironmentVariable("LYN_CLI");
        Environment.SetEnvironmentVariable("LYN_CLI", null);
        try
        {
            AssertFalse(StudioActivity.HasCommand(), "this program isn't lyncs");
            InApp(Project("ui/pages/index.lyncs", Home), app =>
            {
                var ran = new List<object?>();
                LynSchedule.EveryMinute("who", () => ran.Add(LynAuth.User()));
                LynSchedule.EveryMinute("fails", () => throw new InvalidOperationException("password=S3cret refused"));
                using ManualResetEventSlim running = new(), end = new();
                LynSchedule.EveryMinute("slow", () => { running.Set(); end.Wait(); });
                LynAuth.WithUser(Map(("id", 7)), () => { AssertEqual("ran", Post(app, "schedules/run", ("id", "0:who"))["status"]); return 0; });
                Same(List((object?)null), ran, "without the user of the request that asked for it");
                var failed = (Fields)null!;
                AssertContains(Said(() => failed = Post(app, "schedules/run", ("id", "1:fails"))), "scheduled task 'fails' failed", "the log says so too");
                AssertEqual($"failed password={Dots} refused", $"{failed["status"]} {failed["error"]}");
                var wait = StudioActivity.RunNowWait;
                StudioActivity.RunNowWait = TimeSpan.FromMilliseconds(50);
                try
                {
                    AssertEqual("running", Post(app, "schedules/run", ("id", "2:slow"))["status"]);
                    running.Wait();
                    AssertEqual("skipped", Post(app, "schedules/run", ("id", "2:slow"))["status"], "one at a time");
                    Same(true, Task_(app, "2:slow")["running"], "it runs");
                }
                finally { StudioActivity.RunNowWait = wait; end.Set(); }
                Until(() => Task_(app, "2:slow")["running"] is false, "it ends");
                AssertEqual("ran", Value(Task_(app, "2:slow"), "lastRun", "status"));

                // PreventOverlap knows of the runs of other processes only for Run now
                LynSchedule.EveryMinute("alone", () => ran.Add("alone")).PreventOverlap();
                new Activity(app.Config.CacheDir).Renew();
                Activity.KeepIn(app.Config.CacheDir);
                string key = LynSchedule.Keys(LynSchedule.Tasks())[3];
                var elsewhere = Activity.Keeping()!.RunStarted(key)!;
                AssertEqual("skipped", Post(app, "schedules/run", ("id", "3:alone"))["status"], "schedule:work runs it");
                elsewhere.Ended(Activity.LastRun.Ended(Activity.Now(), TimeSpan.Zero, null), new[] { key });
                AssertEqual("ran", Post(app, "schedules/run", ("id", "3:alone"))["status"], "and now no more");
            });
        }
        finally { Environment.SetEnvironmentVariable("LYN_CLI", cli); }
    }

    private static void RunOne()
    {
        string dir = Project("ui/pages/index.lyncs", Home), file = Path.Combine(MakeTempDir(), "run.json");
        int did = 0;
        string? Load()
        {
            LynSchedule.Reset();
            LynSchedule.Hourly("exclusive", 1, () => did++).PreventOverlap();
            return null;
        }
        Fields Asked(int code, Func<string?> load)
        {
            File.WriteAllText(file, "{\"id\":\"0:exclusive\"}");
            AssertEqual(code, StudioActivity.RunOne(file, dir, load), "its exit code");
            return LynJson.ParseObject(File.ReadAllText(file));
        }
        var res = Asked(0, Load);
        AssertEqual("ran ", $"{res["status"]} {res["error"]}", "it says so");
        AssertTrue(res["startedAt"] is not null && res["durationMs"] is not null, "and since when");
        using (new Activity(LynConfig.Load(dir).CacheDir).Once(Activity.TaskKeys(new[] { "exclusive" })[0]))
            AssertEqual("skipped Not run: it is still running", Asked(0, Load) is var s ? $"{s["status"]} {s["error"]}" : "", "another Run now has it");
        AssertEqual(1, did, "once in all");
        AssertEqual("failed no such app", Asked(1, () => "no such app") is var f ? $"{f["status"]} {f["error"]}" : "");
        AssertEqual($"failed redis://{Dots}@h is down", Asked(1, () => throw new InvalidOperationException("redis://app:S3cr/et@1@h is down")) is var g ? $"{g["status"]} {g["error"]}" : "");
        AssertEqual("failed", Asked(1, () => { Load(); LynSchedule.Reset(); LynSchedule.Hourly("exclusive", 1, () => throw new InvalidOperationException()); return null; })["status"], "one that throws");
        File.WriteAllText(file, "{\"id\":\"0:exclusive\"}");
        AssertEqual(0, StudioActivity.RunOne(file, dir, () => { Load(); File.Delete(file); return null; }), "nobody waits any more");
        AssertEqual("2 False", $"{did} {File.Exists(file)}", "it runs all the same, and the file isn't made again");
    }

    // -------------------------------------------------------------------------------------------------- Sent Mail

    private static void Mail()
    {
        InApp(Project("ui/pages/index.lyncs", Home), app =>
        {
            Same(Map(("scope", "shared"), ("messages", List())), Get(app, "mail"), "none");
            Activity.KeepIn(app.Config.CacheDir);
            LynMail.Send("ann@x.example", "Your link", "<a href='https://shop.example/reset/abc'>Reset</a>", "Reset", "Shop <shop@x.example>");
            var row = (Fields)Items(Get(app, "mail"), "messages").Single()!;
            Keys("the list has no bodies: a mail", row, "id", "sentAt", "to", "recipients", "subject", "transport", "status", "error");
            var m = Get(app, "mail/message?id=" + row["id"]);
            AssertEqual("<a href='https://shop.example/reset/abc'>Reset</a> Reset Shop <shop@x.example>", $"{m["html"]} {m["text"]} {m["from"]}", "the message has");
            var res = StudioContractTests.Ask(app, "GET", "mail/message?id=" + row["id"], new() { ["Host"] = "localhost:8080", ["X-Lyn-Studio"] = "1" });
            AssertTrue(res.Header("Content-Type")!.StartsWith("application/json"), "as JSON: no address serves its HTML as a page");
            foreach (string none in new[] { "mail/message", "mail/message?id=" }) Refused(app, 400, "An id is required", none, null);
            foreach (string id in new[] { "7", "../../.env", "..%2Fon", "on", row["id"] + ".json", row["id"] + "%00", "%20" + row["id"] })
                Refused(app, 404, "This mail is no longer kept", "mail/message?id=" + id, null);
            Same(Map(("ok", true)), Post(app, "mail/clear"), "cleared");
            Refused(app, 404, "This mail is no longer kept", "mail/message?id=" + row["id"], null);
            Same(List(), Get(app, "mail")["messages"], "none left");
        });

        // In production none is kept, and Studio, where an app opens it there, has no section for it
        LynReset.All();
        string? was = Environment.GetEnvironmentVariable("LYN_ENV");
        Environment.SetEnvironmentVariable("LYN_ENV", "production");
        LynEnv.Set("APP_KEY", "0123456789abcdef0123456789abcdef");
        try
        {
            var live = LynApp.FromDir(Project("ui/pages/index.lyncs", Home));
            live.UseStudio(_ => true);
            var features = Items(Get(live, "overview"), "features");
            AssertTrue(!features.Contains("activity.mail") && features.Contains("activity.schedules"), "no Sent Mail: " + Canonical(features));
            foreach (string action in new[] { "mail", "mail/message?id=x" }) Refused(live, 404, "Unknown studio endpoint", action, null);
            Refused(live, 404, "Unknown studio endpoint", "mail/clear", Array.Empty<(string, object?)>());
            Activity.KeepIn(live.Config.CacheDir);
            LynMail.Send("ann@x.example", "Hi", null, "x");
            AssertFalse(Directory.Exists(Path.Combine(live.Config.CacheDir, "studio")), "and nothing says that Studio is in use");
            live.Project.Dispose();
        }
        finally { Environment.SetEnvironmentVariable("LYN_ENV", was); }
    }

    private static void ServerRestarts()
    {
        string dir = Project("lyn.json", """{"name":"Shop"}""", "ui/pages/index.lyncs", Home, "app/LynStartup.cs", """
            using Lyn.Http;
            using Lyn.Mail;
            using Lyn.Schedule;
            public static class LynStartup
            {
                public static void Configure(LynApp app)
                {
                    LynSchedule.EveryMinute("tick", () => { });
                    app.Use((req, next) => { if (req.Path == "/send") LynMail.Send("ann@x.example", "Before the restart", null, "x"); return next(req); });
                }
            }
            """);
        string old = Write(dir, ".lyn-cache/studio/mail/1700000000000000-0000000a.json", "{}");
        for (int round = 1; round <= 2; round++)
            Served(dir, get =>
            {
                if (round == 1)
                {
                    AssertFalse(File.Exists(old), "a mail of more than a day ago is gone when the server starts");
                    get("/send");
                    AssertContains(Post_(get, "schedules/run", "{\"id\":\"0:tick\"}"), "\"status\":\"ran\"");
                }
                AssertContains(get("/_lyn/studio/api/mail"), "Before the restart", "through a real server, round " + round);
                string runs = get("/_lyn/studio/api/schedules");
                AssertTrue(runs.Contains("\"status\":\"ran\"") && runs.Contains("\"scope\":\"shared\""), "the last run too: " + runs);
                // The server's own threads compile too, a page with much in it as well
                Write(dir, "ui/pages/deep.lyncs", $"public LynNode Deep() {{ return ({string.Concat(Enumerable.Repeat("<div>", 150))}x{string.Concat(Enumerable.Repeat("</div>", 150))}); }}");
                AssertContains(get("/_lyn/studio/api/diagnostics"), "{\"file\":\"ui/pages/deep.lyncs\",\"errors\":0,\"warnings\":0}");
                AssertContains(get("/_lyn/studio/api/graph"), "\"Deep\"");
            });

        string quiet = Project("lyn.json", """{"name":"Shop","studio":false}""", "ui/pages/index.lyncs", Home);
        Served(quiet, get => get("/"));
        AssertFalse(Directory.Exists(Path.Combine(quiet, ".lyn-cache", "studio")), "a server without Studio keeps nothing");

        // Nor does one that an app's tests start
        AssertTrue(Activity.InTestRun(), "this is one");
        foreach (var (entry, loaded, is_) in new[]
        {
            ("Shop.Tests", "", true), ("Shop.Test", "", true), ("testhost", "", true), ("testhost.x86", "", true), ("Shop", "xunit.core", true), ("Shop", "nunit.framework", true), ("Shop", "Microsoft.Testing.Platform", true),
            ("Shop", "Lyn.Cs", false), ("lyncs", "", false), ("Contest", "", false), ("Tests", "", false), (null, "", false)
        }) AssertEqual(is_, Activity.RunnerOf(entry, new[] { loaded, null }), $"{entry} with {loaded}");
        var app = StudioContractTests.Open(Project("ui/pages/index.lyncs", Home));
        using (var server = new DevServer(app, "127.0.0.1", 0)) server.Start();
        AssertEqual(null, Activity.Keeping(), "nothing is kept");
        AssertFalse(Directory.Exists(Path.Combine(app.Config.CacheDir, "studio")), "and nothing made");
        app.Project.Dispose();
    }

    private static string Post_(Func<string, string> get, string action, string body) => get("POST /_lyn/studio/api/" + action + " " + body);

    /// <summary>Runs `lyncs serve` for the folder, and calls it: "/path", or "POST /path body".</summary>
    private static void Served(string dir, Action<Func<string, string>> test)
    {
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        int port = FreePort();
        foreach (string a in new[] { Path.Combine(AppContext.BaseDirectory, "lyncs.dll"), "serve", dir, "--host", "127.0.0.1", "--port", port.ToString(CultureInfo.InvariantCulture) }) psi.ArgumentList.Add(a);
        psi.Environment.Remove("LYN_ENV");
        using var p = Process.Start(psi)!;
        var said = new System.Text.StringBuilder();
        p.OutputDataReceived += (_, e) => { lock (said) said.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { lock (said) said.AppendLine(e.Data); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            string Fetch(string what)
            {
                string[] w = what.Split(' ', 3);
                using var req = new HttpRequestMessage(w.Length == 3 ? HttpMethod.Post : HttpMethod.Get, $"http://127.0.0.1:{port}{(w.Length == 3 ? w[1] : what)}");
                req.Headers.Add("X-Lyn-Studio", "1");
                if (w.Length == 3) req.Content = new StringContent(w[2], System.Text.Encoding.UTF8, "application/json");
                using var res = http.Send(req);
                return new StreamReader(res.Content.ReadAsStream()).ReadToEnd();
            }
            Until(() =>
            {
                if (p.HasExited) throw new InvalidOperationException("lyncs serve ended: " + said);
                try { Fetch("/"); return true; } catch (HttpRequestException) { return false; }
            }, "it answers");
            test(Fetch);
        }
        finally
        {
            Lyn.Util.ChildProcess.Kill(p);
            p.WaitForExit(5000);
        }
    }

    internal static int FreePort()
    {
        while (true)
        {
            int port = Random.Shared.Next(20001, 60000);
            try
            {
                var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
                l.Start();
                l.Stop();
                return port;
            }
            catch (System.Net.Sockets.SocketException) { /* another one */ }
        }
    }

    // ------------------------------------------------------------------------------------------------ Diagnostics

    private static void Checked()
    {
        string dir = Project("lyn.json", """{"name":"Shop"}""", "ui/pages/index.lyncs", Home, "ui/pages/about.lyncs", Home.Replace("Home", "About"), "ui/pages/zoo.lyncs", Home.Replace("Home", "Zoo"));
        InApp(dir, app =>
        {
            static string Counted(Fields d) => string.Join(", ", Items(d, "checked").Select(c => $"{Value(c, "file")} {Value(c, "errors")} {Value(c, "warnings")}"));
            AssertEqual("ui/pages/about.lyncs 0 0, ui/pages/index.lyncs 0 0, ui/pages/zoo.lyncs 0 0", Counted(Get(app, "diagnostics")), "each file, by name");
            // The C# compiler's first mistake, in a file that isn't a .lyncs
            Write(dir, "app/Helper.cs", "class Helper { Nope a; }");
            AssertEqual("app/Helper.cs 1 0, ui/pages/about.lyncs 0 0, ui/pages/index.lyncs 0 0, ui/pages/zoo.lyncs 0 0", Counted(Get(app, "diagnostics")), "most errors first");
            Write(dir, "ui/pages/zoo.lyncs", "public LynNode Zoo() { return (<p>); }");
            Write(dir, "ui/pages/index.lyncs", "public LynNode Home() { return (<i>); }");
            var d = Get(app, "diagnostics");
            AssertEqual("ui/pages/index.lyncs 1 0, ui/pages/zoo.lyncs 1 0, ui/pages/about.lyncs 0 0", Counted(d), "one for each file that Lyn can't read, then by name");
            Same(List("ui/pages/index.lyncs", "ui/pages/zoo.lyncs"), Items(d, "problems").Select(p => Value(p, "file")).Order(), "the numbers are those of the problems");
        });
    }
}
