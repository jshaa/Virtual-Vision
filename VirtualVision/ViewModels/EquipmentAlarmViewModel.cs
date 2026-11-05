using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using VirtualVision.Core.Messaging;

namespace VirtualVision.ViewModels
{
    /// <summary>One equipment's alarm lamp on the dashboard. Clicking it only focuses that equipment's tab - Reset lives there, not here.</summary>
    public sealed class EquipmentAlarmViewModel : ObservableObject
    {
        private readonly IMessenger _messenger;
        private bool _isErrorLocked;

        public string EquipmentId { get; private set; }
        public string DisplayName { get; private set; }
        public IRelayCommand FocusCommand { get; private set; }

        public bool IsErrorLocked
        {
            get { return _isErrorLocked; }
            set { SetProperty(ref _isErrorLocked, value); }
        }

        public EquipmentAlarmViewModel(string equipmentId, string displayName, IMessenger messenger)
        {
            EquipmentId = equipmentId;
            DisplayName = displayName;
            _messenger = messenger;
            FocusCommand = new RelayCommand(Focus);
        }

        private void Focus()
        {
            _messenger.Send(new FocusEquipmentTabRequestMessage(EquipmentId));
        }
    }
}
