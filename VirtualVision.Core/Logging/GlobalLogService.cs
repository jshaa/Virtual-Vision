using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using CommunityToolkit.Mvvm.Messaging;
using VirtualVision.Core.Messaging;

namespace VirtualVision.Core.Logging
{
    /// <summary>
    /// Single source of truth for the integrated global log: every CommLogEntryMessage published
    /// anywhere (any equipment, any direction) lands here. Bounded ring buffer - no unbounded growth,
    /// no continuous disk writes; Snapshot() is what the UI's manual "Save Log" dumps to a .txt file.
    /// </summary>
    public sealed class GlobalLogService
    {
        private const int DefaultCapacity = 5000;

        private readonly ConcurrentQueue<LogEntry> _buffer = new ConcurrentQueue<LogEntry>();
        private readonly int _capacity;
        private int _count;

        public GlobalLogService(IMessenger messenger)
            : this(messenger, DefaultCapacity)
        {
        }

        public GlobalLogService(IMessenger messenger, int capacity)
        {
            _capacity = capacity;
            messenger.Register<GlobalLogService, CommLogEntryMessage>(this, (recipient, message) => recipient.Append(message.Entry));
        }

        private void Append(LogEntry entry)
        {
            _buffer.Enqueue(entry);
            LogEntry discarded;
            if (Interlocked.Increment(ref _count) > _capacity && _buffer.TryDequeue(out discarded))
            {
                Interlocked.Decrement(ref _count);
            }
        }

        public IReadOnlyList<LogEntry> Snapshot()
        {
            return _buffer.ToArray();
        }
    }
}
