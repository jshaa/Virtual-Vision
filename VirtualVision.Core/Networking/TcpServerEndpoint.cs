using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using VirtualVision.Core.Compatibility;
using VirtualVision.Core.Configuration;
using VirtualVision.Core.Sessions;

namespace VirtualVision.Core.Networking
{
    /// <summary>
    /// Passive side: TcpListener.AcceptTcpClientAsync loop. Every accepted socket becomes an
    /// independently tracked ClientSession, which is what gives 1:N naturally. No retry logic here -
    /// a server just keeps accepting after a client disconnects.
    ///
    /// .NET Framework's AcceptTcpClientAsync() has no CancellationToken overload (that was added in
    /// later .NET versions), so cancellation is wired manually: registering a callback that stops the
    /// listener, which makes the pending accept throw and unblocks the loop.
    /// </summary>
    public sealed class TcpServerEndpoint : EquipmentEndpointBase
    {
        private readonly int _port;
        private TcpListener _listener;
        private CancellationTokenSource _cts;

        public TcpServerEndpoint(string equipmentId, bool autoAppendCrLf, int port, SessionManager sessionManager, IMessenger messenger, TimeProvider timeProvider)
            : base(equipmentId, autoAppendCrLf, sessionManager, messenger, timeProvider)
        {
            _port = port;
        }

        public override EquipmentEndpointMode Mode
        {
            get { return EquipmentEndpointMode.Server; }
        }

        public override Task ConnectAsync(CancellationToken ct)
        {
            _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _listener = new TcpListener(IPAddress.Any, _port);
            _listener.Start();
            SetState(SessionState.Connected, string.Format("{0}번 포트 리스닝 시작", _port));

#pragma warning disable 4014
            AcceptLoopAsync(_cts.Token);
#pragma warning restore 4014
            return Task.FromResult(0);
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            using (ct.Register(() =>
            {
                try { _listener.Stop(); }
                catch { /* already stopped */ }
            }))
            {
                while (!ct.IsCancellationRequested)
                {
                    TcpClient tcpClient;
                    try
                    {
                        tcpClient = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        break; // listener stopped/disposed or cancelled
                    }

                    var session = CreateSession(tcpClient);
                    var receiveTask = session.RunReceiveLoopAsync(ct);
#pragma warning disable 4014
                    HandleSessionEndAsync(session, receiveTask);
#pragma warning restore 4014
                }
            }
        }

        private async Task HandleSessionEndAsync(ClientSession session, Task receiveTask)
        {
            try
            {
                await receiveTask.ConfigureAwait(false);
            }
            catch
            {
                // already logged inside the session
            }

            SessionManagerRef.Unregister(session.Id);
        }

        public override async Task DisconnectAsync()
        {
            if (_cts != null)
            {
                _cts.Cancel();
            }

            if (_listener != null)
            {
                try { _listener.Stop(); }
                catch { /* already stopped */ }
            }

            foreach (var session in Sessions)
            {
                session.Close("사용자 Disconnect");
            }

            SetState(SessionState.Disconnected, "사용자 Disconnect");
            await Task.FromResult(0);
        }

        public override async Task ResetAsync()
        {
            await DisconnectAsync().ConfigureAwait(false);
            await ConnectAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }
}
