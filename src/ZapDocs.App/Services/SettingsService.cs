using System.Text.Json;
using System.Text.Json.Serialization;
using ZapDocs.App.Models;
using ZapDocs.Core;

namespace ZapDocs.App.Services;

/// <summary>Loads and saves <see cref="AppSettings"/>. Never throws.</summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public SettingsService(string? filePath = null)
    {
        FilePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZapDocs", "settings.json");
    }

    public string FilePath { get; }

    /// <summary>Returns the stored settings, or defaults when the file is missing or corrupt.</summary>
    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return new AppSettings();

            var json = File.ReadAllText(FilePath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
            settings.Normalize();
            return settings;
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read settings '{FilePath}', using defaults: {ex.Message}");
            return new AppSettings();
        }
    }

    /// <summary>Writes the settings atomically; failures are only logged.</summary>
    public void Save(AppSettings settings)
    {
        try
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not save settings '{FilePath}': {ex.Message}");
        }
    }
}
