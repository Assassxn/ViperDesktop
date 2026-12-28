using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace ViperDesktop.Services;

public enum AppThemeMode
{
    System,
    Light,
    Dark
}

public enum TrayBadgeStyle
{
    BatteryPercent,
    BatteryIcon,
    MouseIcon
}

public enum MouseColorway
{
    Black,
    White
}

public sealed class AppSettings
{
    public AppThemeMode Theme { get; set; } = AppThemeMode.System;
    public MouseColorway MouseColor { get; set; } = MouseColorway.Black;
    public TrayBadgeStyle TrayStyle { get; set; } = TrayBadgeStyle.BatteryPercent;
    public bool AutoPopupOnConnect { get; set; } = true;
    public bool AutoHideWhenUnfocused { get; set; } = true;
    public int AutoHideSeconds { get; set; } = 8; // 0 = never auto-hide
    public int PollIntervalSeconds { get; set; } = 20;
    public int DpiStep { get; set; } = 50;
    public bool EnableGlobalHotkey { get; set; } = true;
    public bool LaunchAtStartup { get; set; } = false;
}

public sealed class SettingsService
{
    private const string StartupRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "ViperDesktop";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _settingsPath;

    public AppSettings Current { get; private set; }
    public event Action? Changed;

    public SettingsService()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ViperDesktop");
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
        Current = Load();
        Current.LaunchAtStartup = IsStartupEnabled();
    }

    public void Update(Action<AppSettings> mutator)
    {
        mutator(Current);
        Save();
        ApplyStartupSetting(Current.LaunchAtStartup);
        Changed?.Invoke();
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                string json = File.ReadAllText(_settingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                    return loaded;
            }
        }
        catch
        {
            // Fall back to defaults on corrupt settings file
        }
        return new AppSettings();
    }

    private void Save()
    {
        try
        {
            string json = JsonSerializer.Serialize(Current, JsonOptions);
            File.WriteAllText(_settingsPath, json);
        }
        catch
        {
            // Best-effort persistence
        }
    }

    private static bool IsStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRunKey, false);
            return key?.GetValue(StartupValueName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }

    private static void ApplyStartupSetting(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRunKey, true);
            if (key is null) return;

            if (enable)
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                    key.SetValue(StartupValueName, $"\"{exe}\" --minimized");
            }
            else
            {
                key.DeleteValue(StartupValueName, false);
            }
        }
        catch
        {
            // Best-effort registry access
        }
    }
}
