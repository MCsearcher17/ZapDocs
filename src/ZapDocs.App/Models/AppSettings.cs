using ZapDocs.Core;

namespace ZapDocs.App.Models;

/// <summary>Color theme the user picked in the settings.</summary>
public enum ThemeChoice
{
    /// <summary>Follow the Windows setting.</summary>
    System,
    Light,
    Dark,
}

/// <summary>User settings persisted as JSON in %AppData%\ZapDocs\settings.json.</summary>
public sealed class AppSettings
{
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;

    /// <summary>"tr", "en" or null (= follow Windows).</summary>
    public string? Language { get; set; }

    /// <summary>True = write results next to the source file.</summary>
    public bool UseSourceFolder { get; set; } = true;

    /// <summary>Custom output folder, used when <see cref="UseSourceFolder"/> is false.</summary>
    public string? OutputDirectory { get; set; }

    public EnginePreference EnginePreference { get; set; } = EnginePreference.Auto;

    public AppSettings Clone()
    {
        var copy = new AppSettings();
        copy.CopyFrom(this);
        return copy;
    }

    public void CopyFrom(AppSettings other)
    {
        Theme = other.Theme;
        Language = other.Language;
        UseSourceFolder = other.UseSourceFolder;
        OutputDirectory = other.OutputDirectory;
        EnginePreference = other.EnginePreference;
    }

    /// <summary>Replaces invalid values (hand-edited file) with defaults.</summary>
    public void Normalize()
    {
        if (!Enum.IsDefined(Theme))
            Theme = ThemeChoice.System;
        if (!Enum.IsDefined(EnginePreference))
            EnginePreference = EnginePreference.Auto;

        Language = Language?.Trim().ToLowerInvariant() switch
        {
            "tr" => "tr",
            "en" => "en",
            _ => null,
        };

        if (string.IsNullOrWhiteSpace(OutputDirectory))
            OutputDirectory = null;
    }
}
