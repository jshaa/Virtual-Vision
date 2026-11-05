using System;
using System.Threading.Tasks;

namespace VirtualVision.Core.Watchdog
{
    /// <summary>
    /// What WatchdogService needs from a running sequence. SequenceStateMachine implements this;
    /// the watchdog depends only on the interface so a future multi-scenario mode could watch a list of these.
    /// </summary>
    public interface ISequenceWatchdogTarget
    {
        /// <summary>False while idle waiting for a new cycle to start (PickingReadyState) - the watchdog skips inactive targets.</summary>
        bool IsActive { get; }

        DateTimeOffset CycleStartedUtc { get; }
        DateTimeOffset CurrentStepStartedUtc { get; }

        Task FailFastAsync(string reason);
    }
}
