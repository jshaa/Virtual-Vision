using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VirtualVision.Core.Configuration;
using VirtualVision.Core.Sessions;

namespace VirtualVision.Core.Networking
{
    /// <summary>
    /// One configured equipment's communication endpoint, in either Server (1:N accept) or Client
    /// (single outbound, auto-retry) mode. Toggling mode means: stop the current endpoint, then have
    /// EquipmentEndpointFactory build the other kind fresh.
    /// </summary>
    public interface IEquipmentEndpoint
    {
        string EquipmentId { get; }
        EquipmentEndpointMode Mode { get; }
        bool AutoAppendCrLf { get; set; }
        SessionState State { get; }
        IReadOnlyCollection<ClientSession> Sessions { get; }

        Task ConnectAsync(CancellationToken ct);
        Task DisconnectAsync();

        /// <summary>Fail-safe manual recovery: tears down and constructs a brand-new TcpClient/TcpListener.</summary>
        Task ResetAsync();

        /// <summary>Broadcasts to every currently-connected session for this equipment (manual send / macro buttons).</summary>
        Task SendToAllAsync(string payload);
    }
}
