namespace Lyn.Cs.Tests;

public static class TestRunner
{
    public static int Passed;
    public static int Failed;
    public static int Assertions;

    public static void Suite(string name, Action body)
    {
        Console.WriteLine($"\n=== {name} ===");
        body();
    }

    public static void Test(string name, Action body)
    {
        try
        {
            body();
            Passed++;
            Console.WriteLine($"  [PASS] {name}");
        }
        catch (Exception ex)
        {
            Failed++;
            Console.Error.WriteLine($"  [FAIL] {name}: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
        }
    }

    public static void AssertTrue(bool cond, string msg = "Expected true")
    {
        Assertions++;
        if (!cond) throw new InvalidOperationException(msg);
    }

    public static void AssertFalse(bool cond, string msg = "Expected false")
    {
        Assertions++;
        if (cond) throw new InvalidOperationException(msg);
    }

    public static void AssertEqual<T>(T expected, T actual, string? msg = null)
    {
        Assertions++;
        if (!Equals(expected, actual))
            throw new InvalidOperationException(msg ?? $"Expected '{expected}', got '{actual}'");
    }

    public static void AssertContains(string haystack, string needle, string? msg = null)
    {
        Assertions++;
        if (haystack is null || !haystack.Contains(needle, StringComparison.Ordinal))
            throw new InvalidOperationException(msg ?? $"Expected string to contain '{needle}'. Actual: {(haystack ?? "<null>")[..Math.Min((haystack ?? "").Length, 300)]}");
    }

    public static void AssertNotContains(string haystack, string needle, string? msg = null)
    {
        Assertions++;
        if (haystack is not null && haystack.Contains(needle, StringComparison.Ordinal))
            throw new InvalidOperationException(msg ?? $"Expected string NOT to contain '{needle}'.");
    }

    public static T AssertThrows<T>(Action action, string? msg = null) where T : Exception
    {
        Assertions++;
        try { action(); }
        catch (T ex) { return ex; }
        catch (Exception other) { throw new InvalidOperationException(msg ?? $"Expected {typeof(T).Name}, got {other.GetType().Name}: {other.Message}"); }
        throw new InvalidOperationException(msg ?? $"Expected {typeof(T).Name} to be thrown, but nothing was thrown.");
    }

    public static string MakeTempDir(string prefix = "lyncs_test_")
    {
        string dir = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        TempDirs.Add(dir);
        return dir;
    }

    private static readonly System.Collections.Concurrent.ConcurrentBag<string> TempDirs = new();

    /// <summary>Removes the folders MakeTempDir made: thousands of them, after a few runs.</summary>
    public static void RemoveTempDirs()
    {
        foreach (string dir in TempDirs)
            try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* gone, or in use */ }
    }
}
