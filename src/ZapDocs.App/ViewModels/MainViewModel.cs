using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZapDocs.App.Localization;
using ZapDocs.App.Models;
using ZapDocs.App.Services;
using ZapDocs.Converters.Word;
using ZapDocs.Core;

namespace ZapDocs.App.ViewModels;

/// <summary>View model of the main window: queue, output folder, conversion run and summary.</summary>
public partial class MainViewModel : ObservableObject
{
    private readonly ConversionService _service;
    private readonly ConverterRegistry _registry;
    private readonly AppSettings _settings;
    private readonly SettingsService _settingsService;
    private readonly DialogService _dialogs;
    private readonly DispatcherTimer _warningTimer;
    private CancellationTokenSource? _cts;
    private int _converted;
    private int _failed;
    private int _canceled;
    private bool _initialized;

    public MainViewModel(
        ConversionService service,
        AppSettings settings,
        SettingsService settingsService,
        DialogService dialogs)
    {
        _service = service;
        _registry = service.Registry;
        _settings = settings;
        _settingsService = settingsService;
        _dialogs = dialogs;

        _useSourceFolder = settings.UseSourceFolder;
        _outputDirectory = settings.OutputDirectory;

        _warningTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _warningTimer.Tick += (_, _) =>
        {
            _warningTimer.Stop();
            WarningMessage = null;
        };

        Items.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasItems));
            RefreshCommands();
        };

        Loc.Instance.PropertyChanged += OnLocChanged;
        _initialized = true;

        _ = DetectWordAsync();
    }

    public ObservableCollection<QueueItemViewModel> Items { get; } = new();

    [ObservableProperty]
    private QueueItemViewModel? _selectedItem;

    [ObservableProperty]
    private bool _isRunning;

    /// <summary>True while valid files are dragged over the window (highlights the drop zone).</summary>
    [ObservableProperty]
    private bool _isDragOver;

    [ObservableProperty]
    private string? _warningMessage;

    [ObservableProperty]
    private bool _useSourceFolder;

    [ObservableProperty]
    private string? _outputDirectory;

    /// <summary>null = still detecting.</summary>
    [ObservableProperty]
    private bool? _wordFound;

    [ObservableProperty]
    private string? _lastOutputPath;

    [ObservableProperty]
    private bool _hasSummary;

    public bool HasItems => Items.Count > 0;
    public bool HasWarning => !string.IsNullOrEmpty(WarningMessage);
    public bool ShowOpenFolder => LastOutputPath != null && !IsRunning;

    public string WordStatusText => WordFound switch
    {
        true => Loc.Instance["Word_Found"],
        false => Loc.Instance["Word_NotFound"],
        _ => Loc.Instance["Word_Checking"],
    };

    public string WordTooltip => WordFound switch
    {
        true => Loc.Instance["Word_Tooltip_Found"],
        false => Loc.Instance["Word_Tooltip_NotFound"],
        _ => string.Empty,
    };

    public string OutputDirectoryDisplay =>
        string.IsNullOrWhiteSpace(OutputDirectory) ? Loc.Instance["Output_NotChosen"] : OutputDirectory;

    public string SummaryText
    {
        get
        {
            if (!HasSummary)
                return string.Empty;
            return _canceled > 0
                ? Loc.Instance.Format("Summary_FormatCanceled", _converted, _failed, _canceled)
                : Loc.Instance.Format("Summary_Format", _converted, _failed);
        }
    }

    private bool CanConvert => !IsRunning && Items.Any(i => i.CanConvert);
    private bool CanClear => !IsRunning && Items.Count > 0;
    private bool CanCancel => IsRunning;

    /// <summary>Output folder passed to the engine: null = next to the source file.</summary>
    private string? EffectiveOutputDirectory =>
        UseSourceFolder || string.IsNullOrWhiteSpace(OutputDirectory) ? null : OutputDirectory;

    // ---- property change hooks ------------------------------------------------------------

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowOpenFolder));
        RefreshCommands();
    }

    partial void OnWarningMessageChanged(string? value) => OnPropertyChanged(nameof(HasWarning));

    partial void OnWordFoundChanged(bool? value)
    {
        OnPropertyChanged(nameof(WordStatusText));
        OnPropertyChanged(nameof(WordTooltip));
    }

    partial void OnLastOutputPathChanged(string? value) => OnPropertyChanged(nameof(ShowOpenFolder));

    partial void OnHasSummaryChanged(bool value) => OnPropertyChanged(nameof(SummaryText));

    partial void OnUseSourceFolderChanged(bool value) => PersistOutputChoice();

    partial void OnOutputDirectoryChanged(string? value)
    {
        OnPropertyChanged(nameof(OutputDirectoryDisplay));
        PersistOutputChoice();
    }

    private void PersistOutputChoice()
    {
        if (!_initialized)
            return;
        _settings.UseSourceFolder = UseSourceFolder;
        _settings.OutputDirectory = OutputDirectory;
        _settingsService.Save(_settings);
    }

    private void OnLocChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(WordStatusText));
        OnPropertyChanged(nameof(WordTooltip));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(OutputDirectoryDisplay));
        foreach (var item in Items)
            item.RefreshTexts();
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(QueueItemViewModel.CanConvert) or nameof(QueueItemViewModel.State))
            RefreshCommands();
    }

    private void RefreshCommands()
    {
        ConvertAllCommand.NotifyCanExecuteChanged();
        ClearListCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private async Task DetectWordAsync()
    {
        try
        {
            WordFound = await Task.Run(() => WordDetector.IsInstalled());
        }
        catch (Exception ex)
        {
            Log.Warn("Word detection failed: " + ex.Message);
            WordFound = false;
        }
    }

    // ---- adding files ---------------------------------------------------------------------

    /// <summary>Adds files and folders (folders are scanned recursively). Never throws.</summary>
    public async Task AddPathsAsync(IEnumerable<string> paths)
    {
        try
        {
            var list = paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
            if (list.Count == 0)
                return;

            var scan = await Task.Run(() => FileScanner.Scan(list));
            var unsupported = scan.Unsupported;
            var added = 0;
            var duplicates = 0;

            foreach (var file in scan.Files)
            {
                var full = System.IO.Path.GetFullPath(file);
                var existing = Items.FirstOrDefault(i => string.Equals(i.FullPath, full, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    // Re-adding a finished row queues it again; anything else is a plain duplicate.
                    if (!existing.IsBusy && existing.State == QueueItemState.Done)
                    {
                        existing.ResetToWaiting();
                        added++;
                    }
                    else
                    {
                        duplicates++;
                    }
                    continue;
                }

                var item = CreateItem(full);
                if (item == null)
                {
                    unsupported++;
                    continue;
                }

                item.PropertyChanged += OnItemPropertyChanged;
                Items.Add(item);
                added++;
            }

            if (unsupported > 0)
                ShowWarning(Loc.Instance.Format("Warning_Unsupported", unsupported));
            else if (scan.Files.Count == 0)
                ShowWarning(Loc.Instance["Warning_NoSupportedFiles"]);
            else if (added == 0 && duplicates > 0)
                ShowWarning(Loc.Instance["Warning_Duplicate"]);

            RefreshCommands();
        }
        catch (Exception ex)
        {
            Log.Error("Adding files failed", ex);
            ShowWarning(Loc.Instance.Format("Warning_AddFailed", ex.Message));
        }
    }

    private QueueItemViewModel? CreateItem(string path)
    {
        var targets = _registry.GetTargetFormats(path);
        var defaultTarget = _registry.GetDefaultTargetFormat(path);
        if (defaultTarget == null || targets.Count == 0)
            return null;

        long size = 0;
        try { size = new FileInfo(path).Length; }
        catch (Exception ex) { Log.Warn($"Could not read size of '{path}': {ex.Message}"); }

        return new QueueItemViewModel(path, targets, defaultTarget, size);
    }

    private void ShowWarning(string message)
    {
        WarningMessage = message;
        _warningTimer.Stop();
        _warningTimer.Start();
    }

    // ---- commands -------------------------------------------------------------------------

    [RelayCommand]
    private async Task AddFilesAsync()
    {
        var files = _dialogs.PickFiles();
        if (files.Count > 0)
            await AddPathsAsync(files);
    }

    [RelayCommand]
    private void ChooseOutputFolder()
    {
        var folder = _dialogs.PickFolder(OutputDirectory);
        if (folder == null)
            return;
        OutputDirectory = folder;
        UseSourceFolder = false;
    }

    [RelayCommand]
    private void RemoveItem(QueueItemViewModel? item)
    {
        if (item == null || !item.CanRemove)
            return;
        item.PropertyChanged -= OnItemPropertyChanged;
        Items.Remove(item);
    }

    [RelayCommand]
    private void RemoveSelected() => RemoveItem(SelectedItem);

    [RelayCommand(CanExecute = nameof(CanClear))]
    private void ClearList()
    {
        foreach (var item in Items)
            item.PropertyChanged -= OnItemPropertyChanged;
        Items.Clear();
        HasSummary = false;
        LastOutputPath = null;
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        try { _cts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    [RelayCommand]
    private void OpenResult(QueueItemViewModel? item)
    {
        if (item?.OutputPath is not { } path)
            return;
        var error = ShellService.OpenFile(path);
        if (error != null)
            ShowWarning(Loc.Instance.Format("Warning_OpenFailed", error));
    }

    [RelayCommand]
    private void OpenOutputFolder()
    {
        if (LastOutputPath == null)
            return;
        var error = ShellService.SelectInExplorer(LastOutputPath);
        if (error != null)
            ShowWarning(Loc.Instance.Format("Warning_OpenFailed", error));
    }

    [RelayCommand]
    private void OpenSettings()
    {
        var viewModel = new SettingsViewModel(_settings, _dialogs, ApplySettings);
        _dialogs.ShowSettings(viewModel);
    }

    private void ApplySettings(AppSettings updated)
    {
        _settings.CopyFrom(updated);
        _settings.Normalize();
        _settingsService.Save(_settings);

        ThemeService.Apply(_settings.Theme);
        Loc.Instance.SetCulture(Loc.ResolveCulture(_settings.Language));

        _initialized = false;
        UseSourceFolder = _settings.UseSourceFolder;
        OutputDirectory = _settings.OutputDirectory;
        _initialized = true;
    }

    [RelayCommand(CanExecute = nameof(CanConvert))]
    private async Task ConvertAllAsync()
    {
        var targets = Items.Where(i => i.CanConvert).ToList();
        if (targets.Count == 0)
            return;

        // "Folder:" selected but no folder chosen yet: ask now instead of silently writing next to the source.
        if (!UseSourceFolder && string.IsNullOrWhiteSpace(OutputDirectory))
        {
            ChooseOutputFolder();
            if (string.IsNullOrWhiteSpace(OutputDirectory))
                return;
        }

        var outputDirectory = EffectiveOutputDirectory;
        var requests = targets
            .Select(t => new ConversionRequest(t.FullPath, t.TargetFormat, outputDirectory))
            .ToList();

        foreach (var item in targets)
        {
            item.ResetToWaiting();
            item.IsBusy = true;
        }

        _converted = 0;
        _failed = 0;
        _canceled = 0;
        HasSummary = false;
        LastOutputPath = null;

        _cts = new CancellationTokenSource();
        IsRunning = true;

        try
        {
            await _service.ConvertManyAsync(
                requests,
                index => RunOnUi(() => OnItemStarted(targets, index)),
                (index, progress) => RunOnUi(() => OnItemProgress(targets, index, progress)),
                (index, result) => RunOnUi(() => OnItemCompleted(targets, index, result)),
                _cts.Token);
        }
        catch (Exception ex)
        {
            Log.Error("Batch conversion failed", ex);
            ShowWarning(Loc.Instance.Format("Warning_BatchFailed", ex.Message));
        }
        finally
        {
            foreach (var item in targets)
            {
                if (item.State == QueueItemState.Running)
                {
                    item.MarkFailed(ConversionErrorCode.Unknown, null);
                    _failed++;
                }
                item.IsBusy = false;
            }

            _cts?.Dispose();
            _cts = null;
            IsRunning = false;
            HasSummary = _converted + _failed + _canceled > 0;
            OnPropertyChanged(nameof(SummaryText));
        }
    }

    private static void OnItemStarted(List<QueueItemViewModel> targets, int index)
    {
        if (index >= 0 && index < targets.Count)
            targets[index].MarkRunning();
    }

    private static void OnItemProgress(List<QueueItemViewModel> targets, int index, double progress)
    {
        // Progress can arrive after completion; ReportProgress ignores rows that are no longer running.
        if (index >= 0 && index < targets.Count)
            targets[index].ReportProgress(progress);
    }

    private void OnItemCompleted(List<QueueItemViewModel> targets, int index, ConversionResult result)
    {
        if (index < 0 || index >= targets.Count)
            return;

        var item = targets[index];
        switch (result.Status)
        {
            case ConversionStatus.Completed:
                item.MarkDone(result.OutputPath);
                _converted++;
                if (result.OutputPath != null)
                    LastOutputPath = result.OutputPath;
                break;
            case ConversionStatus.Canceled:
                item.MarkCanceled();
                _canceled++;
                break;
            default:
                item.MarkFailed(result.ErrorCode, result.ErrorMessage);
                _failed++;
                break;
        }
        item.IsBusy = false;
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
    }
}
