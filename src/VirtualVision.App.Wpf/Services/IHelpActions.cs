using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using VirtualVision.Infrastructure.Localization;
using VirtualVision.ViewModels;
using VirtualVision.Views;

namespace VirtualVision.Services;

/// <summary>What the help menu asks of Windows. Behind an interface so the help menu can be tested without windows.</summary>
public interface IHelpActions
{
    /// <summary>Opens a file or folder with its usual program.</summary>
    /// <param name="path">The file or folder.</param>
    void Open(string path);

    /// <summary>Opens Explorer with a file selected.</summary>
    /// <param name="path">The file.</param>
    void Reveal(string path);

    /// <summary>Puts text on the clipboard.</summary>
    /// <param name="text">The text.</param>
    void Copy(string text);

    /// <summary>Shows a message.</summary>
    /// <param name="title">Short description.</param>
    /// <param name="message">Details.</param>
    void Inform(string title, string message);

    /// <summary>Asks a yes-or-no question.</summary>
    /// <param name="title">Short description.</param>
    /// <param name="message">The question.</param>
    /// <returns>True for yes.</returns>
    bool Confirm(string title, string message);

    /// <summary>Asks for a file to open.</summary>
    /// <param name="title">Dialog title.</param>
    /// <param name="filter">File type filter.</param>
    /// <returns>The chosen path, or null if cancelled.</returns>
    string? PickFileToOpen(string title, string filter);

    /// <summary>Asks where to save a file.</summary>
    /// <param name="title">Dialog title.</param>
    /// <param name="filter">File type filter.</param>
    /// <param name="suggestedName">Initial file name.</param>
    /// <returns>The chosen path, or null if cancelled.</returns>
    string? PickFileToSave(string title, string filter, string suggestedName);

    /// <summary>Shows the about window.</summary>
    /// <param name="help">Supplies the text and commands.</param>
    void ShowAbout(HelpViewModel help);

    /// <summary>Shows the settings window. It stores the edits itself when confirmed.</summary>
    /// <param name="settings">The settings being edited.</param>
    void ShowSettings(SettingsViewModel settings);
}

/// <summary>The Windows implementation.</summary>
public sealed class WpfHelpActions : IHelpActions
{
    /// <inheritdoc />
    public void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();

    /// <inheritdoc />
    public void Reveal(string path) => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false })?.Dispose();

    /// <inheritdoc />
    public void Copy(string text) => Clipboard.SetText(text);

    /// <inheritdoc />
    public void Inform(string title, string message) => MessageBox.Show(Owner(), message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    /// <inheritdoc />
    public bool Confirm(string title, string message) =>
        MessageBox.Show(Owner(), message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    /// <inheritdoc />
    public string? PickFileToOpen(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <inheritdoc />
    public string? PickFileToSave(string title, string filter, string suggestedName)
    {
        var dialog = new SaveFileDialog { Title = title, Filter = filter, FileName = suggestedName };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <inheritdoc />
    public void ShowAbout(HelpViewModel help) => new AboutWindow(help) { Owner = Owner(), Title = Loc.T("VirtualVision 정보") }.ShowDialog();

    /// <inheritdoc />
    public void ShowSettings(SettingsViewModel settings) => new SettingsWindow(settings) { Owner = Owner() }.ShowDialog();

    private static Window Owner() => System.Windows.Application.Current.MainWindow;
}
