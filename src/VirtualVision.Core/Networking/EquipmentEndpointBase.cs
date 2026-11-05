using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using VirtualVision.Core.Configuration;
using VirtualVision.Core.Messaging;
using VirtualVision.Core.Sessions;

namespace VirtualVision.Core.Networking
{
    /// <summary>Shared plumbing for both endpoint kinds: session bookkeeping (via the shared SessionManager), state, broadcast send.</summary>
    public abstract class EquipmentEndpointBase : IEquipmentEndpoint
    {
        private bool _autoAppendCrLf;

        protected readonly SessionManager SessionManagerRef;
        protected readonly IMessenger Messenger;
        protected readonly TimeProvider TimeProviderRef;

        public string EquipmentId { get; private set; }
        public abstract EquipmentEndpointMode Mode { get; }
        public bool AutoAppendCrLf
        {
            get { return _autoAppendCrLf; }
            set
            {
                _autoAppendCrLf = value;
                foreach (var session in Sessions)
                {
                    session.AutoAppendCrLf = value;
                }
            }
        }

        public SessionState State { get; protected set; }

        protected EquipmentEndpointBase(string equipmentId, bool autoAppendCrLf, SessionManager sessionManager, IMessenger messenger, TimeProvider timeProvider)
        {
            EquipmentId = equipmentId;
            SessionManagerRef = sessionManager;
            _autoAppendCrLf = autoAppendCrLf;
            Messenger = messenger;
            TimeProviderRef = timeProvider;
            State = SessionState.Disconnected;
        }

        public IReadOnlyCollection<ClientSession> Sessions
        {
            get { return SessionManagerRef.SessionsFor(EquipmentId).ToArray(); }
        }

        public abstract Task ConnectAsync(CancellationToken ct);
        public abstract Task DisconnectAsync();
        public abstract Task ResetAsync();

        public async Task SendToAllAsync(string payload)
        {
            var targets = Sessions.Where(s => s.State == SessionState.Connected).ToArray();
            await Task.WhenAll(targets.Select(s => s.SendAsync(payload))).ConfigureAwait(false);
        }

        protected void SetState(SessionState state, string reason)
        {
            State = state;
            Messenger.Send(new SessionStateChangedMessage(EquipmentId, System.Guid.Empty, state, reason));
        }

        protected ClientSession CreateSession(TcpClient tcpClient)
        {
            var session = new ClientSession(tcpClient, EquipmentId, Messenger, AutoAppendCrLf, TimeProviderRef);
            SessionManagerRef.Register(session);
            return session;
        }
    }
}
