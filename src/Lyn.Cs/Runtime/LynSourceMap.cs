using System.Collections.Concurrent;
using System.Diagnostics;

namespace Lyn.Runtime;

/// <summary>
/// Maps generated C# class names and 1-based line numbers back to original .lyncs files and lines.
/// </summary>
public static class LynSourceMap
{
    public sealed class Entry
    {
        public string FullClassName { get; }
        public string AbsoluteFile { get; }
        public string DisplayPath { get; }
        public int[] LineMap { get; }

        public Entry(string fullClassName, string absoluteFile, string displayPath, int[] lineMap)
        {
            FullClassName = fullClassName;
            AbsoluteFile = absoluteFile;
            DisplayPath = displayPath;
            LineMap = lineMap;
        }

        public int MapLine(int generatedLine) =>
            generatedLine > 0 && generatedLine < LineMap.Length ? LineMap[generatedLine] : 0;
    }

    private static readonly ConcurrentDictionary<string, Entry> Entries = new(StringComparer.Ordinal);

    public static void Register(string fullClassName, string absoluteFile, string displayPath, int[] lineMap)
    {
        Entries[fullClassName] = new Entry(fullClassName, absoluteFile, displayPath, lineMap);
    }

    public static void Unregister(string fullClassName) => Entries.TryRemove(fullClassName, out _);

    public static Entry? Get(string fullClassName) =>
        Entries.TryGetValue(fullClassName, out var e) ? e : null;

    public static string? Location(Exception ex)
    {
        var frames = MappedFrames(ex);
        if (frames.Count == 0) return null;
        var f = frames[0];
        return $"{f.File}:{f.Line}";
    }

    public sealed record MappedFrame(string File, string AbsoluteFile, int Line, string Method, bool IsLynSource);

    public static List<MappedFrame> MappedFrames(Exception ex)
    {
        var outList = new List<MappedFrame>();
        var st = new StackTrace(ex, true);
        foreach (var frame in st.GetFrames())
        {
            var method = frame.GetMethod();
            string? fullType = method?.DeclaringType?.FullName;
            int line = frame.GetFileLineNumber();
            if (fullType is not null && Entries.TryGetValue(fullType, out var entry))
            {
                int srcLine = entry.MapLine(line);
                if (srcLine > 0)
                {
                    outList.Add(new MappedFrame(entry.DisplayPath, entry.AbsoluteFile, srcLine, method?.Name ?? "", true));
                    continue;
                }
            }
            string? fn = frame.GetFileName();
            if (!string.IsNullOrEmpty(fn))
            {
                outList.Add(new MappedFrame(fn, fn, line, method?.Name ?? "", false));
            }
        }
        return outList;
    }

    public static void Clear() => Entries.Clear();
}
