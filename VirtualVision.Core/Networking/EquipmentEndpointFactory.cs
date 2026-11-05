using System;
using CommunityToolkit.Mvvm.Messaging;
using VirtualVision.Core.Compatibility;
using VirtualVision.Core.Configuration;
using VirtualVision.Core.Sessions;

namespace VirtualVision.Core.Networking
{
    /// <summary>Builds the concrete endpoint for a mode. Used both for initial tab creation and for a mode-toggle rebuild.</summary>
    public sealed class EquipmentEndpointFactory
    {
        private readonly SessionManager _sessionManager;
        private readonly IMessenger _messenger;
        private readonly TimeProvider _timeProvider;
        private readonly RetryOptions _retryOptions;

        public EquipmentEndpointFactory(SessionManager sessionManager, IMessenger messenger, TimeProvider timeProvider, RetryOptions retryOptions)
        {
            _sessionManager = sessionManager;
            _messenger = messenger;
            _timeProvider = timeProvider;
            _retryOptions = retryOptions;
        }

        public IEquipmentEndpoint Create(EquipmentConfig config, EquipmentEndpointMode mode)
        {
            switch (mode)
            {
                case EquipmentEndpointMode.Server:
                    return new TcpServerEndpoint(config.Id, config.AutoAppendCrLf, config.Port, _sessionManager, _messenger, _timeProvider);
                case EquipmentEndpointMode.Client:
                    return new TcpClientEndpoint(config.Id, config.AutoAppendCrLf, config.Host, config.Port, _sessionManager, _messenger, _timeProvider, _retryOptions);
                default:
                    throw new ArgumentOutOfRangeException("mode", mode, null);
            }
        }
    }
}
