using System.Globalization;
using System.IO.Compression;
using System.Text;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Infrastructure.Hosting;

/// <summary>What the running application knows that the files on disk do not.</summary>
/// <param name="License">The license state, as shown to the user.</param>
/// <param name="MachineId">This PC's license id.</param>
/// <param name="Plugins">Loaded plugins, one line each.</param>
/// <param name="PluginFailures">Plugins that failed to load, one line each.</param>
public sealed record DiagnosticsContext(string License, string MachineId, IReadOnlyList<string> Plugins, IReadOnlyList<string> PluginFailures);

/// <summary>
/// Packs everything support needs into one zip a tester can attach to a problem report: build, environment, settings,
/// recent logs and crash reports, and optionally the project. Nothing is sent anywhere; the user decides what to share.
/// </summary>
public static class DiagnosticsBundle
{
    /// <summary>Upper bound for log content, so a long-running PC does not produce an unsendable file.</summary>
    public const long MaxLogBytes = 50L * 1024 * 1024;

    /// <summary>The most recent crash reports included.</summary>
    public const int MaxCrashReports = 20;

    /// <summary>What the bundle contains, for the notice shown before it is created.</summary>
    public static string ContentNotice =>
        Loc.T("진단 정보에는 버전, Windows 버전, PC 이름, 파일 경로, 설정, 최근 로그와 오류 보고서가 들어갑니다. 프로젝트 파일은 선택한 경우에만 들어갑니다. 파일은 자동으로 전송되지 않으니 내용을 확인한 뒤 직접 보내 주세요.");

    /// <summary>A file name with the current time, such as virtualvision-diag-20261109-153000.zip.</summary>
    /// <param name="now">The local time.</param>
    /// <returns>The name.</returns>
    public static string DefaultFileName(DateTime now) => $"virtualvision-diag-{now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.zip";

    /// <summary>Creates the zip. An existing file at the path is replaced.</summary>
    /// <param name="zipPath">Where to write it.</param>
    /// <param name="paths">The application's data folders.</param>
    /// <param name="product">The build.</param>
    /// <param name="context">State known only to the running application.</param>
    /// <param name="projectFile">A project file to include, or null.</param>
    /// <param name="now">The local time, recorded in the summary.</param>
    /// <returns>The files placed in the zip, by their name inside it.</returns>
    public static IReadOnlyList<string> Create(string zipPath, AppPaths paths, ProductInfo product, DiagnosticsContext context, string? projectFile, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(context);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(zipPath))!);
        var temporary = zipPath + ".tmp";
        try
        {
            var entries = Write(temporary, paths, product, context, projectFile, now);
            File.Move(temporary, zipPath, overwrite: true);
            return entries;
        }
        catch
        {
            // A half-written zip (a full disk, a file that cannot be read) is useless, so it is not left behind.
            try
            {
                File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            throw;
        }
    }

    private static List<string> Write(string temporary, AppPaths paths, ProductInfo product, DiagnosticsContext context, string? projectFile, DateTime now)
    {
        var entries = new List<string>();
        using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
        {
            AddText(zip, entries, "summary.txt", Summary(paths, product, context, now));
            AddFile(zip, entries, paths.SettingsFile, "settings.json");

            long logBytes = 0;
            foreach (var log in Newest(paths.LogDirectory, "*.log"))
            {
                if (logBytes + log.Length > MaxLogBytes)
                {
                    break;
                }

                logBytes += log.Length;
                AddFile(zip, entries, log.FullName, "logs/" + log.Name);
            }

            foreach (var crash in Newest(paths.CrashDirectory, "*.txt").Take(MaxCrashReports))
            {
                AddFile(zip, entries, crash.FullName, "crash/" + crash.Name);
            }

            if (projectFile is not null)
            {
                AddFile(zip, entries, projectFile, "project/" + Path.GetFileName(projectFile));
            }
        }

        return entries;
    }

    private static string Summary(AppPaths paths, ProductInfo product, DiagnosticsContext context, DateTime now)
    {
        var text = new StringBuilder();
        void Line(string name, object? value) => text.AppendLine(CultureInfo.InvariantCulture, $"{name,-16}: {value}");
        Line("Created", now.ToString("O", CultureInfo.InvariantCulture));
        Line("Version", product.DisplayVersion);
        Line("Commit", product.Commit ?? "-");
        Line("Channel", product.Channel);
        Line("Build date", product.BuildDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-");
        Line("Test ends", product.TestExpires?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-");
        Line("License", context.License);
        Line("Machine id", context.MachineId);
        Line("OS", Environment.OSVersion);
        Line("64-bit OS", Environment.Is64BitOperatingSystem);
        Line("Runtime", Environment.Version);
        Line("UI culture", CultureInfo.CurrentUICulture.Name);
        Line("Machine", Environment.MachineName);
        Line("Processors", Environment.ProcessorCount);
        Line("User data", paths.UserRoot);
        Line("Machine data", paths.MachineRoot);
        text.AppendLine().AppendLine("Plugins:");
        foreach (var plugin in context.Plugins)
        {
            text.AppendLine("  " + plugin);
        }

        text.AppendLine().AppendLine("Plugin failures:");
        foreach (var failure in context.PluginFailures)
        {
            text.AppendLine("  " + failure);
        }

        if (context.PluginFailures.Count == 0)
        {
            text.AppendLine("  (none)");
        }

        return text.ToString();
    }

    private static IEnumerable<FileInfo> Newest(string directory, string pattern) =>
        Directory.Exists(directory)
            ? new DirectoryInfo(directory).GetFiles(pattern).OrderByDescending(f => f.LastWriteTimeUtc)
            : [];

    private static void AddText(ZipArchive zip, List<string> entries, string name, string content)
    {
        using (var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)))
        {
            writer.Write(content);
        }

        entries.Add(name);
    }

    private static void AddFile(ZipArchive zip, List<string> entries, string source, string name)
    {
        try
        {
            // The running application keeps today's log open for writing, so it must be read with sharing allowed.
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using (var output = zip.CreateEntry(name).Open())
            {
                input.CopyTo(output);
            }

            entries.Add(name);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or IOException)
        {
            AddText(zip, entries, name + ".missing.txt", $"Could not read {source}: {ex.Message}");
        }
    }
}
