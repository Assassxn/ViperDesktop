using System.Runtime.InteropServices;
using System.Text;

namespace ViperDesktop.Hardware;

/// <summary>
/// Direct Windows HID driver for Razer Viper V4 Pro (Wired 1532:00E5 and Wireless 1532:00E6).
/// Uses the native 90-byte Razer Feature Report protocol on MI_03 (FeatureReportByteLength == 91)
/// with transaction ID 0x1F. Zero Razer Synapse dependency, no admin rights required.
/// </summary>
public sealed class RazerViperHid : IDisposable
{
    public const ushort RazerVendorId = 0x1532;
    public const ushort ViperV4ProWiredPid = 0x00E5;
    public const ushort ViperV4ProWirelessPid = 0x00E6;

    public const int MinDpi = 100;
    public const int MaxDpi = 50000;
    public const int MaxDpiStages = 5;

    public static readonly int[] SupportedPollingRates = [125, 500, 1000, 2000, 4000, 8000];

    private const byte TransactionId = 0x1F;
    private const byte VarStore = 0x01;
    private const byte StatusBusy = 0x01;
    private const byte StatusSuccess = 0x02;
    private const int ReportLength = 91; // 1 byte Report ID (0x00) + 90 byte Razer report

    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private string _cachedFirmware = string.Empty;
    private string _cachedSerial = string.Empty;
    private bool _disposed;

    private sealed record HidCandidate(string Path, ushort ProductId, ConnectionMode Mode);

    public async Task<MouseState> ReadStateAsync(CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return ReadStateCore();
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<bool> SetActiveDpiStageAsync(int activeStageOneBased, IReadOnlyList<DpiStage> stages, CancellationToken ct = default)
    {
        if (stages.Count == 0)
            return false;

        int clampedActive = Math.Clamp(activeStageOneBased, 1, Math.Min(stages.Count, MaxDpiStages));

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var dev = OpenActiveDevice();
            if (dev is null) return false;

            if (!WriteDpiStages(dev.Handle, clampedActive, stages))
                return false;

            // Keep live DPI XY synchronized with the selected stage
            var stage = stages[clampedActive - 1];
            WriteDpiXY(dev.Handle, stage.DpiX, stage.DpiY);
            return true;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<bool> SetCustomDpiAsync(int dpi, int activeStageOneBased, IReadOnlyList<DpiStage> currentStages, CancellationToken ct = default)
    {
        int clamped = Math.Clamp(dpi, MinDpi, MaxDpi);

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var dev = OpenActiveDevice();
            if (dev is null) return false;

            // Update the active stage in onboard storage so hardware DPI cycle button stays consistent
            if (currentStages.Count > 0 && activeStageOneBased >= 1 && activeStageOneBased <= currentStages.Count)
            {
                var updated = currentStages
                    .Select((s, idx) => idx == activeStageOneBased - 1 ? new DpiStage(idx + 1, clamped, clamped) : new DpiStage(idx + 1, s.DpiX, s.DpiY))
                    .ToList();
                WriteDpiStages(dev.Handle, activeStageOneBased, updated);
            }

            return WriteDpiXY(dev.Handle, clamped, clamped);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<bool> SetPollingRateAsync(int pollingRateHz, CancellationToken ct = default)
    {
        byte code = PollingRateToCode(pollingRateHz);
        if (code == 0) return false;

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var dev = OpenActiveDevice();
            if (dev is null) return false;

            // OpenRazer / Synapse sends both argument 0x00 (live) and 0x01 (varstore/onboard)
            var r0 = SendCommand(dev.Handle, 0x00, 0x40, 0x02, [0x00, code]);
            var r1 = SendCommand(dev.Handle, 0x00, 0x40, 0x02, [0x01, code]);
            return IsSuccess(r0) || IsSuccess(r1);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<bool> SetIdleTimeSecondsAsync(int seconds, CancellationToken ct = default)
    {
        int clamped = Math.Clamp(seconds, 60, 900);
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var dev = OpenActiveDevice();
            if (dev is null) return false;

            var r = SendCommand(dev.Handle, 0x07, 0x03, 0x02, [(byte)((clamped >> 8) & 0xFF), (byte)(clamped & 0xFF)]);
            return IsSuccess(r);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<bool> SetLowBatteryThresholdAsync(int percent, CancellationToken ct = default)
    {
        int clamped = Math.Clamp(percent, 5, 30);
        byte raw = (byte)Math.Clamp((int)Math.Round(clamped * 255.0 / 100.0), 0x0C, 0x4D);
        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var dev = OpenActiveDevice();
            if (dev is null) return false;

            var r = SendCommand(dev.Handle, 0x07, 0x01, 0x01, [raw]);
            return IsSuccess(r);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private MouseState ReadStateCore()
    {
        var candidates = EnumerateCandidates();
        if (candidates.Count == 0)
            return MouseState.Disconnected();

        bool sawWirelessDongle = false;

        // Candidates are ordered Wired (0x00E5) first, then Wireless (0x00E6).
        // If both cable & dongle are plugged in, Wired answers immediately while dongle may return sleeping/error.
        foreach (var candidate in candidates)
        {
            if (candidate.Mode == ConnectionMode.Wireless)
                sawWirelessDongle = true;

            using var dev = OpenCandidate(candidate);
            if (dev is null) continue;

            var batResp = SendCommand(dev.Handle, 0x07, 0x80, 0x02, null);
            var dpiResp = SendCommand(dev.Handle, 0x04, 0x85, 0x07, [VarStore]);

            bool batOk = IsSuccess(batResp);
            bool dpiOk = IsSuccess(dpiResp);

            if (!batOk && !dpiOk)
                continue;

            int dpiX = dpiOk ? ((dpiResp![10] << 8) | dpiResp[11]) : 0;
            int dpiY = dpiOk ? ((dpiResp![12] << 8) | dpiResp[13]) : 0;
            int batRaw = batOk ? batResp![10] : 0;

            // Wireless dongle plugged in while mouse is turned off or deeply asleep returns 0/0 or failure
            if (candidate.Mode == ConnectionMode.Wireless && dpiX == 0 && batRaw == 0)
                continue;

            int batPercent = batOk ? Math.Clamp((int)Math.Round(batRaw * 100.0 / 255.0), 0, 100) : -1;

            var chgResp = SendCommand(dev.Handle, 0x07, 0x84, 0x02, null);
            bool isCharging = IsSuccess(chgResp) && chgResp![10] != 0;

            var prResp = SendCommand(dev.Handle, 0x00, 0xC0, 0x01, null);
            int pollingRate = IsSuccess(prResp) ? CodeToPollingRate(prResp![10]) : 0;

            var stagesResp = SendCommand(dev.Handle, 0x04, 0x86, 0x26, [VarStore]);
            var (activeStage, stages) = ParseDpiStages(stagesResp, dpiX, dpiY);

            if (string.IsNullOrEmpty(_cachedFirmware))
            {
                var fwResp = SendCommand(dev.Handle, 0x00, 0x81, 0x02, null);
                if (IsSuccess(fwResp))
                    _cachedFirmware = $"v{fwResp![9]}.{fwResp[10]}";
            }

            if (string.IsNullOrEmpty(_cachedSerial))
            {
                var serResp = SendCommand(dev.Handle, 0x00, 0x82, 0x16, null);
                if (IsSuccess(serResp))
                {
                    var rawSerial = Encoding.ASCII.GetString(serResp!, 9, 22).TrimEnd('\0', ' ');
                    if (!string.IsNullOrWhiteSpace(rawSerial))
                        _cachedSerial = rawSerial;
                }
            }

            int idleSec = 300;
            var idleResp = SendCommand(dev.Handle, 0x07, 0x83, 0x02, null);
            if (IsSuccess(idleResp))
            {
                int v = (idleResp![9] << 8) | idleResp[10];
                if (v is >= 60 and <= 900) idleSec = v;
            }

            int lowBatPct = 15;
            var lowBatResp = SendCommand(dev.Handle, 0x07, 0x81, 0x01, null);
            if (IsSuccess(lowBatResp))
                lowBatPct = Math.Clamp((int)Math.Round(lowBatResp![9] * 100.0 / 255.0), 5, 30);

            return new MouseState
            {
                Mode = candidate.Mode,
                DeviceName = "Razer Viper V4 Pro",
                BatteryPercent = batPercent,
                IsCharging = isCharging,
                CurrentDpiX = dpiX,
                CurrentDpiY = dpiY,
                ActiveDpiStage = activeStage,
                DpiStages = stages,
                PollingRateHz = pollingRate,
                FirmwareVersion = _cachedFirmware,
                SerialNumber = _cachedSerial,
                IdleTimeSeconds = idleSec,
                LowBatteryThresholdPercent = lowBatPct,
                UpdatedAt = DateTime.UtcNow
            };
        }

        return sawWirelessDongle
            ? MouseState.Sleeping(_cachedFirmware, _cachedSerial)
            : MouseState.Disconnected();
    }

    private OpenDevice? OpenActiveDevice()
    {
        var candidates = EnumerateCandidates();
        foreach (var candidate in candidates)
        {
            var dev = OpenCandidate(candidate);
            if (dev is null) continue;

            // Quick liveness probe if multiple interfaces exist (e.g. cable + dongle)
            if (candidates.Count > 1)
            {
                var probe = SendCommand(dev.Handle, 0x04, 0x85, 0x07, [VarStore]);
                int dx = IsSuccess(probe) ? ((probe![10] << 8) | probe[11]) : 0;
                if (!IsSuccess(probe) || (candidate.Mode == ConnectionMode.Wireless && dx == 0))
                {
                    dev.Dispose();
                    continue;
                }
            }

            return dev;
        }
        return null;
    }

    private static List<HidCandidate> EnumerateCandidates()
    {
        var result = new List<HidCandidate>();
        NativeHid.HidD_GetHidGuid(out Guid hidGuid);

        IntPtr info = NativeHid.SetupDiGetClassDevs(
            ref hidGuid,
            IntPtr.Zero,
            IntPtr.Zero,
            NativeHid.DIGCF_PRESENT | NativeHid.DIGCF_DEVICEINTERFACE);

        if (info == NativeHid.INVALID_HANDLE_VALUE)
            return result;

        try
        {
            var data = new NativeHid.SP_DEVICE_INTERFACE_DATA
            {
                cbSize = (uint)Marshal.SizeOf<NativeHid.SP_DEVICE_INTERFACE_DATA>()
            };

            for (uint i = 0; NativeHid.SetupDiEnumDeviceInterfaces(info, IntPtr.Zero, ref hidGuid, i, ref data); i++)
            {
                NativeHid.SetupDiGetDeviceInterfaceDetail(info, ref data, IntPtr.Zero, 0, out uint reqSize, IntPtr.Zero);
                if (reqSize == 0) continue;

                IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                try
                {
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (!NativeHid.SetupDiGetDeviceInterfaceDetail(info, ref data, detailBuf, reqSize, out _, IntPtr.Zero))
                        continue;

                    string? path = Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4));
                    if (string.IsNullOrEmpty(path)) continue;
                    if (!path.Contains("vid_1532", StringComparison.OrdinalIgnoreCase)) continue;

                    IntPtr h = NativeHid.CreateFile(
                        path,
                        0,
                        NativeHid.FILE_SHARE_READ | NativeHid.FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        NativeHid.OPEN_EXISTING,
                        0,
                        IntPtr.Zero);

                    if (h == NativeHid.INVALID_HANDLE_VALUE) continue;

                    try
                    {
                        var attr = new NativeHid.HIDD_ATTRIBUTES
                        {
                            Size = (uint)Marshal.SizeOf<NativeHid.HIDD_ATTRIBUTES>()
                        };

                        if (!NativeHid.HidD_GetAttributes(h, ref attr)) continue;
                        if (attr.VendorID != RazerVendorId) continue;
                        if (attr.ProductID != ViperV4ProWiredPid && attr.ProductID != ViperV4ProWirelessPid) continue;

                        if (!NativeHid.HidD_GetPreparsedData(h, out IntPtr ppd)) continue;
                        try
                        {
                            NativeHid.HidP_GetCaps(ppd, out NativeHid.HIDP_CAPS caps);
                            if (caps.FeatureReportByteLength == ReportLength)
                            {
                                var mode = attr.ProductID == ViperV4ProWiredPid
                                    ? ConnectionMode.Wired
                                    : ConnectionMode.Wireless;
                                result.Add(new HidCandidate(path, attr.ProductID, mode));
                            }
                        }
                        finally
                        {
                            NativeHid.HidD_FreePreparsedData(ppd);
                        }
                    }
                    finally
                    {
                        NativeHid.CloseHandle(h);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            NativeHid.SetupDiDestroyDeviceInfoList(info);
        }

        // Wired first, then Wireless
        result.Sort((a, b) => a.ProductId.CompareTo(b.ProductId));
        return result;
    }

    private static OpenDevice? OpenCandidate(HidCandidate candidate)
    {
        IntPtr h = NativeHid.CreateFile(
            candidate.Path,
            NativeHid.GENERIC_READ | NativeHid.GENERIC_WRITE,
            NativeHid.FILE_SHARE_READ | NativeHid.FILE_SHARE_WRITE,
            IntPtr.Zero,
            NativeHid.OPEN_EXISTING,
            0,
            IntPtr.Zero);

        if (h == NativeHid.INVALID_HANDLE_VALUE)
        {
            // Fallback to metadata-only handle (Feature reports still work on some setups)
            h = NativeHid.CreateFile(
                candidate.Path,
                0,
                NativeHid.FILE_SHARE_READ | NativeHid.FILE_SHARE_WRITE,
                IntPtr.Zero,
                NativeHid.OPEN_EXISTING,
                0,
                IntPtr.Zero);
        }

        return h == NativeHid.INVALID_HANDLE_VALUE ? null : new OpenDevice(h, candidate.Mode);
    }

    private static bool WriteDpiXY(IntPtr handle, int dpiX, int dpiY)
    {
        int x = Math.Clamp(dpiX, MinDpi, MaxDpi);
        int y = Math.Clamp(dpiY, MinDpi, MaxDpi);

        byte[] args =
        [
            VarStore,
            (byte)((x >> 8) & 0xFF),
            (byte)(x & 0xFF),
            (byte)((y >> 8) & 0xFF),
            (byte)(y & 0xFF),
            0x00,
            0x00
        ];

        var resp = SendCommand(handle, 0x04, 0x05, 0x07, args);
        return IsSuccess(resp);
    }

    private static bool WriteDpiStages(IntPtr handle, int activeStageOneBased, IReadOnlyList<DpiStage> stages)
    {
        int count = Math.Clamp(stages.Count, 1, MaxDpiStages);
        int active = Math.Clamp(activeStageOneBased, 1, count);

        byte[] args = new byte[0x26];
        args[0] = VarStore;
        args[1] = (byte)active;
        args[2] = (byte)count;

        int offset = 3;
        for (int i = 0; i < count; i++)
        {
            int x = Math.Clamp(stages[i].DpiX, MinDpi, MaxDpi);
            int y = Math.Clamp(stages[i].DpiY, MinDpi, MaxDpi);

            // Viper V4 Pro uses 1-based stage indices (1..5)
            args[offset++] = (byte)(i + 1);
            args[offset++] = (byte)((x >> 8) & 0xFF);
            args[offset++] = (byte)(x & 0xFF);
            args[offset++] = (byte)((y >> 8) & 0xFF);
            args[offset++] = (byte)(y & 0xFF);
            args[offset++] = 0x00;
            args[offset++] = 0x00;
        }

        var resp = SendCommand(handle, 0x04, 0x06, 0x26, args);
        return IsSuccess(resp);
    }

    private static (int ActiveStage, IReadOnlyList<DpiStage> Stages) ParseDpiStages(byte[]? resp, int fallbackX, int fallbackY)
    {
        if (!IsSuccess(resp))
        {
            if (fallbackX > 0)
                return (1, [new DpiStage(1, fallbackX, fallbackY > 0 ? fallbackY : fallbackX)]);
            return (1, Array.Empty<DpiStage>());
        }

        int active = resp![10];
        int count = Math.Clamp((int)resp[11], 0, MaxDpiStages);
        var list = new List<DpiStage>(count);

        for (int i = 0; i < count; i++)
        {
            int off = 12 + i * 7;
            if (off + 5 >= resp.Length) break;
            int id = resp[off];
            int x = (resp[off + 1] << 8) | resp[off + 2];
            int y = (resp[off + 3] << 8) | resp[off + 4];
            if (x > 0)
                list.Add(new DpiStage(id > 0 ? id : i + 1, x, y > 0 ? y : x));
        }

        if (list.Count == 0 && fallbackX > 0)
            list.Add(new DpiStage(1, fallbackX, fallbackY > 0 ? fallbackY : fallbackX));

        active = Math.Clamp(active, 1, Math.Max(1, list.Count));
        return (active, list);
    }

    private static byte[]? SendCommand(IntPtr handle, byte cmdClass, byte cmdId, byte dataSize, byte[]? args)
    {
        byte[] req = new byte[ReportLength];
        req[0] = 0x00; // Report ID
        req[1] = 0x00; // Status: new command
        req[2] = TransactionId;
        req[3] = 0x00;
        req[4] = 0x00;
        req[5] = 0x00;
        req[6] = dataSize;
        req[7] = cmdClass;
        req[8] = cmdId;

        if (args is not null)
            Array.Copy(args, 0, req, 9, Math.Min(args.Length, 80));

        byte crc = 0;
        for (int i = 2; i < 88; i++)
            crc ^= req[1 + i];
        req[89] = crc;
        req[90] = 0x00;

        if (!NativeHid.HidD_SetFeature(handle, req, (uint)req.Length))
            return null;

        // Wait for device response; retry if device reports 0x01 (busy)
        for (int attempt = 0; attempt < 8; attempt++)
        {
            Thread.Sleep(attempt == 0 ? 6 : 12);
            byte[] resp = new byte[ReportLength];
            resp[0] = 0x00;
            if (!NativeHid.HidD_GetFeature(handle, resp, (uint)resp.Length))
                return null;

            byte status = resp[1];
            if (status == StatusBusy)
                continue;

            // Verify matching command class/id
            if (status == StatusSuccess && resp[7] == cmdClass && resp[8] == cmdId)
                return resp;

            if (status != 0x00)
                return resp;
        }

        return null;
    }

    private static bool IsSuccess(byte[]? resp) => resp is not null && resp.Length >= ReportLength && resp[1] == StatusSuccess;

    public static int CodeToPollingRate(byte code) => code switch
    {
        0x01 => 8000,
        0x02 => 4000,
        0x04 => 2000,
        0x08 => 1000,
        0x10 => 500,
        0x20 => 250,
        0x40 => 125,
        _ => 0
    };

    public static byte PollingRateToCode(int hz) => hz switch
    {
        8000 => 0x01,
        4000 => 0x02,
        2000 => 0x04,
        1000 => 0x08,
        500 => 0x10,
        250 => 0x20,
        125 => 0x40,
        _ => 0x00
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ioLock.Dispose();
    }

    private sealed class OpenDevice(IntPtr handle, ConnectionMode mode) : IDisposable
    {
        public IntPtr Handle { get; } = handle;
        public ConnectionMode Mode { get; } = mode;

        public void Dispose()
        {
            if (Handle != IntPtr.Zero && Handle != NativeHid.INVALID_HANDLE_VALUE)
                NativeHid.CloseHandle(Handle);
        }
    }
}
