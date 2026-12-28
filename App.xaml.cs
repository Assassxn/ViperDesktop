using System.Threading;
using System.Windows;
using ViperDesktop.Hardware;
using ViperDesktop.Services;
using ViperDesktop.UI;

namespace ViperDesktop;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = "ViperDesktop_SingleInstance_Mutex_v1";
    private const string ShowSignalEventName = "ViperDesktop_ShowPopup_Event_v1";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showSignal;
    private CancellationTokenSource? _signalCts;

    private RazerViperHid? _hid;
    private SettingsService? _settings;
    private ThemeService? _theme;
    private MouseMonitorService? _monitor;
    private TrayIconService? _tray;
    private PopupWindow? _popup;
    private SettingsWindow? _settingsWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instanceMutex = new Mutex(true, SingleInstanceMutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            // Signal the running instance to slide up the widget immediately
            try
            {
                using var evt = EventWaitHandle.OpenExisting(ShowSignalEventName);
                evt.Set();
            }
            catch
            {
                // Ignore if signal isn't ready
            }
            Shutdown();
            return;
        }

        StartSingleInstanceSignalListener();

        _settings = new SettingsService();
        _theme = new ThemeService();

        // Optional CLI overrides: --minimized, --theme=light, --theme=dark
        AppThemeMode effectiveTheme = _settings.Current.Theme;
        bool startMinimized = false;
        foreach (string arg in e.Args)
        {
            if (arg.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
                startMinimized = true;
            else if (arg.Equals("--theme=light", StringComparison.OrdinalIgnoreCase))
                effectiveTheme = AppThemeMode.Light;
            else if (arg.Equals("--theme=dark", StringComparison.OrdinalIgnoreCase))
                effectiveTheme = AppThemeMode.Dark;
        }

        _theme.SetMode(effectiveTheme);

        _hid = new RazerViperHid();
        _monitor = new MouseMonitorService(_hid, _settings);

        _popup = new PopupWindow(_monitor, _settings, _theme);
        _popup.SettingsRequested += ShowSettingsWindow;

        _tray = new TrayIconService(_monitor, _settings, _theme);
        _tray.TogglePopupRequested += () => _popup.TogglePopup();
        _tray.SettingsRequested += ShowSettingsWindow;
        _tray.ExitRequested += Shutdown;

        _monitor.StateChanged += state =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _popup.UpdateState(state);
                _tray.UpdateState(state);
            });
        };

        _monitor.DeviceConnectedOrModeChanged += state =>
        {
            if (_settings.Current.AutoPopupOnConnect)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    _popup.UpdateState(state);
                    _popup.ShowAnimated(activate: false);
                });
            }
        };

        _monitor.GlobalHotkeyPressed += () =>
        {
            Dispatcher.BeginInvoke(() => _popup.TogglePopup());
        };

        _monitor.Start();

        if (!startMinimized)
        {
            // Show the AirPodsDesktop-style slide-up popup right away on normal launch
            Dispatcher.BeginInvoke(() => _popup.ShowAnimated(activate: true), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private void StartSingleInstanceSignalListener()
    {
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalEventName);
        _signalCts = new CancellationTokenSource();
        var token = _signalCts.Token;

        Task.Run(() =>
        {
            var handles = new WaitHandle[] { _showSignal, token.WaitHandle };
            while (!token.IsCancellationRequested)
            {
                int idx = WaitHandle.WaitAny(handles);
                if (idx == 0)
                {
                    Dispatcher.BeginInvoke(() => _popup?.ShowAnimated(activate: true));
                }
                else
                {
                    break;
                }
            }
        }, token);
    }

    private void ShowSettingsWindow()
    {
        if (_monitor is null || _settings is null || _theme is null)
            return;

        if (_settingsWindow is not null && _settingsWindow.IsLoaded)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_monitor, _settings, _theme);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _signalCts?.Cancel();
        _showSignal?.Dispose();
        _tray?.Dispose();
        _monitor?.Dispose();
        _hid?.Dispose();
        _theme?.Dispose();
        _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
