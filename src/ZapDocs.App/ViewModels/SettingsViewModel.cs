using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ZapDocs.App.Localization;
using ZapDocs.App.Models;
using ZapDocs.App.Services;
using ZapDocs.Core;

namespace ZapDocs.App.ViewModels;

/// <summary>
/// Backs the settings window. Theme and language are applied immediately as a preview;
/// Cancel (or closing the window) reverts them.
/// </summary>
public partial class SettingsViewModel : ObservableObject
{
    private const string SystemLanguage = "system";

    private readonly AppSettings _original;
    private readonly DialogService _dialogs;
    private readonly Action<AppSettings> _onSave;
    private bool _saved;

    public SettingsViewModel(AppSettings current, DialogService dialogs, Action<AppSettings> onSave)
    {
        _original = current.Clone();
        _dialogs = dialogs;
        _onSave = onSave;

        ThemeOptions =
        [
            new OptionItem<ThemeChoice>(ThemeChoice.System, "Settings_Theme_System"),
            new OptionItem<ThemeChoice>(ThemeChoice.Light, "Settings_Theme_Light"),
            new OptionItem<ThemeChoice>(ThemeChoice.Dark, "Settings_Theme_Dark"),
        ];
        LanguageOptions =
        [
            new OptionItem<string>(SystemLanguage, "Settings_Language_System"),
            new OptionItem<string>("tr", "Settings_Language_Turkish"),
            new OptionItem<string>("en", "Settings_Language_English"),
        ];
        EngineOptions =
        [
            new OptionItem<EnginePreference>(EnginePreference.Auto, "Settings_Engine_Auto"),
            new OptionItem<EnginePreference>(EnginePreference.WordOnly, "Settings_Engine_WordOnly"),
            new OptionItem<EnginePreference>(EnginePreference.BuiltInOnly, "Settings_Engine_BuiltInOnly"),
        ];

        // Assign the backing fields directly so no preview is triggered while loading.
        _theme = current.Theme;
        _language = current.Language ?? SystemLanguage;
        _engine = current.EnginePreference;
        _useSourceFolder = current.UseSourceFolder;
        _outputDirectory = current.OutputDirectory;
    }

    /// <summary>Raised with true after Save, false after Cancel.</summary>
    public event EventHandler<bool>? CloseRequested;

    public IReadOnlyList<OptionItem<ThemeChoice>> ThemeOptions { get; }
    public IReadOnlyList<OptionItem<string>> LanguageOptions { get; }
    public IReadOnlyList<OptionItem<EnginePreference>> EngineOptions { get; }

    [ObservableProperty]
    private ThemeChoice _theme;

    /// <summary>"system", "tr" or "en".</summary>
    [ObservableProperty]
    private string _language;

    [ObservableProperty]
    private EnginePreference _engine;

    [ObservableProperty]
    private bool _useSourceFolder;

    [ObservableProperty]
    private string? _outputDirectory;

    public string OutputDirectoryDisplay =>
        string.IsNullOrWhiteSpace(OutputDirectory) ? Loc.Instance["Output_NotChosen"] : OutputDirectory;

    public string VersionText
    {
        get
        {
            var assembly = Assembly.GetEntryAssembly() ?? typeof(SettingsViewModel).Assembly;
            var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                          ?? assembly.GetName().Version?.ToString()
                          ?? "1.0.0";
            var plus = version.IndexOf('+');
            if (plus > 0)
                version = version.Substring(0, plus);
            return Loc.Instance.Format("Settings_Version", version);
        }
    }

    partial void OnThemeChanged(ThemeChoice value) => ThemeService.Apply(value);

    partial void OnLanguageChanged(string value)
    {
        Loc.Instance.SetCulture(Loc.ResolveCulture(value == SystemLanguage ? null : value));
        OnPropertyChanged(nameof(OutputDirectoryDisplay));
        OnPropertyChanged(nameof(VersionText));
    }

    partial void OnOutputDirectoryChanged(string? value) => OnPropertyChanged(nameof(OutputDirectoryDisplay));

    [RelayCommand]
    private void ChooseFolder()
    {
        var folder = _dialogs.PickFolder(OutputDirectory);
        if (folder == null)
            return;
        OutputDirectory = folder;
        UseSourceFolder = false;
    }

    [RelayCommand]
    private void OpenLogs()
    {
        try
        {
            Directory.CreateDirectory(Log.Directory);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not create log folder: " + ex.Message);
        }
        ShellService.OpenFolder(Log.Directory);
    }

    [RelayCommand]
    private void Save()
    {
        var settings = new AppSettings
        {
            Theme = Theme,
            Language = Language == SystemLanguage ? null : Language,
            UseSourceFolder = UseSourceFolder,
            OutputDirectory = string.IsNullOrWhiteSpace(OutputDirectory) ? null : OutputDirectory,
            EnginePreference = Engine,
        };
        // A custom folder without a path makes no sense: fall back to "same folder".
        if (!settings.UseSourceFolder && settings.OutputDirectory == null)
            settings.UseSourceFolder = true;

        _saved = true;
        _onSave(settings);
        CloseRequested?.Invoke(this, true);
    }

    [RelayCommand]
    private void Cancel()
    {
        RevertPreview();
        CloseRequested?.Invoke(this, false);
    }

    /// <summary>Restores the theme and language that were active when the window opened (no-op after Save).</summary>
    public void RevertPreview()
    {
        if (_saved)
            return;
        ThemeService.Apply(_original.Theme);
        Loc.Instance.SetCulture(Loc.ResolveCulture(_original.Language));
    }
}
