using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using VirtualVision.Core.Configuration;
using VirtualVision.Core.Messaging;

namespace VirtualVision.ViewModels
{
    /// <summary>
    /// Hosts the tab collection: a fixed Dashboard tab plus one dynamically-created tab per config.json
    /// equipment entry - adding equipment means adding a config entry, not writing code.
    /// </summary>
    public sealed class MainViewModel : ObservableObject
    {
        private ITabViewModel _selectedTab;

        public ObservableCollection<ITabViewModel> Tabs { get; private set; }

        public ITabViewModel SelectedTab
        {
            get { return _selectedTab; }
            set { SetProperty(ref _selectedTab, value); }
        }

        public MainViewModel(
            AppConfig config,
            DashboardViewModel dashboard,
            LayoutViewModel layout,
            Func<EquipmentConfig, EquipmentTabViewModel> tabFactory,
            IMessenger messenger)
        {
            Tabs = new ObservableCollection<ITabViewModel>();
            Tabs.Add(dashboard);
            Tabs.Add(layout);
            foreach (var equipmentConfig in config.Equipment)
            {
                Tabs.Add(tabFactory(equipmentConfig));
            }

            SelectedTab = Tabs.FirstOrDefault();

            messenger.Register<MainViewModel, FocusEquipmentTabRequestMessage>(this, (recipient, message) =>
            {
                var tab = recipient.Tabs.OfType<EquipmentTabViewModel>().FirstOrDefault(t => t.EquipmentId == message.EquipmentId);
                if (tab != null)
                {
                    Application.Current.Dispatcher.Invoke(new Action(delegate { recipient.SelectedTab = tab; }));
                }
            });
        }
    }
}
