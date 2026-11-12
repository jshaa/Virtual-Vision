using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Infrastructure.Mx;

/// <summary>
/// Connects MX Component programs to the virtual PLC for the length of one run, so that nobody has to run
/// <c>vv mx install</c> and remember <c>vv mx uninstall</c>. It is the same per-user TreatAs registration (no administrator
/// rights), made when a run with a virtual MELSEC PLC starts and removed when it ends; mxshim.ini as it was before is put
/// back. A marker file records the run that made the registration, so one left by a run that crashed is removed the next
/// time VirtualVision starts. A registration made by hand with <c>vv mx install</c> is left as it is.
/// </summary>
public sealed class MxAutoConnect : IDisposable
{
    /// <summary>The marker written while a run holds the registration.</summary>
    public const string MarkerName = "auto-connect.json";

    private readonly MxShimInstaller? _installer;
    private readonly string _target;
    private bool _owned;

    private MxAutoConnect(MxShimInstaller? installer, string target, bool owned, bool connected, string message)
    {
        _installer = installer;
        _target = target;
        _owned = owned;
        Connected = connected;
        Message = message;
    }

    /// <summary>True when MX Component calls reach the virtual PLC during this run.</summary>
    public bool Connected { get; }

    /// <summary>True when this run made the registration and removes it when it ends.</summary>
    public bool Owned => _owned;

    /// <summary>What happened, for the user, or empty when there is nothing to say.</summary>
    public string Message { get; }

    /// <summary>Connects MX Component programs to the run's virtual PLC, unless something else already decided where they go.</summary>
    /// <param name="endpoints">host:port of each MC protocol face the run serves. Nothing is done without one.</param>
    /// <param name="source">The built replacement (x86 and x64 folders), or null when it is not available.</param>
    /// <param name="target">Where the DLLs and mxshim.ini go (<see cref="MxShimFiles.TargetFolder"/>).</param>
    /// <param name="registry">The per-user class registry.</param>
    /// <returns>The connection; dispose it when the run ends.</returns>
    public static MxAutoConnect Begin(IReadOnlyList<string> endpoints, string? source, string target, IClassRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        if (endpoints.Count == 0)
        {
            return new MxAutoConnect(null, target, owned: false, connected: false, string.Empty);
        }

        var installer = new MxShimInstaller(registry);
        var status = installer.Status();
        var settingsPath = Path.Combine(target, "mxshim.ini");
        if (status.Any(s => s.Redirected))
        {
            return new MxAutoConnect(null, target, owned: false, connected: true,
                Loc.F("MX Component 호출은 이미 가상 PLC로 연결되어 있어 그대로 둡니다. 연결 설정: {0}", settingsPath));
        }

        if (status.Any(s => s.OtherRedirect is not null))
        {
            return new MxAutoConnect(null, target, owned: false, connected: false,
                Loc.T("다른 프로그램이 MX Component 클래스의 연결을 바꿔 두어 자동으로 연결하지 않았습니다. vv mx status로 확인하세요."));
        }

        if (source is null)
        {
            return new MxAutoConnect(null, target, owned: false, connected: false,
                Loc.T("MX 대체 DLL을 찾을 수 없어 MX Component 프로그램은 자동으로 연결하지 않았습니다."));
        }

        Directory.CreateDirectory(target);
        if (MxShimFiles.Deploy(source, target) is { } busy)
        {
            return new MxAutoConnect(null, target, owned: false, connected: false,
                Loc.F("{0}을(를) 사용 중인 프로그램이 있어 MX Component를 자동으로 연결하지 못했습니다. MX Component를 쓰는 프로그램을 종료한 뒤 다시 실행하세요.", busy));
        }

        // The marker goes first: a crash anywhere after this point is undone on the next start.
        var previous = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
        WriteMarker(target, previous);
        var served = endpoints.Select(Local).ToList();
        MxShimInstaller.WriteSettings(settingsPath, served[0], StationsServed(previous, served));
        var problems = installer.Install(MxShimFiles.DllIn(target, "x86"), MxShimFiles.DllIn(target, "x64"));
        if (problems.Count > 0)
        {
            Restore(target, installer);
            return new MxAutoConnect(null, target, owned: false, connected: false, string.Join(Environment.NewLine, problems));
        }

        return new MxAutoConnect(installer, target, owned: true, connected: true,
            Loc.F("이번 실행 동안 MX Component 호출을 가상 PLC {0}(으)로 연결했습니다. 실행이 끝나면 해제합니다.", served[0]));
    }

    /// <summary>Removes a registration left by a run that ended without removing it (a crash, a killed process).</summary>
    /// <param name="target">The folder of the DLLs and the marker.</param>
    /// <param name="registry">The per-user class registry.</param>
    /// <param name="isRunning">Whether the process recorded in the marker still runs. Defaults to asking Windows.</param>
    /// <returns>A message when something was removed, otherwise null.</returns>
    public static string? Recover(string target, IClassRegistry registry, Func<int, DateTime, bool>? isRunning = null)
    {
        var marker = ReadMarker(target);
        if (marker is null || (isRunning ?? IsRunning)(marker.ProcessId, marker.ProcessStarted))
        {
            return null;
        }

        Restore(target, new MxShimInstaller(registry));
        return Loc.T("지난 실행이 정상적으로 끝나지 않아 남아 있던 MX Component 자동 연결을 해제했습니다.");
    }

    /// <summary>True while a run holds the registration, or a run that crashed left it.</summary>
    /// <param name="target">The folder of the DLLs and the marker.</param>
    /// <returns>True when the marker exists.</returns>
    public static bool IsHeldByRun(string target) => File.Exists(Path.Combine(target, MarkerName));

    /// <summary>True when the run that made the registration has ended without removing it.</summary>
    /// <param name="target">The folder of the DLLs and the marker.</param>
    /// <returns>True when a marker exists and its process no longer runs.</returns>
    public static bool IsLeftBehind(string target) => ReadMarker(target) is { } marker && !IsRunning(marker.ProcessId, marker.ProcessStarted);

    /// <summary>Removes the registration this run made and puts mxshim.ini back as it was.</summary>
    public void Dispose()
    {
        if (_owned && _installer is not null)
        {
            _owned = false;
            Restore(_target, _installer);
        }
    }

    private static void Restore(string target, MxShimInstaller installer)
    {
        installer.Uninstall();
        MxShimFiles.Remove(target);
        var settingsPath = Path.Combine(target, "mxshim.ini");
        var marker = ReadMarker(target);
        if (marker is { SettingsSaved: true })
        {
            if (marker.PreviousSettings is { } previous)
            {
                File.WriteAllBytes(settingsPath, Convert.FromBase64String(previous));
            }
            else
            {
                File.Delete(settingsPath);
            }
        }

        File.Delete(Path.Combine(target, MarkerName));
    }

    /// <summary>A face listening on every address is reached through the loopback address.</summary>
    private static string Local(string endpoint)
    {
        var colon = endpoint.LastIndexOf(':');
        var host = colon > 0 ? endpoint[..colon] : string.Empty;
        return host is "" or "0.0.0.0" or "*" or "+" or "[::]" or "::"
            ? "127.0.0.1" + endpoint[colon..]
            : endpoint;
    }

    /// <summary>Station routes set up by hand are kept when the run serves their port.</summary>
    private static Dictionary<int, string> StationsServed(byte[]? previous, IReadOnlyList<string> served)
    {
        var stations = new Dictionary<int, string>();
        if (previous is null)
        {
            return stations;
        }

        var ports = served.Select(e => e[(e.LastIndexOf(':') + 1)..]).ToHashSet(StringComparer.Ordinal);
        var inStations = false;
        foreach (var raw in System.Text.Encoding.ASCII.GetString(previous).Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                inStations = line.Equals("[station]", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            var equals = line.IndexOf('=', StringComparison.Ordinal);
            if (inStations && equals > 0 && int.TryParse(line[..equals].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var station))
            {
                var route = line[(equals + 1)..].Trim();
                if (ports.Contains(route[(route.LastIndexOf(':') + 1)..]))
                {
                    stations[station] = route;
                }
            }
        }

        return stations;
    }

    // SettingsSaved is false for a marker that could not be read: mxshim.ini is then left as it is.
    private sealed record Marker(int ProcessId, DateTime ProcessStarted, bool SettingsSaved, string? PreviousSettings);

    private static void WriteMarker(string target, byte[]? previous)
    {
        using var self = Process.GetCurrentProcess();
        var marker = new Marker(self.Id, self.StartTime.ToUniversalTime(), true, previous is null ? null : Convert.ToBase64String(previous));
        File.WriteAllText(Path.Combine(target, MarkerName), JsonSerializer.Serialize(marker));
    }

    private static Marker? ReadMarker(string target)
    {
        var path = Path.Combine(target, MarkerName);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Marker>(File.ReadAllText(path)) : null;
        }
        catch (JsonException)
        {
            // An unreadable marker still means a run held the registration; treat it as left behind.
            return new Marker(0, DateTime.MinValue, false, null);
        }
    }

    private static bool IsRunning(int processId, DateTime started)
    {
        try
        {
            using var process = Process.GetProcessById(processId);

            // A new process may have been given the same number.
            return !process.HasExited && Math.Abs((process.StartTime.ToUniversalTime() - started).TotalSeconds) < 2;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
