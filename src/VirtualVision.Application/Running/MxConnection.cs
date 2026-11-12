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

    /// <summary>Removes a connection left by a run that ended without removing it.</summary>
    /// <returns>A message when one was removed, otherwise null.</returns>
    public static string? RecoverLeftover() =>
        OperatingSystem.IsWindows() ? MxAutoConnect.Recover(MxShimFiles.TargetFolder(allUsers: false), new WindowsClassRegistry(allUsers: false)) : null;
}
