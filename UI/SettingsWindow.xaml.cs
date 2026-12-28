using System.Windows;
using System.Windows.Controls;
using ViperDesktop.Hardware;
using ViperDesktop.Services;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace ViperDesktop.UI;

public partial class SettingsWindow : Window
{
    private readonly MouseMonitorService _monitor;
    private readonly SettingsService _settings;
    private readonly ThemeService _theme;
    private readonly List<WpfTextBox> _stageInputs = new();
    private bool _loading = true;

    public SettingsWindow(MouseMonitorService monitor, SettingsService settings, ThemeService theme)
    {
        InitializeComponent();

        _monitor = monitor;
        _settings = settings;
        _theme = theme;

        SourceInitialized += (_, _) => ThemeService.ApplyDwmTitleBar(this, _theme.IsDark);
        _theme.ThemeChanged += OnThemeChanged;

        LoadFromSettings();
        LoadFromMouseState(_monitor.CurrentState);
        _loading = false;
    }

    private void OnThemeChanged()
    {
        Dispatcher.BeginInvoke(() => ThemeService.ApplyDwmTitleBar(this, _theme.IsDark));
    }

    protected override void OnClosed(EventArgs e)
    {
        _theme.ThemeChanged -= OnThemeChanged;
        base.OnClosed(e);
    }

    private void LoadFromSettings()
    {
        var s = _settings.Current;
        SelectComboByTag(ThemeCombo, s.Theme.ToString());
        SelectComboByTag(MouseColorCombo, s.MouseColor.ToString());
        SelectComboByTag(TrayStyleCombo, s.TrayStyle.ToString());

        StartupCheck.IsChecked = s.LaunchAtStartup;
        AutoPopupCheck.IsChecked = s.AutoPopupOnConnect;
        AutoHideUnfocusedCheck.IsChecked = s.AutoHideWhenUnfocused;
        HotkeyCheck.IsChecked = s.EnableGlobalHotkey;

        SelectComboByTag(DpiStepCombo, s.DpiStep.ToString());
        SelectComboByTag(AutoHideDelayCombo, s.AutoHideSeconds.ToString());
    }

    private void LoadFromMouseState(MouseState state)
    {
        bool prevLoading = _loading;
        _loading = true;

        var stages = state.DpiStages.Count > 0
            ? state.DpiStages
            : [new DpiStage(1, 400, 400), new DpiStage(2, 800, 800), new DpiStage(3, 1200, 1200), new DpiStage(4, 1600, 1600), new DpiStage(5, 3200, 3200)];

        RebuildStageEditors(stages);

        SaveStagesBtn.IsEnabled = state.IsConnected;
        IdleTimeCombo.IsEnabled = state.IsConnected;
        LowBatCombo.IsEnabled = state.IsConnected;

        SelectClosestNumericCombo(IdleTimeCombo, state.IdleTimeSeconds);
        SelectClosestNumericCombo(LowBatCombo, state.LowBatteryThresholdPercent);

        string modeLabel = state.Mode switch
        {
            ConnectionMode.Wired => "Wired (USB-C)",
            ConnectionMode.Wireless => "Wireless (2.4 GHz)",
            ConnectionMode.Sleeping => "Sleeping",
            _ => "Disconnected"
        };

        DeviceInfoLine1.Text = $"Razer Viper V4 Pro · {modeLabel}";
        string fw = string.IsNullOrEmpty(state.FirmwareVersion) ? "--" : state.FirmwareVersion;
        string sn = string.IsNullOrEmpty(state.SerialNumber) ? "--" : state.SerialNumber;
        DeviceInfoLine2.Text = $"Firmware {fw}  ·  Serial {sn}";

        _loading = prevLoading;
    }

    private void RebuildStageEditors(IReadOnlyList<DpiStage> stages)
    {
        StageEditorsPanel.Children.Clear();
        _stageInputs.Clear();

        for (int i = 0; i < stages.Count; i++)
        {
            int idx = i + 1;
            var grid = new Grid { Margin = new Thickness(0, i == 0 ? 0 : 8, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var lbl = new TextBlock
            {
                Text = $"Stage {idx}" + (idx == _monitor.CurrentState.ActiveDpiStage ? " (Active)" : ""),
                FontSize = 12.5,
                FontWeight = idx == _monitor.CurrentState.ActiveDpiStage ? FontWeights.SemiBold : FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "MainTextBrush");

            var tb = new WpfTextBox
            {
                Text = stages[i].DpiX.ToString(),
                Width = 100,
                Height = 28,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Right,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 8, 0),
                MaxLength = 5
            };
            tb.SetResourceReference(WpfTextBox.BackgroundProperty, "ControlBgBrush");
            tb.SetResourceReference(WpfTextBox.ForegroundProperty, "MainTextBrush");
            tb.SetResourceReference(WpfTextBox.CaretBrushProperty, "MainTextBrush");
            tb.SetResourceReference(WpfTextBox.BorderBrushProperty, "ControlBorderBrush");

            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(tb, 1);
            grid.Children.Add(lbl);
            grid.Children.Add(tb);

            StageEditorsPanel.Children.Add(grid);
            _stageInputs.Add(tb);
        }

        AddStageBtn.IsEnabled = _stageInputs.Count < RazerViperHid.MaxDpiStages;
        RemoveStageBtn.IsEnabled = _stageInputs.Count > 1;
    }

    private void OnAppearanceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;

        var themeMode = Enum.TryParse<AppThemeMode>(GetSelectedTag(ThemeCombo), out var tm) ? tm : AppThemeMode.System;
        var mouseColor = Enum.TryParse<MouseColorway>(GetSelectedTag(MouseColorCombo), out var mc) ? mc : MouseColorway.Black;
        var trayStyle = Enum.TryParse<TrayBadgeStyle>(GetSelectedTag(TrayStyleCombo), out var ts) ? ts : TrayBadgeStyle.BatteryPercent;

        _settings.Update(s =>
        {
            s.Theme = themeMode;
            s.MouseColor = mouseColor;
            s.TrayStyle = trayStyle;
        });
        _theme.SetMode(themeMode);
    }

    private void OnBehaviorChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;

        int dpiStep = int.TryParse(GetSelectedTag(DpiStepCombo), out int ds) ? ds : 50;
        int autoHideSec = int.TryParse(GetSelectedTag(AutoHideDelayCombo), out int ah) ? ah : 8;

        _settings.Update(s =>
        {
            s.LaunchAtStartup = StartupCheck.IsChecked == true;
            s.AutoPopupOnConnect = AutoPopupCheck.IsChecked == true;
            s.AutoHideWhenUnfocused = AutoHideUnfocusedCheck.IsChecked == true;
            s.EnableGlobalHotkey = HotkeyCheck.IsChecked == true;
            s.DpiStep = dpiStep;
            s.AutoHideSeconds = autoHideSec;
        });
    }

    private void OnAddStageClick(object sender, RoutedEventArgs e)
    {
        if (_stageInputs.Count >= RazerViperHid.MaxDpiStages) return;
        var list = ReadCurrentStageInputs();
        int lastDpi = list.Count > 0 ? list[^1].DpiX : 1600;
        int nextDpi = Math.Clamp(lastDpi * 2, RazerViperHid.MinDpi, RazerViperHid.MaxDpi);
        list.Add(new DpiStage(list.Count + 1, nextDpi, nextDpi));
        RebuildStageEditors(list);
    }

    private void OnRemoveStageClick(object sender, RoutedEventArgs e)
    {
        if (_stageInputs.Count <= 1) return;
        var list = ReadCurrentStageInputs();
        list.RemoveAt(list.Count - 1);
        RebuildStageEditors(list);
    }

    private async void OnSaveStagesClick(object sender, RoutedEventArgs e)
    {
        var stages = ReadCurrentStageInputs();
        if (stages.Count == 0) return;

        int active = Math.Clamp(_monitor.CurrentState.ActiveDpiStage, 1, stages.Count);
        SaveStagesBtn.IsEnabled = false;
        bool ok = await _monitor.SaveDpiStagesAsync(active, stages);
        SaveStagesBtn.IsEnabled = _monitor.CurrentState.IsConnected;

        StagesStatusText.Text = ok ? "Saved directly to mouse onboard memory." : "Could not write to mouse. Make sure it is awake.";
        StagesStatusText.Visibility = Visibility.Visible;
        LoadFromMouseState(_monitor.CurrentState);
    }

    private async void OnHardwarePowerChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !_monitor.CurrentState.IsConnected) return;

        if (sender == IdleTimeCombo && int.TryParse(GetSelectedTag(IdleTimeCombo), out int idleSec))
        {
            await _monitor.SetIdleTimeSecondsAsync(idleSec);
        }
        else if (sender == LowBatCombo && int.TryParse(GetSelectedTag(LowBatCombo), out int pct))
        {
            await _monitor.SetLowBatteryThresholdAsync(pct);
        }
    }

    private async void OnRefreshHardwareClick(object sender, RoutedEventArgs e)
    {
        var state = await _monitor.RefreshNowAsync(suppressConnectPopup: true);
        LoadFromMouseState(state);
    }

    private List<DpiStage> ReadCurrentStageInputs()
    {
        var list = new List<DpiStage>(_stageInputs.Count);
        for (int i = 0; i < _stageInputs.Count; i++)
        {
            int val = int.TryParse(_stageInputs[i].Text.Trim(), out int parsed) ? parsed : 800;
            val = Math.Clamp(val, RazerViperHid.MinDpi, RazerViperHid.MaxDpi);
            list.Add(new DpiStage(i + 1, val, val));
        }
        return list;
    }

    private static string? GetSelectedTag(System.Windows.Controls.ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString();

    private static void SelectComboByTag(System.Windows.Controls.ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private static void SelectClosestNumericCombo(System.Windows.Controls.ComboBox combo, int value)
    {
        ComboBoxItem? best = null;
        int bestDiff = int.MaxValue;
        foreach (ComboBoxItem item in combo.Items)
        {
            if (int.TryParse(item.Tag?.ToString(), out int v))
            {
                int diff = Math.Abs(v - value);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    best = item;
                }
            }
        }
        if (best is not null) combo.SelectedItem = best;
    }
}
