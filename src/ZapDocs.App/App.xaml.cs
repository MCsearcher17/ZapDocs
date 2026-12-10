using System.Windows;
using System.Windows.Threading;
using ZapDocs.App.Localization;
using ZapDocs.App.Services;
using ZapDocs.App.ViewModels;
using ZapDocs.App.Views;
using ZapDocs.Converters;
using ZapDocs.Core;

namespace ZapDocs.App;

/// <summary>Application entry point and composition root (no DI container).</summary>
public partial class App : Application
{
    private int _errorDialogOpen;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Register the global handlers first so that startup problems are logged too.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        base.OnStartup(e);

        var settingsService = new SettingsService();
        var settings = settingsService.Load();

        Loc.Instance.SetCulture(Loc.ResolveCulture(settings.Language));
        ThemeService.Initialize(settings.Theme);

        var registry = ConverterCatalog.CreateRegistry();
        var service = new ConversionService(registry, () => settings.EnginePreference);

        var viewModel = new MainViewModel(service, settings, settingsService, new DialogService());
        var window = new MainWindow { DataContext = viewModel };
        MainWindow = window;
        window.Show();

        // "Open with" / command-line arguments: existing files and folders go straight into the queue.
        var startupPaths = e.Args.Where(a => File.Exists(a) || Directory.Exists(a)).ToList();
        if (startupPaths.Count > 0)
            _ = viewModel.AddPathsAsync(startupPaths);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        e.Handled = true;
        ShowFatalMessage();
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled domain exception (terminating=" + e.IsTerminating + ")", e.ExceptionObject as Exception);
        ShowFatalMessage();
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Log.Error("Unobserved task exception", e.Exception);
        e.SetObserved();
    }

    private void ShowFatalMessage()
    {
        // One friendly message at a time; never let the reporting itself throw.
        if (Interlocked.Exchange(ref _errorDialogOpen, 1) == 1)
            return;

        try
        {
            void Show() => MessageBox.Show(
                Loc.Instance["Error_UnhandledText"],
                Loc.Instance["Error_UnhandledTitle"],
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            if (Dispatcher.CheckAccess())
                Show();
            else
                Dispatcher.Invoke(Show);
        }
        catch (Exception ex)
        {
            Log.Error("Could not show the error message", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _errorDialogOpen, 0);
        }
    }
}
