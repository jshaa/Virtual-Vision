using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using VirtualVision.Core.Configuration;
using VirtualVision.Core.Messaging;
using VirtualVision.Core.Sessions;

namespace VirtualVision.Core.Heartbeat
{
    /// <summary>
    /// Independent PING/PONG liveness loop, separate from both the main watchdog and the sequence
    /// state machine. A TCP socket can stay ESTABLISHED while the remote application is hung, so
    /// N consecutive missed PONGs (default 3) feeds into the SAME fail-fast/retry/ErrorLocked pipeline
    /// as a watchdog timeout, via ClientSession.Close - one shared recovery path, not two.
    /// </summary>
    public sealed class HeartbeatService
    {
        private readonly HeartbeatOptions _options;
        private readonly SessionManager _sessionManager;
        private readonly IMessenger _messenger;
        private readonly TimeProvider _timeProvider;
        private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastPongUtc = new ConcurrentDictionary<Guid, DateTimeOffset>();

        public HeartbeatService(HeartbeatOptions options, SessionManager sessionManager, IMessenger messenger, TimeProvider timeProvider)
        {
            _options = options;
            _sessionManager = sessionManager;
            _messenger = messenger;
            _timeProvider = timeProvider;
        }

        public void Start(IEnumerable<string> heartbeatEquipmentIds, CancellationToken ct)
        {
            _messenger.Register<HeartbeatService, InboundMessageReceivedMessage>(this, (recipient, message) =>
            {
                if (message.RawLine == recipient._options.PongPayload)
                {
                    recipient._lastPongUtc[message.SessionId] = recipient._timeProvider.GetUtcNow();
                }
            });

            foreach (var equipmentId in heartbeatEquipmentIds)
            {
#pragma warning disable 4014
                RunForEquipmentAsync(equipmentId, ct);
#pragma warning restore 4014
            }
        }

        private async Task RunForEquipmentAsync(string equipmentId, CancellationToken ct)
        {
            var misses = 0;
            DateTimeOffset? lastSentAt = null;

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(_options.IntervalMs), _timeProvider, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                var session = _sessionManager.GetPrimarySession(equipmentId);
                if (session == null || session.State != Sessions.SessionState.Connected)
                {
                    misses = 0;
                    lastSentAt = null;
                    continue;
                }

                if (lastSentAt.HasValue)
                {
                    DateTimeOffset lastPong;
                    _lastPongUtc.TryGetValue(session.Id, out lastPong);

                    if (lastPong >= lastSentAt.Value)
                    {
                        misses = 0;
                    }
                    else
                    {
                        misses++;
                        if (misses >= _options.MissThreshold)
                        {
                            session.Close(string.Format("하트비트 {0}회 연속 미수신", _options.MissThreshold));
                            misses = 0;
                            lastSentAt = null;
                            continue;
                        }
                    }
                }

                lastSentAt = _timeProvider.GetUtcNow();
                try
                {
                    await session.SendAsync(_options.PingPayload).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // The session died between the state check and the write. Close it and keep the loop alive.
                    session.Close("PING 전송 실패: " + ex.Message);
                    misses = 0;
                    lastSentAt = null;
                }
            }
        }
    }
}
