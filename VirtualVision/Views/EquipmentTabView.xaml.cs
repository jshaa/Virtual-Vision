using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using VirtualVision.ViewModels;

namespace VirtualVision.Views
{
    public partial class EquipmentTabView : UserControl
    {
        public EquipmentTabView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            var oldVm = e.OldValue as EquipmentTabViewModel;
            if (oldVm != null)
            {
                ((INotifyCollectionChanged)oldVm.LogLines).CollectionChanged -= OnLogLinesChanged;
            }

            var newVm = e.NewValue as EquipmentTabViewModel;
            if (newVm != null)
            {
                ((INotifyCollectionChanged)newVm.LogLines).CollectionChanged += OnLogLinesChanged;
            }
        }

        private void OnLogLinesChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Add && LogListBox.Items.Count > 0)
            {
                LogListBox.ScrollIntoView(LogListBox.Items[LogListBox.Items.Count - 1]);
            }
        }
    }
}
