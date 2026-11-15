using VirtualVision.Infrastructure.Localization;
using VirtualVision.Infrastructure.Mx;

namespace VirtualVision.Application.Running;

/// <summary>
/// Connects MX Component programs to a run's virtual MELSEC PLC for as long as the run lasts (per user, no administrator
/// rights), so that nobody has to run vv mx install. See <see cref="MxAutoConnect"/>.
/// </summary>
public static class MxConnection
{
    /// <summary>host:port of each MC protocol face the run serves.</summary>
    /// <param name="session">The run.</param>
    /// <returns>The endpoints, empty when the project has no virtual MELSEC PLC.</returns>
    public static IReadOnlyList<string> Endpoints(SimulationSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return session.Project.Devices
            .SelectMany(d => session.Host.FacesOf(d.Id))
            .Where(f => f.Protocol == "mc-protocol" && f.Endpoint.Length > 0)
            .Select(f => f.Endpoint)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Connects for the run; dispose the result when the run ends. Off Windows, or without a virtual MELSEC PLC, nothing happens.</summary>
    /// <param name="session">The run, with its faces started.</param>
    /// <returns>The connection, or null when there is nothing to connect.</returns>
    public static MxAutoConnect? Begin(SimulationSession session)
    {
        var endpoints = Endpoints(session);
        if (endpoints.Count == 0 || !OperatingSystem.IsWindows())
        {
            return null;
        }

        return MxAutoConnect.Begin(endpoints, MxShimFiles.FindSource(), MxShimFiles.TargetFolder(allUsers: false), new WindowsClassRegistry(allUsers: false));
    }

    /// <summary>What hosts add to the reason when MX Component programs are not routed to the run.</summary>
    public static string NotRoutedWarning => Loc.T("이번 실행에서는 MX Component를 쓰는 프로그램을 시나리오로 시작하지 않습니다. 직접 실행한 프로그램은 실제 PLC에 접속할 수 있으니 주의하세요.");

    /// <summary>
    /// Records on the run why MX Component programs started now would not reach its virtual MELSEC PLC, so that a launch
    /// step refuses to start one (<see cref="SimulationSession.MxNotRouted"/>). Nothing is recorded when the run serves no
    /// MC protocol face, or when <c>vv mx install</c> already routes MX Component to the replacement.
    /// </summary>
    /// <param name="session">The run.</param>
    /// <param name="reason">Why the run did not connect MX Component, for the user.</param>
    /// <returns>True when it was recorded, so the host should warn.</returns>
    public static bool NoteNotRouted(SimulationSession session, string reason)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (Endpoints(session).Count == 0 || RoutedByHand())
        {
            return false;
        }

        session.MxNotRouted = reason;
        return true;
    }

    private static bool RoutedByHand()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        foreach (var allUsers in new[] { false, true })
        {
            if (new MxShimInstaller(new WindowsClassRegistry(allUsers)).Status().Any(s => s.Redirected))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Removes a connection left by a run that ended without removing it.</summary>
    /// <returns>A message when one was removed, otherwise null.</returns>
    public static string? RecoverLeftover() =>
        OperatingSystem.IsWindows() ? MxAutoConnect.Recover(MxShimFiles.TargetFolder(allUsers: false), new WindowsClassRegistry(allUsers: false)) : null;
}
