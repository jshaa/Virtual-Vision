using System.Text;

namespace VirtualVision.Infrastructure.Programs;

/// <summary>Finds the lines added to a log between two readings.</summary>
public static class LogFollower
{
    /// <summary>
    /// Compares two readings of an on-screen log, which may drop old lines from the top as new ones are added (a log box
    /// that keeps the last 500 lines), and returns the lines that are new.
    /// </summary>
    /// <param name="previous">The earlier reading.</param>
    /// <param name="current">The later reading.</param>
    /// <returns>The lines after the part the readings share; all of the later reading when they share nothing.</returns>
    public static IReadOnlyList<string> NewLines(IReadOnlyList<string> previous, IReadOnlyList<string> current)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);

        // The overlap is the start of the later reading equal to the end of the earlier one. The longest overlap wins, so a
        // line repeated in the log is not mistaken for the place where new lines begin.
        for (var overlap = Math.Min(previous.Count, current.Count); overlap > 0; overlap--)
        {
            if (Matches(previous, previous.Count - overlap, current, overlap))
            {
                return current.Skip(overlap).ToList();
            }
        }

        return current;
    }

    /// <summary>Splits text into lines, dropping the empty line after a final line break.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The lines.</returns>
    public static IReadOnlyList<string> SplitLines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }

    private static bool Matches(IReadOnlyList<string> previous, int start, IReadOnlyList<string> current, int count)
    {
        for (var i = 0; i < count; i++)
        {
            if (!string.Equals(previous[start + i], current[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>Reads the lines appended to a log file since the last reading. A line is returned once it is complete.</summary>
public sealed class FileLogFollower
{
    private readonly string _path;
    private readonly Encoding _encoding;
    private long _offset;
    private byte[] _partial = [];

    /// <summary>Creates a follower that starts at the beginning of the file.</summary>
    /// <param name="path">The file.</param>
    /// <param name="encoding">Its text encoding.</param>
    public FileLogFollower(string path, Encoding encoding)
    {
        _path = path;
        _encoding = encoding;
    }

    /// <summary>Returns complete lines added since the previous call. A missing file has no lines yet.</summary>
    /// <returns>New lines, oldest first.</returns>
    /// <exception cref="IOException">The file cannot be read.</exception>
    public IReadOnlyList<string> ReadNew()
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        // Programs keep their log open for writing, so share every access.
        using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length < _offset)
        {
            // The file was replaced or truncated, as by a daily log rotation: start over.
            _offset = 0;
            _partial = [];
        }

        stream.Position = _offset;
        var added = new byte[stream.Length - _offset];
        stream.ReadExactly(added);
        _offset = stream.Length;

        byte[] bytes = [.. _partial, .. added];
        var lastBreak = Array.LastIndexOf(bytes, (byte)'\n');
        if (lastBreak < 0)
        {
            _partial = bytes;
            return [];
        }

        _partial = bytes[(lastBreak + 1)..];
        return LogFollower.SplitLines(_encoding.GetString(bytes, 0, lastBreak + 1));
    }
}
