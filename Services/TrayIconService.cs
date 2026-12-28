using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ViperDesktop.Hardware;

namespace ViperDesktop.Services;

/// <summary>
/// Windows Notification Area (System Tray) integration with crisp dynamically rendered
/// battery percentage / icon badges and quick DPI, Polling Rate, and Theme menus.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly MouseMonitorService _monitor;
    private readonly SettingsService _settings;
    private readonly ThemeService _theme;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;

    private readonly ToolStripMenuItem _dpiMenu;
    private readonly ToolStripMenuItem _pollMenu;
    private readonly ToolStripMenuItem _themeMenu;
    private readonly ToolStripMenuItem _colorMenu;

    private MouseState _lastState = MouseState.Disconnected();
    private IntPtr _currentHIcon = IntPtr.Zero;
    private Icon? _currentIcon;
    private bool _disposed;

    public event Action? TogglePopupRequested;
    public event Action? SettingsRequested;
    public event Action? ExitRequested;

    public TrayIconService(MouseMonitorService monitor, SettingsService settings, ThemeService theme)
    {
        _monitor = monitor;
        _settings = settings;
        _theme = theme;

        _menu = new ContextMenuStrip
        {
            ShowImageMargin = false
        };

        var showItem = new ToolStripMenuItem("Show / Hide Widget")
        {
            Font = new Font("Segoe UI", 9f, FontStyle.Bold)
        };
        showItem.Click += (_, _) => TogglePopupRequested?.Invoke();

        _dpiMenu = new ToolStripMenuItem("DPI Stage");
        _pollMenu = new ToolStripMenuItem("Polling Rate");
        _themeMenu = new ToolStripMenuItem("Theme");
        _colorMenu = new ToolStripMenuItem("Mouse Color");

        var refreshItem = new ToolStripMenuItem("Refresh Now");
        refreshItem.Click += (_, _) => _ = _monitor.RefreshNowAsync(suppressConnectPopup: true);

        var settingsItem = new ToolStripMenuItem("Settings...");
        settingsItem.Click += (_, _) => SettingsRequested?.Invoke();

        var exitItem = new ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.Add(showItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_dpiMenu);
        _menu.Items.Add(_pollMenu);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_themeMenu);
        _menu.Items.Add(_colorMenu);
        _menu.Items.Add(refreshItem);
        _menu.Items.Add(settingsItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _menu.Opening += (_, _) => RebuildDynamicSubmenus();

        _notifyIcon = new NotifyIcon
        {
            ContextMenuStrip = _menu,
            Visible = true,
            Text = "Razer Viper V4 Pro"
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                TogglePopupRequested?.Invoke();
        };

        _settings.Changed += OnAppearanceChanged;
        _theme.ThemeChanged += OnAppearanceChanged;

        UpdateState(_lastState);
    }

    public void UpdateState(MouseState state)
    {
        _lastState = state;
        UpdateTooltip(state);
        UpdateTrayIcon(state);
    }

    private void OnAppearanceChanged()
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            ApplyMenuTheme();
            UpdateTrayIcon(_lastState);
        });
    }

    private void ApplyMenuTheme()
    {
        bool dark = _theme.IsDark;
        _menu.Renderer = new ToolStripProfessionalRenderer(new ModernMenuColorTable(dark));
        Color fg = dark ? Color.FromArgb(242, 242, 247) : Color.FromArgb(27, 27, 27);
        Color bg = dark ? Color.FromArgb(38, 38, 41) : Color.FromArgb(255, 255, 255);
        _menu.BackColor = bg;
        _menu.ForeColor = fg;
        ApplyItemColors(_menu.Items, fg, bg);
    }

    private static void ApplyItemColors(ToolStripItemCollection items, Color fg, Color bg)
    {
        foreach (ToolStripItem item in items)
        {
            item.ForeColor = fg;
            item.BackColor = bg;
            if (item is ToolStripMenuItem mi && mi.HasDropDownItems)
                ApplyItemColors(mi.DropDownItems, fg, bg);
        }
    }

    private void RebuildDynamicSubmenus()
    {
        // DPI stages submenu
        _dpiMenu.DropDownItems.Clear();
        if (_lastState.IsConnected && _lastState.DpiStages.Count > 0)
        {
            _dpiMenu.Enabled = true;
            for (int i = 0; i < _lastState.DpiStages.Count; i++)
            {
                int stageNum = i + 1;
                var st = _lastState.DpiStages[i];
                var item = new ToolStripMenuItem($"Stage {stageNum}: {st.DpiX} DPI")
                {
                    Checked = stageNum == _lastState.ActiveDpiStage
                };
                item.Click += (_, _) => _ = _monitor.SelectDpiStageAsync(stageNum);
                _dpiMenu.DropDownItems.Add(item);
            }
        }
        else
        {
            _dpiMenu.Enabled = false;
            _dpiMenu.DropDownItems.Add(new ToolStripMenuItem("Unavailable") { Enabled = false });
        }

        // Polling rate submenu
        _pollMenu.DropDownItems.Clear();
        _pollMenu.Enabled = _lastState.IsConnected;
        foreach (int hz in RazerViperHid.SupportedPollingRates)
        {
            int capturedHz = hz;
            var item = new ToolStripMenuItem($"{hz} Hz")
            {
                Checked = _lastState.IsConnected && _lastState.PollingRateHz == hz
            };
            item.Click += (_, _) => _ = _monitor.SetPollingRateAsync(capturedHz);
            _pollMenu.DropDownItems.Add(item);
        }

        // Theme submenu
        _themeMenu.DropDownItems.Clear();
        foreach (AppThemeMode mode in Enum.GetValues<AppThemeMode>())
        {
            var captured = mode;
            var item = new ToolStripMenuItem(mode.ToString())
            {
                Checked = _settings.Current.Theme == mode
            };
            item.Click += (_, _) =>
            {
                _settings.Update(s => s.Theme = captured);
                _theme.SetMode(captured);
            };
            _themeMenu.DropDownItems.Add(item);
        }

        // Mouse Colorway submenu
        _colorMenu.DropDownItems.Clear();
        foreach (MouseColorway color in Enum.GetValues<MouseColorway>())
        {
            var captured = color;
            var item = new ToolStripMenuItem(color.ToString())
            {
                Checked = _settings.Current.MouseColor == color
            };
            item.Click += (_, _) => _settings.Update(s => s.MouseColor = captured);
            _colorMenu.DropDownItems.Add(item);
        }

        ApplyMenuTheme();
    }

    private void UpdateTooltip(MouseState state)
    {
        string text;
        if (state.IsConnected)
        {
            string modeStr = state.Mode == ConnectionMode.Wired ? "Wired" : "Wireless";
            string chg = state.IsCharging ? "+" : "";
            string poll = state.PollingRateHz >= 1000 ? $"{state.PollingRateHz / 1000}K" : $"{state.PollingRateHz}";
            text = $"Viper V4 Pro ({modeStr})\n{state.BatteryPercent}%{chg} · {state.CurrentDpiX} DPI · {poll} Hz";
        }
        else if (state.Mode == ConnectionMode.Sleeping)
        {
            text = "Razer Viper V4 Pro\nSleeping (move mouse to wake)";
        }
        else
        {
            text = "Razer Viper V4 Pro\nDisconnected";
        }

        // WinForms NotifyIcon enforces max 63 characters
        if (text.Length > 63)
            text = text[..63];

        _notifyIcon.Text = text;
    }

    private void UpdateTrayIcon(MouseState state)
    {
        using var bmp = RenderIconBitmap(state, _settings.Current.TrayStyle, _theme.IsSystemTaskbarDark);
        IntPtr hIcon = bmp.GetHicon();
        var newIcon = Icon.FromHandle(hIcon);

        var oldIcon = _currentIcon;
        IntPtr oldHandle = _currentHIcon;

        _currentIcon = newIcon;
        _currentHIcon = hIcon;
        _notifyIcon.Icon = newIcon;

        oldIcon?.Dispose();
        if (oldHandle != IntPtr.Zero)
            DestroyIcon(oldHandle);
    }

    private static Bitmap RenderIconBitmap(MouseState state, TrayBadgeStyle style, bool taskbarDark)
    {
        const int size = 32;
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        Color fg = taskbarDark ? Color.FromArgb(245, 245, 247) : Color.FromArgb(27, 27, 29);
        Color muted = taskbarDark ? Color.FromArgb(145, 145, 152) : Color.FromArgb(115, 115, 122);
        Color green = Color.FromArgb(52, 199, 89);
        Color amber = Color.FromArgb(255, 159, 10);
        Color red = Color.FromArgb(255, 59, 48);

        if (!state.IsConnected || style == TrayBadgeStyle.MouseIcon)
        {
            DrawMouseGlyph(g, size, state.IsConnected ? fg : muted, state.IsConnected ? green : Color.Transparent);
            return bmp;
        }

        int pct = Math.Clamp(state.BatteryPercent, 0, 100);
        Color levelColor = pct <= 15 ? red : (pct <= 25 && !state.IsCharging ? amber : green);

        if (style == TrayBadgeStyle.BatteryIcon)
        {
            // Clean vertical/horizontal battery glyph
            using var pen = new Pen(fg, 2.2f);
            using var path = RoundedRect(new RectangleF(2, 8, 24, 16), 4f);
            g.DrawPath(pen, path);

            // Terminal nub
            using var nubBrush = new SolidBrush(fg);
            g.FillRectangle(nubBrush, 27.5f, 12.5f, 2.5f, 7f);

            // Fill bar
            float fillW = Math.Max(2.5f, 18.5f * pct / 100f);
            using var fillBrush = new SolidBrush(levelColor);
            using var fillPath = RoundedRect(new RectangleF(4.8f, 10.8f, fillW, 10.4f), 2f);
            g.FillPath(fillBrush, fillPath);
            return bmp;
        }

        // Default: Crisp Battery % Number + slim level bar underneath
        string label = pct >= 100 ? "100" : pct.ToString();
        float fontSize = pct >= 100 ? 11.2f : 14.5f;
        using var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(pct <= 15 ? red : fg);
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(label, font, textBrush, new RectangleF(0, 1, size, 22), sf);

        // Slim rounded progress bar along the bottom edge
        using var trackBrush = new SolidBrush(Color.FromArgb(taskbarDark ? 70 : 55, fg));
        using var trackPath = RoundedRect(new RectangleF(3, 25, 26, 4.2f), 2.1f);
        g.FillPath(trackBrush, trackPath);

        float barW = Math.Max(4f, 26f * pct / 100f);
        using var barBrush = new SolidBrush(levelColor);
        using var barPath = RoundedRect(new RectangleF(3, 25, barW, 4.2f), 2.1f);
        g.FillPath(barBrush, barPath);

        // Small green charging dot in top-right corner when charging
        if (state.IsCharging)
        {
            using var chgBrush = new SolidBrush(green);
            g.FillEllipse(chgBrush, 25.5f, 1.5f, 5f, 5f);
        }

        return bmp;
    }

    private static void DrawMouseGlyph(Graphics g, int size, Color outline, Color ledColor)
    {
        using var pen = new Pen(outline, 2.2f);
        using var body = RoundedRect(new RectangleF(7, 3, 18, 26), 9f);
        g.DrawPath(pen, body);
        // Split line + scroll wheel
        g.DrawLine(pen, 7.5f, 13.5f, 24.5f, 13.5f);
        g.DrawLine(pen, 16f, 3.5f, 16f, 13.5f);

        if (ledColor.A > 0)
        {
            using var ledBrush = new SolidBrush(ledColor);
            g.FillEllipse(ledBrush, 14f, 6.2f, 4f, 4f);
        }
    }

    private static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _settings.Changed -= OnAppearanceChanged;
        _theme.ThemeChanged -= OnAppearanceChanged;

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();

        _currentIcon?.Dispose();
        if (_currentHIcon != IntPtr.Zero)
        {
            DestroyIcon(_currentHIcon);
            _currentHIcon = IntPtr.Zero;
        }
    }

    private sealed class ModernMenuColorTable(bool dark) : ProfessionalColorTable
    {
        public override Color MenuItemSelected => dark ? Color.FromArgb(62, 62, 68) : Color.FromArgb(232, 232, 237);
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuBorder => dark ? Color.FromArgb(72, 72, 76) : Color.FromArgb(210, 210, 216);
        public override Color ToolStripDropDownBackground => dark ? Color.FromArgb(38, 38, 41) : Color.FromArgb(255, 255, 255);
        public override Color SeparatorDark => dark ? Color.FromArgb(58, 58, 62) : Color.FromArgb(224, 224, 230);
        public override Color SeparatorLight => Color.Transparent;
        public override Color ImageMarginGradientBegin => ToolStripDropDownBackground;
        public override Color ImageMarginGradientMiddle => ToolStripDropDownBackground;
        public override Color ImageMarginGradientEnd => ToolStripDropDownBackground;
    }
}
