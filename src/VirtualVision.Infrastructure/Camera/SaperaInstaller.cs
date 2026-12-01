using System.Text;

namespace VirtualVision.Infrastructure.Camera;

/// <summary>How VirtualVision's DALSA.SaperaLT.SapClassBasic.dll stands in a program's folder.</summary>
/// <param name="Folder">The program's folder.</param>
/// <param name="Installed">True when the folder's SapClassBasic DLL is VirtualVision's.</param>
/// <param name="OriginalKept">True when the program's own Sapera DLL is kept aside, to be put back on uninstall.</param>
/// <param name="Settings">The settings in sapera.vv.ini, if any.</param>
public sealed record SaperaStatus(string Folder, bool Installed, bool OriginalKept, IReadOnlyDictionary<string, string> Settings);

/// <summary>
/// Puts VirtualVision's DALSA.SaperaLT.SapClassBasic.dll next to a program built against Teledyne DALSA Sapera LT, so the
/// program receives image files as camera frames, and takes it out again. The program's own copy is kept aside and put
/// back on uninstall. The stand-in has Sapera's identity but not DALSA's signature: .NET Framework programs accept it from
/// their own folder because they do not check strong-name signatures, but only while Sapera's DLL is not in the GAC
/// (the Sapera runtime installs it into the program's folder or Program Files, not the GAC). Use it on a copy of the program.
/// </summary>
public static class SaperaInstaller
{
    /// <summary>The Sapera .NET classes' file name.</summary>
    public const string DllName = "DALSA.SaperaLT.SapClassBasic.dll";

    /// <summary>Where the program's own DLL is kept while VirtualVision's is in place.</summary>
    public const string BackupName = "DALSA.SaperaLT.SapClassBasic.dll.vv-original";

    /// <summary>The stand-in's settings file.</summary>
    public const string SettingsName = "sapera.vv.ini";

    /// <summary>The stand-in's log, which names the image each frame came from.</summary>
    public const string LogName = "sapera.vv.log";

    private const string Marker = "VirtualVision stand-in for DALSA.SaperaLT.SapClassBasic.dll";
    private const string SettingsMarker = "; VirtualVision Sapera stand-in settings";

    /// <summary>Finds the stand-in to install: next to this program (installed), or built in the source tree (development).</summary>
    /// <returns>The file, or null when it was not built.</returns>
    public static string? FindSource()
    {
        var installed = Path.Combine(AppContext.BaseDirectory, "sapera", DllName);
        if (File.Exists(installed))
        {
            return installed;
        }

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            foreach (var configuration in new[] { "Release", "Debug" })
            {
                var built = Path.Combine(directory.FullName, "src", "VirtualVision.Sapera", "bin", configuration, "net48", DllName);
                if (File.Exists(built))
                {
                    return built;
                }
            }
        }

        return null;
    }

    /// <summary>True when a file is VirtualVision's stand-in.</summary>
    /// <param name="path">The file.</param>
    /// <returns>True when it carries VirtualVision's description.</returns>
    public static bool IsOurs(string path) =>
        File.Exists(path) && File.ReadAllBytes(path).AsSpan().IndexOf(Encoding.UTF8.GetBytes(Marker)) >= 0;

    /// <summary>Reports how a folder stands.</summary>
    /// <param name="folder">The program's folder.</param>
    /// <returns>The status.</returns>
    public static SaperaStatus Status(string folder)
    {
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var file = Path.Combine(folder, SettingsName);
        if (File.Exists(file))
        {
            foreach (var line in File.ReadAllLines(file))
            {
                var equals = line.IndexOf('=', StringComparison.Ordinal);
                if (equals > 0 && !line.TrimStart().StartsWith(';'))
                {
                    settings[line[..equals].Trim()] = line[(equals + 1)..].Trim();
                }
            }
        }

        return new SaperaStatus(folder, IsOurs(Path.Combine(folder, DllName)), File.Exists(Path.Combine(folder, BackupName)), settings);
    }

    /// <summary>Puts the stand-in in a program's folder.</summary>
    /// <param name="folder">The program's folder (a copy of the program).</param>
    /// <param name="source">The stand-in DLL.</param>
    /// <param name="settings">Settings such as frames (the image folder), endpoint, softwareTrigger, autoTriggerMs, loop, pattern.</param>
    /// <returns>The new status.</returns>
    /// <exception cref="IOException">The folder has a Sapera DLL that is not VirtualVision's and a kept copy already.</exception>
    public static SaperaStatus Install(string folder, string source, IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var target = Path.Combine(folder, DllName);
        var backup = Path.Combine(folder, BackupName);
        if (File.Exists(target) && !IsOurs(target))
        {
            if (File.Exists(backup))
            {
                throw new IOException($"{backup} already exists; {DllName} in {folder} is not VirtualVision's and would be lost.");
            }

            File.Move(target, backup);
        }

        File.Copy(source, target, overwrite: true);
        var text = new StringBuilder(SettingsMarker).Append('\n');
        foreach (var (key, value) in settings)
        {
            text.Append(key).Append('=').Append(value).Append('\n');
        }

        File.WriteAllText(Path.Combine(folder, SettingsName), text.ToString());
        return Status(folder);
    }

    /// <summary>Takes the stand-in out of a folder and puts back the program's own DLL. The log is kept.</summary>
    /// <param name="folder">The program's folder.</param>
    /// <returns>The new status.</returns>
    public static SaperaStatus Uninstall(string folder)
    {
        var target = Path.Combine(folder, DllName);
        var backup = Path.Combine(folder, BackupName);
        var settings = Path.Combine(folder, SettingsName);
        if (IsOurs(target))
        {
            File.Delete(target);
        }

        if (File.Exists(backup) && !File.Exists(target))
        {
            File.Move(backup, target);
        }

        if (File.Exists(settings) && File.ReadAllText(settings).StartsWith(SettingsMarker, StringComparison.Ordinal))
        {
            File.Delete(settings);
        }

        return Status(folder);
    }
}
