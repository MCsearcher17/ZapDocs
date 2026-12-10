using System.Windows;
using ZapDocs.App.ViewModels;
using ZapDocs.Core;

namespace ZapDocs.App.Views;

/// <summary>Main window. Code-behind only forwards drag &amp; drop to the view model.</summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        var paths = GetDroppedPaths(e);
        if (paths == null)
        {
            e.Effects = DragDropEffects.None;
            SetDragOver(false);
        }
        else
        {
            // Always accept file drops (unsupported ones get an inline warning); highlight only plausible ones.
            e.Effects = DragDropEffects.Copy;
            SetDragOver(paths.Any(LooksAcceptable));
        }

        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        SetDragOver(false);
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        SetDragOver(false);
        e.Handled = true;

        var paths = GetDroppedPaths(e);
        if (paths == null || ViewModel == null)
            return;

        try
        {
            await ViewModel.AddPathsAsync(paths);
        }
        catch (Exception ex)
        {
            Log.Error("Drop failed", ex);
        }
    }

    private void SetDragOver(bool value)
    {
        if (ViewModel is { } vm && vm.IsDragOver != value)
            vm.IsDragOver = value;
    }

    private static string[]? GetDroppedPaths(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return null;
        return e.Data.GetData(DataFormats.FileDrop) as string[];
    }

    /// <summary>Cheap check without disk access: a supported extension, or no extension at all (probably a folder).</summary>
    private static bool LooksAcceptable(string path)
    {
        var extension = System.IO.Path.GetExtension(path);
        return string.IsNullOrEmpty(extension) || Formats.IsSupportedInput(path);
    }
}
