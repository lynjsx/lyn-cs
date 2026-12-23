using System.Text;
using Lyn;
using Lyn.Cache;
using Lyn.Db;
using Lyn.Json;
using Lyn.Queue;
using Lyn.Testing;
using static Lyn.Cs.Tests.Contract;
using static Lyn.Cs.Tests.TestRunner;
using Fields = System.Collections.Generic.Dictionary<string, object?>;

namespace Lyn.Cs.Tests;

/// <summary>
/// What an app kept under Lyn C# 0.8.1 (its database, its queue's folder, its cache) is opened by this version: nothing in it
/// is lost, and it goes on. The other tests all begin with new ones, so they can't see what only an older version wrote.
/// </summary>
public static class UpgradeTests
{
    private const string Sql = """
        CREATE TABLE "lyn_migrations" ("id" INTEGER PRIMARY KEY AUTOINCREMENT, "name" VARCHAR(190) NOT NULL, "ran_at" VARCHAR(40) NOT NULL, UNIQUE("name"));
        CREATE TABLE users (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT, email TEXT UNIQUE, password TEXT, role TEXT);
        CREATE TABLE "lyn_permission_objects" ("id" INTEGER PRIMARY KEY AUTOINCREMENT, "perm_key" VARCHAR(190) NOT NULL,
          "label" VARCHAR(190) NOT NULL DEFAULT '', "category" VARCHAR(120) NOT NULL DEFAULT 'General', "description" TEXT,
          "is_custom" INTEGER NOT NULL DEFAULT 1, "created_at" TEXT, "updated_at" TEXT, UNIQUE("perm_key"));
        CREATE TABLE "lyn_roles" ("id" INTEGER PRIMARY KEY AUTOINCREMENT, "slug" VARCHAR(120) NOT NULL, "name" VARCHAR(160) NOT NULL, "description" TEXT,
          "is_system" INTEGER NOT NULL DEFAULT 0, "created_at" TEXT, "updated_at" TEXT, UNIQUE("slug"));
        CREATE TABLE "lyn_role_permissions" ("id" INTEGER PRIMARY KEY AUTOINCREMENT, "role_id" INTEGER NOT NULL, "permission_key" VARCHAR(190) NOT NULL,
          UNIQUE("role_id", "permission_key"));
        CREATE TABLE "lyn_user_groups" ("id" INTEGER PRIMARY KEY AUTOINCREMENT, "slug" VARCHAR(120) NOT NULL, "name" VARCHAR(160) NOT NULL,
          "description" TEXT, "created_at" TEXT, "updated_at" TEXT, UNIQUE("slug"));
        CREATE TABLE "lyn_user_group_members" ("id" INTEGER PRIMARY KEY AUTOINCREMENT, "group_id" INTEGER NOT NULL, "user_id" VARCHAR(120) NOT NULL,
          UNIQUE("group_id", "user_id"));
        CREATE TABLE "lyn_group_roles" ("id" INTEGER PRIMARY KEY AUTOINCREMENT, "group_id" INTEGER NOT NULL, "role_id" INTEGER NOT NULL, UNIQUE("group_id",
          "role_id"));
        CREATE TABLE "lyn_user_roles" ("id" INTEGER PRIMARY KEY AUTOINCREMENT, "user_id" VARCHAR(120) NOT NULL, "role_id" INTEGER NOT NULL, UNIQUE("user_id",
          "role_id"));
        INSERT INTO lyn_migrations VALUES (1, '20260101000001_users', '2026-12-23T16:15:47.7383980Z'), (2, '20260102000001_notes',
          '2026-12-23T16:15:47.7694050Z');
        INSERT INTO users VALUES (1, 'Ann', 'ann@x.example', 'x', 'admin'), (2, 'Ed', 'ed@x.example', 'x', 'editor'), (3, 'Greta', 'greta@x.example', 'x',
          'member'), (4, 'Sue', 'sue@x.example', 'x', 'support'), (5, 'Una', 'una@x.example', 'x', 'member');
        INSERT INTO lyn_permission_objects VALUES (1, 'refunds.issue', 'Issue refunds', 'Refunds', '', 1, '2026-12-23 16:15:51', '2026-12-23 16:15:51');
        INSERT INTO lyn_roles VALUES (1, 'editor', 'Editor', 'writes', 0, '2026-12-23 16:15:51', '2026-12-23 16:15:51'), (2, 'manager', 'Manager', '', 0,
          '2026-12-23 16:15:51', '2026-12-23 16:15:51');
        INSERT INTO lyn_role_permissions VALUES (1, 1, 'pages.edit'), (2, 1, 'reports.view'), (3, 2, 'refunds.*');
        INSERT INTO lyn_user_groups VALUES (1, 'helpers', 'Helpers', '', '2026-12-23 16:15:52', '2026-12-23 16:15:52');
        INSERT INTO lyn_user_group_members VALUES (1, 1, '3');
        INSERT INTO lyn_group_roles VALUES (1, 1, 2);
        INSERT INTO lyn_user_roles VALUES (1, '5', 2);
        """;

    public static void Run() => Suite("Upgrade: what lyn-cs 0.8.1 kept", () =>
    {
        ATest("the database: rights, groups and migrations, at every start", Database);
        ATest("the queue's folder: waiting jobs run once, the failed one again", Queue);
        ATest("the cache: an old entry", Cache);
    });

    private static void ATest(string name, Action body) => Test(name, () =>
    {
        LynReset.All();
        try { body(); }
        finally { LynReset.All(); }
    });

    private static void Database()
    {
        string file = Path.Combine(MakeTempDir(), "app.sqlite");
        LynDb.Connect(file).Execute(Sql);
        for (int start = 1; start <= 2; start++) // a start may leave something behind that the next one can't take
        {
            LynReset.All();
            LynDb.Connect(file);
            Permissions.EnsureTables();
            var may = LynDb.Table("users").OrderBy("id").Get().ToDictionary(u => u["name"]!.ToString()!, u => (object?)string.Join(" ", Permissions.EffectivePermissions(u)));
            // By the account's role, the group, no role that exists, and a role of their own
            Same(Map(("Ann", ""), ("Ed", "pages.edit reports.view"), ("Greta", "refunds.*"), ("Sue", ""), ("Una", "refunds.*")), may, $"start {start}");
            Same(List("3"), Permissions.ListUserGroups()[0]["memberIds"], "the group's member");
            Same(List(2), Permissions.ListUserGroups()[0]["roleIds"], "the group's role");

            // 0.8 recorded them without their M
            var all = new LynDb.Migrator();
            foreach (string name in new[] { "M20260101000001_users", "M20260102000001_notes", "M20261224000002_more" })
                all.Add(name, db => db.Execute($"CREATE TABLE made_{name} (id INTEGER);"), db => db.Execute($"DROP TABLE made_{name};"));
            AssertEqual("ran ran pending", string.Join(" ", all.History().Select(m => m["status"])), "what ran");
            AssertEqual("M20261224000002_more", string.Join(" ", all.Up()), "only the one that waited runs");
            AssertEqual("", string.Join(" ", all.Up()), "once");
            AssertEqual("M20261224000002_more", string.Join(" ", all.DownBatch()), "and can be undone alone");
        }
    }

    private static void Queue()
    {
        string dir = MakeTempDir();
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Job(dir, 'a', "boom", Map(("x", 1)), now - 5_000, ("status", "failed"), ("message", "Failed: no luck"), ("attempts", 1), ("max_attempts", 1), ("error", "no luck"), ("error_detail", "no luck"));
        Job(dir, 'b', "note", Map(("text", "waiting é")), now - 4_000);
        Job(dir, 'c', "note", Map(("text", "delayed")), now + 86_400_000);
        Job(dir, 'd', "note", Map(("text", "unique")), now - 3_000, ("unique_key", "u1"));
        var ran = new List<string>();
        LynQueue.Configure(dir);
        LynQueue.Define("note", 3, (p, _) => { ran.Add(p["text"]!.ToString()!); return null; });
        LynQueue.Define("boom", 1, (_, _) => { ran.Add("boom"); return null; });

        Same(Map(("pending", 2), ("delayed", 1), ("reserved", 0), ("failed", 1), ("queues", Map(("default", 3)))), LynQueue.Default.Counts(), "Studio counts them");
        var failed = LynQueue.Default.FailedJobs(10).Single();
        AssertEqual("no luck", failed["error_message"], "and has the reason");
        AssertEqual((now - 5_000) / 1000, Convert.ToInt64(failed["failed_at"]), "and a time, which 0.8 didn't write");

        AssertEqual("job_" + new string('d', 32), LynQueue.Dispatch("note", Map(("text", "again")), uniqueKey: "u1"), "the key is still taken");
        AssertEqual(2, LynQueue.WorkAll());
        AssertEqual("waiting é, unique", string.Join(", ", ran), "the waiting ones run");
        AssertEqual(0, LynQueue.WorkAll(), "once");
        AssertTrue(LynQueue.Retry(failed["id"]!.ToString()!), "the failed one can be tried again");
        AssertEqual(1, LynQueue.WorkAll());
        AssertEqual("waiting é, unique, boom", string.Join(", ", ran), "and works this time");
        Same(Map(("pending", 0), ("delayed", 1), ("reserved", 0), ("failed", 0), ("queues", Map(("default", 1)))), LynQueue.Default.Counts(), "the delayed one waits");
    }

    /// <summary>A job's file as 0.8.1 wrote it.</summary>
    private static void Job(string dir, char id, string name, Fields payload, long at, params (string Key, object? Value)[] more)
    {
        var rec = Map(("id", "job_" + new string(id, 32)), ("name", name), ("payload", payload), ("priority", 0), ("unique_key", null), ("status", "queued"), ("percent", 0),
            ("message", "Queued"), ("attempts", 0), ("max_attempts", 3), ("available_at", at), ("created_at", at), ("error", null), ("result", null));
        foreach (var (key, value) in more) rec[key] = value;
        File.WriteAllText(Path.Combine(dir, rec["id"] + ".json"), LynJson.Stringify(rec), new UTF8Encoding(false));
    }

    private static void Cache()
    {
        string dir = MakeTempDir();
        var store = new LynCache.FileStore(dir);
        LynCache.Use(store);
        store.Put("kept", Map(("a", 1)), 3600);
        string file = Directory.GetFiles(dir, "*.cache").Single();
        var rec = LynJson.ParseObject(File.ReadAllText(file));
        AssertTrue(rec.Remove("key"), "0.8.1 didn't write an entry's key into its file");
        File.WriteAllText(file, LynJson.Stringify(rec));
        AssertEqual(0, store.Entries(10).Count, "so it can't be listed");
        Same(Map(("a", 1)), LynCache.Get("kept"), "an old entry");
        store.Put("kept", Map(("a", 2)), 3600);
        AssertEqual("kept", store.Entries(10).Single().Key, "listed once it is written again");
    }
}
