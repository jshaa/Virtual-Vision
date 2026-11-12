using System.Text;

namespace VirtualVision.Infrastructure.Dio;

/// <summary>How VirtualVision's cdio.dll stands in a program's folder.</summary>
/// <param name="Folder">The program's folder.</param>
/// <param name="Architecture">"x86" or "x64", from the program's executable.</param>
/// <param name="Installed">True when the folder's cdio.dll is VirtualVision's.</param>
/// <param name="OriginalKept">True when a cdio.dll that was there before is kept aside, to be put back on uninstall.</param>
/// <param name="Endpoint">The address in cdio.vv.ini, if any.</param>
public sealed record CdioStatus(string Folder, string Architecture, bool Installed, bool OriginalKept, string? Endpoint);

/// <summary>
/// Puts VirtualVision's cdio.dll next to a program that drives a CONTEC digital IO board, so the program loads it instead
/// of the driver's, and takes it out again. Windows looks for a DLL in the program's own folder first, so nothing outside
/// that folder changes: no registry, no system DLL. A cdio.dll already in the folder is kept aside and put back on
/// uninstall. Use it on a copy of the program, not on the installation the line runs.
/// </summary>
public static class CdioInstaller
{
    /// <summary>The DLL's file name.</summary>
    public const string DllName = "cdio.dll";

    /// <summary>Where the program's own cdio.dll is kept while VirtualVision's is in place.</summary>
    public const string BackupName = "cdio.dll.vv-original";

    /// <summary>The DLL's settings file.</summary>
    public const string SettingsName = "cdio.vv.ini";

    /// <summary>The address the DLL connects to unless told otherwise.</summary>
    public const string DefaultEndpoint = "127.0.0.1:50300";

    private const string Marker = "VvCdioVersion";
    private const string SettingsMarker = "; VirtualVision cdio.dll settings";

    /// <summary>Finds the DLL to install: next to this program (installed), or in artifacts/cdio (development).</summary>
    /// <param name="architecture">"x86" or "x64".</param>
    /// <returns>The file, or null when it was not built.</returns>
    public static string? FindSource(string architecture)
    {
        var installed = Path.Combine(AppContext.BaseDirectory, "cdio", architecture, DllName);
        if (File.Exists(installed))
        {
            return installed;
        }

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var built = Path.Combine(directory.FullName, "artifacts", "cdio", architecture, DllName);
            if (File.Exists(built))
            {
                return built;
            }
        }

        return null;
    }

    /// <summary>True when a file is VirtualVision's cdio.dll.</summary>
    /// <param name="path">The file.</param>
    /// <returns>True when it carries VirtualVision's marker export.</returns>
    public static bool IsOurs(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        var bytes = File.ReadAllBytes(path);
        var marker = Encoding.ASCII.GetBytes(Marker);
        return bytes.AsSpan().IndexOf(marker) >= 0;
    }

    /// <summary>
    /// Works out whether the program in a folder runs as 32-bit or 64-bit, from its newest executable. A .NET program built
    /// for Any CPU runs as 64-bit unless it prefers 32-bit.
    /// </summary>
    /// <param name="folder">The program's folder.</param>
    /// <returns>"x86" or "x64".</returns>
    /// <exception cref="FileNotFoundException">The folder has no executable.</exception>
    public static string DetectArchitecture(string folder)
    {
        var exe = Directory.EnumerateFiles(folder, "*.exe")
            .Where(f => !f.EndsWith(".vshost.exe", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault() ?? throw new FileNotFoundException("No .exe in " + folder);
        return Architecture(File.ReadAllBytes(exe));
    }

    /// <summary>The architecture a Windows executable runs as.</summary>
    /// <param name="image">The file's bytes.</param>
    /// <returns>"x86" or "x64".</returns>
    public static string Architecture(byte[] image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var pe = BitConverter.ToInt32(image, 0x3C);
        var machine = BitConverter.ToUInt16(image, pe + 4);
        var optional = pe + 24;
        var magic = BitConverter.ToUInt16(image, optional);
        if (magic == 0x20B || machine == 0x8664)
        {
            return "x64";
        }

        // PE32: a .NET image marked IL-only without the 32-bit flags runs as 64-bit on a 64-bit Windows.
        var directories = optional + 96;
        var clrRva = BitConverter.ToUInt32(image, directories + (14 * 8));
        if (clrRva == 0)
        {
            return "x86";
        }

        var sections = optional + BitConverter.ToUInt16(image, pe + 20);
        var count = BitConverter.ToUInt16(image, pe + 6);
        for (var i = 0; i < count; i++)
        {
            var section = sections + (i * 40);
            var virtualSize = BitConverter.ToUInt32(image, section + 8);
            var virtualAddress = BitConverter.ToUInt32(image, section + 12);
            var rawSize = BitConverter.ToUInt32(image, section + 16);
            var rawPointer = BitConverter.ToUInt32(image, section + 20);
            if (clrRva >= virtualAddress && clrRva < virtualAddress + Math.Max(virtualSize, rawSize))
            {
                var flags = BitConverter.ToUInt32(image, (int)(clrRva - virtualAddress + rawPointer + 16));
                const uint IlOnly = 0x1;
                const uint Requires32 = 0x2;
                const uint Prefers32 = 0x20000;
                return (flags & IlOnly) != 0 && (flags & (Requires32 | Prefers32)) == 0 ? "x64" : "x86";
            }
        }

        return "x86";
    }

    /// <summary>Reports how a folder stands.</summary>
    /// <param name="folder">The program's folder.</param>
    /// <returns>The status.</returns>
    public static CdioStatus Status(string folder)
    {
        var settings = Path.Combine(folder, SettingsName);
        string? endpoint = null;
        if (File.Exists(settings))
        {
            endpoint = File.ReadAllLines(settings).Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("endpoint=", StringComparison.Ordinal))?["endpoint=".Length..];
        }

        return new CdioStatus(folder, DetectArchitecture(folder), IsOurs(Path.Combine(folder, DllName)), File.Exists(Path.Combine(folder, BackupName)), endpoint);
    }

    /// <summary>Puts VirtualVision's cdio.dll in a program's folder.</summary>
    /// <param name="folder">The program's folder (a copy of the program).</param>
    /// <param name="source">The DLL to install, of the program's architecture.</param>
    /// <param name="endpoint">Where the DLL connects: the cdio face of an io.virtual device.</param>
    /// <returns>The new status.</returns>
    public static CdioStatus Install(string folder, string source, string endpoint = DefaultEndpoint)
    {
        var target = Path.Combine(folder, DllName);
        var backup = Path.Combine(folder, BackupName);
        if (File.Exists(target) && !IsOurs(target))
        {
            if (File.Exists(backup))
            {
                throw new IOException($"{backup} already exists; cdio.dll in {folder} is not VirtualVision's and would be lost.");
            }

            File.Move(target, backup);
        }

        File.Copy(source, target, overwrite: true);
        File.WriteAllText(Path.Combine(folder, SettingsName), $"{SettingsMarker}\nendpoint={endpoint}\n");
        return Status(folder);
    }

    /// <summary>Takes VirtualVision's cdio.dll out of a folder and puts back the one that was there.</summary>
    /// <param name="folder">The program's folder.</param>
    /// <returns>The new status.</returns>
    public static CdioStatus Uninstall(string folder)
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
