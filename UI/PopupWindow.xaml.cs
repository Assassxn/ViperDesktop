using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ViperDesktop.Hardware;
using ViperDesktop.Services;
using MediaBrush = System.Windows.Media.Brush;
using WpfButton = System.Windows.Controls.Button;

namespace ViperDesktop.UI;

public partial class PopupWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const double ScreenEdgeMargin = 16.0;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    private readonly MouseMonitorService _monitor;
    private readonly SettingsService _settings;
    private readonly ThemeService _theme;
    private readonly DispatcherTimer _autoHideTimer;
    private readonly Dictionary<int, WpfButton> _pollButtons = new();

    private MouseState _state = MouseState.Disconnected();
    private bool _isShown;
    private bool _isHiding;
    private bool _isHovering;
    private bool _isEditingDpi;
    private bool _suppressDeactivateHide;
    private double _targetTop;
    private double _offscreenTop;

    public event Action? SettingsRequested;

    public PopupWindow(MouseMonitorService monitor, SettingsService settings, ThemeService theme)
    {
        InitializeComponent();

        _monitor = monitor;
        _settings = settings;
        _theme = theme;

        _autoHideTimer = new DispatcherTimer();
        _autoHideTimer.Tick += (_, _) =>
        {
            _autoHideTimer.Stop();
            if (!_isHovering && !_isEditingDpi)
                HideAnimated();
        };

        BuildPollingRateButtons();
        ApplyMouseImage();
        ApplyThemeVisuals();

        _settings.Changed += () => Dispatcher.BeginInvoke(ApplyMouseImage);
        _theme.ThemeChanged += () => Dispatcher.BeginInvoke(() =>
        {
            ApplyThemeVisuals();
            UpdateState(_state);
        });
    }

    private void ApplyThemeVisuals()
    {
        CardShadow.Opacity = _theme.IsDark ? 0.48 : 0.16;
        MouseGlowStop.Color = _theme.IsDark
            ? System.Windows.Media.Color.FromArgb(0x28, 0x34, 0xC7, 0x59)
            : System.Windows.Media.Color.FromArgb(0x14, 0x00, 0x00, 0x00);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Hide from Alt+Tab like AirPodsDesktop's Qt::Tool flag
        var hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW);
    }

    public void UpdateState(MouseState state)
    {
        _state = state;

        DeviceTitleText.Text = state.DeviceName;

        switch (state.Mode)
        {
            case ConnectionMode.Wired:
                ConnectionSubtitleText.Text = "Wired · USB-C";
                SetStatusDot("AccentGreenBrush");
                MouseImage.Opacity = 1.0;
                ControlsPanel.IsEnabled = true;
                ReconnectButton.Visibility = Visibility.Collapsed;
                break;

            case ConnectionMode.Wireless:
                ConnectionSubtitleText.Text = "Wireless · 2.4 GHz";
                SetStatusDot("AccentGreenBrush");
                MouseImage.Opacity = 1.0;
                ControlsPanel.IsEnabled = true;
                ReconnectButton.Visibility = Visibility.Collapsed;
                break;

            case ConnectionMode.Sleeping:
                ConnectionSubtitleText.Text = "Sleeping · Move mouse to wake";
                SetStatusDot("BatteryMediumBrush");
                MouseImage.Opacity = 0.48;
                ControlsPanel.IsEnabled = true;
                ReconnectButton.Visibility = Visibility.Visible;
                break;

            default:
                ConnectionSubtitleText.Text = "Not Connected";
                SetStatusDot("MainTextMutedBrush");
                MouseImage.Opacity = 0.42;
                ControlsPanel.IsEnabled = true;
                ReconnectButton.Visibility = Visibility.Visible;
                break;
        }

        string? batOverride = state.Mode == ConnectionMode.Sleeping ? "Sleeping" : "--%";
        BatteryWidget.UpdateBattery(state.BatteryPercent, state.IsCharging, state.IsConnected, batOverride);

        // DPI section
        bool interactive = state.IsConnected;
        DpiMinusBtn.IsEnabled = interactive;
        DpiPlusBtn.IsEnabled = interactive;
        DpiStagesGrid.IsEnabled = interactive;
        DpiStagesGrid.Opacity = interactive ? 1.0 : 0.45;
        PollingRateGrid.IsEnabled = interactive;
        PollingRateGrid.Opacity = interactive ? 1.0 : 0.45;

        if (interactive)
        {
            if (!_isEditingDpi)
                DpiValueText.Text = state.CurrentDpiX > 0 ? state.CurrentDpiX.ToString() : "--";

            if (state.DpiStages.Count > 0)
            {
                StageBadge.Visibility = Visibility.Visible;
                StageBadgeText.Text = $"Stage {state.ActiveDpiStage}/{state.DpiStages.Count}";
                RebuildDpiStageButtons(state.DpiStages, state.ActiveDpiStage);
            }
            else
            {
                StageBadge.Visibility = Visibility.Collapsed;
                DpiStagesGrid.Children.Clear();
            }

            PollingRateValueText.Text = state.PollingRateHz > 0 ? $"{state.PollingRateHz} Hz" : "-- Hz";
            string pollColorKey = state.PollingRateHz >= 2000 ? "HyperPollAccentBrush" : "MainTextBrush";
            if (System.Windows.Application.Current?.TryFindResource(pollColorKey) is MediaBrush pb)
                PollingRateValueText.Foreground = pb;

            UpdatePollingRateSelection(state.PollingRateHz);
        }
        else
        {
            DpiValueText.Text = "--";
            StageBadge.Visibility = Visibility.Collapsed;
            PollingRateValueText.Text = "-- Hz";
            if (DpiStagesGrid.Children.Count == 0)
            {
                RebuildDpiStageButtons(
                    [new(1, 400, 400), new(2, 800, 800), new(3, 1200, 1200), new(4, 1600, 1600), new(5, 3200, 3200)],
                    0);
            }
            UpdatePollingRateSelection(0);
        }
    }

    public void TogglePopup()
    {
        if (_isShown && !_isHiding)
            HideAnimated();
        else
            ShowAnimated(activate: true);
    }

    public void ShowAnimated(bool activate)
    {
        _isHiding = false;
        _autoHideTimer.Stop();

        // Trigger fresh live hardware poll immediately so data is always up-to-date
        _ = _monitor.RefreshNowAsync(suppressConnectPopup: true);

        // Compute screen geometry on the active monitor under the cursor (AirPodsDesktop behavior)
        PositionForCurrentScreen();

        ShowActivated = activate;

        if (!_isShown)
        {
            BeginAnimation(TopProperty, null);
            BeginAnimation(OpacityProperty, null);
            Top = _offscreenTop;
            Opacity = 0;

            if (!IsVisible)
            {
                Show();
                ApplyNoActivateStyle(!activate);
            }
            else
            {
                ApplyNoActivateStyle(!activate);
            }

            _isShown = true;

            var slideIn = new DoubleAnimation
            {
                From = _offscreenTop,
                To = _targetTop,
                Duration = TimeSpan.FromMilliseconds(460),
                EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5.0 }
            };

            var fadeIn = new DoubleAnimation
            {
                From = 0.0,
                To = 1.0,
                Duration = TimeSpan.FromMilliseconds(220),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            BeginAnimation(TopProperty, slideIn);
            BeginAnimation(OpacityProperty, fadeIn);
        }

        if (activate)
        {
            ApplyNoActivateStyle(false);
            Activate();
        }

        RestartAutoHideTimer(!activate);
    }

    public void HideAnimated()
    {
        if (!_isShown || _isHiding)
            return;

        CommitOrCancelDpiEdit(commit: false);
        _isHiding = true;
        _autoHideTimer.Stop();

        var slideOut = new DoubleAnimation
        {
            To = _offscreenTop,
            Duration = TimeSpan.FromMilliseconds(240),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        slideOut.Completed += (_, _) =>
        {
            if (_isHiding)
            {
                _isShown = false;
                _isHiding = false;
                Hide();
            }
        };

        var fadeOut = new DoubleAnimation
        {
            To = 0.0,
            Duration = TimeSpan.FromMilliseconds(200),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };

        BeginAnimation(TopProperty, slideOut);
        BeginAnimation(OpacityProperty, fadeOut);
    }

    private void PositionForCurrentScreen()
    {
        var cursor = System.Windows.Forms.Cursor.Position;
        var screen = System.Windows.Forms.Screen.FromPoint(cursor);
        var workPx = screen.WorkingArea;
        var boundsPx = screen.Bounds;

        // Resolve Per-Monitor DPI scaling factor cleanly
        double scaleX = 1.0, scaleY = 1.0;
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            scaleX = source.CompositionTarget.TransformToDevice.M11;
            scaleY = source.CompositionTarget.TransformToDevice.M22;
        }
        else
        {
            using var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero);
            scaleX = g.DpiX / 96.0;
            scaleY = g.DpiY / 96.0;
        }

        // Force measure if not yet rendered so ActualHeight is exact
        if (ActualHeight < 100)
        {
            Measure(new System.Windows.Size(Width, double.PositiveInfinity));
            Arrange(new Rect(0, 0, Width, DesiredSize.Height));
        }

        double windowW = Width;
        double windowH = ActualHeight > 100 ? ActualHeight : DesiredSize.Height;

        double workRight = workPx.Right / scaleX;
        double workBottom = workPx.Bottom / scaleY;
        double screenBottom = boundsPx.Bottom / scaleY;

        // Account for the 28px/30px transparent shadow gutter around MainCard
        Left = workRight - windowW + 28.0 - ScreenEdgeMargin;
        _targetTop = workBottom - windowH + 30.0 - ScreenEdgeMargin;
        _offscreenTop = screenBottom + 6.0;
    }

    private void ApplyNoActivateStyle(bool noActivate)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        if (noActivate)
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        else
            SetWindowLong(hwnd, GWL_EXSTYLE, (exStyle | WS_EX_TOOLWINDOW) & ~WS_EX_NOACTIVATE);
    }

    private void RestartAutoHideTimer(bool forceStart = false)
    {
        _autoHideTimer.Stop();
        int seconds = _settings.Current.AutoHideSeconds;
        if (seconds <= 0) return;

        if (forceStart || (_settings.Current.AutoHideWhenUnfocused && !IsActive))
        {
            _autoHideTimer.Interval = TimeSpan.FromSeconds(seconds);
            _autoHideTimer.Start();
        }
    }

    private void ApplyMouseImage()
    {
        string asset = _settings.Current.MouseColor == MouseColorway.White
            ? "pack://application:,,,/Assets/Images/viper_v4_pro_white.png"
            : "pack://application:,,,/Assets/Images/viper_v4_pro_black.png";

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(asset, UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            MouseImage.Source = bmp;
        }
        catch
        {
            // Keep existing image if load fails
        }
    }

    private void SetStatusDot(string brushKey)
    {
        if (System.Windows.Application.Current?.TryFindResource(brushKey) is MediaBrush brush)
            StatusDot.Fill = brush;
    }

    private void BuildPollingRateButtons()
    {
        PollingRateGrid.Children.Clear();
        _pollButtons.Clear();

        var style = (Style)FindResource("SegmentedPillButton");
        foreach (int hz in RazerViperHid.SupportedPollingRates)
        {
            string label = hz >= 1000 ? $"{hz / 1000}K" : hz.ToString();
            int capturedHz = hz;
            var btn = new WpfButton
            {
                Content = label,
                Style = style,
                ToolTip = $"{hz} Hz Polling Rate"
            };
            btn.Click += async (_, _) => await OnPollingRateClickedAsync(capturedHz);
            _pollButtons[hz] = btn;
            PollingRateGrid.Children.Add(btn);
        }
    }

    private void UpdatePollingRateSelection(int activeHz)
    {
        foreach (var (hz, btn) in _pollButtons)
        {
            btn.Tag = hz == activeHz ? "Active" : null;
        }
    }

    private void RebuildDpiStageButtons(IReadOnlyList<DpiStage> stages, int activeStage)
    {
        DpiStagesGrid.Children.Clear();
        DpiStagesGrid.Columns = Math.Max(1, stages.Count);

        var style = (Style)FindResource("SegmentedPillButton");
        for (int i = 0; i < stages.Count; i++)
        {
            int stageNum = i + 1;
            var st = stages[i];
            string label = st.DpiX >= 10000 ? $"{st.DpiX / 1000.0:0.#}K" : st.DpiX.ToString();
            var btn = new WpfButton
            {
                Content = label,
                Style = style,
                Tag = stageNum == activeStage ? "Active" : null,
                ToolTip = $"Stage {stageNum}: {st.DpiX} DPI"
            };
            btn.Click += async (_, _) => await OnDpiStageClickedAsync(stageNum);
            DpiStagesGrid.Children.Add(btn);
        }
    }

    private async Task OnDpiStageClickedAsync(int stageNum)
    {
        if (!_state.IsConnected || stageNum < 1 || stageNum > _state.DpiStages.Count)
            return;

        // Optimistic instant visual feedback
        var targetStage = _state.DpiStages[stageNum - 1];
        DpiValueText.Text = targetStage.DpiX.ToString();
        StageBadgeText.Text = $"Stage {stageNum}/{_state.DpiStages.Count}";
        for (int i = 0; i < DpiStagesGrid.Children.Count; i++)
        {
            if (DpiStagesGrid.Children[i] is WpfButton b)
                b.Tag = (i + 1) == stageNum ? "Active" : null;
        }

        await _monitor.SelectDpiStageAsync(stageNum);
    }

    private async Task OnPollingRateClickedAsync(int hz)
    {
        if (!_state.IsConnected) return;

        // Optimistic instant visual feedback
        UpdatePollingRateSelection(hz);
        PollingRateValueText.Text = $"{hz} Hz";
        string pollColorKey = hz >= 2000 ? "HyperPollAccentBrush" : "MainTextBrush";
        if (System.Windows.Application.Current?.TryFindResource(pollColorKey) is MediaBrush pb)
            PollingRateValueText.Foreground = pb;

        await _monitor.SetPollingRateAsync(hz);
    }

    private async void OnDpiMinusClick(object sender, RoutedEventArgs e)
    {
        await StepDpiAsync(-1);
    }

    private async void OnDpiPlusClick(object sender, RoutedEventArgs e)
    {
        await StepDpiAsync(+1);
    }

    private async void OnDpiAreaMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_state.IsConnected || _isEditingDpi) return;
        e.Handled = true;
        await StepDpiAsync(e.Delta > 0 ? +1 : -1);
    }

    private async Task StepDpiAsync(int direction)
    {
        if (!_state.IsConnected || _state.CurrentDpiX <= 0) return;

        int step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0
            ? Math.Max(100, _settings.Current.DpiStep * 2)
            : Math.Clamp(_settings.Current.DpiStep, 1, 1000);

        int next = Math.Clamp(_state.CurrentDpiX + direction * step, RazerViperHid.MinDpi, RazerViperHid.MaxDpi);
        if (next == _state.CurrentDpiX) return;

        DpiValueText.Text = next.ToString();
        await _monitor.SetCustomDpiAsync(next);
    }

    private void OnDpiValueClick(object sender, MouseButtonEventArgs e)
    {
        if (!_state.IsConnected) return;
        _isEditingDpi = true;
        _autoHideTimer.Stop();
        DpiValueText.Visibility = Visibility.Collapsed;
        DpiValueInput.Text = _state.CurrentDpiX.ToString();
        DpiValueInput.Visibility = Visibility.Visible;
        DpiValueInput.Focus();
        DpiValueInput.SelectAll();
    }

    private void OnDpiInputKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            CommitOrCancelDpiEdit(commit: true);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CommitOrCancelDpiEdit(commit: false);
        }
    }

    private void OnDpiInputLostFocus(object sender, RoutedEventArgs e)
    {
        CommitOrCancelDpiEdit(commit: true);
    }

    private async void CommitOrCancelDpiEdit(bool commit)
    {
        if (!_isEditingDpi) return;
        _isEditingDpi = false;

        string raw = DpiValueInput.Text.Trim();
        DpiValueInput.Visibility = Visibility.Collapsed;
        DpiValueText.Visibility = Visibility.Visible;

        if (commit && int.TryParse(raw, out int parsed))
        {
            int clamped = Math.Clamp(parsed, RazerViperHid.MinDpi, RazerViperHid.MaxDpi);
            DpiValueText.Text = clamped.ToString();
            await _monitor.SetCustomDpiAsync(clamped);
        }
    }

    private async void OnMouseHeroClick(object sender, MouseButtonEventArgs e)
    {
        // Subtle spring pulse feedback on manual refresh
        var pulse = new DoubleAnimation(1.0, 0.94, TimeSpan.FromMilliseconds(90))
        {
            AutoReverse = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        MouseScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        MouseScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);

        await _monitor.RefreshNowAsync(suppressConnectPopup: true);
    }

    private async void OnReconnectClick(object sender, RoutedEventArgs e)
    {
        await _monitor.RefreshNowAsync(suppressConnectPopup: true);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        HideAnimated();
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        _suppressDeactivateHide = true;
        SettingsRequested?.Invoke();
        Dispatcher.BeginInvoke(() => _suppressDeactivateHide = false, DispatcherPriority.Background);
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_isEditingDpi)
        {
            HideAnimated();
        }
    }

    private void OnWindowMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isHovering = true;
        _autoHideTimer.Stop();
    }

    private void OnWindowMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isHovering = false;
        if (!IsActive)
            RestartAutoHideTimer();
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_suppressDeactivateHide || !_isShown || _isHiding)
            return;

        if (_settings.Current.AutoHideWhenUnfocused)
        {
            // Hide immediately when user clicks away onto another app, just like a native Windows flyout
            HideAnimated();
        }
    }
}
