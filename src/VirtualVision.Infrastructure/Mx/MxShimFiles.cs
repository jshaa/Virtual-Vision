namespace VirtualVision.Infrastructure.Mx;

/// <summary>Where the MX Component replacement's DLLs come from and where they are put while connected.</summary>
public static class MxShimFiles
{
    /// <summary>The architectures the replacement is built for. 32-bit and 64-bit programs each load their own copy.</summary>
    public static IReadOnlyList<string> Architectures { get; } = ["x86", "x64"];

    /// <summary>The folder the DLLs and mxshim.ini are put in: per user, or for all users.</summary>
    /// <param name="allUsers">True for the all-users folder.</param>
    /// <returns>The folder.</returns>
    public static string TargetFolder(bool allUsers) =>
        Path.Combine(Environment.GetFolderPath(allUsers ? Environment.SpecialFolder.CommonApplicationData : Environment.SpecialFolder.LocalApplicationData), "VirtualVision", "mxshim");

    /// <summary>Finds the built replacement: mxshim next to this program (installed) or artifacts/mxshim above it (development).</summary>
    /// <param name="start">Where to start looking. Defaults to this program's folder.</param>
    /// <returns>The folder holding x86 and x64, or null when it was not built.</returns>
    public static string? FindSource(string? start = null)
    {
        for (var dir = new DirectoryInfo(start ?? AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            foreach (var candidate in new[] { Path.Combine(dir.FullName, "mxshim"), Path.Combine(dir.FullName, "artifacts", "mxshim") })
            {
                if (Architectures.All(arch => File.Exists(Path.Combine(candidate, arch, MxShimInstaller.DllName))))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>Copies the DLLs into the target folder.</summary>
    /// <param name="source">The folder holding x86 and x64.</param>
    /// <param name="target">The target folder.</param>
    /// <returns>The DLL that could not be replaced because a program has it loaded, or null when all were copied.</returns>
    public static string? Deploy(string source, string target)
    {
        foreach (var arch in Architectures)
        {
            Directory.CreateDirectory(Path.Combine(target, arch));
            var dll = Path.Combine(target, arch, MxShimInstaller.DllName);
            try
            {
                File.Copy(Path.Combine(source, arch, MxShimInstaller.DllName), dll, overwrite: true);
            }
            catch (IOException) when (File.Exists(dll))
            {
                return dll;
            }
        }

        return null;
    }

    /// <summary>The DLL a class view loads from the target folder.</summary>
    /// <param name="target">The target folder.</param>
    /// <param name="arch">x86 or x64.</param>
    /// <returns>The path.</returns>
    public static string DllIn(string target, string arch) => Path.Combine(target, arch, MxShimInstaller.DllName);

    /// <summary>Deletes the DLL copies. A copy a running program still has loaded is left; it is no longer registered.</summary>
    /// <param name="target">The target folder.</param>
    /// <returns>The folders left in place.</returns>
    public static IReadOnlyList<string> Remove(string target)
    {
        var left = new List<string>();
        foreach (var arch in Architectures)
        {
            var folder = Path.Combine(target, arch);
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                left.Add(folder);
            }
        }

        return left;
    }
}
