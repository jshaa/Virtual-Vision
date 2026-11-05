using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using VirtualVision.Core.Compatibility;
using VirtualVision.Core.Framing;
using VirtualVision.Core.Logging;
using VirtualVision.Core.Messaging;

namespace VirtualVision.Core.Sessions
{
    /// <summary>
    /// Wraps one TcpClient connection. Owns Tx/Rx, CRLF-on-send, and both fault-injection primitives:
    /// ForceSendNgAsync (immediate, no arming) and ArmIgnoreNextInbound (one-shot, consumed on next received line).
    /// </summary>
    public sealed class ClientSession
    {
        private readonly TcpClient _tcpClient;
        private readonly IMessenger _messenger;
        private readonly TimeProvider _timeProvider;
        private readonly IMessageFramer _framer = new LineFramer();
        private readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);
        private int _ignoreNextInbound;
        private int _closed;

        public Guid Id { get; private set; }
        public string EquipmentId { get; private set; }
        public IPEndPoint RemoteEndPoint { get; private set; }
        public bool AutoAppendCrLf { get; set; }
        public SessionState State { get; private set; }
        public DateTimeOffset CreatedUtc { get; private set; }
        public DateTimeOffset LastActivityUtc { get; private set; }

        public ClientSession(TcpClient tcpClient, string equipmentId, IMessenger messenger, bool autoAppendCrLf, TimeProvider timeProvider)
        {
            _tcpClient = tcpClient;
            _messenger = messenger;
            _timeProvider = timeProvider;
            Id = Guid.NewGuid();
            EquipmentId = equipmentId;
            AutoAppendCrLf = autoAppendCrLf;
            RemoteEndPoint = tcpClient.Client.RemoteEndPoint as IPEndPoint;
            State = SessionState.Connected;
            CreatedUtc = timeProvider.GetUtcNow();
            LastActivityUtc = CreatedUtc;
        }

        public void ArmIgnoreNextInbound()
        {
            Interlocked.Exchange(ref _ignoreNextInbound, 1);
        }

        /// <summary>Fires immediately through the normal send path - no arming, logged like any other Tx line.</summary>
        public Task ForceSendNgAsync(string ngPayload)
        {
            return SendAsync(ngPayload);
        }

        public async Task SendAsync(string payload)
        {
            var text = AutoAppendCrLf ? payload + "\r\n" : payload;
            var bytes = Encoding.UTF8.GetBytes(text);

            await _sendLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var stream = _tcpClient.GetStream();
                await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }

            LastActivityUtc = _timeProvider.GetUtcNow();
            Publish(new LogEntry(LastActivityUtc, EquipmentId, LogDirection.Tx, payload));
        }

        public async Task RunReceiveLoopAsync(CancellationToken ct)
        {
            var buffer = new byte[4096];
            try
            {
                var stream = _tcpClient.GetStream();
                while (!ct.IsCancellationRequested)
                {
                    var read = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break; // graceful remote close
                    }

                    LastActivityUtc = _timeProvider.GetUtcNow();
                    foreach (var line in _framer.Feed(buffer, read))
                    {
                        HandleLine(line);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                Close("수신 루프 종료");
            }
        }

        private void HandleLine(string line)
        {
            LastActivityUtc = _timeProvider.GetUtcNow();
            var wasIgnored = Interlocked.Exchange(ref _ignoreNextInbound, 0) == 1;

            Publish(new LogEntry(LastActivityUtc, EquipmentId, wasIgnored ? LogDirection.Ignored : LogDirection.Rx, line));

            if (!wasIgnored)
            {
                _messenger.Send(new InboundMessageReceivedMessage(EquipmentId, Id, line, LastActivityUtc));
            }
        }

        public void Close(string reason)
        {
            if (Interlocked.Exchange(ref _closed, 1) == 1)
            {
                return; // idempotent - fail-fast (external) and a natural loop exit can both call this
            }

            State = SessionState.Disconnected;
            try
            {
                _tcpClient.Close();
            }
            catch
            {
                // best-effort close
            }

            _messenger.Send(new SessionStateChangedMessage(EquipmentId, Id, SessionState.Disconnected, reason));
        }

        private void Publish(LogEntry entry)
        {
            _messenger.Send(new CommLogEntryMessage(entry));
        }
    }
}
