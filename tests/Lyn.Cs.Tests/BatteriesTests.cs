using Lyn;
using Lyn.Auth;
using Lyn.Cache;
using Lyn.Db;
using Lyn.Env;
using Lyn.Events;
using Lyn.Http;
using Lyn.Mail;
using Lyn.Queue;
using Lyn.Schedule;
using Lyn.Service;
using Lyn.Storage;
using static Lyn.Cs.Tests.TestRunner;

namespace Lyn.Cs.Tests;

public static class BatteriesTests
{
    public static void Run()
    {
        Suite("Full-Stack Batteries (Db, ORM, Cache, Storage, Mail, Auth, Queue, Schedule, Service, Events)", () =>
        {
            Test("LynEnv & LynConfig dot-path config", () =>
            {
                string dir = MakeTempDir("lyncs_env_");
                try
                {
                    LynEnv.Reset();
                    string envFile = Path.Combine(dir, ".env");
                    File.WriteAllText(envFile, "APP_NAME=\"Lyn C# App\"\nWORKERS=4\nDEBUG=true\n");
                    LynEnv.Load(envFile);
                    AssertEqual("Lyn C# App", LynEnv.Get("APP_NAME"));
                    AssertEqual(4, LynEnv.GetInt("WORKERS"));
                    AssertTrue(LynEnv.GetBool("DEBUG"));

                    LynConfig.ResetStore();
                    LynConfig.LoadDict(new Dictionary<string, object?> { ["mail"] = new Dictionary<string, object?> { ["from"] = "hi@lyn.dev" } });
                    AssertEqual("hi@lyn.dev", LynConfig.Get("mail.from"));
                }
                finally { LynEnv.Reset(); LynConfig.ResetStore(); Directory.Delete(dir, true); }
            });

            Test("LynDb SQLite3 Schema, Migrator, Query Builder, SQL identifier injection guard, and ActiveRecord Model ORM", () =>
            {
                string dir = MakeTempDir("lyncs_db_");
                try
                {
                    LynDb.Reset();
                    string dbFile = Path.Combine(dir, "app.sqlite");
                    LynDb.Connect(dbFile);

                    var migrator = new LynDb.Migrator()
                        .Add("001_create_users", _ => LynDb.Schema.Create("users", t => t.Id().String("name").String("password", nullable: true).Boolean("active", true).SoftDeletes()))
                        .Add("002_create_posts", _ => LynDb.Schema.Create("posts", t => t.Id().Integer("user_id").String("title")));
                    var ran = migrator.Up();
                    AssertEqual(2, ran.Count);
                    AssertEqual(0, migrator.Up().Count, "Second Up() must be idempotent");
                    AssertTrue(LynDb.HasTable("users"));

                    // Of several that wait, the message names the one that failed, on the way up and down
                    var three = new LynDb.Migrator()
                        .Add("003_ok", _ => { }, _ => throw new InvalidOperationException("can't undo"))
                        .Add("004_broken", c => c.Execute("CREATE TABLE nope (;"))
                        .Add("005_never", _ => throw new InvalidOperationException("ran"));
                    string? why = null;
                    try { three.Up(); } catch (InvalidOperationException e) { why = e.Message; AssertTrue(e.InnerException is not null, "the database's own error is kept"); }
                    AssertTrue(why?.StartsWith("004_broken: ", StringComparison.Ordinal) == true, why);
                    AssertTrue(three.Applied().Contains("003_ok") && !three.Applied().Contains("004_broken"));
                    try { three.Down(); why = null; } catch (InvalidOperationException e) { why = e.Message; }
                    AssertEqual("003_ok: can't undo", why);
                    LynDb.Connection().Execute("DELETE FROM lyn_migrations WHERE name = '003_ok';");

                    // SQL injection identifier guard
                    AssertThrows<ArgumentException>(() => LynDb.Table("users; DROP TABLE users;--"));
                    AssertThrows<ArgumentException>(() => LynDb.Table("users").Where("id; --", 1));

                    // Fail-closed mass assignment on Model
                    var closedModel = new LynDb.Model("users");
                    AssertThrows<InvalidOperationException>(() => closedModel.Create(new Dictionary<string, object?> { ["name"] = "Bad" }));

                    var postModel = new LynDb.Model("posts").Fillable("user_id", "title");
                    var userModel = new LynDb.Model("users")
                        .Fillable("name", "password", "active")
                        .Hidden("password")
                        .Cast("active", "bool")
                        .SoftDeletes()
                        .HasMany("posts", postModel, "user_id");

                    var ada = userModel.Create(new Dictionary<string, object?> { ["name"] = "Ada\nLovelace", ["password"] = "secret", ["active"] = 1 });
                    AssertEqual("Ada\nLovelace", ada["name"]);
                    AssertFalse(ada.ContainsKey("password"), "Hidden column must not leak");
                    AssertEqual(true, ada["active"]);

                    postModel.Create(new Dictionary<string, object?> { ["user_id"] = ada["id"], ["title"] = "Analytical Engine" });
                    var loaded = userModel.FindOrFail(ada["id"]!, "posts");
                    var posts = loaded["posts"] as List<Dictionary<string, object?>>;
                    AssertEqual(1, posts!.Count);
                    AssertEqual("Analytical Engine", posts[0]["title"]);

                    // Soft delete hides row
                    userModel.Delete(ada["id"]!);
                    AssertEqual(0, userModel.All().Count);
                    AssertThrows<LynErrors.HttpError>(() => userModel.FindOrFail(ada["id"]!));
                }
                finally { LynDb.Reset(); Directory.Delete(dir, true); }
            });

            Test("LynCache MemoryStore & FileStore", () =>
            {
                string dir = MakeTempDir("lyncs_cache_");
                try
                {
                    LynCache.Reset();
                    LynCache.Put("k1", "v1", 60);
                    AssertEqual("v1", LynCache.Get("k1"));
                    AssertEqual(5L, LynCache.Increment("hits", 5));
                    AssertEqual("computed", LynCache.Remember("k2", 60, () => "computed"));

                    var fs = new LynCache.FileStore(dir);
                    fs.Put("f1", new Dictionary<string, object?> { ["a"] = 99 }, 60);
                    var got = fs.Get("f1") as Dictionary<string, object?>;
                    AssertEqual(99, Convert.ToInt32(got!["a"]));
                    fs.Forget("f1");
                    AssertTrue(fs.Get("f1") is null);
                }
                finally { LynCache.Reset(); Directory.Delete(dir, true); }
            });

            Test("LynStorage LocalDisk traversal protection + signed temporary URLs & S3Disk SigV4 signing", () =>
            {
                string dir = MakeTempDir("lyncs_store_");
                try
                {
                    LynAuth.SetSecret("0123456789abcdef0123456789abcdef");
                    var disk = new LynStorage.LocalDisk(dir, "/uploads");
                    disk.Put("docs/readme.txt", "hello storage");
                    AssertTrue(disk.Exists("docs/readme.txt"));
                    AssertEqual("hello storage", System.Text.Encoding.UTF8.GetString(disk.Get("docs/readme.txt")!));
                    AssertThrows<ArgumentException>(() => disk.Get("../etc/passwd"));

                    string signed = disk.TemporaryUrl("docs/readme.txt", 300);
                    AssertContains(signed, "sig=");
                    var uri = new Uri("http://localhost" + signed);
                    var q = new LynRequest("GET", uri.PathAndQuery).Query();
                    AssertTrue(disk.VerifyTemporaryUrl("docs/readme.txt", long.Parse(q["exp"]), q["sig"]));
                    AssertFalse(disk.VerifyTemporaryUrl("docs/other.txt", long.Parse(q["exp"]), q["sig"]));

                    var s3 = new LynStorage.S3Disk("my-bucket", "us-east-1", "https://r2.example.com", "AKIAEXAMPLE", "SECRETKEY");
                    var hdrs = s3.SignHeaders("PUT", "avatars/u1.png", new byte[] { 1, 2, 3 });
                    AssertContains(hdrs["Authorization"], "AWS4-HMAC-SHA256 Credential=AKIAEXAMPLE/");
                    AssertTrue(hdrs.ContainsKey("x-amz-date"));
                    AssertTrue(hdrs.ContainsKey("x-amz-content-sha256"));
                }
                finally { Directory.Delete(dir, true); }
            });

            Test("LynMail Fake ArrayDriver & Queued delivery", () =>
            {
                LynQueue.Reset();
                var fake = LynMail.Fake();
                LynMail.Send("user@example.com", "Welcome", html: "<h1>Hi</h1>");
                AssertEqual(1, fake.Sent().Count);
                AssertEqual("Welcome", fake.Sent()[0].Subject);

                LynMail.Queue("queued@example.com", "Async Digest", text: "Body");
                AssertEqual(1, LynQueue.WorkAll());
                AssertEqual(2, fake.Sent().Count);
            });

            Test("LynAuth PBKDF2, Sessions, Bearer Tokens + FileTokenRevocations, CSRF & OAuth PKCE S256", () =>
            {
                string dir = MakeTempDir("lyncs_auth_");
                try
                {
                    LynAuth.Reset();
                    LynAuth.SetSecret("super-secret-32-bytes-minimum-key!!");
                    string hash = LynAuth.HashPassword("hunter2", 10_000);
                    AssertTrue(LynAuth.VerifyPassword("hunter2", hash));
                    AssertFalse(LynAuth.VerifyPassword("wrong", hash));
                    AssertTrue(LynAuth.NeedsRehash(hash));

                    string sess = LynAuth.EncodeSession(new Dictionary<string, object?> { ["id"] = 42, ["role"] = "admin" }, 3600);
                    var decoded = LynAuth.DecodeSession(sess);
                    AssertEqual(42, Convert.ToInt32(decoded!["id"]));
                    AssertTrue(LynAuth.DecodeSession(sess + "tampered") is null);

                    var revStore = new FileTokenRevocations(Path.Combine(dir, "revoked.json"));
                    LynAuth.SetTokenRevocations(revStore);
                    string tok = LynAuth.IssueToken(new Dictionary<string, object?> { ["sub"] = "u9" }, 3600);
                    AssertEqual("u9", LynAuth.VerifyToken(tok)!["sub"]);
                    LynAuth.RevokeToken(tok);
                    AssertTrue(LynAuth.VerifyToken(tok) is null);

                    var pkce = LynAuth.GeneratePkce();
                    AssertEqual("S256", pkce.Method);
                    string url = LynAuth.OAuthAuthorizeUrl(LynAuth.GitHub("cid", "csec", "http://localhost/cb"), "st1", pkce);
                    AssertContains(url, "code_challenge_method=S256");
                    AssertContains(url, "github.com/login/oauth/authorize");
                }
                finally { LynAuth.Reset(); Directory.Delete(dir, true); }
            });

            Test("LynQueue durability, uniqueKey dedupe, retries, failed recovery & live progress", () =>
            {
                string dir = MakeTempDir("lyncs_q_");
                try
                {
                    LynQueue.Configure(dir);
                    int calls = 0;
                    LynQueue.Define("export_csv", 2, (payload, job) =>
                    {
                        calls++;
                        job.Progress(50, "Halfway");
                        if (calls == 1) throw new Exception("Transient failure");
                        job.Progress(100, "Done");
                        return new Dictionary<string, object?> { ["rows"] = 42 };
                    });

                    string j1 = LynQueue.Dispatch("export_csv", new Dictionary<string, object?> { ["org"] = 1 }, uniqueKey: "exp-1");
                    string j2 = LynQueue.Dispatch("export_csv", new Dictionary<string, object?> { ["org"] = 1 }, uniqueKey: "exp-1");
                    AssertEqual(j1, j2, "uniqueKey must deduplicate active queued jobs");

                    var afterFail = LynQueue.WorkNext();
                    AssertEqual("queued", afterFail!["status"], "First failure must schedule retry");
                    var afterRetry = LynQueue.WorkNext(DateTimeOffset.UtcNow.AddSeconds(10).ToUnixTimeMilliseconds());
                    AssertEqual("completed", afterRetry!["status"]);
                    AssertEqual(100, Convert.ToInt32(afterRetry["percent"]));
                }
                finally { LynQueue.Reset(); Directory.Delete(dir, true); }
            });

            Test("LynSchedule 5-field cron matching & execution, LynService V2 replay protection, LynEvents", () =>
            {
                LynSchedule.Reset();
                int ran = 0;
                LynSchedule.Cron("every_five", "*/5 * * * *", () => ran++);
                var t = new DateTimeOffset(2026, 12, 16, 10, 15, 0, TimeSpan.Zero);
                AssertTrue(LynSchedule.Matches("*/5 * * * *", t));
                AssertFalse(LynSchedule.Matches("*/5 * * * *", t.AddMinutes(1)));
                AssertEqual(1, LynSchedule.RunDue(t).Count);
                AssertEqual(1, ran);

                LynService.Reset();
                string sec = "mesh-secret-key-at-least-32-chars!!";
                string ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
                string body = "{\"fn\":\"charge\",\"args\":[100]}";
                string sig = LynService.SignV2(ts, body, sec);
                var req1 = new LynRequest("POST", "/_lyn/rpc", null, new Dictionary<string, string>
                {
                    ["X-Lyn-Service-Ts"] = ts, ["X-Lyn-Service-Sig-V2"] = sig
                }, System.Text.Encoding.UTF8.GetBytes(body));
                AssertTrue(LynService.VerifyRequest(req1, sec, 300), "First signed request must succeed");
                var reqReplay = new LynRequest("POST", "/_lyn/rpc", null, new Dictionary<string, string>
                {
                    ["X-Lyn-Service-Ts"] = ts, ["X-Lyn-Service-Sig-V2"] = sig
                }, System.Text.Encoding.UTF8.GetBytes(body));
                AssertFalse(LynService.VerifyRequest(reqReplay, sec, 300), "Replayed V2 signature must be rejected");

                LynEvents.Reset();
                int evCount = 0;
                LynEvents.Once("order.paid", _ => evCount++);
                LynEvents.Emit("order.paid", 1);
                LynEvents.Emit("order.paid", 2);
                AssertEqual(1, evCount);
            });
        });
    }
}
