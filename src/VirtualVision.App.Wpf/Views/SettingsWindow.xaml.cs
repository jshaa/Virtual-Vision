using System.Windows;
using VirtualVision.ViewModels;

namespace VirtualVision.Views;

/// <summary>Edits user preferences. Everything it shows and checks comes from <see cref="SettingsViewModel"/>.</summary>
public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _settings;

    /// <summary>Creates the window.</summary>
    /// <param name="settings">The settings being edited.</param>
    public SettingsWindow(SettingsViewModel settings)
    {
        InitializeComponent();
        _settings = settings;
        DataContext = settings;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.Apply())
        {
            DialogResult = true;
        }
    }
}
