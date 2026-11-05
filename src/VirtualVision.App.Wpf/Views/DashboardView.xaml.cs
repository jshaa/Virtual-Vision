using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using VirtualVision.ViewModels;

namespace VirtualVision.Views
{
    public partial class DashboardView : UserControl
    {
        public DashboardView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            var oldVm = e.OldValue as DashboardViewModel;
            if (oldVm != null)
            {
                ((INotifyCollectionChanged)oldVm.GlobalLog.Entries).CollectionChanged -= OnGlobalLogChanged;
            }

            var newVm = e.NewValue as DashboardViewModel;
            if (newVm != null)
            {
                ((INotifyCollectionChanged)newVm.GlobalLog.Entries).CollectionChanged += OnGlobalLogChanged;
            }
        }

        private void OnGlobalLogChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Add && GlobalLogListBox.Items.Count > 0)
            {
                GlobalLogListBox.ScrollIntoView(GlobalLogListBox.Items[GlobalLogListBox.Items.Count - 1]);
            }
        }
    }
}
