using System.Windows;
using VirtualVision.ViewModels;

namespace VirtualVision.Views;

/// <summary>Shows which build this is. Everything it shows comes from <see cref="HelpViewModel"/>.</summary>
public partial class AboutWindow : Window
{
    /// <summary>Creates the window.</summary>
    /// <param name="help">The help menu's state and commands.</param>
    public AboutWindow(HelpViewModel help)
    {
        InitializeComponent();
        DataContext = help;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
