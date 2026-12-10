using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZapDocs.App.Localization;
using ZapDocs.Core;

namespace ZapDocs.App.ViewModels;

/// <summary>Lifecycle of one row in the queue.</summary>
public enum QueueItemState
{
    Waiting,
    Running,
    Done,
    Failed,
    Canceled,
}

/// <summary>One file in the conversion queue.</summary>
public partial class QueueItemViewModel : ObservableObject
{
    private ConversionErrorCode? _errorCode;
    private string? _errorMessage;

    public QueueItemViewModel(string fullPath, IReadOnlyList<string> targetFormats, string defaultTarget, long sizeBytes)
    {
        FullPath = fullPath;
        FileName = System.IO.Path.GetFileName(fullPath);
        TargetFormats = targetFormats;
        _targetFormat = defaultTarget;
        SizeText = FormatSize(sizeBytes);
        IsPdf = string.Equals(System.IO.Path.GetExtension(fullPath), ".pdf", StringComparison.OrdinalIgnoreCase);
    }

    public string FullPath { get; }
    public string FileName { get; }
    public string SizeText { get; }
    public bool IsPdf { get; }

    /// <summary>Segoe Fluent Icons / Segoe MDL2 Assets glyph: page for PDF, document for Word files.</summary>
    public string IconGlyph => IsPdf ? "\uE7C3" : "\uE8A5";

    public IReadOnlyList<string> TargetFormats { get; }

    /// <summary>Path of the converted file once the row is <see cref="QueueItemState.Done"/>.</summary>
    public string? OutputPath { get; private set; }

    [ObservableProperty]
    private string _targetFormat;

    [ObservableProperty]
    private QueueItemState _state = QueueItemState.Waiting;

    /// <summary>0..1</summary>
    [ObservableProperty]
    private double _progress;

    /// <summary>True while the row belongs to a running batch (cannot be removed or edited).</summary>
    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isErrorDetailVisible;

    public bool IsRunning => State == QueueItemState.Running;
    public bool IsDone => State == QueueItemState.Done;
    public bool IsFailed => State == QueueItemState.Failed;
    public bool CanRemove => !IsBusy;
    public bool CanEdit => !IsBusy;

    /// <summary>Waiting, failed or canceled rows are picked up by "Convert all".</summary>
    public bool CanConvert => !IsBusy && State is QueueItemState.Waiting or QueueItemState.Failed or QueueItemState.Canceled;

    public double ProgressPercent => Math.Round(Progress * 100);

    public string StatusText => State switch
    {
        QueueItemState.Running => Loc.Instance.Format("Status_Converting", (int)ProgressPercent),
        QueueItemState.Done => Loc.Instance["Status_Done"],
        QueueItemState.Failed => Loc.Instance["Status_Failed"],
        QueueItemState.Canceled => Loc.Instance["Status_Canceled"],
        _ => Loc.Instance["Status_Waiting"],
    };

    /// <summary>Localized, user-friendly error text for failed rows.</summary>
    public string ErrorText
    {
        get
        {
            if (_errorCode is { } code && Loc.Instance.TryGet("Error_" + code, out var text))
                return text;
            return string.IsNullOrWhiteSpace(_errorMessage) ? Loc.Instance["Error_Unknown"] : _errorMessage;
        }
    }

    /// <summary>Technical message from the engine (shown when the user clicks the error text).</summary>
    public string ErrorDetail => _errorMessage ?? string.Empty;

    public bool HasErrorDetail => !string.IsNullOrWhiteSpace(_errorMessage);

    partial void OnTargetFormatChanged(string value)
    {
        // A finished / failed row with a new target format must be converted again.
        if (!IsBusy && State is QueueItemState.Done or QueueItemState.Failed or QueueItemState.Canceled)
            ResetToWaiting();
    }

    partial void OnStateChanged(QueueItemState value)
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsDone));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(CanConvert));
        OnPropertyChanged(nameof(StatusText));
    }

    partial void OnProgressChanged(double value)
    {
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(StatusText));
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanRemove));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanConvert));
    }

    /// <summary>Re-evaluates localized texts after a language change.</summary>
    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ErrorText));
    }

    public void MarkRunning()
    {
        Progress = 0;
        State = QueueItemState.Running;
    }

    /// <summary>Updates progress (0..1); ignored unless the row is running.</summary>
    public void ReportProgress(double value)
    {
        if (State == QueueItemState.Running)
            Progress = Math.Clamp(value, 0, 1);
    }

    public void MarkDone(string? outputPath)
    {
        OutputPath = outputPath;
        _errorCode = null;
        _errorMessage = null;
        Progress = 1;
        State = QueueItemState.Done;
    }

    public void MarkFailed(ConversionErrorCode? code, string? message)
    {
        _errorCode = code;
        _errorMessage = message;
        IsErrorDetailVisible = false;
        Progress = 0;
        State = QueueItemState.Failed;
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(ErrorDetail));
        OnPropertyChanged(nameof(HasErrorDetail));
    }

    public void MarkCanceled()
    {
        Progress = 0;
        State = QueueItemState.Canceled;
    }

    /// <summary>Back to "Waiting" (clears result and error).</summary>
    public void ResetToWaiting()
    {
        OutputPath = null;
        _errorCode = null;
        _errorMessage = null;
        IsErrorDetailVisible = false;
        Progress = 0;
        State = QueueItemState.Waiting;
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(ErrorDetail));
        OnPropertyChanged(nameof(HasErrorDetail));
    }

    [RelayCommand]
    private void ToggleErrorDetail()
    {
        if (HasErrorDetail)
            IsErrorDetailVisible = !IsErrorDetailVisible;
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes < 1024 * 1024)
            return Math.Max(1, (long)Math.Round(bytes / 1024.0)) + " KB";
        return (bytes / (1024.0 * 1024.0)).ToString("0.#") + " MB";
    }
}
