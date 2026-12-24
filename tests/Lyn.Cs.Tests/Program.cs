using System.Diagnostics;
using Lyn;
using Lyn.Cs.Tests;
using Lyn.Http;
using static Lyn.Cs.Tests.TestRunner;

// The other process of ActivityStoreTests
if (args is ["--hold", var cache, var key]) return ActivityStoreTests.Hold(cache, key);

// Each file starts from a fresh process state (B4): no connection, grant cache or rate bucket carries over.
// With arguments, only the test classes named run (dotnet run -- DocChallengeTests); "LiveE2E" names the last suite.
bool Only(string name) => args.Length == 0 || args.Contains(name);
foreach (var (name, run) in new (string, Action)[]
{
    ("CompilerTests", CompilerTests.Run),
    ("ParityTests", ParityTests.Run),
    ("RuntimeHttpTests", RuntimeHttpTests.Run),
    ("BatteriesTests", BatteriesTests.Run),
    ("AdminAndRbacTests", AdminAndRbacTests.Run),
    ("CliLspUiKitTests", CliLspUiKitTests.Run),
    ("DemoAppsTests", DemoAppsTests.Run),
    ("CommonHardeningTests", CommonHardeningTests.Run),
    ("HardeningRound2Tests", HardeningRound2Tests.Run),
    ("LocalVisitorTests", LocalVisitorTests.Run),
    ("DocChallengeTests", DocChallengeTests.Run),
    ("ConditionsTests", ConditionsTests.Run),
    ("AlignTests", AlignTests.Run),
    ("GeneratedPageTests", GeneratedPageTests.Run),
    ("StudioGraphTests", StudioGraphTests.Run),
    ("ProjectLayoutTests", ProjectLayoutTests.Run),
    ("FirstInstallTests", FirstInstallTests.Run),
    ("OnlineComponentTests", OnlineComponentTests.Run),
    ("StudioDatabaseTests", StudioDatabaseTests.Run),
    ("EdgeCaseTests", EdgeCaseTests.Run),
    ("ActivityStoreTests", ActivityStoreTests.Run),
    ("ClearTests", ClearTests.Run),
    ("AccessControlTests", AccessControlTests.Run),
    ("StudioConnectionsTests", StudioConnectionsTests.Run),
    ("SqlPlaceholdersTests", SqlPlaceholdersTests.Run),
    ("StudioActivityTests", StudioActivityTests.Run),
    ("ErrorDetailsTests", ErrorDetailsTests.Run),
    ("StudioContractTests", StudioContractTests.Run),
    ("AdminContractTests", AdminContractTests.Run),
    ("SourceExtensionTests", SourceExtensionTests.Run),
    ("SharedPagesTests", SharedPagesTests.Run),
    ("TypedBeforeTests", TypedBeforeTests.Run),
    ("UpgradeTests", UpgradeTests.Run),
    ("SharedRulesTests", SharedRulesTests.Run),
    ("RequestWorkTests", RequestWorkTests.Run),
    ("LspHostCheckTests", LspHostCheckTests.Run),
    ("LspHostCheckEdgeTests", LspHostCheckEdgeTests.Run),
})
{
    if (!Only(name)) continue;
    run();
    Lyn.Testing.LynReset.All();
}

// Live DevServer + Node.js E2E test against examples/taskboard!
if (Only("LiveE2E")) Suite("Live DevServer + Node.js Browser Hydration & HTML5 DnD E2E", () =>
{
    Test("TaskBoard showcase runs on live DevServer and passes Node.js E2E hydration + DnD + validation + RBAC", () =>
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string exampleDir = Path.Combine(repoRoot, "examples", "taskboard");
        string nodeTest = Path.Combine(repoRoot, "test", "node_e2e_test.mjs");

        var app = LynApp.FromDir(exampleDir);
        using var server = new DevServer(app, "127.0.0.1", 0);
        server.Start();

        var psi = new ProcessStartInfo("node");
        psi.ArgumentList.Add(nodeTest);
        psi.ArgumentList.Add(server.BaseUrl);
        // A hard limit: a Node child that never exits must fail the test, not hang the suite (and CI)
        var run = Lyn.Util.ChildProcess.Run(psi, null, TimeSpan.FromSeconds(120));
        string stdout = run.Stdout;
        string stderr = run.Stderr;

        if (run.ExitCode != 0)
            throw new InvalidOperationException($"Node E2E failed (exit {run.ExitCode}):\n{stdout}\n{stderr}");
        AssertContains(stdout, "PASSED!");
    });
});

Console.WriteLine($"\n==========================================");
Console.WriteLine($"Lyn C# Test Summary: {Passed} passed, {Failed} failed ({Assertions} assertions)");
Console.WriteLine($"==========================================");
RemoveTempDirs();
return Failed == 0 ? 0 : 1;
