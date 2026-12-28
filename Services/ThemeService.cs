using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using MediaColor = System.Windows.Media.Color;

namespace ViperDesktop.Services;

/// <summary>
/// Faithful recreation of AirPodsDesktop's Theme.cpp palette (Light, Dark, System)
/// with live Windows theme tracking and DWM immersive dark title bar support.
/// </summary>
public sealed class ThemeService : IDisposable
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public bool IsDark { get; private set; }
    public bool IsSystemTaskbarDark { get; private set; }
    public AppThemeMode Mode { get; private set; } = AppThemeMode.System;

    public event Action? ThemeChanged;

    public ThemeService()
    {
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Refresh(AppThemeMode.System, notify: false);
    }

    public void SetMode(AppThemeMode mode)
    {
        Refresh(mode, notify: true);
    }

    public void Refresh(AppThemeMode mode, bool notify = true)
    {
        Mode = mode;
        var (appsDark, systemDark) = ReadWindowsTheme();
        IsSystemTaskbarDark = systemDark;

        bool resolvedDark = mode switch
        {
            AppThemeMode.Light => false,
            AppThemeMode.Dark => true,
            _ => appsDark
        };

        bool changed = resolvedDark != IsDark || notify;
        IsDark = resolvedDark;

        ApplyResources(IsDark);

        if (changed)
            ThemeChanged?.Invoke();
    }

    public static void ApplyDwmTitleBar(Window window, bool dark)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        int val = dark ? 1 : 0;
        if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref val, sizeof(int)) != 0)
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref val, sizeof(int));
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Refresh(Mode, notify: true));
        }
    }

    private static (bool AppsDark, bool SystemDark) ReadWindowsTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            bool appsDark = (int)(key?.GetValue("AppsUseLightTheme", 1) ?? 1) == 0;
            bool sysDark = (int)(key?.GetValue("SystemUsesLightTheme", 1) ?? 1) == 0;
            return (appsDark, sysDark);
        }
        catch
        {
            return (true, true);
        }
    }

    private static void ApplyResources(bool dark)
    {
        var res = System.Windows.Application.Current?.Resources;
        if (res is null) return;

        // Exact AirPodsDesktop light/dark token values from Theme.cpp
        if (!dark)
        {
            SetBrush(res, "MainSurfaceBrush", "#FFFFFF");
            SetBrush(res, "MainBorderBrush", "#18000000");
            SetBrush(res, "MainTextBrush", "#1B1B1B");
            SetBrush(res, "MainTextSecondaryBrush", "#6E6E73");
            SetBrush(res, "MainTextMutedBrush", "#8E8E93");
            SetBrush(res, "CloseBgBrush", "#EEEEEF");
            SetBrush(res, "CloseHoverBrush", "#E4E4E5");
            SetBrush(res, "ClosePressedBrush", "#DADADB");
            SetBrush(res, "CloseGlyphBrush", "#838387");
            SetBrush(res, "SectionSurfaceBrush", "#F5F5F7");
            SetBrush(res, "SectionBorderBrush", "#E5E5EA");
            SetBrush(res, "PillTrackBrush", "#E9E9ED");
            SetBrush(res, "PillActiveBrush", "#FFFFFF");
            SetBrush(res, "PillActiveTextBrush", "#1B1B1B");
            SetBrush(res, "PillHoverBrush", "#DCDCE2");
            SetBrush(res, "PillTextBrush", "#5E5E63");
            SetBrush(res, "ControlBgBrush", "#FFFFFF");
            SetBrush(res, "ControlHoverBrush", "#EBEBF0");
            SetBrush(res, "ControlBorderBrush", "#D1D1D6");
            SetBrush(res, "BatteryBorderBrush", "#8E8E93");
            SetBrush(res, "WindowBgBrush", "#F5F5F7");
            SetBrush(res, "SettingsCardBgBrush", "#FFFFFF");
            SetBrush(res, "SettingsCardBorderBrush", "#D9D9DD");
            SetBrush(res, "SeparatorBrush", "#E5E5EA");
            SetColor(res, "MouseGlowColor", "#14000000");
            SetColor(res, "CardShadowColor", "#000000");
            res["CardShadowOpacity"] = 0.16;
        }
        else
        {
            SetBrush(res, "MainSurfaceBrush", "#1C1C1E");
            SetBrush(res, "MainBorderBrush", "#22FFFFFF");
            SetBrush(res, "MainTextBrush", "#F2F2F7");
            SetBrush(res, "MainTextSecondaryBrush", "#A1A1A6");
            SetBrush(res, "MainTextMutedBrush", "#636366");
            SetBrush(res, "CloseBgBrush", "#2C2C2E");
            SetBrush(res, "CloseHoverBrush", "#3A3A3C");
            SetBrush(res, "ClosePressedBrush", "#48484A");
            SetBrush(res, "CloseGlyphBrush", "#A1A1A6");
            SetBrush(res, "SectionSurfaceBrush", "#252528");
            SetBrush(res, "SectionBorderBrush", "#323236");
            SetBrush(res, "PillTrackBrush", "#19191B");
            SetBrush(res, "PillActiveBrush", "#3A3A3F");
            SetBrush(res, "PillActiveTextBrush", "#FFFFFF");
            SetBrush(res, "PillHoverBrush", "#2E2E32");
            SetBrush(res, "PillTextBrush", "#98989F");
            SetBrush(res, "ControlBgBrush", "#2C2C2E");
            SetBrush(res, "ControlHoverBrush", "#3A3A3C");
            SetBrush(res, "ControlBorderBrush", "#48484A");
            SetBrush(res, "BatteryBorderBrush", "#6E6E73");
            SetBrush(res, "WindowBgBrush", "#1C1C1E");
            SetBrush(res, "SettingsCardBgBrush", "#2C2C2E");
            SetBrush(res, "SettingsCardBorderBrush", "#3A3A3C");
            SetBrush(res, "SeparatorBrush", "#38383A");
            SetColor(res, "MouseGlowColor", "#2834C759");
            SetColor(res, "CardShadowColor", "#000000");
            res["CardShadowOpacity"] = 0.48;
        }

        // Shared Apple iOS status accents
        SetBrush(res, "BatteryNormalBrush", "#34C759");
        SetBrush(res, "BatteryMediumBrush", "#FF9F0A");
        SetBrush(res, "BatteryAlarmBrush", "#FF3B30");
        SetBrush(res, "AccentGreenBrush", "#34C759");
        SetBrush(res, "HyperPollAccentBrush", dark ? "#30D158" : "#248A3D");
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        var color = (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        res[key] = brush;
    }

    private static void SetColor(ResourceDictionary res, string key, string hex)
    {
        res[key] = (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(hex);
    }

    public void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }
}
