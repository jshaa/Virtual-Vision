using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using VirtualVision.Core.Configuration;
using VirtualVision.Core.Logging;
using VirtualVision.Core.Messaging;
using VirtualVision.Core.Sequence;
using VirtualVision.Core.Sessions;

namespace VirtualVision.ViewModels
{
    /// <summary>
    /// The full sequence dashboard: step lamps, per-equipment alarm lamps, delay/fault injection
    /// controls, and the embedded global log. Fault injection targets an explicitly selected equipment
    /// id (not "whichever tab has focus") so the effect is deterministic regardless of what's on screen.
    /// </summary>
    public sealed class DashboardViewModel : ObservableObject, ITabViewModel
    {
        private readonly SessionManager _sessionManager;
        private readonly SimulationOptions _simulation;

        private int _calcDataDelayMs;
        private string _targetEquipmentId;

        public string Header
        {
            get { return "대시보드"; }
        }

        public ObservableCollection<SequenceStepViewModel> Steps { get; private set; }
        public ObservableCollection<EquipmentAlarmViewModel> EquipmentAlarms { get; private set; }
        public ObservableCollection<string> AvailableEquipmentIds { get; private set; }
        public GlobalLogViewModel GlobalLog { get; private set; }

        public IAsyncRelayCommand ForceNgSendCommand { get; private set; }
        public IRelayCommand IgnoreNextPacketCommand { get; private set; }

        public int CalcDataDelayMs
        {
            get { return _calcDataDelayMs; }
            set
            {
                if (SetProperty(ref _calcDataDelayMs, value))
                {
                    _simulation.CalcDataDelayMs = value;
                }
            }
        }

        public string TargetEquipmentId
        {
            get { return _targetEquipmentId; }
            set { SetProperty(ref _targetEquipmentId, value); }
        }

        public DashboardViewModel(AppConfig config, IMessenger messenger, SessionManager sessionManager, GlobalLogService globalLog)
        {
            _sessionManager = sessionManager;
            _simulation = config.Simulation;
            _calcDataDelayMs = config.Simulation.CalcDataDelayMs;
            _targetEquipmentId = config.Sequence.PrimaryEquipmentId;

            Steps = new ObservableCollection<SequenceStepViewModel>();
            foreach (SequenceStepId step in Enum.GetValues(typeof(SequenceStepId)))
            {
                Steps.Add(new SequenceStepViewModel(step));
            }

            EquipmentAlarms = new ObservableCollection<EquipmentAlarmViewModel>(
                config.Equipment.Select(e => new EquipmentAlarmViewModel(e.Id, e.DisplayName, messenger)));
            AvailableEquipmentIds = new ObservableCollection<string>(config.Equipment.Select(e => e.Id));

            GlobalLog = new GlobalLogViewModel(globalLog, messenger);

            ForceNgSendCommand = new AsyncRelayCommand(ForceNgSendAsync);
            IgnoreNextPacketCommand = new RelayCommand(IgnoreNextPacket);

            messenger.Register<DashboardViewModel, SequenceStepStatusChangedMessage>(this, (recipient, message) =>
                Application.Current?.Dispatcher.BeginInvoke(new Action(delegate { recipient.OnStepStatusChanged(message); })));

            messenger.Register<DashboardViewModel, SessionStateChangedMessage>(this, (recipient, message) =>
                Application.Current?.Dispatcher.BeginInvoke(new Action(delegate { recipient.OnSessionStateChanged(message); })));
        }

        private void OnStepStatusChanged(SequenceStepStatusChangedMessage message)
        {
            var step = Steps.FirstOrDefault(s => s.StepId == message.StepId);
            if (step != null)
            {
                step.Status = message.Status;
            }
        }

        private void OnSessionStateChanged(SessionStateChangedMessage message)
        {
            var alarm = EquipmentAlarms.FirstOrDefault(a => a.EquipmentId == message.EquipmentId);
            if (alarm != null && message.SessionId == Guid.Empty)
            {
                alarm.IsErrorLocked = message.NewState == SessionState.ErrorLocked;
            }
        }

        private async Task ForceNgSendAsync()
        {
            if (TargetEquipmentId == null)
            {
                return;
            }

            var session = _sessionManager.GetPrimarySession(TargetEquipmentId);
            if (session != null)
            {
                try
                {
                    await session.ForceSendNgAsync(_simulation.NgPayload).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceWarning("NG 강제 송신 실패: " + ex.Message);
                }
            }
        }

        private void IgnoreNextPacket()
        {
            if (TargetEquipmentId == null)
            {
                return;
            }

            var session = _sessionManager.GetPrimarySession(TargetEquipmentId);
            if (session != null)
            {
                session.ArmIgnoreNextInbound();
            }
        }
    }
}
