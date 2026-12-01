using System.Windows;
using Microsoft.Win32;
using VirtualVision.Infrastructure.Localization;
using VirtualVision.ViewModels;

namespace VirtualVision.Views;

/// <summary>Folder pickers for the per-program DVP image substitution settings.</summary>
public partial class DvpSettingsWindow : Window
{
    private readonly DvpSettingsViewModel _settings;

    /// <summary>Creates the settings window.</summary>
    /// <param name="settings">Settings and commands.</param>
    public DvpSettingsWindow(DvpSettingsViewModel settings)
    {
        InitializeComponent();
        DataContext = _settings = settings;
    }

    private void Program_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Loc.T("대상 프로그램 실행 폴더") };
        if (dialog.ShowDialog(this) == true) _settings.ProgramFolder = dialog.FolderName;
    }

    private void Frames_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Loc.T("대체 이미지 폴더") };
        if (dialog.ShowDialog(this) == true) _settings.FramesFolder = dialog.FolderName;
    }
}
