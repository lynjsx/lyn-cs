using System.Diagnostics;
using System.Text.RegularExpressions;
using Lyn;
using Lyn.Env;
using Lyn.Json;
using Lyn.Mail;
using Lyn.Queue;
using Lyn.Studio;
using Lyn.Testing;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.TestRunner;
using Activity = Lyn.Studio.Activity;
using Fields = System.Collections.Generic.Dictionary<string, object?>;

namespace Lyn.Cs.Tests;

/// <summary>What Studio keeps (mails and last runs): when, how much, for whom, and that it never gets in the app's way. And <see cref="Mask"/>.</summary>
public static class ActivityStoreTests
{
    private const string Dots = "••••••••";
    private const long Second = 1_000_000L, Day = 24 * 3600 * Second;

    public static void Run() => Suite("Studio: what it keeps, and what it hides", () =>
    {
        ATest("masking: addresses, passwords, the values of .env", Masking);
        ATest("cutting: characters and bytes, never half of one", Cuts);
        ATest("when it keeps: Studio in use on this computer within a day, never in production", WhenItKeeps);
        ATest("whose folder: for this user only, no links, no pipes", WhoseFolder);
        ATest("mails: what is kept of one, and other versions' files", Mails);
        ATest("mails: 50, 8 MiB, a day, 256 KiB each", Limits);
        ATest("sending comes first: once, whatever becomes of the copy", SendingComesFirst);
        ATest("each mailer's transport and result; a queued mail; many at once", SendingIsKept);
        ATest("runs: the last one of each task", Runs);
        ATest("runs of other processes, and of one that died", RunsOfOtherProcesses);
        ATest("locks: one at a time, and none where none can be made", Locks);
    });

    private static void ATest(string name, Action body) => Test(name, () =>
    {
        LynReset.All();
        LynMail.Reset();
        var (clock, machine) = (Activity.Clock, Activity.Machine);
        try { body(); }
        finally
        {
            (Activity.Clock, Activity.Machine) = (clock, machine);
            LynReset.All();
            LynMail.Reset();
        }
    });

    // --------------------------------------------------------------------------------------------------- Masking

    private static void Masking()
    {
        foreach (var (text, left) in new[]
        {
            ("can't connect to redis://app:S3cr/et@1@cache.internal:6379/0: timeout", $"can't connect to redis://{Dots}@cache.internal:6379/0: timeout"),
            ("no route to app:S3cr/et@1@cache.internal", $"no route to {Dots}@cache.internal"),
            ("postgresql://db/x?user=u&password=S3cr/et&ssl=true", $"postgresql://db/x?user=u&password={Dots}&ssl=true"),
            ("Host=db;Username=u;Password=S3cr/et@1;Database=x", $"Host=db;Username=u;Password={Dots};Database=x"),
            ("password = \"two words\" passwd='it' PWD=x;Host=db", $"password = {Dots} passwd={Dots} PWD={Dots};Host=db"),
            ("https://token@api.example/v1 (\"app:pw@db\")", $"https://{Dots}@api.example/v1 (\"{Dots}@db\")"),
            ("mail to ann@x.example, or Bo <bo@x.example>", "mail to ann@x.example, or Bo <bo@x.example>"),
            ("a: b@c d:@e @ :@", "a: b@c d:@e @ :@"),
            ("line one\n\tredis://a:b@h\nline  three", $"line one\n\tredis://{Dots}@h\nline  three"),
            ("redis://app@cache", $"redis://{Dots}@cache"),
            ("REDISS+SRV://u:p@h and mysql://v:q@i", $"REDISS+SRV://{Dots}@h and mysql://{Dots}@i"),
            ("https://shop.example/path?x=1", "https://shop.example/path?x=1"),
            ("(app:S3cr/et@1@cache.internal:6379/0)", $"({Dots}@cache.internal:6379/0)"),
            ("dsn=app:S3cr@db/shop,next", $"dsn={Dots}@db/shop,next"),
            ("for ':S3cr@cache'\tand `u:p@h`", $"for '{Dots}@cache'\tand `{Dots}@h`"),
            ("{\"dsn\":\"app:S3cr@db\",\"to\":\"x\"}", $"{{\"dsn\":\"{Dots}@db\",\"to\":\"x\"}}"),
            ("{\"to\":\"ann@x.example\"}", "{\"to\":\"ann@x.example\"}"),
            ("{\"id\":7,\"to\":\"ann@x.example\",\"cc\":[\"bob@x.example\"]}", "{\"id\":7,\"to\":\"ann@x.example\",\"cc\":[\"bob@x.example\"]}"),
            ("{\"id\":7,\"to\":\"app:pw@host\"}", $"{{\"id\":7,\"to\":\"{Dots}@host\"}}"),
            ("{\\\"id\\\":7,\\\"to\\\":\\\"ann@x.example\\\"}", "{\\\"id\\\":7,\\\"to\\\":\\\"ann@x.example\\\"}"),
            ("{\"full name\":7,\"to\":\"ann@x.example\"}", "{\"full name\":7,\"to\":\"ann@x.example\"}"),
            ("{\"url\":\"app:s3cret@host\"}", $"{{\"url\":\"{Dots}@host\"}}"),
            ("{\"id\":7,\"url\":\"app:S3cr/et@1@host\"}", $"{{\"id\":7,\"url\":\"{Dots}@host\"}}"),
            ("{\"id\":7,\"url\":\":S3cr@host\"}", $"{{\"id\":7,\"url\":\"{Dots}@host\"}}"),
            ("corp\\:S3cr@host", $"{Dots}@host"),
            ("to: ann@x.example, npm:@scope/x, @1:2, 12:30 @ home, a:b", "to: ann@x.example, npm:@scope/x, @1:2, 12:30 @ home, a:b"),
            ("", "")
        }) AssertEqual(left, Mask.Secrets(text), $"what is left of {text}: {Mask.Secrets(text)}");
        AssertEqual("", Mask.Secrets(null), "nothing of nothing");
        // An address in an address keeps its secret to itself, however often it is encoded
        AssertEqual($"/a?api_key={Dots}&x=1&reset%5Ftoken={Dots}#token=y", Mask.Query("/a?api_key=1&x=1&reset%5Ftoken=2#token=y"));
        foreach (string next in new[] { "/x?token=abc", "%2Fx%3Ftoken%3Dabc", "%252Fx%253Fa%253D1%2526token%253Dabc", "/x?a=1%26token=abc", "%2525252525" })
        {
            AssertEqual($"/login?next={Dots}&b=2", Mask.Query($"/login?next={next}&b=2"), next);
            AssertEqual($"next={Dots}&b=2", Profiler.RedactText($"next={next}&b=2", new(), 500), next + " in a form");
        }
        AssertEqual(Dots, Mask.Query("%2Fx%3Ftoken%3Dabc"), "a whole value");
        foreach (string next in new[] { "/x?page=2", "%2Fx%3Fpage%3D2", "100%25", "a%", "%2Ftoken%3Dabc", "/x?token=" }) AssertEqual($"/login?next={next}&b=2", Mask.Query($"/login?next={next}&b=2"), next);
        foreach (var (name, secret) in new[]
        {
            ("DB_PASSWORD", true), ("API_TOKEN", true), ("apiKey", true), ("STRIPE_SECRET", true), ("REGION", false), ("APP_NAME", false)
        }) AssertEqual(secret, Mask.IsSecretName(name), name);

        string env = Path.Combine(MakeTempDir(), ".env");
        File.WriteAllText(env, "DB_PASSWORD='p w+1/é'\nSHORT_KEY=abc\nREGION=frankfurt\nAPI_TOKEN=tok-1234\nAPI_TOKEN_LONG=tok-1234-5678\n");
        AssertEqual("p w+1/é", Mask.Secrets("p w+1/é"), "before it is loaded");
        LynEnv.Load(env);
        AssertEqual($"in frankfurt with {Dots}, {Dots}, {Dots} and abc", Mask.Secrets("in frankfurt with p w+1/é, p+w%2B1%2F%C3%A9, p%20w%2B1%2F%C3%A9 and abc"),
            "the values of .env's secrets, also as they stand in an address; not those of three letters");
        AssertEqual($"{Dots} {Dots}", Mask.Secrets("tok-1234-5678 tok-1234"), "the longer one first");
        LynEnv.Reset();
        AssertEqual("tok-1234", Mask.Secrets("tok-1234"), "and no more when it is gone");
        // Paths under a name like a secret's: every message with a file's name has the app's own
        string dir = Path.GetDirectoryName(env)!;
        File.WriteAllText(env, $"PWD=/srv/shop\nOLDPWD=/srv/old\nSSH_AUTH_SOCK=/tmp/agent.42\nAUTH_DIR={dir}\nAUTH_FILE=/no/such/folder\nDB_PWD=/srv/shop2\n");
        LynEnv.Load(env);
        AssertEqual($"{dir}/app.cs: /srv/shop /srv/old /tmp/agent.42 {Dots} {Dots}", Mask.Secrets($"{dir}/app.cs: /srv/shop /srv/old /tmp/agent.42 /no/such/folder /srv/shop2"), "a folder is no secret");
        LynEnv.Reset();

        string at = Mask.Message(new string('x', 995) + " redis://app:S3cr/et@1@host/" + new string('y', 500));
        AssertTrue(at.Length == 1001 && at.EndsWith(" redi…") && !at.Contains("S3"), "masked first, then cut at 1,000 characters: " + at.Length);
        AssertNotContains(Mask.Message(new string('x', 980) + " redis://app:S3cr/et@1@host"), "S3cr", "so no half of a password is left");
        AssertEqual("", Mask.Message((string?)null), "no message at all");
        AssertEqual("System.IO.IOException", Mask.Message(new IOException(" ")), "an error without a message");
        AssertContains(Mask.Message(new AggregateException(new IOException("redis://a:b@h"))), $"redis://{Dots}@h", "one inside another");
        var clock = Stopwatch.StartNew();
        static string Many(string s, int n) => string.Concat(Enumerable.Repeat(s, n));
        foreach (string odd in new[] { Many("a:", 32_000), Many("a-", 32_000) + "@", Many("\":\"", 21_000) + "@", new string('@', 64_000), Many("://", 21_000) + "@" }) Mask.Message(odd);
        Mask.Message(new string(':', 60_000) + " " + new string('a', 60_000) + "@ password=" + new string('"', 60_000) + new string('z', 12 << 20));
        AssertTrue(clock.ElapsedMilliseconds < 3000, "a message of 12 MB takes no time: " + clock.ElapsedMilliseconds);
    }

    private static void Cuts()
    {
        AssertEqual("abc", Mask.Cut("abc", 3), "as long as it may be");
        AssertEqual("ab…", Mask.Cut("abc", 2), "one longer");
        AssertEqual("a😀…", Mask.Cut("a😀b", 2), "characters are code points");
        AssertEqual("a😀", Mask.Cut("a😀", 2), "also when they are two chars");
        AssertEqual("é…", Mask.Start("éé", 3), "bytes of UTF-8: no character is cut");
        AssertEqual("a…", Mask.Start("a😀", 4), "of four bytes");
        AssertEqual("a😀", Mask.Start("a😀", 5), "that just fits");
        AssertEqual("a…", Mask.Start("a€b", 3), "of three");
        AssertTrue(Mask.IsLonger("ab", 1) && !Mask.IsLonger("ab", 2) && !Mask.IsLonger("", 0), "IsLonger");
    }

    // ------------------------------------------------------------------------------------------------ When and where

    private static string Cache() => RemoteDemo.RealPath(MakeTempDir("lyncs_kept_"));

    private static List<string> Names(string dir) =>
        Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(dir, p).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();

    private static Activity.Mail Mail_(string? subject) => new("shop@x.example", "Ann <ann@x.example>", subject, "Hello", null, "smtp", "sent", null, Array.Empty<(string, string)>());

    private static void Send(string subject) => LynMail.Send("ann@x.example", subject, null, "Hello");

    private static List<object?> Subjects(Activity store) => store.Mails().Select(m => m["subject"]).ToList();

    private static void WhenItKeeps()
    {
        string cache = Cache();
        var store = new Activity(cache);
        store.Renew();
        AssertEqual(null, Activity.Keeping(), "a process that isn't one of lyncs' commands keeps nothing");
        Send("not kept");
        Activity.KeepIn(cache);
        AssertTrue(Activity.Keeping() is not null, "with Studio in use on this computer a command keeps");
        Send("kept");
        Same(List("kept"), Subjects(store), "the mail is there");

        string none = Cache();
        Activity.KeepIn(none);
        AssertEqual(null, Activity.Keeping(), "nobody opened Studio here");
        Send("not kept");
        Same(List(), Names(none), "nothing is made then");

        // Another computer: a folder that was copied to a server, or shared by two containers
        Activity.KeepIn(cache);
        var here = Activity.Machine;
        Activity.Machine = () => "another.host";
        AssertEqual(null, Activity.Keeping(), "on another machine nothing is kept");
        Send("not kept");
        AssertEqual(1, store.Mails().Count, "and nothing deleted");
        store.Renew();
        AssertTrue(Activity.Keeping() is not null, "until Studio is used there");
        Activity.Machine = here;
        AssertEqual(null, Activity.Keeping(), "then no longer here");
        store.Renew();

        // A day after the last request to Studio
        var clock = Activity.Clock;
        Activity.Clock = () => clock() + Day - 60 * Second;
        AssertTrue(Activity.Keeping() is not null, "for a day");
        store.Renew();
        Activity.Clock = () => clock() + 2 * Day - 120 * Second;
        AssertTrue(Activity.Keeping() is not null, "which each request to Studio starts again");
        Activity.Clock = () => clock() + 2 * Day;
        Send("not kept");
        AssertEqual(null, Activity.Keeping(), "then no more");
        Activity.Clock = clock;
        AssertEqual(0, store.Mails().Count, "and what was there is deleted");

        store.Renew();
        string on = Path.Combine(cache, "studio", "on.json");
        File.SetLastWriteTimeUtc(on, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        store.Renew();
        AssertEqual(2020, File.GetLastWriteTimeUtc(on).Year, "one page of requests writes on.json once");
        string machine = LynJson.Quote(Activity.Machine());
        foreach (string bad in new[] { "", "{", "[]", $"{{\"machine\":{machine}}}", $"{{\"machine\":{machine},\"until\":\"99999999999\"}}", "{\"until\":99999999999}" })
        {
            File.WriteAllText(on, bad);
            AssertEqual(null, Activity.Keeping(), "an on.json that says nothing: " + bad);
        }
        store.Renew();
        AssertTrue(Activity.Keeping() is not null, "a new one replaces it");

        string? was = Environment.GetEnvironmentVariable("LYN_ENV");
        Environment.SetEnvironmentVariable("LYN_ENV", "production");
        try
        {
            AssertEqual(null, Activity.Keeping(), "nothing in production");
            Send("not kept");
            new Activity(none).Renew();
        }
        finally { Environment.SetEnvironmentVariable("LYN_ENV", was); }
        Same(List(), Names(none), "nor does Studio there say that it is in use");
        AssertEqual(0, store.Mails().Count, "nothing was kept");
        Activity.KeepIn(null);
        Activity.WorkerStarts(cache);
        AssertEqual(null, Activity.Keeping(), "a command that a test calls doesn't keep");
    }

    private static void WhoseFolder()
    {
        if (OperatingSystem.IsWindows()) return;
        string cache = Cache(), a = new('a', 40);
        var store = new Activity(cache);
        store.Renew();
        store.Add(Mail_("one"), Activity.Now());
        var run = store.RunStarted(a)!;
        store.Once(a)!.Dispose();
        static UnixFileMode Mode(string path) => File.GetUnixFileMode(path);
        const UnixFileMode mine = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        foreach (string name in Names(cache))
        {
            string path = Path.Combine(cache, name);
            AssertEqual(Directory.Exists(path) ? mine | UnixFileMode.UserExecute : mine, Mode(path), name + ": for this user only");
        }
        run.Ended(Activity.LastRun.Ended(Activity.Now(), TimeSpan.Zero, null), new[] { a });
        AssertEqual(mine, Mode(Path.Combine(cache, "studio", "schedule.json")), "schedule.json too");

        Activity.KeepIn(cache);
        File.SetUnixFileMode(Path.Combine(cache, "studio"), (UnixFileMode)0b111_111_111);
        AssertEqual(null, Activity.Keeping(), "a folder others can write to isn't trusted");
        store.Renew();
        store.Add(Mail_("two"), Activity.Now());
        AssertEqual(mine | UnixFileMode.UserExecute, Mode(Path.Combine(cache, "studio")), "it is closed before anything goes in");

        string linked = Cache(), elsewhere = Cache();
        Directory.CreateSymbolicLink(Path.Combine(linked, "studio"), elsewhere);
        var through = new Activity(linked);
        through.Renew();
        through.Add(Mail_("x"), Activity.Now());
        AssertEqual(null, through.RunStarted(new string('b', 40)), "no run");
        Same(List(), Names(elsewhere), "a link leads nothing elsewhere");
        string says = LynJson.Stringify(Map(("machine", Activity.Machine()), ("until", 99999999999L)));
        File.WriteAllText(Path.Combine(elsewhere, "on.json"), says);
        Activity.KeepIn(linked);
        AssertEqual(null, Activity.Keeping(), "nor is one followed to read");

        string on = Path.Combine(cache, "studio", "on.json"), other = Path.Combine(Cache(), "on.json");
        File.WriteAllText(other, says);
        File.Delete(on);
        File.CreateSymbolicLink(on, other);
        Activity.KeepIn(cache);
        AssertEqual(null, Activity.Keeping(), "nor a linked file");
        using (var fifo = Process.Start("mkfifo", Path.Combine(cache, "studio", "mail", "9999999999999999-00000000.json"))) fifo.WaitForExit();
        Same(List("two", "one"), Subjects(store), "a pipe in the folder isn't waited for");
    }

    // ----------------------------------------------------------------------------------------------------- Mails

    private static void Mails()
    {
        string cache = Cache();
        var store = new Activity(cache);
        Same(List(), store.Mails(), "none yet");
        Same(List(), Names(cache), "and reading makes no folder");
        var m = Mail_("Your <order>") with { Html = "<p>Hi</p>", Text = "", Headers = new[] { ("Content-Type", "text/html"), ("X-Id", "7") } };
        store.Add(m, 1_700_000_000_123_456L);
        Same(List(), store.Mails(), "a mail of 2023 isn't kept");
        long at = Activity.Now();
        store.Add(m, at);
        var got = store.Mails()[0];
        AssertTrue(Regex.IsMatch((string)got["id"]!, @"\A\d{16}-[0-9a-f]{8}\z"), "its id");
        got.Remove("id");
        Same(Map(("sentAt", at / Second), ("from", "shop@x.example"), ("replyTo", null), ("to", List("Ann <ann@x.example>")), ("cc", List()), ("bcc", List()), ("recipients", 1),
            ("subject", "Your <order>"), ("transport", "smtp"), ("status", "sent"), ("error", null), ("text", null), ("html", "<p>Hi</p>"), ("cut", false),
            ("headers", List(Map(("name", "Content-Type"), ("value", "text/html")), Map(("name", "X-Id"), ("value", "7")))), ("attachments", List())), got, "all of it, an empty text is none");

        object? Error(string? why)
        {
            store.Add(Mail_("Failed") with { Status = "failed", Error = why }, Activity.Now());
            return store.Mails()[0]["error"];
        }
        string error = (string)Error("535 for smtp://app:S3cr/et@1@mx " + new string('x', 2000))!;
        AssertTrue(error.StartsWith($"535 for smtp://{Dots}@mx ") && error.Length == 1001, "its error is masked and cut: " + error);
        AssertEqual("The mail wasn't sent", Error(""), "a failure always has a reason");
        AssertEqual("The mail wasn't sent", Error(null), "without one too");
        store.Add(Mail_(null) with { To = null, Error = "x" }, Activity.Now());
        Same(Map(("error", null), ("to", List()), ("recipients", 0), ("subject", "")), Pick(store.Mails()[0], "error", "to", "recipients", "subject"), "one that was sent has no error");

        string folder = Path.Combine(cache, "studio", "mail");
        const string lists = "\"cc\":[],\"bcc\":[],\"headers\":[],\"attachments\":[]}";
        foreach (string other in new[] { "{", "[1]", "{}", "{\"sentAt\":1,\"status\":\"new\",\"to\":[]," + lists, "{\"sentAt\":1,\"status\":\"sent\",\"to\":\"x\"," + lists, "{\"status\":\"sent\",\"to\":[]," + lists })
            File.WriteAllText(Path.Combine(folder, $"{Activity.Now():D16}-0000000f.json"), other);
        AssertEqual(5, store.Mails().Count, "files another version wrote are passed over");
        string half = Path.Combine(folder, "1700000000000000-0a1b2c3d.json." + new string('0', 32) + ".tmp");
        File.WriteAllText(half, "{");
        store.Mails();
        AssertTrue(File.Exists(half), "one that is being written stays");
        File.SetLastWriteTimeUtc(half, DateTime.UtcNow.AddMinutes(-2));
        store.Mails();
        AssertFalse(File.Exists(half), "one of a process that died is cleaned up");
        File.WriteAllText(half, "{");
        store.ClearMails();
        Same(List("studio", "studio/mail"), Names(cache), "emptied");
    }

    private static void Limits()
    {
        var store = new Activity(Cache());
        for (int i = 1; i <= 60; i++) store.Add(Mail_("Mail " + i), Activity.Now());
        var kept = Subjects(store);
        AssertEqual("50 Mail 60 Mail 11", $"{kept.Count} {kept[0]} {kept[49]}", "the newest 50, newest first");

        store.ClearMails();
        var big = Mail_(new string('s', 999) + "😀tail") with
        {
            Html = new string('h', 300 << 10), Text = new string('t', 256 << 10), To = new string('a', 5000),
            Headers = Enumerable.Range(0, 150).Select(i => ("X-" + i, new string('v', 2000))).ToList()
        };
        store.Add(big, Activity.Now());
        var m = store.Mails()[0];
        AssertTrue(m["html"] is string html && html.Length == (256 << 10) + 1 && html.EndsWith("h…") && m["cut"] is true, "256 KiB of HTML and the sign that there was more");
        AssertEqual(big.Text, m["text"], "a text of 256 KiB fits");
        AssertEqual(new string('s', 999) + "😀…", m["subject"], "a subject of 1,000 characters");
        AssertEqual(1001, ((string)Value(m, "to", 0)!).Length, "an address too");
        AssertEqual(100, Items(m, "headers").Count, "100 headers");
        store.Add(big with { Html = null }, Activity.Now());
        Same(false, store.Mails()[0]["cut"], "cut is about the text and the HTML");

        store.ClearMails();
        for (int i = 0; i < 45; i++) store.Add(Mail_("quarter") with { Html = new string('h', 200 << 10) }, Activity.Now());
        AssertEqual(40, store.Mails().Count, "8 MiB in all");

        store.ClearMails();
        store.Add(Mail_("nearly a day old"), Activity.Now() - Day + 30 * Second);
        AssertEqual(1, store.Mails().Count, "nearly a day old");
        var clock = Activity.Clock;
        Activity.Clock = () => clock() + 60 * Second;
        AssertEqual(0, store.Mails().Count, "older than a day");
    }

    private sealed class OwnMailer(Action<LynMail.Message> does) : LynMail.IDriver
    {
        public void Deliver(LynMail.Message msg) => does(msg);
    }

    private static string Summary(string cache) => new Activity(cache).Mails()[0] is var m ? $"{m["subject"]} {m["status"]} {m["error"]}" : "";

    private static void SendingComesFirst()
    {
        string cache = Cache(), folder = Path.Combine(cache, "studio", "mail");
        new Activity(cache).Renew();
        Activity.KeepIn(cache);
        var sent = new List<object?>();
        LynMail.Use(new OwnMailer(m => sent.Add(m.Subject)));
        File.WriteAllText(folder, "a file where the folder should be");
        Send("one");
        Same(List("one"), sent, "sent, though nothing could be kept");
        File.Delete(folder);
        LynMail.Use(new OwnMailer(m => { sent.Add(m.Subject); throw new InvalidOperationException("550 mailbox full"); }));
        AssertEqual("550 mailbox full", AssertThrows<InvalidOperationException>(() => Send("two")).Message, "a failure comes out as it was");
        AssertEqual("two failed 550 mailbox full", Summary(cache), "and is kept");
        AssertEqual(2, sent.Count, "handed over once");
        foreach (string bad in new[] { "a@b.example\r\nBcc: c@d.example", "a@b.example, c@d.example" }) AssertThrows<ArgumentException>(() => LynMail.Send(bad, "x", null, "y"));
        AssertEqual(1, new Activity(cache).Mails().Count, "an address that is refused before the mailer has it isn't kept");

        // 12 MB, and more: what isn't kept isn't looked at
        LynMail.Use(new OwnMailer(m => sent.Add(m.Subject)));
        LynMail.Send("ann@x.example", "huge", new string('\ud800', 12 << 20)); // no character: it can't be written as UTF-8
        var huge = new Activity(cache).Mails()[0];
        AssertTrue(huge["subject"] is "huge" && huge["cut"] is true && ((string)huge["html"]!).Length <= (256 << 10) + 1, "12 MB that aren't text: sent, kept in part");
    }

    private static void SendingIsKept()
    {
        string cache = Cache();
        var store = new Activity(cache);
        store.Renew();
        Activity.KeepIn(cache);
        foreach (var (what, driver) in new (string, LynMail.IDriver)[]
        {
            ("memory logged", new LynMail.ArrayDriver()), ("log logged", new LynMail.LogDriver(TextWriter.Null)), ("OwnMailer sent", new OwnMailer(_ => { })), ("smtp failed", new LynMail.SmtpDriver("127.0.0.1", 1)),
            ("resend failed", new LynMail.HttpApiDriver("resend", "re_key", "http://127.0.0.1:1")), ("postmark failed", new LynMail.HttpApiDriver("postmark", "pm_key", "http://127.0.0.1:1")),
            ("mailgun failed", new LynMail.HttpApiDriver("mailgun", "mg_key", "http://127.0.0.1:1"))
        })
        {
            LynMail.Use(driver);
            try { LynMail.Send("ann@x.example", "Hi", "<b>x</b>", "x", "Shop <shop@x.example>"); } catch (Exception) when (what.EndsWith("failed")) { /* kept as failed */ }
            var m = store.Mails()[0];
            AssertEqual(what, $"{m["transport"]} {m["status"]}", "transport and status");
            AssertEqual(what.EndsWith("failed"), m["error"] is not null, "an error only for one that failed");
            AssertEqual(what.StartsWith("smtp"), Items(m, "headers").Any(h => Value(h, "name") is "MIME-Version"), "the headers it was built with");
            AssertNotContains(Canonical(m), "_key", "never a key");
        }
        LynMail.Reset();
        Send("by default");
        AssertEqual("by default logged ", Summary(cache), "a mailer that nobody configured keeps it in memory");
        LynMail.Fake();
        Send("a test's");
        AssertEqual("by default logged ", Summary(cache), "a fake for a test isn't looked for in Studio");
        LynMail.Reset();
        LynMail.Queue("ann@x.example", "later", null, "x");
        AssertEqual("by default logged ", Summary(cache), "a queued mail isn't sent yet");
        AssertEqual(1, LynQueue.WorkAll(), "a worker");
        AssertEqual("later logged ", Summary(cache), "once a worker sends it, it is there");

        store.ClearMails();
        Parallel.For(0, 40, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => Send("n" + i));
        AssertEqual(40, Subjects(store).Distinct().Count(), "40 mails of 8 threads at once");
    }

    // ------------------------------------------------------------------------------------------------------ Runs

    private static Activity.LastRun Ended(long at, double ms = 1, Exception? failed = null) => Activity.LastRun.Ended(at, TimeSpan.FromMilliseconds(ms), failed);

    private static void Runs()
    {
        var keys = Activity.TaskKeys(new[] { "clean", "report", "clean" });
        AssertEqual(3, keys.Distinct().Count(), "two tasks of one name have two keys");
        Same(keys[..2], Activity.TaskKeys(new[] { "clean", "report" }), "which another task doesn't change");
        AssertEqual("0:clean", Activity.TaskId(0, "clean"), "an id");
        string cache = Cache();
        var store = new Activity(cache);
        AssertEqual(0, store.Runs().Count, "none yet");
        Same(List(), Names(cache), "and reading makes no folder");
        long at = Activity.Now();
        var run = store.RunStarted(keys[0])!;
        var going = store.Runs()[keys[0]];
        AssertTrue(going.Running && going.Last is null, "it runs, and none has ended");
        var second = store.RunStarted(keys[0])!;
        run.Ended(Ended(at, 1.234567, new InvalidOperationException("redis://app:S3cr/et@1@h")), keys);
        var state = store.Runs()[keys[0]];
        AssertTrue(state.Running, "the second one still runs");
        Same(Map(("startedAt", at / Second), ("status", "failed"), ("durationMs", 1.23), ("error", $"redis://{Dots}@h")), state.Last!.ToMap(), "the first one failed");
        second.Ended(Ended(at, 5), keys);
        state = store.Runs()[keys[0]];
        AssertTrue(!state.Running && state.Last is { Status: "ran", DurationMs: 5.0 }, "the last one ran");
        Same(List("studio", "studio/runs", "studio/schedule.json", "studio/schedule.lock"), Names(cache), "no marks are left");

        // The run that started last counts, whichever ended last
        Activity.Run early = store.RunStarted(keys[1])!, late = store.RunStarted(keys[1])!;
        late.Ended(Ended(at), keys);
        early.Ended(Ended(at, 1, new InvalidOperationException("earlier")), keys);
        AssertEqual("ran", store.Runs()[keys[1]].Last!.Status, "of two at once the one that started last");
        store.RunStarted(keys[2])!.Ended(Ended(at), keys[..1]);
        Same(keys[..1], store.Runs().Keys, "tasks that are gone are forgotten");

        string file = Path.Combine(cache, "studio", "schedule.json");
        const string when = "\"at\":\"1700000000000000-0000000a\"";
        File.WriteAllText(file, $"{{\"a\":{{{when},\"status\":\"ran\",\"durationMs\":null,\"error\":null}},\"b\":7,\"c\":{{\"at\":\"soon\",\"status\":\"ran\"}},\"d\":{{{when},\"status\":\"failed\"}},"
            + $"\"e\":{{{when},\"status\":\"ran\",\"error\":\"x\"}},\"f\":{{{when},\"status\":\"skipped\"}}}}");
        Same(List("a"), store.Runs().Keys, "what can't be read isn't there");
        AssertEqual(null, store.Runs()["a"].Last!.DurationMs, "a time that isn't known");
        File.WriteAllText(file, "nonsense");
        store.RunStarted(keys[0])!.Ended(Ended(at), keys);
        AssertEqual(1, store.Runs().Count, "a file that can't be read is replaced");

        // Another process has the list for a moment, or for longer than a task is held up for
        var brief = store.RunStarted(keys[1])!;
        var list = Activity.Lock(Path.Combine(cache, "studio", "schedule.lock"))!;
        var other = new Thread(() => { Thread.Sleep(200); list.Dispose(); });
        other.Start();
        brief.Ended(Ended(at), keys);
        other.Join();
        AssertEqual("ran", store.Runs()[keys[1]].Last?.Status, "a run that ended meanwhile is noted all the same");
        using (Activity.Lock(Path.Combine(cache, "studio", "schedule.lock")))
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            store.RunStarted(keys[2])!.Ended(Ended(at), keys);
            AssertTrue(watch.ElapsedMilliseconds < 5000, "the task isn't held up");
        }
        AssertTrue(!store.Runs().ContainsKey(keys[2]), "and goes without");

        // Many tasks that end at once
        var many = Enumerable.Range(0, 12).Select(i => i.ToString("x40")).ToList();
        Parallel.ForEach(many, new ParallelOptions { MaxDegreeOfParallelism = 12 }, key => store.RunStarted(key)?.Ended(Ended(at), many));
        AssertTrue(store.Runs().Count >= 10, "their results are kept (one that waited too long for the file goes without): " + store.Runs().Count);
    }

    /// <summary>In a process of its own (Program.cs): starts a run and waits to be killed.</summary>
    internal static int Hold(string cache, string key)
    {
        var store = new Activity(cache);
        using var once = store.Once(key);
        var run = store.RunStarted(key);
        Console.WriteLine(once is not null && run is not null ? "holding" : "not noted");
        Console.In.ReadToEnd();
        GC.KeepAlive(run);
        return 0;
    }

    private static void RunsOfOtherProcesses()
    {
        string cache = Cache(), key = new('c', 40), another = new('d', 40);
        var store = new Activity(cache);
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false };
        foreach (string a in new[] { typeof(ActivityStoreTests).Assembly.Location, "--hold", cache, key }) psi.ArgumentList.Add(a);
        using (var p = Process.Start(psi)!)
        {
            try
            {
                AssertEqual("holding", p.StandardOutput.ReadLine(), "the other process");
                AssertTrue(store.Runs()[key].Running, "its run is seen");
                AssertTrue(store.Runs()[key].Running, "also a second time: looking doesn't take its lock away");
                AssertEqual(null, store.Once(key), "and its Run now can't be started again");
            }
            finally
            {
                p.Kill(true);
                p.WaitForExit();
            }
        }
        var state = store.Runs()[key];
        AssertFalse(state.Running, "a process that is gone runs nothing");
        AssertEqual("failed The task's process ended before it finished ", $"{state.Last!.Status} {state.Last.Error} {state.Last.DurationMs}", "its run failed");
        using (var again = store.Once(key)) AssertTrue(again is not null, "and its lock is free");
        store.RunStarted(another)!.Ended(Ended(Activity.Now()), new[] { key, another });
        AssertEqual(2, store.Runs().Count, "the next run that ends writes it down");
        AssertFalse(Names(cache).Any(n => n.EndsWith(".run")), "and takes its mark away: " + string.Join(' ', Names(cache)));
        File.WriteAllText(Path.Combine(cache, "studio", "runs", $"9999999999999999-0000000a-{key}.run"), "");
        AssertTrue(store.Runs()[key] is { Running: false, Last.StartedAt: < 9_999_999_999L }, "a mark that isn't locked yet says nothing");
    }

    private static void Locks()
    {
        string dir = Cache(), file = Path.Combine(dir, "x.lock");
        using (var held = Activity.Lock(file))
        {
            AssertTrue(held is not null, "taken");
            AssertEqual(null, Activity.Lock(file), "one at a time, in this process too");
            using var other = Activity.Lock(Path.Combine(dir, "y.lock"));
            AssertTrue(other is not null, "another file isn't held up");
        }
        using (var next = Activity.Lock(file)) AssertTrue(next is not null, "until it is given back");
        string notAFolder = Path.Combine(dir, "file");
        File.WriteAllText(notAFolder, "");
        using (var free = new Activity(notAFolder).Once(new string('e', 40))) AssertTrue(free is not null, "where no lock can be made Run now goes on");
        AssertEqual(null, new Activity(notAFolder).RunStarted(new string('e', 40)), "and nothing is noted");
        new Activity(notAFolder).Add(Mail_("x"), Activity.Now());
        AssertEqual(0, new Activity(notAFolder).Mails().Count);
    }
}
