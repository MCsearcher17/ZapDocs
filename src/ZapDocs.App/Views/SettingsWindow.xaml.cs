using System.Windows;
using ZapDocs.App.ViewModels;

namespace ZapDocs.App.Views;

/// <summary>Modal settings dialog.</summary>
public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closed += (_, _) => (DataContext as SettingsViewModel)?.RevertPreview();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is SettingsViewModel oldViewModel)
            oldViewModel.CloseRequested -= OnCloseRequested;
        if (e.NewValue is SettingsViewModel newViewModel)
            newViewModel.CloseRequested += OnCloseRequested;
    }

    private void OnCloseRequested(object? sender, bool saved)
    {
        // Setting DialogResult closes a window that was shown with ShowDialog().
        try
        {
            DialogResult = saved;
        }
        catch (InvalidOperationException)
        {
            Close();
        }
    }
}
