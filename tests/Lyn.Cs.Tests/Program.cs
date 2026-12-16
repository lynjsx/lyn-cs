using System.Diagnostics;
using Lyn;
using Lyn.Cs.Tests;
using Lyn.Http;
using static Lyn.Cs.Tests.TestRunner;

CompilerTests.Run();
RuntimeHttpTests.Run();
BatteriesTests.Run();
AdminAndRbacTests.Run();
CliLspUiKitTests.Run();
DemoAppsTests.Run();

// Live DevServer + Node.js E2E test against examples/taskboard!
Suite("Live DevServer + Node.js Browser Hydration & HTML5 DnD E2E", () =>
{
    Test("TaskBoard showcase runs on live DevServer and passes Node.js E2E hydration + DnD + validation + RBAC", () =>
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string exampleDir = Path.Combine(repoRoot, "examples", "taskboard");
        string nodeTest = Path.Combine(repoRoot, "test", "node_e2e_test.mjs");

        var app = LynApp.FromDir(exampleDir);
        using var server = new DevServer(app, "127.0.0.1", 0);
        server.Start();

        var psi = new ProcessStartInfo("node")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        psi.ArgumentList.Add(nodeTest);
        psi.ArgumentList.Add(server.BaseUrl);
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start node");
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();

        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"Node E2E failed (exit {proc.ExitCode}):\n{stdout}\n{stderr}");
        AssertContains(stdout, "PASSED!");
    });
});

Console.WriteLine($"\n==========================================");
Console.WriteLine($"Lyn C# Test Summary: {Passed} passed, {Failed} failed ({Assertions} assertions)");
Console.WriteLine($"==========================================");
return Failed == 0 ? 0 : 1;
