using System.Windows;
using Microsoft.Win32;
using ZapDocs.App.Localization;
using ZapDocs.App.ViewModels;
using ZapDocs.App.Views;

namespace ZapDocs.App.Services;

/// <summary>Native dialogs (file/folder pickers) and the settings window. Kept out of the view models' logic.</summary>
public sealed class DialogService
{
    private static Window? ActiveWindow =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;

    /// <summary>Multi-select picker for PDF / Word files. Empty list when canceled.</summary>
    public IReadOnlyList<string> PickFiles()
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            CheckFileExists = true,
            Title = Loc.Instance["Dialog_ChooseFilesTitle"],
            Filter = Loc.Instance["Dialog_FileFilter"] + " (*.pdf;*.docx;*.doc)|*.pdf;*.docx;*.doc",
        };

        var owner = ActiveWindow;
        var ok = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return ok == true ? dialog.FileNames : Array.Empty<string>();
    }

    /// <summary>Folder picker. Returns null when canceled.</summary>
    public string? PickFolder(string? initialDirectory)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Loc.Instance["Dialog_ChooseFolderTitle"],
        };
        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            dialog.InitialDirectory = initialDirectory;

        var owner = ActiveWindow;
        var ok = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return ok == true && !string.IsNullOrWhiteSpace(dialog.FolderName) ? dialog.FolderName : null;
    }

    /// <summary>Shows the modal settings window owned by the main window.</summary>
    public bool? ShowSettings(SettingsViewModel viewModel)
    {
        var window = new SettingsWindow { DataContext = viewModel };
        var owner = Application.Current?.MainWindow;
        if (owner != null && owner.IsLoaded)
            window.Owner = owner;
        return window.ShowDialog();
    }
}
