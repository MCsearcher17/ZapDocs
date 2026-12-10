using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace ZapDocs.App.Localization;

/// <summary>
/// Runtime localization. XAML binds with <c>{Binding [Key], Source={x:Static loc:Loc.Instance}}</c>;
/// changing the culture raises PropertyChanged so every binding refreshes without a restart.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    private static readonly ResourceManager Manager =
        new("ZapDocs.App.Resources.Strings", typeof(Loc).Assembly);

    /// <summary>The UI culture Windows gave us at startup (before any override).</summary>
    public static CultureInfo SystemCulture { get; } = CultureInfo.CurrentUICulture;

    public static Loc Instance { get; } = new();

    private Loc()
    {
        Culture = SystemCulture;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Culture currently used for lookups.</summary>
    public CultureInfo Culture { get; private set; }

    /// <summary>Returns the localized string, or "[Key]" when the key is missing.</summary>
    public string this[string key] => TryGet(key, out var value) ? value : "[" + key + "]";

    /// <summary>Looks a key up without the "[Key]" fallback.</summary>
    public bool TryGet(string key, out string value)
    {
        try
        {
            var text = Manager.GetString(key, Culture);
            if (text != null)
            {
                value = text;
                return true;
            }
        }
        catch (MissingManifestResourceException)
        {
        }
        catch (MissingSatelliteAssemblyException)
        {
        }

        value = string.Empty;
        return false;
    }

    /// <summary>Localized string.Format.</summary>
    public string Format(string key, params object[] args)
    {
        var template = this[key];
        try
        {
            return string.Format(Culture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    /// <summary>Maps the stored language ("tr", "en", null) to a culture.</summary>
    public static CultureInfo ResolveCulture(string? language) => language switch
    {
        "tr" => new CultureInfo("tr-TR"),
        "en" => new CultureInfo("en-US"),
        _ => SystemCulture,
    };

    /// <summary>Switches the UI language and refreshes all bindings.</summary>
    public void SetCulture(CultureInfo culture)
    {
        Culture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
