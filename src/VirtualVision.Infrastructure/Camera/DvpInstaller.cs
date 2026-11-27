using System.Text;

namespace VirtualVision.Infrastructure.Camera;

/// <summary>How VirtualVision's DVPCamera64.dll stands in a program's folder.</summary>
/// <param name="Folder">The program's folder.</param>
/// <param name="Installed">True when the folder's DVPCamera64.dll is VirtualVision's.</param>
/// <param name="OriginalKept">True when the program's own DVPCamera64.dll is kept aside, to be put back on uninstall.</param>
/// <param name="Settings">The settings in dvp.vv.ini, if any.</param>
public sealed record DvpStatus(string Folder, bool Installed, bool OriginalKept, IReadOnlyDictionary<string, string> Settings);

/// <summary>
/// Puts VirtualVision's DVPCamera64.dll next to a program built against the Do3think DVP2 SDK (for example a DSR8K line scan
/// camera), so the program receives image files as camera frames, and takes it out again. The SDK's .NET wrapper
/// (DVPCameraCS64.dll) stays as it is: it loads the native DLL from the program's folder first, and so does any DllImport of
/// the program's own. The program's DVPCamera64.dll is kept aside and put back on uninstall. Use it on a copy of the program.
/// </summary>
public static class DvpInstaller
{
    /// <summary>The SDK's native DLL.</summary>
    public const string DllName = "DVPCamera64.dll";

    /// <summary>Where the program's own DLL is kept while VirtualVision's is in place.</summary>
    public const string BackupName = "DVPCamera64.dll.vv-original";

    /// <summary>The stand-in's settings file.</summary>
    public const string SettingsName = "dvp.vv.ini";

    /// <summary>The stand-in's log, which names the image each frame came from.</summary>
    public const string LogName = "dvp.vv.log";

    private const string Marker = "VirtualVision stand-in for DVPCamera64.dll";
    private const string SettingsMarker = "; VirtualVision DVP2 stand-in settings";

    /// <summary>Finds the stand-in to install: next to this program (installed), or built by tools/dvp/build.ps1 (development).</summary>
    /// <returns>The file, or null when it was not built.</returns>
    public static string? FindSource()
    {
        var installed = Path.Combine(AppContext.BaseDirectory, "dvp", "x64", DllName);
        if (File.Exists(installed))
        {
            return installed;
        }

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var built = Path.Combine(directory.FullName, "artifacts", "dvp", "x64", DllName);
            if (File.Exists(built))
            {
                return built;
            }
        }

        return null;
    }

    /// <summary>True when a file is VirtualVision's stand-in.</summary>
    /// <param name="path">The file.</param>
    /// <returns>True when it carries VirtualVision's marker.</returns>
    public static bool IsOurs(string path) =>
        File.Exists(path) && File.ReadAllBytes(path).AsSpan().IndexOf(Encoding.ASCII.GetBytes(Marker)) >= 0;

    /// <summary>Reports how a folder stands.</summary>
    /// <param name="folder">The program's folder.</param>
    /// <returns>The status.</returns>
    public static DvpStatus Status(string folder)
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

        return new DvpStatus(folder, IsOurs(Path.Combine(folder, DllName)), File.Exists(Path.Combine(folder, BackupName)), settings);
    }

    /// <summary>Puts the stand-in in a program's folder.</summary>
    /// <param name="folder">The program's folder (a copy of the program).</param>
    /// <param name="source">The stand-in DLL.</param>
    /// <param name="settings">Settings such as frames (the image folder), endpoint, softwareTrigger, autoTriggerMs, model, serial.</param>
    /// <returns>The new status.</returns>
    /// <exception cref="IOException">The folder has a DVPCamera64.dll that is not VirtualVision's and a kept copy already.</exception>
    public static DvpStatus Install(string folder, string source, IReadOnlyDictionary<string, string> settings)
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
    public static DvpStatus Uninstall(string folder)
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
