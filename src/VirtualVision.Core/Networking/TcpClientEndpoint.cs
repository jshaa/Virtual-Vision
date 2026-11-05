using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using VirtualVision.Core.Configuration;
using VirtualVision.Core.Logging;
using VirtualVision.Core.Messaging;
using VirtualVision.Core.Sessions;

namespace VirtualVision.Core.Networking
{
    /// <summary>
    /// Active side: connects out to host:port. Owns the fail-safe retry/backoff loop - on any
    /// disconnect (remote close, fail-fast, heartbeat exhaustion) it retries up to RetryOptions.MaxAttempts
    /// with a fixed delay between attempts, then locks ErrorLocked until a manual ResetAsync.
    ///
    /// .NET Framework's TcpClient.ConnectAsync(host, port) has no CancellationToken overload, so
    /// cancellation is wired manually: registering a callback that closes the client, which makes the
    /// pending connect throw and unblocks the wait.
    /// </summary>
    public sealed class TcpClientEndpoint : EquipmentEndpointBase
    {
        private readonly string _host;
        private readonly int _port;
        private readonly RetryOptions _retryOptions;

        private CancellationTokenSource _cts;
        private Task _runTask;
        private volatile bool _intentionalStop;

        public TcpClientEndpoint(
            string equipmentId,
            bool autoAppendCrLf,
            string host,
            int port,
            SessionManager sessionManager,
            IMessenger messenger,
            TimeProvider timeProvider,
            RetryOptions retryOptions)
            : base(equipmentId, autoAppendCrLf, sessionManager, messenger, timeProvider)
        {
            _host = host;
            _port = port;
            _retryOptions = retryOptions;
        }

        public override EquipmentEndpointMode Mode
        {
            get { return EquipmentEndpointMode.Client; }
        }

        public override Task ConnectAsync(CancellationToken ct)
        {
            _intentionalStop = false;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _runTask = RunAsync(_cts.Token);
            return Task.FromResult(0);
        }

        private async Task RunAsync(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested && !_intentionalStop)
                {
                    SetState(SessionState.Connecting, string.Format("{0}:{1} 연결 시도", _host, _port));
                    var attempt = await TryConnectWithRetryAsync(ct).ConfigureAwait(false);
                    if (!attempt.Connected)
                    {
                        SetState(SessionState.ErrorLocked, "재시도 소진 - 수동 Reset 필요");
                        return;
                    }

                    SetState(SessionState.Connected, "연결됨");
                    try
                    {
                        await attempt.ReceiveTask.ConfigureAwait(false);
                    }
                    catch
                    {
                        // already logged inside the session
                    }
                    finally
                    {
                        SessionManagerRef.Unregister(attempt.SessionId);
                    }

                    if (_intentionalStop || ct.IsCancellationRequested)
                    {
                        return;
                    }

                    SetState(SessionState.Disconnected, "연결 끊김 - 재연결 시도");
                }
            }
            catch (OperationCanceledException)
            {
                // expected on Disconnect/Reset cancelling the token mid-attempt
            }
        }

        private sealed class ConnectAttemptResult
        {
            public bool Connected;
            public Task ReceiveTask;
            public Guid SessionId;
        }

        private async Task<ConnectAttemptResult> TryConnectWithRetryAsync(CancellationToken ct)
        {
            for (var attempt = 1; attempt <= _retryOptions.MaxAttempts; attempt++)
            {
                var tcpClient = new TcpClient();
                using (ct.Register(() =>
                {
                    try { tcpClient.Close(); }
                    catch { /* already closed */ }
                }))
                {
                    try
                    {
                        await tcpClient.ConnectAsync(_host, _port).ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();

                        var session = CreateSession(tcpClient);
                        var receiveTask = session.RunReceiveLoopAsync(ct);
                        return new ConnectAttemptResult { Connected = true, ReceiveTask = receiveTask, SessionId = session.Id };
                    }
                    catch (Exception ex)
                    {
                        tcpClient.Close();
                        if (ct.IsCancellationRequested)
                        {
                            throw new OperationCanceledException(ct);
                        }

                        Messenger.Send(new CommLogEntryMessage(new LogEntry(TimeProviderRef.GetUtcNow(), EquipmentId, LogDirection.System,
                            string.Format("연결 시도 {0}/{1} 실패: {2}", attempt, _retryOptions.MaxAttempts, ex.Message))));

                        if (attempt < _retryOptions.MaxAttempts)
                        {
                            await Task.Delay(TimeSpan.FromMilliseconds(_retryOptions.DelayBetweenAttemptsMs), TimeProviderRef, ct).ConfigureAwait(false);
                        }
                    }
                }
            }

            return new ConnectAttemptResult { Connected = false, ReceiveTask = null };
        }

        public override async Task DisconnectAsync()
        {
            _intentionalStop = true;
            if (_cts != null)
            {
                _cts.Cancel();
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
            _intentionalStop = true;
            if (_cts != null)
            {
                _cts.Cancel();
            }

            foreach (var session in Sessions)
            {
                session.Close("Reset");
            }

            if (_runTask != null)
            {
                try
                {
                    await _runTask.ConfigureAwait(false);
                }
                catch
                {
                    // already logged / expected cancellation
                }
            }

            await ConnectAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }
}
