using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ZapDocs.App.Localization;

namespace ZapDocs.App.ViewModels;

/// <summary>An entry of a settings ComboBox whose display text follows the UI language live.</summary>
public sealed class OptionItem<T> : ObservableObject
{
    private readonly string _key;

    public OptionItem(T value, string key)
    {
        Value = value;
        _key = key;
        // Weak subscription: the settings window is short-lived but Loc.Instance lives forever.
        PropertyChangedEventManager.AddHandler(Loc.Instance, OnLocChanged, "Item[]");
    }

    public T Value { get; }

    public string DisplayName => Loc.Instance[_key];

    private void OnLocChanged(object? sender, PropertyChangedEventArgs e) =>
        OnPropertyChanged(nameof(DisplayName));
}
