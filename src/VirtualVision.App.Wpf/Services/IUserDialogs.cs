using System.Windows;
using Microsoft.Win32;
using VirtualVision.Application.Cad;
using VirtualVision.ViewModels;
using VirtualVision.Views;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Services;

/// <summary>Answer to an unsaved-changes prompt.</summary>
public enum SaveChoice
{
    /// <summary>Save, then continue.</summary>
    Save,

    /// <summary>Discard the changes and continue.</summary>
    Discard,

    /// <summary>Stay where you are.</summary>
    Cancel,
}

/// <summary>Everything the view models ask of the user. Behind an interface so they can be tested without windows.</summary>
public interface IUserDialogs
{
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

    /// <summary>Shows an error.</summary>
    /// <param name="title">Short description.</param>
    /// <param name="message">Details.</param>
    void ShowError(string title, string message);

    /// <summary>Asks what to do with unsaved changes.</summary>
    /// <param name="projectName">The project's name.</param>
    /// <returns>The user's choice.</returns>
    SaveChoice AskToSave(string projectName);

    /// <summary>Lets the user confirm how a CAD file maps to real size.</summary>
    /// <param name="settings">The settings being decided. Changed by the user.</param>
    /// <param name="library">Loads the preview mesh.</param>
    /// <returns>True when confirmed.</returns>
    bool ConfirmCadImport(CadImportViewModel settings, CadLibrary library);
}

/// <summary>Standard Windows dialogs.</summary>
public sealed class WpfUserDialogs : IUserDialogs
{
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
    public bool ConfirmCadImport(CadImportViewModel settings, CadLibrary library)
    {
        var window = new CadImportWindow(settings, library) { Owner = System.Windows.Application.Current.MainWindow };
        return window.ShowDialog() == true;
    }

    /// <inheritdoc />
    public void ShowError(string title, string message) =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    /// <inheritdoc />
    public SaveChoice AskToSave(string projectName) =>
        MessageBox.Show(Loc.F("'{0}'의 변경 내용을 저장할까요?", projectName), "VirtualVision", MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
        {
            MessageBoxResult.Yes => SaveChoice.Save,
            MessageBoxResult.No => SaveChoice.Discard,
            _ => SaveChoice.Cancel,
        };
}
