using System.Collections.Concurrent;
using System.Text;

namespace VirtualVision.Infrastructure.Mx;

/// <summary>
/// Tells whether a program calls MX Component, by looking for the names of its classes in the executable and the
/// libraries beside it: .NET interop assemblies (<c>Interop.ActUtlTypeLib.dll</c>, type names such as
/// <c>ActUtlTypeLib</c>), ProgIDs used by VB6, VBScript and late binding (<c>ActUtlType.ActUtlType</c>), and the 64-bit
/// wrappers (<c>ActUtlType64</c>). The names are searched as ASCII and as UTF-16 text. A program that builds the class
/// name at run time, or loads MX Component from another folder, is not found.
/// </summary>
public static class MxUsage
{
    /// <summary>Larger files are skipped: MX Component names live in the program and its interop assemblies, not in large data files.</summary>
    public const long MaxFileBytes = 64L * 1024 * 1024;

    private static readonly string[] ClassNames = ["ActUtlType", "ActProgType"];
    // Libraries only: another program in the same folder using MX Component says nothing about this one.
    private static readonly string[] Extensions = [".dll", ".ocx"];
    private static readonly byte[][] Patterns = ClassNames
        .SelectMany(name => new[] { Encoding.ASCII.GetBytes(name), Encoding.Unicode.GetBytes(name) })
        .ToArray();

    // A launch step may start the same program every cycle, so a file is read again only when it changes.
    private static readonly ConcurrentDictionary<(string Path, long Length, DateTime Written), bool> Seen = new();

    /// <summary>Looks for MX Component in a program and the libraries in its folder.</summary>
    /// <param name="executablePath">The program's executable.</param>
    /// <returns>True when an MX Component class name was found. False when none was, or the program does not exist.</returns>
    public static bool UsesMxComponent(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        var executable = new FileInfo(executablePath);
        if (!executable.Exists || executable.Directory is not { Exists: true } folder)
        {
            return false;
        }

        IEnumerable<FileInfo> libraries;
        try
        {
            libraries = folder.EnumerateFiles()
                .Where(f => Extensions.Contains(f.Extension, StringComparer.OrdinalIgnoreCase))
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            libraries = [];
        }

        // An interop assembly is recognised by its name alone; then the program itself, then the other libraries.
        return libraries.Any(f => ClassNames.Any(n => f.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))
            || Contains(executable)
            || libraries.Any(Contains);
    }

    private static bool Contains(FileInfo file)
    {
        if (file.Length is 0 or > MaxFileBytes)
        {
            return false;
        }

        var key = (file.FullName, file.Length, file.LastWriteTimeUtc);
        if (Seen.TryGetValue(key, out var known))
        {
            return known;
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(file.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        var found = Patterns.Any(p => bytes.AsSpan().IndexOf(p) >= 0);
        Seen[key] = found;
        return found;
    }
}
