namespace Lyn.Runtime;

/// <summary>
/// Server-side representation of a reactive call() wrapper (mirrors browser call.js state slots).
/// </summary>
public sealed class LynCall
{
    public object? data { get; set; }
    /// <summary>Where the call is: "idle" (not run yet), "loading", "success" or "error" (as call.js sets it).</summary>
    public string status { get; set; } = "idle";
    public string? error { get; set; }
    public bool loading { get; set; }
    public int progress { get; set; }

    public object? run(params object?[] args) => null;
}
