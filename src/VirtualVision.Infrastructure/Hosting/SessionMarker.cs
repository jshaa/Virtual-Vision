using System.Diagnostics;
using System.Globalization;

namespace VirtualVision.Infrastructure.Hosting;

/// <summary>
/// Notices when the application did not shut down cleanly. Each running instance leaves a marker naming its process;
/// a clean exit removes it. A marker whose process is gone means that run crashed or was killed. Several instances can
/// run at once without mistaking each other for a crash.
/// </summary>
public static class SessionMarker
{
    /// <summary>Checks for runs that ended without cleaning up, and forgets them.</summary>
    /// <param name="directory">Where markers are kept.</param>
    /// <returns>True when at least one earlier run ended abnormally.</returns>
    public static bool CollectAbnormalEnds(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        var found = false;
        foreach (var marker in Directory.EnumerateFiles(directory, "*.session"))
        {
            if (IsAlive(marker))
            {
                continue;
            }

            found = true;
            TryDelete(marker);
        }

        return found;
    }

    /// <summary>Marks this process as running.</summary>
    /// <param name="directory">Where markers are kept.</param>
    /// <returns>The marker, to pass to <see cref="End"/> on a clean exit. Null when it could not be written.</returns>
    public static string? Begin(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            using var self = Process.GetCurrentProcess();
            var marker = Path.Combine(directory, self.Id.ToString(CultureInfo.InvariantCulture) + ".session");
            File.WriteAllText(marker, self.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
            return marker;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Records a clean exit.</summary>
    /// <param name="marker">The marker from <see cref="Begin"/>.</param>
    public static void End(string? marker)
    {
        if (marker is not null)
        {
            TryDelete(marker);
        }
    }

    private static bool IsAlive(string marker)
    {
        try
        {
            var id = int.Parse(Path.GetFileNameWithoutExtension(marker), NumberStyles.None, CultureInfo.InvariantCulture);
            var started = long.Parse(File.ReadAllText(marker).Trim(), NumberStyles.None, CultureInfo.InvariantCulture);
            using var process = Process.GetProcessById(id);

            // Process ids are reused: the same id with another start time is a different program.
            return process.StartTime.ToUniversalTime().Ticks == started;
        }
        catch (ArgumentException)
        {
            return false; // No process with that id.
        }
        catch (FormatException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            return true; // Cannot tell: assume it is running rather than report a crash that did not happen.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
