using Lyn;
using Lyn.Cli;
using Lyn.Http;
using Lyn.Json;
using Lyn.Studio;
using Lyn.Testing;
using static Lyn.Cs.Tests.TestRunner;
using Activity = Lyn.Studio.Activity;

namespace Lyn.Cs.Tests;

/// <summary><c>lyncs clear</c> never deletes the app or somebody else's files, whatever folder lyn.json's "cache" names.</summary>
public static class ClearTests
{
    private const string Task = "0123456789012345678901234567890123456789";
    private static readonly string Online = "remote-ui-" + new string('a', 64) + ".json";

    public static void Run() => Suite("lyncs clear: never the app, never other people's files", () =>
    {
        Test("a folder that holds something of the app is refused", FoldersOfTheApp);
        Test("of any other folder only Lyn's files go", OtherFolders);
        Test(".lyn-cache goes whole, and the app runs on", LynCache);
        Test("links are removed, never followed", Links);
        Test("what can't be deleted is named", Stuck);
        Test("Studio's list of mails, with \"cache\": \".\"", Mails);
    });

    /// <summary>A throwaway app in box/outer/app, with box/outside beside it. Everything below stays in box.</summary>
    private static string App(string? cache)
    {
        string temp = CacheFolder.RealPath(Path.GetTempPath()), box = CacheFolder.RealPath(MakeTempDir("lyncs clear ü-"));
        if (temp.Length < 2 || box.Length <= temp.Length || !box.StartsWith(temp, StringComparison.Ordinal)) throw new InvalidOperationException($"{box} isn't in the temp folder");
        string app = Path.Combine(box, "outer", "app");
        foreach (var (file, text) in new[]
        {
            ("ui/pages/index.lyncs", "public LynNode Home() { return (<p>home</p>); }"), ("ui/components/B.lyncs", "public LynNode B() { return (<b>b</b>); }"),
            ("public/style.css", "p {}"), ("data/app.sqlite", ""), ("database/migrations/.gitkeep", ""), ("app/Rules.cs", "static class Rules { }"),
            ("storage/up.txt", "an upload"), (".git/HEAD", "ref"), (".env", ""), ("studio/mail/welcome.json", "{}"), ("studio/mail/half.tmp", "mine"), ("F_mine.txt", "mine"),
            ("../../outside/precious.txt", "precious")
        }) Write(Path.Combine(app, file), text);
        Cache(app, cache);
        return app;
    }

    private static void Cache(string app, string? cache)
    {
        var json = new Dictionary<string, object?> { ["name"] = "Mine", ["database"] = "data/app.sqlite" };
        if (cache is not null) json["cache"] = cache;
        Write(Path.Combine(app, "lyn.json"), LynJson.Stringify(json));
    }

    private static void Write(string file, string text)
    {
        file = Path.GetFullPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    /// <summary>Everything two levels above the app, with what is in the files, one per line.</summary>
    private static string All(string app)
    {
        string box = Path.GetFullPath(Path.Combine(app, "..", ".."));
        var lines = new List<string>();
        void Walk(string dir)
        {
            foreach (string p in Directory.GetFileSystemEntries(dir))
            {
                string at = Path.GetRelativePath(box, p).Replace('\\', '/');
                if (new FileInfo(p).LinkTarget is { } to) lines.Add(at + " -> " + to);
                else if (Directory.Exists(p)) { lines.Add(at + "/"); Walk(p); }
                else lines.Add(at + " = " + Convert.ToHexString(File.ReadAllBytes(p)));
            }
        }
        Walk(box);
        lines.Sort(StringComparer.Ordinal);
        return string.Join("\n", lines);
    }

    /// <summary>What <c>lyncs clear</c> said, after its exit code.</summary>
    private static string Clear(string app)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        int code = LynCli.Run(new[] { "clear", app }, o, e);
        AssertTrue(code == 0 ? e.ToString() == "" && o.ToString() != "" : e.ToString() != "" && o.ToString() == "", $"errors go to stderr: {o}{e}");
        return $"{code} {o}{e}".Trim();
    }

    private static string CacheOf(string app) => Path.TrimEndingDirectorySeparator(LynConfig.Load(app).CacheDir);

    /// <summary>Lyn's files as <c>lyncs cache</c>, Studio and its list of online components leave them.</summary>
    private static void Fill(string app)
    {
        var said = new StringWriter();
        AssertEqual(0, LynCli.Run(new[] { "cache", app }, said, said), "lyncs cache: " + said);
        string cache = CacheOf(app);
        var studio = new Activity(cache);
        studio.Renew();
        studio.Add(new Activity.Mail("b@example.com", "a@example.com", "Hi", "text", null, "log", "sent", null, Array.Empty<(string, string)>()), Activity.Now());
        studio.RunStarted(Task)?.Ended(Activity.LastRun.Ended(Activity.Now(), TimeSpan.Zero, new InvalidOperationException("no")), new[] { Task });
        studio.RunStarted(Task); // and one that never ends
        studio.Once(Task)?.Dispose();
        Write(Path.Combine(cache, Online), "{}");
        Write(Path.Combine(cache, Online + "." + new string('b', 32) + ".tmp"), "{");
        foreach (string made in new[] { "on.json", "schedule.json", "mail", "runs" }) AssertTrue(Path.Exists(Path.Combine(cache, "studio", made)), "Studio made " + made);
    }

    private static void Refused(string app, string cache, string holds)
    {
        Cache(app, cache);
        string before = All(app);
        AssertEqual($"1 lyn.json's \"cache\" is {cache}, which holds {holds}: nothing was deleted", Clear(app));
        AssertEqual(before, All(app), "every file is there: " + cache);
    }

    private static void FoldersOfTheApp()
    {
        string app = App(null);
        foreach (string self in new[] { ".", "./", "..", "../..", "ui/..", app }) Refused(app, self, "the app itself");
        foreach (var (cache, holds) in new[]
        {
            ("ui", "ui"), ("ui/pages/..", "ui"), ("public", "public"), ("data", "data/app.sqlite"), ("data/app.sqlite", "data/app.sqlite"), ("database", "database/migrations"),
            ("database/migrations", "database/migrations"), ("app", "app"), ("storage", "storage"), (".git", ".git"), ("lyn.json", "lyn.json")
        }) Refused(app, cache, "the app's " + holds);
        if (Directory.Exists(Path.Combine(app, "UI"))) Refused(app, "UI", "the app's ui"); // upper and lower case are the same here

        Directory.CreateSymbolicLink(Path.Combine(app, "..", "link"), app);
        Refused(app, "../link", "the app itself");
        Directory.CreateSymbolicLink(Path.Combine(app, "sources"), "public/../ui");
        Refused(app, "sources", "the app's ui");

        // The name .lyn-cache alone doesn't make a folder Lyn's, and a database to come counts as well
        app = App(null);
        Write(Path.Combine(app, ".lyn-cache", "other.txt"), "x");
        Write(Path.Combine(app, "lyn.json"), "{\"database\": \".lyn-cache/app.sqlite\"}");
        string before = All(app);
        AssertEqual($"1 lyn.json's \"cache\" is {CacheOf(app)}, which holds the app's .lyn-cache/app.sqlite: nothing was deleted", Clear(app));
        AssertEqual(before, All(app));
    }

    private static void OtherFolders()
    {
        foreach (string cache in new[] { "tmp/lyn", "../shared", "storage/cache", "ui/cache" })
        {
            string app = App(cache), dir = CacheOf(app);
            Directory.CreateDirectory(Path.GetDirectoryName(dir)!);
            string before = All(app);
            Fill(app);
            AssertEqual("0 Cleared cache: " + dir, Clear(app));
            AssertEqual(before, All(app), "Lyn's files are gone, and the empty folder: " + cache);

            foreach (string theirs in new[] { "README.txt", "F_mine.txt", "remote-ui-mine.json", "Budget/2026.txt", "studio/plan.json", "studio/mail/letter.json", "studio/runs/a.txt" })
                Write(Path.Combine(dir, theirs), "theirs");
            before = All(app);
            Fill(app);
            AssertEqual($"0 Cleared cache: {dir} (files that aren't Lyn's stay)", Clear(app));
            AssertEqual(before, All(app), "other people's files stay: " + cache);
        }
    }

    private static void LynCache()
    {
        string app = App(null), before = All(app), said = "0 Cleared cache: " + CacheOf(app);
        AssertEqual(said, Clear(app));
        AssertEqual(before, All(app), "without a cache folder nothing happens");
        Fill(app);
        Write(Path.Combine(CacheOf(app), "store", "x.json"), "{}");
        AssertEqual(said, Clear(app));
        AssertEqual(before, All(app), "it goes whole, and nothing else");
        new LynAppTester(LynApp.FromDir(app)).Get("/").AssertOk().AssertSee("home");
    }

    private static void Links()
    {
        foreach (string cache in new[] { ".lyn-cache", "tmp/lyn" })
        {
            string app = App(cache), outside = Path.GetFullPath(Path.Combine(app, "../../outside")), dir = CacheOf(app);
            Write(Path.Combine(outside, "mail", "1700000000000000-0a1b2c3d.json"), "theirs");
            Directory.CreateDirectory(Path.Combine(dir, "sub"));
            Directory.CreateSymbolicLink(Path.Combine(dir, "sub", "link"), outside);
            Directory.CreateSymbolicLink(Path.Combine(dir, "studio"), outside);
            File.CreateSymbolicLink(Path.Combine(dir, "nowhere"), Path.Combine(outside, "nothing"));
            AssertTrue(Clear(app).StartsWith("0 ", StringComparison.Ordinal));
            AssertEqual("precious", File.ReadAllText(Path.Combine(outside, "precious.txt")));
            AssertEqual("theirs", File.ReadAllText(Path.Combine(outside, "mail", "1700000000000000-0a1b2c3d.json")), "also where names are like Lyn's");
            if (cache == ".lyn-cache") AssertFalse(Path.Exists(dir), "and .lyn-cache is gone");
        }
        foreach (string real in new[] { "outside", "outside/.lyn-cache" })
        {
            string app = App("tmp"), to = Path.GetFullPath(Path.Combine(app, "../..", real));
            Directory.CreateDirectory(to);
            Directory.CreateSymbolicLink(Path.Combine(app, "tmp"), to);
            string before = All(app);
            Fill(app);
            AssertEqual("0 Cleared cache: " + CacheOf(app), Clear(app));
            AssertEqual(before, All(app), "Lyn's files are gone; the link stays, and so does the rest");
        }
        string round = App("tmp");
        Directory.CreateSymbolicLink(Path.Combine(round, "tmp"), "tmp");
        AssertTrue(Clear(round).StartsWith("1 Can't read the cache folder: ", StringComparison.Ordinal), "a link to itself");
    }

    private static void Stuck()
    {
        string app = App("notes.txt");
        Write(Path.Combine(app, "notes.txt"), "mine");
        AssertEqual("1 lyn.json's \"cache\" is notes.txt, which isn't a folder: nothing was deleted", Clear(app));
        AssertEqual("mine", File.ReadAllText(Path.Combine(app, "notes.txt")));

        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return; // root writes anywhere
        app = App(null);
        string locked = Path.Combine(CacheOf(app), "locked"), free = Path.Combine(CacheOf(app), "free.txt");
        Write(Path.Combine(locked, "a.txt"), "a");
        Write(free, "b");
        var mode = File.GetUnixFileMode(locked);
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            AssertEqual("1 Couldn't delete " + Path.Combine(locked, "a.txt"), Clear(app));
            File.SetUnixFileMode(locked, UnixFileMode.None);
            AssertEqual("1 Couldn't delete " + locked, Clear(app));
        }
        finally { File.SetUnixFileMode(locked, mode); }
        AssertFalse(File.Exists(free), "the rest is gone");
    }

    /// <summary>Studio empties its list of mails: with "cache": "." that is the app's own studio/mail.</summary>
    private static void Mails()
    {
        string app = App(".");
        Fill(app);
        var studio = new Activity(CacheOf(app));
        AssertEqual(1, studio.Mails().Count);
        studio.ClearMails();
        AssertEqual(0, studio.Mails().Count);
        foreach (string mine in new[] { "welcome.json", "half.tmp" }) AssertTrue(File.Exists(Path.Combine(app, "studio", "mail", mine)), "the app's file stays: " + mine);
    }
}
