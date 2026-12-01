using System.Text;
using System.Security.Cryptography;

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
        folder = Path.GetFullPath(folder);
        source = Path.GetFullPath(source);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
        if (!IsOurs(source)) throw new IOException("The source is not a VirtualVision DVP replacement DLL.");
        using var lease = LockFolder(folder);
        var target = Path.Combine(folder, DllName);
        var backup = Path.Combine(folder, BackupName);
        var settingsPath = Path.Combine(folder, SettingsName);
        if (string.Equals(target, source, StringComparison.OrdinalIgnoreCase)) throw new IOException("The source DLL must be outside the target folder.");
        var normalized = ValidateSettings(settings);
        var keepOriginal = File.Exists(target) && !IsOurs(target);
        if (keepOriginal && File.Exists(backup))
        {
            throw new IOException($"{backup} already exists; {DllName} in {folder} is not VirtualVision's and would be lost.");
        }
        if (normalized["mode"] == "real") ValidateVendor(keepOriginal ? target : backup);
        if (File.Exists(settingsPath) && !File.ReadAllText(settingsPath).StartsWith(SettingsMarker, StringComparison.Ordinal))
            throw new IOException($"{SettingsName} is not owned by VirtualVision; keep it aside before installing.");
        var text = new StringBuilder(SettingsMarker).Append('\n');
        foreach (var (key, value) in normalized)
        {
            text.Append(key).Append('=').Append(value).Append('\n');
        }
        var previousDll = File.Exists(target) ? File.ReadAllBytes(target) : null;
        var previousSettings = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
        var stagedDll = target + ".tmp-" + Guid.NewGuid().ToString("N");
        var stagedSettings = settingsPath + ".tmp-" + Guid.NewGuid().ToString("N");
        var movedOriginal = false;
        var wroteDll = false;
        var wroteSettings = false;
        try
        {
            File.Copy(source, stagedDll);
            File.WriteAllText(stagedSettings, text.ToString(), new UTF8Encoding(false));
            if (keepOriginal) { File.Move(target, backup); movedOriginal = true; }
            File.Move(stagedDll, target, overwrite: true);
            wroteDll = true;
            File.Move(stagedSettings, settingsPath, overwrite: true);
            wroteSettings = true;
            return Status(folder);
        }
        catch
        {
            if (movedOriginal)
            {
                if (wroteDll) File.Delete(target);
                File.Move(backup, target);
            }
            else if (wroteDll) RestoreFile(target, previousDll);
            if (wroteSettings) RestoreFile(settingsPath, previousSettings);
            throw;
        }
        finally
        {
            if (File.Exists(stagedDll)) File.Delete(stagedDll);
            if (File.Exists(stagedSettings)) File.Delete(stagedSettings);
        }
    }

    /// <summary>Takes the stand-in out of a folder and puts back the program's own DLL. The log is kept.</summary>
    /// <param name="folder">The program's folder.</param>
    /// <returns>The new status.</returns>
    public static DvpStatus Uninstall(string folder)
    {
        folder = Path.GetFullPath(folder);
        using var lease = LockFolder(folder);
        var target = Path.Combine(folder, DllName);
        var backup = Path.Combine(folder, BackupName);
        var settings = Path.Combine(folder, SettingsName);
        if (IsOurs(target))
        {
            if (File.Exists(backup)) File.Replace(backup, target, null);
            else File.Delete(target);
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

    /// <summary>Checks and normalizes settings before any program file is changed.</summary>
    /// <param name="settings">Settings entered in the GUI or CLI.</param>
    /// <returns>Validated settings, including explicit mode and size policy.</returns>
    public static IReadOnlyDictionary<string, string> ValidateSettings(IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in settings)
        {
            if (string.IsNullOrWhiteSpace(key) || key.IndexOfAny(['=', '\r', '\n', '\0']) >= 0 || value is null || value.IndexOfAny(['\r', '\n', '\0']) >= 0)
                throw new ArgumentException("DVP setting names and values must fit on a single line.", nameof(settings));
            result[key.Trim()] = value.Trim();
        }
        var mode = result.GetValueOrDefault("mode", "virtual").ToLowerInvariant();
        if (mode is not ("real" or "virtual")) throw new ArgumentException("DVP mode must be real or virtual.", nameof(settings));
        result["mode"] = mode;
        var sizePolicy = result.GetValueOrDefault("sizePolicy", mode == "real" ? "exact" : "fit").ToLowerInvariant();
        if (sizePolicy is not ("exact" or "fit")) throw new ArgumentException("DVP sizePolicy must be exact or fit.", nameof(settings));
        result["sizePolicy"] = sizePolicy;
        if (!result.TryGetValue("frames", out var frames) || !Directory.Exists(frames))
            throw new ArgumentException("Choose an existing replacement image folder.", nameof(settings));
        result["frames"] = Path.GetFullPath(frames);
        foreach (var key in new[] { "loop", "recursive" })
        {
            if (result.TryGetValue(key, out var value) && !bool.TryParse(value, out _))
                throw new ArgumentException($"DVP {key} must be true or false.", nameof(settings));
        }
        var recursive = !result.TryGetValue("recursive", out var recurse) || bool.Parse(recurse);
        var patterns = result.GetValueOrDefault("pattern", "*").Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var options = new EnumerationOptions { RecurseSubdirectories = recursive, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        if (!Directory.EnumerateFiles(result["frames"], "*", options).Any(f =>
            Path.GetExtension(f).ToLowerInvariant() is ".bmp" or ".png" or ".jpg" or ".jpeg" or ".tif" or ".tiff"
            && patterns.Any(p => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(p, Path.GetFileName(f), ignoreCase: true))))
            throw new ArgumentException("The replacement folder contains no supported images matching the configured pattern.", nameof(settings));
        return result;
    }

    private static void ValidateVendor(string path)
    {
        if (!File.Exists(path) || IsOurs(path)) throw new IOException("Real-camera mode requires the original 64-bit DVPCamera64.dll in the program folder.");
        using var file = File.OpenRead(path);
        using var reader = new BinaryReader(file);
        if (file.Length < 64 || reader.ReadUInt16() != 0x5A4D) throw new IOException("The original DVP runtime is not a Windows DLL.");
        file.Position = 0x3C;
        var offset = reader.ReadInt32();
        if (offset < 64 || offset > file.Length - 6) throw new IOException("The original DVP runtime has an invalid PE header.");
        file.Position = offset;
        if (reader.ReadUInt32() != 0x4550 || reader.ReadUInt16() != 0x8664) throw new IOException("Real-camera mode requires an x64 DVP runtime.");
    }

    private static void RestoreFile(string path, byte[]? content)
    {
        if (content is null) { File.Delete(path); return; }
        var temporary = path + ".rollback-" + Guid.NewGuid().ToString("N");
        try { File.WriteAllBytes(temporary, content); File.Move(temporary, path, overwrite: true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private sealed class FolderLease(Mutex mutex) : IDisposable
    {
        public void Dispose() { mutex.ReleaseMutex(); mutex.Dispose(); }
    }

    private static IDisposable LockFolder(string folder)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant())));
        var mutex = new Mutex(false, @"Local\VirtualVision.Dvp." + key);
        try
        {
            try { if (!mutex.WaitOne(0)) throw new IOException("Another DVP installation is updating this program folder."); }
            catch (AbandonedMutexException) { }
            return new FolderLease(mutex);
        }
        catch { mutex.Dispose(); throw; }
    }
}
