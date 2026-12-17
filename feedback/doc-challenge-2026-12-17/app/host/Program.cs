using Lyn.Admin;
using Lyn.Auth;
using Lyn.Http;
using Lyn.Storage;

// Usage: dotnet run --project host -- <appDir> <port>
var dir = Path.GetFullPath(args.Length > 0 ? args[0] : "..");
int port = args.Length > 1 ? int.Parse(args[1]) : 9271;
Directory.SetCurrentDirectory(dir);
var app = LynApp.FromDir(dir);
app.Use(LynApp.SessionMiddleware("lyn_session"));
app.Use(LynApp.BearerTokenMiddleware());
LynAuth.Configure(table: "users", idCol: "id", pwCol: "password_hash", loginRedirect: "/login");
LynAuth.RegisterUsers(new[] {
    new Dictionary<string, object?> { ["id"] = 1, ["name"] = "Ada", ["email"] = "ada@example.com", ["password_hash"] = LynAuth.HashPassword("secret123"), ["role"] = "admin" },
    new Dictionary<string, object?> { ["id"] = 2, ["name"] = "Bob", ["email"] = "bob@example.com", ["password_hash"] = LynAuth.HashPassword("hunter22"), ["role"] = "member" },
});
LynAuth.DefineGate("admin", u => u is Dictionary<string, object?> d && d.GetValueOrDefault("role")?.ToString() == "admin");
LynStorage.Register("local", new LynStorage.LocalDisk(root: "storage/uploads", publicPrefix: "/files"));
using var server = new DevServer(app, host: "127.0.0.1", port: port);
server.Start();
Console.WriteLine($"Serving {server.BaseUrl}");
Thread.Sleep(Timeout.Infinite);
