using System.Text.RegularExpressions;

namespace Lyn;

/// <summary>
/// What <c>lyncs clear</c> deletes. lyn.json's "cache" can name any folder, also one with the app or with somebody else's
/// files in it: a folder that holds something of the app is refused, one named .lyn-cache goes whole, and of any other only
/// the files that Lyn makes there. Links are removed, never followed.
/// </summary>
internal sealed class CacheFolder
{
    private const string Name = ".lyn-cache";
    private const string Half = @"(?:\.[0-9a-f]{32}\.tmp)?\z"; // PrivateFiles.ReplaceAllText writes to such a name first
    /// <summary><c>lyncs cache</c> writes F_*.cs, and Studio's list of online components is remote-ui-*.json.</summary>
    private static readonly Regex Own = Names(@"\A(?:F_[0-9]+_[0-9]+_[0-9a-f]{8}\.cs\z|remote-ui-[0-9a-f]{64}\.json" + Half + ")");
    /// <summary>The folder studio/ (see <see cref="Studio.Activity"/>). An app can have one too: only files with these names go.</summary>
    private static readonly Regex Kept = Names(@"\A(?:schedule\.lock\z|(?:on|schedule)\.json" + Half + ")");
    private static readonly Regex Mail = Names(@"\A[0-9]{16}-[0-9a-f]{8}\.json" + Half);
    private static readonly Regex Runs = Names(@"\A(?:[0-9]{16}-[0-9a-f]{8}-[0-9a-f]{40}\.run|[0-9a-f]{40}\.lock)\z");

    private readonly List<string> _stuck = new();

    private CacheFolder() { }

    private static Regex Names(string pattern) => new(pattern, RegexOptions.CultureInvariant);

    /// <exception cref="InvalidOperationException">Nothing was deleted, or not everything; the message says why.</exception>
    public static void Clear(LynConfig cfg)
    {
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cfg.CacheDir));
        string written = $"lyn.json's \"cache\" is {(cfg.CacheAsWritten ?? folder).ReplaceLineEndings(" ")}";
        var run = new CacheFolder();
        try
        {
            string real = RealPath(folder);
            if (!Path.Exists(real)) return;
            if (HeldBy(real, cfg) is { } held) throw new InvalidOperationException($"{written}, which holds {held}: nothing was deleted");
            if (!Directory.Exists(real)) throw new InvalidOperationException($"{written}, which isn't a folder: nothing was deleted");

            if (Path.GetFileName(real) == Name)
            {
                foreach (string p in Directory.GetFileSystemEntries(real)) run.Tree(p);
            }
            else
            {
                run.Files(real, Own);
                string studio = Path.Combine(real, "studio");
                if (IsFolder(studio))
                {
                    run.Folder(Path.Combine(studio, "mail"), Mail);
                    run.Folder(Path.Combine(studio, "runs"), Runs);
                    run.Folder(studio, Kept);
                }
            }
            // A link stays, and so does the folder it leads to
            if (new DirectoryInfo(folder).LinkTarget is null && Directory.GetFileSystemEntries(real).Length == 0) run.Delete(real);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Can't read the cache folder: {e.Message.ReplaceLineEndings(" ")} Not everything was deleted", e);
        }
        if (run._stuck.Count > 0) throw new InvalidOperationException("Couldn't delete " + string.Join(", ", run._stuck).ReplaceLineEndings(" "));
    }

    /// <summary>What of the app is in this folder, or is this folder; null when nothing is.</summary>
    private static string? HeldBy(string folder, LynConfig cfg)
    {
        if (Holds(folder, cfg.Root)) return "the app itself";
        var own = new List<string?>(cfg.SourceDirs()) { cfg.UiDir };
        own.AddRange(cfg.MoreSources);
        own.AddRange(new[] { cfg.PagesDir(), cfg.ComponentsDir(), cfg.PublicDir, cfg.MigrationsDir, cfg.Database });
        own.AddRange(new[] { "app", "src", "storage", "lyn.json", ".git" }.Select(name => Path.Combine(cfg.Root, name)));
        foreach (string? thing in own)
        {
            if (thing is null || !Holds(folder, thing)) continue;
            string at = Path.GetRelativePath(cfg.Root, thing);
            return "the app's " + (at.StartsWith("..", StringComparison.Ordinal) ? thing : at.Replace('\\', '/')).ReplaceLineEndings(" ");
        }
        return null;
    }

    /// <summary>Whether <paramref name="thing"/> is this folder (a <see cref="RealPath"/>) or lies in it, as written or with
    /// links resolved.</summary>
    private static bool Holds(string folder, string thing)
    {
        string inside = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        for (string? p = Path.GetFullPath(thing); p is not null; p = Path.GetDirectoryName(p))
        {
            string real = RealPath(p);
            if (real == folder || real.StartsWith(inside, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>
    /// The path without links, each part spelled as its folder has it, so that two paths of one file are the same text also
    /// where upper and lower case don't differ. What doesn't exist stays as it is written.
    /// </summary>
    internal static string RealPath(string path)
    {
        string full = Path.GetFullPath(path), real = Path.GetPathRoot(full)!;
        var todo = new Stack<string>();
        Push(full[real.Length..]);
        int links = 0;
        while (todo.TryPop(out string? part))
        {
            if (part is "" or ".") continue;
            if (part == "..") { real = Path.GetDirectoryName(real) ?? real; continue; }
            string at = Path.Combine(real, part);
            if (new FileInfo(at).LinkTarget is not { } to) { real = Spelled(real, at, part); continue; }
            if (++links > 64) throw new IOException($"{path} is a link that leads back to itself.");
            if (Path.IsPathRooted(to)) real = Path.GetPathRoot(Path.GetFullPath(to))!;
            Push(Path.IsPathRooted(to) ? to[Path.GetPathRoot(to)!.Length..] : to);
        }
        return real;

        void Push(string parts)
        {
            foreach (string part in parts.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Reverse()) todo.Push(part);
        }
    }

    private static string Spelled(string parent, string at, string part)
    {
        if (!Path.Exists(at)) return at;
        try
        {
            string? like = null;
            foreach (string entry in Directory.EnumerateFileSystemEntries(parent))
            {
                string name = Path.GetFileName(entry);
                if (name == part) return at;
                if (name.Normalize().Equals(part.Normalize(), StringComparison.OrdinalIgnoreCase)) like = entry;
            }
            return like ?? at;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return at; } // a folder that can't be listed
    }

    /// <summary>Whether it is a folder, and no link to one.</summary>
    private static bool IsFolder(string path) => new DirectoryInfo(path) is { Exists: true, LinkTarget: null };

    /// <summary>Deletes a file, a link or a folder with all that is in it.</summary>
    private void Tree(string path)
    {
        if (IsFolder(path))
        {
            try { foreach (string p in Directory.GetFileSystemEntries(path)) Tree(p); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _stuck.Add(path); return; }
        }
        Delete(path);
    }

    /// <summary>Deletes the files of <paramref name="dir"/> with these names.</summary>
    private void Files(string dir, Regex names)
    {
        foreach (string p in Directory.GetFileSystemEntries(dir))
            if (names.IsMatch(Path.GetFileName(p)) && !IsFolder(p)) Delete(p);
    }

    /// <summary>As <see cref="Files"/>, and then <paramref name="dir"/> itself when it is empty. Not when it is a link: Lyn makes none.</summary>
    private void Folder(string dir, Regex names)
    {
        if (!IsFolder(dir)) return;
        Files(dir, names);
        if (Directory.GetFileSystemEntries(dir).Length == 0) Delete(dir);
    }

    private void Delete(string path)
    {
        try
        {
            if (IsFolder(path)) Directory.Delete(path);
            // Windows deletes a link to a folder as a folder
            else if (OperatingSystem.IsWindows() && (File.GetAttributes(path) & FileAttributes.Directory) != 0) Directory.Delete(path);
            else File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A folder that isn't empty: what is in it was named already, or was made just now
            if (_stuck.Count == 0 || !IsFolder(path)) _stuck.Add(path);
        }
    }
}
