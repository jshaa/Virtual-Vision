using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using VirtualVision.Core.Configuration;
using VirtualVision.Core.Logging;
using VirtualVision.Core.Messaging;
using VirtualVision.Core.Sessions;

namespace VirtualVision.Core.Sequence
{
    /// <summary>
    /// Mutable state shared across the sequence's State Pattern classes. States only ever address
    /// equipment by id (via SendToPrimaryAsync) - never touch a ClientSession directly - so this stays
    /// swappable toward a future JSON-driven scenario without a redesign.
    /// </summary>
    public sealed class SequenceContext
    {
        private readonly Dictionary<SequenceStepId, StepStatus> _stepStatuses;

        public IMessenger Messenger { get; private set; }
        public SessionManager SessionManager { get; private set; }
        public SequenceOptions Options { get; private set; }
        public SimulationOptions Simulation { get; private set; }
        public TimeProvider TimeProvider { get; private set; }

        public DateTimeOffset CycleStartedUtc { get; set; }

        /// <summary>Cancelled when the running cycle is aborted, so a pending delay cannot outlive it.</summary>
        public System.Threading.CancellationToken CycleToken { get; set; }

        public SequenceContext(IMessenger messenger, SessionManager sessionManager, SequenceOptions options, SimulationOptions simulation, TimeProvider timeProvider)
        {
            Messenger = messenger;
            SessionManager = sessionManager;
            Options = options;
            Simulation = simulation;
            TimeProvider = timeProvider;

            _stepStatuses = new Dictionary<SequenceStepId, StepStatus>();
            foreach (SequenceStepId step in Enum.GetValues(typeof(SequenceStepId)))
            {
                _stepStatuses[step] = StepStatus.Pending;
            }
        }

        public IReadOnlyDictionary<SequenceStepId, StepStatus> StepStatuses
        {
            get { return _stepStatuses; }
        }

        public void SetStepStatus(SequenceStepId step, StepStatus status)
        {
            _stepStatuses[step] = status;
            Messenger.Send(new SequenceStepStatusChangedMessage(step, status));
        }

        public async Task SendToPrimaryAsync(string payload)
        {
            var session = SessionManager.GetPrimarySession(Options.PrimaryEquipmentId);
            if (session != null)
            {
                await session.SendAsync(payload).ConfigureAwait(false);
            }
            else
            {
                Messenger.Send(new CommLogEntryMessage(new LogEntry(TimeProvider.GetUtcNow(), "SYSTEM", LogDirection.System,
                    string.Format("{0} 세션 없음 - 전송 실패: {1}", Options.PrimaryEquipmentId, payload))));
            }
        }
    }
}
