using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Serilog;
using Serilog.Events;

namespace VirtualVision.Infrastructure.Hosting;

/// <summary>
/// Where the product keeps its files. Nothing is written next to the executable, because an install under Program Files is
/// read-only for normal users.
/// </summary>
public sealed class AppPaths
{
    /// <summary>Environment variable that redirects all data, for tests and portable use.</summary>
    public const string DataDirectoryVariable = "VIRTUALVISION_DATA";

    /// <summary>Creates the paths.</summary>
    /// <param name="machineRoot">Root of machine-wide data.</param>
    /// <param name="userRoot">Root of per-user data.</param>
    public AppPaths(string machineRoot, string userRoot)
    {
        MachineRoot = machineRoot;
        UserRoot = userRoot;
    }

    /// <summary>Root of machine-wide data.</summary>
    public string MachineRoot { get; }

    /// <summary>Root of per-user data.</summary>
    public string UserRoot { get; }

    /// <summary>Log files. Per-user, because normal users may not write to machine-wide folders.</summary>
    public string LogDirectory => Path.Combine(UserRoot, "logs");

    /// <summary>Crash reports.</summary>
    public string CrashDirectory => Path.Combine(UserRoot, "crash");

    /// <summary>Markers of running instances, for noticing a run that did not end cleanly.</summary>
    public string SessionDirectory => Path.Combine(UserRoot, "sessions");

    /// <summary>Copies of unsaved work, for recovery after a crash.</summary>
    public string RecoveryDirectory => Path.Combine(UserRoot, "recovery");

    /// <summary>The user's settings file.</summary>
    public string SettingsFile => Path.Combine(UserRoot, "settings.json");

    /// <summary>The license file. Machine-wide, so one activation covers all users of the PC.</summary>
    public string LicenseFile => Path.Combine(MachineRoot, "license.vvlic");

    /// <summary>Plugins installed for the machine, in addition to those next to the executable.</summary>
    public string MachinePluginDirectory => Path.Combine(MachineRoot, "plugins");

    /// <summary>The plugins approved to load from <see cref="MachinePluginDirectory"/>.</summary>
    public string PluginAllowListFile => Path.Combine(MachineRoot, "plugins-allowed.json");

    /// <summary>Finds the standard locations, honoring the redirect variable.</summary>
    /// <returns>The paths.</returns>
    public static AppPaths Default()
    {
        var redirect = Environment.GetEnvironmentVariable(DataDirectoryVariable);
        if (!string.IsNullOrWhiteSpace(redirect))
        {
            return new AppPaths(redirect, redirect);
        }

        return new AppPaths(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "VirtualVision"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VirtualVision"));
    }
}

/// <summary>User preferences. Project content never goes here: it belongs in the project file.</summary>
public sealed class AppSettings
{
    private const int MaxRecentProjects = 10;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The settings schema version.</summary>
    public int Version { get; set; } = 1;

    /// <summary>The port of the external program API.</summary>
    public int BridgePort { get; set; } = 50051;

    /// <summary>The screen language: ko, en, or auto to follow the Windows display language. Applied at the next start.</summary>
    public string Language { get; set; } = "auto";

    /// <summary>Last external program folder edited in the DVP image substitution screen.</summary>
    public string DvpProgramFolder { get; set; } = string.Empty;

    /// <summary>Which version of the terms of use was accepted (see TermsGate), or null when none was.</summary>
    public string? TermsAccepted { get; set; }

    /// <summary>Recently opened projects, newest first.</summary>
    public List<string> RecentProjects { get; set; } = [];

    /// <summary>Reads settings. A missing or damaged file must not stop the application, so it falls back to defaults.</summary>
    /// <param name="path">The settings file.</param>
    /// <param name="problem">Describes what was wrong with an existing file, if anything.</param>
    /// <returns>The settings.</returns>
    public static AppSettings Load(string path, out string? problem)
    {
        problem = null;
        if (!File.Exists(path))
        {
            return new AppSettings();
        }

        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options) ?? new AppSettings();
            if (settings.BridgePort is < 0 or > 65535)
            {
                problem = $"bridgePort {settings.BridgePort} is out of range. Using the default.";
                settings.BridgePort = new AppSettings().BridgePort;
            }

            return settings;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
            return new AppSettings();
        }
    }

    /// <summary>Writes settings atomically.</summary>
    /// <param name="path">The settings file.</param>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Options));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Moves a project to the top of the recent list.</summary>
    /// <param name="path">The project file.</param>
    public void AddRecent(string path)
    {
        RecentProjects.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentProjects.Insert(0, path);
        if (RecentProjects.Count > MaxRecentProjects)
        {
            RecentProjects.RemoveRange(MaxRecentProjects, RecentProjects.Count - MaxRecentProjects);
        }
    }
}

/// <summary>Operational logging and crash reports. Separate from the simulation trace, which describes the run itself.</summary>
public static class AppLogging
{
    private const long MaxFileBytes = 20L * 1024 * 1024;
    private const int RetainedFiles = 14;

    /// <summary>Creates the rolling file logger.</summary>
    /// <param name="logDirectory">Where log files go.</param>
    /// <returns>The logger. Dispose it on exit to flush.</returns>
    public static Serilog.Core.Logger Create(string logDirectory)
    {
        Directory.CreateDirectory(logDirectory);
        return new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.WithProperty("Version", ProductInfo.Current.DisplayVersion)
            .WriteTo.File(
                Path.Combine(logDirectory, "virtualvision-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: RetainedFiles,
                fileSizeLimitBytes: MaxFileBytes,
                rollOnFileSizeLimit: true,
                restrictedToMinimumLevel: LogEventLevel.Information,
                formatProvider: CultureInfo.InvariantCulture,
                encoding: new UTF8Encoding(false),
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}",
                shared: true)
            .CreateLogger();
    }

    /// <summary>Writes a crash report. Never throws: it runs while the process is already failing.</summary>
    /// <param name="crashDirectory">Where reports go.</param>
    /// <param name="source">What caught the exception.</param>
    /// <param name="exception">The exception.</param>
    /// <returns>The report's path, or null if it could not be written.</returns>
    public static string? WriteCrashReport(string crashDirectory, string source, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        try
        {
            Directory.CreateDirectory(crashDirectory);
            var now = DateTime.Now;
            var path = Path.Combine(crashDirectory, $"crash-{now:yyyyMMdd-HHmmss-fff}.txt");
            var report = new StringBuilder()
                .AppendLine(CultureInfo.InvariantCulture, $"Time: {now:O}")
                .AppendLine(CultureInfo.InvariantCulture, $"Source: {source}")
                .AppendLine(CultureInfo.InvariantCulture, $"Version: {ProductInfo.Current.DisplayVersion}")
                .AppendLine(CultureInfo.InvariantCulture, $"Channel: {ProductInfo.Current.Channel}")
                .AppendLine(CultureInfo.InvariantCulture, $"OS: {Environment.OSVersion}")
                .AppendLine(CultureInfo.InvariantCulture, $"Runtime: {Environment.Version}")
                .AppendLine()
                .AppendLine(exception.ToString());
            File.WriteAllText(path, report.ToString());
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
