namespace AlienControl.Core;

public enum ThermalMode : int
{
    Custom = 0,
    Quiet = 150,
    Balanced = 151,
    Performance = 152,
    FullSpeed = 153,
    UsttBalanced = 160,
    UsttPerformance = 161,
    UsttCool = 162,
    UsttQuiet = 163,
    UsttFullSpeed = 164,
    UsttBatterySaver = 165,
    GMode = 171
}

public enum MuxMode
{
    Unsupported = 0,
    HybridIGpuEnabled = 1,   // MUX OFF: Intel iGPU + NVIDIA dGPU (default)
    DiscreteGpuOnly = 2      // MUX ON: iGPU bypassed/disabled, dGPU wired directly
}

public enum GpuOcPreset
{
    Off = 0,
    Overclock01 = 1,  // +25 MHz GPU, +50 MHz VRAM
    Overclock02 = 2,  // +50 MHz GPU, +100 MHz VRAM
    Custom = 3
}

public sealed record FanPoint(int TempC, int BoostPercent);

public sealed class FanCurveConfig
{
    public bool Enabled { get; set; } = false;
    public int CpuManualBoost { get; set; } = 0;
    public int GpuManualBoost { get; set; } = 0;

    public List<FanPoint> CpuCurve { get; set; } =
    [
        new(45, 0),
        new(60, 25),
        new(75, 55),
        new(88, 90)
    ];

    public List<FanPoint> GpuCurve { get; set; } =
    [
        new(45, 0),
        new(60, 25),
        new(72, 55),
        new(82, 90)
    ];
}

public sealed class BiosCapabilities
{
    public bool WmiAvailable { get; set; }
    public string PlatformName { get; set; } = "Alienware";
    public string? ErrorMessage { get; set; }

    public int CpuFanId { get; set; } = 50;
    public int GpuFanId { get; set; } = 51;
    public int CpuFanMaxRpm { get; set; } = 6000;
    public int GpuFanMaxRpm { get; set; } = 6000;
    public int CpuSensorId { get; set; } = 1;
    public int GpuSensorId { get; set; } = 6;
    public ThermalMode DefaultThermalMode { get; set; } = ThermalMode.UsttBalanced;

    public bool MuxSupported { get; set; }
    public bool TccSupported { get; set; }
    public int TccTjMax { get; set; } = 100;
    public int TccMaxOffset { get; set; } = 0;
    public bool GameShiftSupported { get; set; }
    public bool IntelBoostSupported { get; set; }
    public bool PowerAdapterSupported { get; set; }
    public bool TouchpadBacklightSupported { get; set; }
    public bool BootupSoundSupported { get; set; }
}

public sealed class GpuTelemetry
{
    public bool Available { get; set; }
    public bool OcAvailable { get; set; }
    public string Name { get; set; } = "NVIDIA GPU";
    public int TemperatureC { get; set; }
    public double PowerWatts { get; set; }
    public double DefaultPowerLimitWatts { get; set; }
    public double MaxPowerLimitWatts { get; set; }
    public int GraphicsClockMHz { get; set; }
    public int MemoryClockMHz { get; set; }
    public int UtilizationPercent { get; set; }
    public int CoreOffsetMHz { get; set; }
    public int MemoryOffsetMHz { get; set; }
    public int ThermalLimitC { get; set; } = 87;
    public int MinThermalLimitC { get; set; } = 65;
    public int MaxThermalLimitC { get; set; } = 87;
}

public sealed class TelemetrySnapshot
{
    public ThermalMode ActiveThermalMode { get; set; } = ThermalMode.UsttBalanced;
    public bool GModeActive { get; set; }
    public bool StealthModeActive { get; set; }
    public MuxMode MuxState { get; set; } = MuxMode.Unsupported;
    public bool MuxRebootPending { get; set; }

    public int CpuTempC { get; set; }
    public int GpuTempC { get; set; }
    public int CpuFanRpm { get; set; }
    public int CpuFanPercent { get; set; }
    public int GpuFanRpm { get; set; }
    public int GpuFanPercent { get; set; }

    public int TccOffset { get; set; }
    public int TccEffectiveMaxC { get; set; } = 100;
    public bool IntelBoostEnabled { get; set; }
    public int PowerAdapterWatts { get; set; }

    public bool OnAcPower { get; set; } = true;
    public int BatteryPercent { get; set; } = 100;
    public bool HasBattery { get; set; } = true;

    public GpuTelemetry Gpu { get; set; } = new();
    public double AppMemoryMB { get; set; }
}

public sealed record OperationResult(bool Success, string Message, bool RebootRequired = false);

public static class ThermalModeExtensions
{
    public static string ToDisplayName(this ThermalMode mode) => mode switch
    {
        ThermalMode.UsttQuiet or ThermalMode.Quiet => "Silencioso",
        ThermalMode.UsttCool => "Frio",
        ThermalMode.UsttBalanced or ThermalMode.Balanced => "Equilibrado",
        ThermalMode.UsttPerformance or ThermalMode.Performance => "Desempenho",
        ThermalMode.UsttFullSpeed or ThermalMode.FullSpeed => "Máximo",
        ThermalMode.UsttBatterySaver => "Economia",
        ThermalMode.GMode => "G-Mode",
        ThermalMode.Custom => "Custom",
        _ => mode.ToString()
    };

    public static string ToShortTag(this ThermalMode mode) => mode switch
    {
        ThermalMode.UsttQuiet or ThermalMode.Quiet => "QUIET",
        ThermalMode.UsttCool => "COOL",
        ThermalMode.UsttBalanced or ThermalMode.Balanced => "BAL",
        ThermalMode.UsttPerformance or ThermalMode.Performance => "PERF",
        ThermalMode.UsttFullSpeed or ThermalMode.FullSpeed => "MAX",
        ThermalMode.UsttBatterySaver => "ECO",
        ThermalMode.GMode => "G-MODE",
        ThermalMode.Custom => "CUSTOM",
        _ => "AUTO"
    };

    public static string ToDescription(this ThermalMode mode) => mode switch
    {
        ThermalMode.UsttQuiet or ThermalMode.Quiet => "BIOS: CPU 2★ · GPU 2★ · Acústica 5★ (silêncio máximo)",
        ThermalMode.UsttCool => "BIOS: CPU 3★ · GPU 2★ · Térmica 5★ (chassi mais frio)",
        ThermalMode.UsttBalanced or ThermalMode.Balanced => "BIOS: CPU 4★ · GPU 3★ · Equilíbrio ideal para trabalho",
        ThermalMode.UsttPerformance or ThermalMode.Performance => "BIOS: CPU 3★ · GPU 4★ · Mais TGP na RTX 3050",
        ThermalMode.UsttFullSpeed or ThermalMode.FullSpeed => "BIOS: CPU 4★ · GPU 5★ · Potência máxima + fans até 6000 RPM",
        ThermalMode.UsttBatterySaver => "BIOS: Economia máxima de bateria",
        ThermalMode.GMode => "BIOS: GameShift / G-Mode (potência máxima imediata)",
        ThermalMode.Custom => "Controle manual / curva de ventoinhas personalizada",
        _ => string.Empty
    };
}
