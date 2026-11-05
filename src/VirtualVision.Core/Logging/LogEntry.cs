using System;

namespace VirtualVision.Core.Logging
{
    public enum LogDirection
    {
        Tx,
        Rx,
        Ignored,
        System
    }

    public sealed class LogEntry
    {
        public DateTimeOffset TimestampUtc { get; private set; }
        public string EquipmentId { get; private set; }
        public LogDirection Direction { get; private set; }
        public string Text { get; private set; }

        public LogEntry(DateTimeOffset timestampUtc, string equipmentId, LogDirection direction, string text)
        {
            TimestampUtc = timestampUtc;
            EquipmentId = equipmentId;
            Direction = direction;
            Text = text;
        }

        public string ToDisplayString()
        {
            string tag;
            switch (Direction)
            {
                case LogDirection.Tx:
                    tag = "TX";
                    break;
                case LogDirection.Rx:
                    tag = "RX";
                    break;
                case LogDirection.Ignored:
                    tag = "RX(무시됨)";
                    break;
                case LogDirection.System:
                    tag = "SYS";
                    break;
                default:
                    tag = "?";
                    break;
            }

            return string.Format("[{0:HH:mm:ss.fff}] [{1}] {2}> {3}", TimestampUtc.LocalDateTime, EquipmentId, tag, Text);
        }
    }
}
