using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using ZapDocs.App.Models;
using ZapDocs.Core;

namespace ZapDocs.App.Services;

/// <summary>
/// Applies the WPF Fluent theme (Application.ThemeMode) and keeps a small set of app brushes
/// (keys "App...Brush") in sync with light/dark so the XAML can use DynamicResource.
/// </summary>
public static class ThemeService
{
    private static ThemeChoice _current = ThemeChoice.System;
    private static bool _hooked;

    /// <summary>Call once at startup, before any window is created.</summary>
    public static void Initialize(ThemeChoice choice)
    {
        try
        {
            // Make sure the Fluent dictionaries are (re)merged after App.xaml resources were loaded.
            Application.Current.ThemeMode = ThemeMode.None;
        }
        catch (Exception ex)
        {
            Log.Warn("ThemeMode reset failed: " + ex.Message);
        }

        Apply(choice);

        if (!_hooked)
        {
            _hooked = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
    }

    /// <summary>Applies a theme immediately.</summary>
    public static void Apply(ThemeChoice choice)
    {
        _current = choice;
        var app = Application.Current;
        if (app == null)
            return;

        try
        {
            app.ThemeMode = choice switch
            {
                ThemeChoice.Light => ThemeMode.Light,
                ThemeChoice.Dark => ThemeMode.Dark,
                _ => ThemeMode.System,
            };
        }
        catch (Exception ex)
        {
            Log.Warn("Applying ThemeMode failed: " + ex.Message);
        }

        ApplyPalette(IsDark(choice));
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_current != ThemeChoice.System || e.Category != UserPreferenceCategory.General)
            return;

        Application.Current?.Dispatcher.BeginInvoke(new Action(() => ApplyPalette(IsDark(ThemeChoice.System))));
    }

    private static bool IsDark(ThemeChoice choice)
    {
        if (choice == ThemeChoice.Dark) return true;
        if (choice == ThemeChoice.Light) return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void ApplyPalette(bool dark)
    {
        var resources = Application.Current?.Resources;
        if (resources == null)
            return;

        void Set(string key, string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            resources[key] = brush;
        }

        if (dark)
        {
            Set("AppTextPrimaryBrush", "#FFFFFFFF");
            Set("AppTextSecondaryBrush", "#FFC8C8C8");
            Set("AppSurfaceBrush", "#FF2B2B2B");
            Set("AppBorderBrush", "#FF4D4D4D");
            Set("AppAccentBrush", "#FF60CDFF");
            Set("AppAccentSoftBrush", "#2660CDFF");
            Set("AppOnAccentBrush", "#FF000000");
            Set("AppDangerBrush", "#FFFF99A4");
            Set("AppSuccessBrush", "#FF6CCB5F");
            Set("AppWarningBackgroundBrush", "#FF433519");
            Set("AppWarningBorderBrush", "#FF6B5A22");
            Set("AppHoverBrush", "#1AFFFFFF");
        }
        else
        {
            Set("AppTextPrimaryBrush", "#FF1B1B1B");
            Set("AppTextSecondaryBrush", "#FF5F5F5F");
            Set("AppSurfaceBrush", "#FFFFFFFF");
            Set("AppBorderBrush", "#FFCFCFCF");
            Set("AppAccentBrush", "#FF0067C0");
            Set("AppAccentSoftBrush", "#1A0067C0");
            Set("AppOnAccentBrush", "#FFFFFFFF");
            Set("AppDangerBrush", "#FFC42B1C");
            Set("AppSuccessBrush", "#FF0F7B0F");
            Set("AppWarningBackgroundBrush", "#FFFFF4CE");
            Set("AppWarningBorderBrush", "#FFE9D58A");
            Set("AppHoverBrush", "#0F000000");
        }
    }
}
