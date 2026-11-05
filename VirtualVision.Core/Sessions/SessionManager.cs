using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace VirtualVision.Core.Sessions
{
    /// <summary>
    /// Central thread-safe registry of every active session across every equipment endpoint.
    /// The single source WatchdogService scans - no per-session timers.
    /// </summary>
    public sealed class SessionManager
    {
        private readonly ConcurrentDictionary<Guid, ClientSession> _sessions = new ConcurrentDictionary<Guid, ClientSession>();

        public void Register(ClientSession session)
        {
            _sessions[session.Id] = session;
        }

        public void Unregister(Guid id)
        {
            ClientSession removed;
            _sessions.TryRemove(id, out removed);
        }

        public IReadOnlyCollection<ClientSession> AllSessions
        {
            get { return _sessions.Values.ToArray(); }
        }

        public IEnumerable<ClientSession> SessionsFor(string equipmentId)
        {
            return _sessions.Values.Where(s => s.EquipmentId == equipmentId);
        }

        /// <summary>
        /// The session that drives the hardcoded sequence / fault-injection commands for a Server-mode
        /// equipment with multiple simultaneous clients: the oldest still-connected session.
        /// </summary>
        public ClientSession GetPrimarySession(string equipmentId)
        {
            return SessionsFor(equipmentId)
                .Where(s => s.State == SessionState.Connected)
                .OrderBy(s => s.CreatedUtc)
                .FirstOrDefault();
        }
    }
}
