using System.Windows;
using VirtualVision.ViewModels;

namespace VirtualVision
{
    public partial class MainWindow : Window
    {
        public MainWindow(MainViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}
