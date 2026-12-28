using System.Runtime.InteropServices;
using System.Windows.Interop;
using ViperDesktop.Hardware;

namespace ViperDesktop.Services;

/// <summary>
/// Coordinates periodic gentle background polling, Windows USB HID arrival/removal notifications,
/// and state change events (connect / disconnect / mode switch / hardware DPI change) for the UI and tray.
/// </summary>
public sealed class MouseMonitorService : IDisposable
{
    private readonly RazerViperHid _hid;
    private readonly SettingsService _settings;
    private readonly CancellationTokenSource _cts = new();
    private System.Threading.Timer? _pollTimer;
    private HwndSource? _messageWindow;
    private IntPtr _deviceNotifyHandle = IntPtr.Zero;
    private DateTime _lastDeviceChangeHandled = DateTime.MinValue;
    private int _isPolling;
    private bool _disposed;

    public MouseState CurrentState { get; private set; } = MouseState.Disconnected();

    public event Action<MouseState>? StateChanged;
    public event Action<MouseState>? DeviceConnectedOrModeChanged;
    public event Action? GlobalHotkeyPressed;

    private const int WM_HOTKEY = 0x0312;
    private const int HOTKEY_ID = 0x5649; // "VI"
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_M = 0x4D; // Ctrl + Alt + M

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public MouseMonitorService(RazerViperHid hid, SettingsService settings)
    {
        _hid = hid;
        _settings = settings;
        _settings.Changed += OnSettingsChanged;
    }

    public void Start()
    {
        CreateHiddenMessageWindow();
        ApplyGlobalHotkey();
        RestartTimer();
        _ = RefreshNowAsync(suppressConnectPopup: true);
    }

    public async Task<MouseState> RefreshNowAsync(bool suppressConnectPopup = false)
    {
        if (Interlocked.Exchange(ref _isPolling, 1) == 1)
            return CurrentState;

        try
        {
            var prev = CurrentState;
            var next = await _hid.ReadStateAsync(_cts.Token).ConfigureAwait(false);
            CurrentState = next;

            StateChanged?.Invoke(next);

            bool newlyConnected = (!prev.IsConnected && next.IsConnected) ||
                                  (prev.IsConnected && next.IsConnected && prev.Mode != next.Mode);
            if (!suppressConnectPopup && newlyConnected)
            {
                DeviceConnectedOrModeChanged?.Invoke(next);
            }

            return next;
        }
        catch (OperationCanceledException)
        {
            return CurrentState;
        }
        catch
        {
            return CurrentState;
        }
        finally
        {
            Interlocked.Exchange(ref _isPolling, 0);
        }
    }

    public async Task<bool> SelectDpiStageAsync(int stageOneBased)
    {
        var stages = CurrentState.DpiStages;
        if (stages.Count == 0) return false;

        bool ok = await _hid.SetActiveDpiStageAsync(stageOneBased, stages, _cts.Token).ConfigureAwait(false);
        if (ok)
            await RefreshNowAsync(suppressConnectPopup: true).ConfigureAwait(false);
        return ok;
    }

    public async Task<bool> SetCustomDpiAsync(int dpi)
    {
        bool ok = await _hid.SetCustomDpiAsync(dpi, CurrentState.ActiveDpiStage, CurrentState.DpiStages, _cts.Token).ConfigureAwait(false);
        if (ok)
            await RefreshNowAsync(suppressConnectPopup: true).ConfigureAwait(false);
        return ok;
    }

    public async Task<bool> SaveDpiStagesAsync(int activeStageOneBased, IReadOnlyList<DpiStage> stages)
    {
        bool ok = await _hid.SetActiveDpiStageAsync(activeStageOneBased, stages, _cts.Token).ConfigureAwait(false);
        if (ok)
            await RefreshNowAsync(suppressConnectPopup: true).ConfigureAwait(false);
        return ok;
    }

    public async Task<bool> SetPollingRateAsync(int hz)
    {
        bool ok = await _hid.SetPollingRateAsync(hz, _cts.Token).ConfigureAwait(false);
        if (ok)
            await RefreshNowAsync(suppressConnectPopup: true).ConfigureAwait(false);
        return ok;
    }

    public async Task<bool> SetIdleTimeSecondsAsync(int seconds)
    {
        bool ok = await _hid.SetIdleTimeSecondsAsync(seconds, _cts.Token).ConfigureAwait(false);
        if (ok)
            await RefreshNowAsync(suppressConnectPopup: true).ConfigureAwait(false);
        return ok;
    }

    public async Task<bool> SetLowBatteryThresholdAsync(int percent)
    {
        bool ok = await _hid.SetLowBatteryThresholdAsync(percent, _cts.Token).ConfigureAwait(false);
        if (ok)
            await RefreshNowAsync(suppressConnectPopup: true).ConfigureAwait(false);
        return ok;
    }

    private void OnSettingsChanged()
    {
        RestartTimer();
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(ApplyGlobalHotkey);
    }

    private void RestartTimer()
    {
        int intervalMs = Math.Clamp(_settings.Current.PollIntervalSeconds, 5, 300) * 1000;
        _pollTimer?.Dispose();
        _pollTimer = new System.Threading.Timer(_ => _ = RefreshNowAsync(suppressConnectPopup: false), null, intervalMs, intervalMs);
    }

    private void CreateHiddenMessageWindow()
    {
        var p = new HwndSourceParameters("ViperDesktopMessageSink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };

        _messageWindow = new HwndSource(p);
        _messageWindow.AddHook(WndProc);

        NativeHid.HidD_GetHidGuid(out Guid hidGuid);
        var filter = new NativeHid.DEV_BROADCAST_DEVICEINTERFACE
        {
            dbcc_size = Marshal.SizeOf<NativeHid.DEV_BROADCAST_DEVICEINTERFACE>(),
            dbcc_devicetype = NativeHid.DBT_DEVTYP_DEVICEINTERFACE,
            dbcc_classguid = hidGuid
        };

        IntPtr buf = Marshal.AllocHGlobal(filter.dbcc_size);
        try
        {
            Marshal.StructureToPtr(filter, buf, false);
            _deviceNotifyHandle = NativeHid.RegisterDeviceNotification(
                _messageWindow.Handle,
                buf,
                NativeHid.DEVICE_NOTIFY_WINDOW_HANDLE);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private void ApplyGlobalHotkey()
    {
        if (_messageWindow is null || _messageWindow.Handle == IntPtr.Zero)
            return;

        UnregisterHotKey(_messageWindow.Handle, HOTKEY_ID);
        if (_settings.Current.EnableGlobalHotkey)
        {
            RegisterHotKey(_messageWindow.Handle, HOTKEY_ID, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_M);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
        {
            GlobalHotkeyPressed?.Invoke();
            handled = true;
        }
        else if (msg == NativeHid.WM_DEVICECHANGE)
        {
            int evt = wParam.ToInt32();
            if (evt is NativeHid.DBT_DEVICEARRIVAL or NativeHid.DBT_DEVICEREMOVECOMPLETE or NativeHid.DBT_DEVNODES_CHANGED)
            {
                var now = DateTime.UtcNow;
                if ((now - _lastDeviceChangeHandled).TotalMilliseconds > 800)
                {
                    _lastDeviceChangeHandled = now;
                    // Short delay so Windows finishes bringing up MI_03 HID endpoint
                    _ = Task.Delay(750, _cts.Token).ContinueWith(
                        _ => RefreshNowAsync(suppressConnectPopup: false),
                        TaskScheduler.Default);
                }
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _settings.Changed -= OnSettingsChanged;
        _cts.Cancel();
        _pollTimer?.Dispose();

        if (_deviceNotifyHandle != IntPtr.Zero)
        {
            NativeHid.UnregisterDeviceNotification(_deviceNotifyHandle);
            _deviceNotifyHandle = IntPtr.Zero;
        }

        if (_messageWindow is not null)
        {
            UnregisterHotKey(_messageWindow.Handle, HOTKEY_ID);
            _messageWindow.RemoveHook(WndProc);
            _messageWindow.Dispose();
            _messageWindow = null;
        }

        _cts.Dispose();
    }
}
