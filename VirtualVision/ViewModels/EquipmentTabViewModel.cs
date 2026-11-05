using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using VirtualVision.Core.Configuration;
using VirtualVision.Core.Logging;
using VirtualVision.Core.Messaging;
using VirtualVision.Core.Networking;
using VirtualVision.Core.Sessions;

namespace VirtualVision.ViewModels
{
    /// <summary>
    /// One equipment's control tab: connection controls, CRLF toggle, macro buttons, raw Tx/Rx log.
    /// Owns an IEquipmentEndpoint built by the shared factory; toggling Server/Client mode disposes the
    /// current endpoint and asks the factory to build the other kind (only while disconnected).
    ///
    /// MVVM boilerplate here is written out by hand (no [ObservableProperty]/[RelayCommand] source
    /// generator attributes) because CommunityToolkit.Mvvm's generator requires a Roslyn version newer
    /// than VS2017 ships - only its plain runtime classes (ObservableObject, RelayCommand) are used.
    /// </summary>
    public sealed class EquipmentTabViewModel : ObservableObject, ITabViewModel
    {
        private const int MaxLogLines = 2000;

        private readonly EquipmentConfig _config;
        private readonly EquipmentEndpointFactory _factory;
        private IEquipmentEndpoint _endpoint;

        private bool _autoAppendCrLf;
        private SessionState _connectionState;
        private string _manualSendText;
        private EquipmentEndpointMode _mode;

        public string EquipmentId
        {
            get { return _config.Id; }
        }

        public string Header
        {
            get { return _config.DisplayName; }
        }

        public ObservableCollection<string> LogLines { get; private set; }
        public ObservableCollection<MacroConfig> Macros { get; private set; }

        public IAsyncRelayCommand ConnectCommand { get; private set; }
        public IAsyncRelayCommand DisconnectCommand { get; private set; }
        public IAsyncRelayCommand ResetCommand { get; private set; }
        public IAsyncRelayCommand SendCommand { get; private set; }
        public IAsyncRelayCommand<MacroConfig> SendMacroCommand { get; private set; }

        public bool AutoAppendCrLf
        {
            get { return _autoAppendCrLf; }
            set
            {
                if (SetProperty(ref _autoAppendCrLf, value))
                {
                    _endpoint.AutoAppendCrLf = value;
                }
            }
        }

        public SessionState ConnectionState
        {
            get { return _connectionState; }
            set
            {
                if (SetProperty(ref _connectionState, value))
                {
                    OnPropertyChanged("CanChangeMode");
                    ConnectCommand.NotifyCanExecuteChanged();
                    DisconnectCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string ManualSendText
        {
            get { return _manualSendText; }
            set { SetProperty(ref _manualSendText, value); }
        }

        public EquipmentEndpointMode Mode
        {
            get { return _mode; }
            private set { SetProperty(ref _mode, value); }
        }

        public bool CanChangeMode
        {
            get { return ConnectionState == SessionState.Disconnected; }
        }

        public bool IsServerMode
        {
            get { return Mode == EquipmentEndpointMode.Server; }
            set
            {
                if (value)
                {
                    ChangeModeAsync(EquipmentEndpointMode.Server);
                }
            }
        }

        public bool IsClientMode
        {
            get { return Mode == EquipmentEndpointMode.Client; }
            set
            {
                if (value)
                {
                    ChangeModeAsync(EquipmentEndpointMode.Client);
                }
            }
        }

        public EquipmentTabViewModel(EquipmentConfig config, EquipmentEndpointFactory factory, IMessenger messenger)
        {
            _config = config;
            _factory = factory;
            _mode = config.Mode;
            _autoAppendCrLf = config.AutoAppendCrLf;
            _connectionState = SessionState.Disconnected;
            _manualSendText = string.Empty;

            LogLines = new ObservableCollection<string>();
            Macros = new ObservableCollection<MacroConfig>(config.Macros);
            _endpoint = factory.Create(config, config.Mode);

            ConnectCommand = new AsyncRelayCommand(ConnectAsync, CanConnect);
            DisconnectCommand = new AsyncRelayCommand(DisconnectAsync, CanDisconnect);
            ResetCommand = new AsyncRelayCommand(ResetAsync);
            SendCommand = new AsyncRelayCommand(SendAsync);
            SendMacroCommand = new AsyncRelayCommand<MacroConfig>(SendMacroAsync);

            messenger.Register<EquipmentTabViewModel, CommLogEntryMessage>(this, (recipient, message) =>
            {
                if (message.Entry.EquipmentId == recipient.EquipmentId)
                {
                    recipient.OnLogEntry(message.Entry);
                }
            });

            messenger.Register<EquipmentTabViewModel, SessionStateChangedMessage>(this, (recipient, message) =>
            {
                if (message.EquipmentId == recipient.EquipmentId)
                {
                    Application.Current.Dispatcher.Invoke(new System.Action(delegate
                    {
                        recipient.ConnectionState = message.NewState;
                    }));
                }
            });
        }

        private void OnLogEntry(LogEntry entry)
        {
            Application.Current.Dispatcher.Invoke(new System.Action(delegate
            {
                LogLines.Add(entry.ToDisplayString());
                if (LogLines.Count > MaxLogLines)
                {
                    LogLines.RemoveAt(0);
                }
            }));
        }

        private Task ConnectAsync()
        {
            return _endpoint.ConnectAsync(System.Threading.CancellationToken.None);
        }

        private bool CanConnect()
        {
            return ConnectionState == SessionState.Disconnected;
        }

        private Task DisconnectAsync()
        {
            return _endpoint.DisconnectAsync();
        }

        private bool CanDisconnect()
        {
            return ConnectionState == SessionState.Connected || ConnectionState == SessionState.Connecting;
        }

        private Task ResetAsync()
        {
            return _endpoint.ResetAsync();
        }

        private Task SendAsync()
        {
            if (string.IsNullOrEmpty(ManualSendText))
            {
                return Task.FromResult(0);
            }

            return _endpoint.SendToAllAsync(ManualSendText);
        }

        private Task SendMacroAsync(MacroConfig macro)
        {
            return _endpoint.SendToAllAsync(macro.Payload);
        }

        private async void ChangeModeAsync(EquipmentEndpointMode newMode)
        {
            if (Mode == newMode || ConnectionState != SessionState.Disconnected)
            {
                return;
            }

            try
            {
                await _endpoint.DisconnectAsync().ConfigureAwait(true);
                _endpoint = _factory.Create(_config, newMode);
                _endpoint.AutoAppendCrLf = AutoAppendCrLf;
                Mode = newMode;
                OnPropertyChanged("IsServerMode");
                OnPropertyChanged("IsClientMode");
            }
            catch (System.Exception)
            {
                // Endpoint construction/teardown is expected to be exception-safe on its own;
                // this guard only exists because ChangeModeAsync is invoked from a property setter (async void).
            }
        }
    }
}
