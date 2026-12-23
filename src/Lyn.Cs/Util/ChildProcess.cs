using System.ComponentModel;
using System.Diagnostics;

namespace Lyn.Util;

/// <summary>
/// Runs a child binary (sqlite3, node, dotnet csc, scheduled commands) with a hard timeout. A missing or
/// non-executable binary fails with an error naming the path, and a child that outlives its timeout is killed
/// with its whole process tree instead of hanging the caller.
/// </summary>
public static class ChildProcess
{
    public sealed record Result(int ExitCode, string Stdout, string Stderr);

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    /// <param name="maxChars">Most characters of output to take; a child that writes more is killed (null: no limit).</param>
    public static Result Run(ProcessStartInfo psi, string? stdin = null, TimeSpan? timeout = null, int? maxChars = null)
    {
        psi.UseShellExecute = false;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.RedirectStandardInput = stdin is not null;
        var limit = timeout ?? DefaultTimeout;

        using var proc = Start(psi);
        var outTask = maxChars is int most ? ReadUpTo(proc, most) : proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        if (stdin is not null)
        {
            try
            {
                proc.StandardInput.Write(stdin);
                proc.StandardInput.Close();
            }
            catch (IOException) { /* the child exited early; its stderr says why */ }
        }
        if (!proc.WaitForExit((int)Math.Min(int.MaxValue, limit.TotalMilliseconds)))
        {
            Kill(proc);
            throw new TimeoutException($"'{psi.FileName}' did not finish within {limit.TotalSeconds:0.#}s and was killed");
        }
        proc.WaitForExit(); // flush the redirected streams
        if (outTask.IsFaulted) throw outTask.Exception!.InnerException!;
        return new Result(proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
    }

    private static async Task<string> ReadUpTo(Process proc, int most)
    {
        var text = new System.Text.StringBuilder();
        var part = new char[64 * 1024];
        int n;
        while ((n = await proc.StandardOutput.ReadAsync(part)) > 0)
        {
            text.Append(part, 0, n);
            if (text.Length <= most) continue;
            Kill(proc);
            throw new InvalidOperationException($"The result is larger than {most / 1024 / 1024} MB: add a LIMIT");
        }
        return text.ToString();
    }

    /// <summary>Process.Start with an error that names the binary when it is missing or not executable.</summary>
    public static Process Start(ProcessStartInfo psi)
    {
        string name = psi.FileName;
        psi.FileName = OnPath(name) ?? name;
        try
        {
            return Process.Start(psi) ?? throw new InvalidOperationException($"Could not start '{name}'");
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(
                $"Could not start '{name}': {ex.Message}. Check that it is installed, on PATH and executable.", ex);
        }
    }

    /// <summary>Where the installed program of this name is. .NET looks in the current folder before PATH: a file "sqlite3" or "dotnet"
    /// in the folder of a project would be started instead.</summary>
    private static string? OnPath(string name)
    {
        if (OperatingSystem.IsWindows() || name.Length == 0 || name.Contains('/')) return null;
        const UnixFileMode run = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Where(Path.IsPathRooted).Select(dir => Path.Combine(dir, name))
            .FirstOrDefault(file => File.Exists(file) && (File.GetUnixFileMode(file) & run) != 0);
    }

    public static void Kill(Process proc)
    {
        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
        try { proc.WaitForExit(5000); } catch { /* ignore */ }
    }
}
