namespace ViperDesktop.Hardware;

public enum ConnectionMode
{
    Disconnected,
    Sleeping,
    Wired,
    Wireless
}

public sealed record DpiStage(int Index, int DpiX, int DpiY)
{
    public int Dpi => DpiX;
}

public sealed class MouseState
{
    public ConnectionMode Mode { get; init; } = ConnectionMode.Disconnected;
    public string DeviceName { get; init; } = "Razer Viper V4 Pro";
    public int BatteryPercent { get; init; } = -1;
    public bool IsCharging { get; init; }
    public int CurrentDpiX { get; init; }
    public int CurrentDpiY { get; init; }
    public int ActiveDpiStage { get; init; } = 1; // 1-based
    public IReadOnlyList<DpiStage> DpiStages { get; init; } = Array.Empty<DpiStage>();
    public int PollingRateHz { get; init; }
    public string FirmwareVersion { get; init; } = string.Empty;
    public string SerialNumber { get; init; } = string.Empty;
    public int IdleTimeSeconds { get; init; } = 300;
    public int LowBatteryThresholdPercent { get; init; } = 15;
    public DateTime UpdatedAt { get; init; } = DateTime.UtcNow;

    public bool IsConnected => Mode is ConnectionMode.Wired or ConnectionMode.Wireless;

    public static MouseState Disconnected() => new()
    {
        Mode = ConnectionMode.Disconnected,
        UpdatedAt = DateTime.UtcNow
    };

    public static MouseState Sleeping(string? firmware = null, string? serial = null) => new()
    {
        Mode = ConnectionMode.Sleeping,
        FirmwareVersion = firmware ?? string.Empty,
        SerialNumber = serial ?? string.Empty,
        UpdatedAt = DateTime.UtcNow
    };
}
