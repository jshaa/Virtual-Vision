using System;
using VirtualVision.Core.Logging;
using VirtualVision.Core.Sequence;
using VirtualVision.Core.Sessions;

namespace VirtualVision.Core.Messaging
{
    /// <summary>
    /// The semantic inbound-data channel that SequenceStateMachine and HeartbeatService react to.
    /// Never published for a line dropped by an armed "ignore next inbound" fault injection -
    /// that line still gets a CommLogEntryMessage (tagged Ignored) but not this one.
    /// </summary>
    public sealed class InboundMessageReceivedMessage
    {
        public string EquipmentId { get; private set; }
        public Guid SessionId { get; private set; }
        public string RawLine { get; private set; }
        public DateTimeOffset ReceivedAtUtc { get; private set; }

        public InboundMessageReceivedMessage(string equipmentId, Guid sessionId, string rawLine, DateTimeOffset receivedAtUtc)
        {
            EquipmentId = equipmentId;
            SessionId = sessionId;
            RawLine = rawLine;
            ReceivedAtUtc = receivedAtUtc;
        }
    }

    /// <summary>Display-only. Published for every Tx/Rx/Ignored/System line; feeds per-tab logs and the global log.</summary>
    public sealed class CommLogEntryMessage
    {
        public LogEntry Entry { get; private set; }

        public CommLogEntryMessage(LogEntry entry)
        {
            Entry = entry;
        }
    }

    /// <summary>Drives tab connection-status UI and the dashboard alarm lamp (NewState == ErrorLocked lights it red).</summary>
    public sealed class SessionStateChangedMessage
    {
        public string EquipmentId { get; private set; }
        public Guid SessionId { get; private set; }
        public SessionState NewState { get; private set; }
        public string Reason { get; private set; }

        public SessionStateChangedMessage(string equipmentId, Guid sessionId, SessionState newState, string reason)
        {
            EquipmentId = equipmentId;
            SessionId = sessionId;
            NewState = newState;
            Reason = reason;
        }
    }

    /// <summary>Drives the sequence dashboard's step lamps.</summary>
    public sealed class SequenceStepStatusChangedMessage
    {
        public SequenceStepId StepId { get; private set; }
        public StepStatus Status { get; private set; }

        public SequenceStepStatusChangedMessage(SequenceStepId stepId, StepStatus status)
        {
            StepId = stepId;
            Status = status;
        }
    }

    /// <summary>Published when a dashboard alarm lamp is clicked; MainViewModel switches the selected tab to match.</summary>
    public sealed class FocusEquipmentTabRequestMessage
    {
        public string EquipmentId { get; private set; }

        public FocusEquipmentTabRequestMessage(string equipmentId)
        {
            EquipmentId = equipmentId;
        }
    }
}
