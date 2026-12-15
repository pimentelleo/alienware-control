using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AlienControl.Core;

public sealed class AppSettings
{
    public ThermalMode PreferredAcMode { get; set; } = ThermalMode.UsttPerformance;
    public ThermalMode PreferredBatteryMode { get; set; } = ThermalMode.UsttQuiet;
    public bool AutoSwitchOnPowerChange { get; set; } = true;
    public bool SyncWindowsPowerMode { get; set; } = true;
    public bool ApplyOnStartup { get; set; } = true;
    public bool ReapplyOnResume { get; set; } = true;
    public bool CaptureHardwareHotkeys { get; set; } = true;

    public int TccOffset { get; set; } = 0;

    public GpuOcPreset GpuOcPreset { get; set; } = GpuOcPreset.Overclock01;
    public int GpuCoreOffsetMHz { get; set; } = 25;
    public int GpuMemoryOffsetMHz { get; set; } = 50;
    public int GpuThermalLimitC { get; set; } = 87;

    public FanCurveConfig FanCurve { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string SettingsPath
    {
        get
        {
            string progData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "AlienControl", "settings.json");
            return progData;
        }
    }

    public static AppSettings Load()
    {
        foreach (var path in CandidatePaths())
        {
            try
            {
                if (File.Exists(path))
                {
                    var json = File.ReadAllText(path);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                    if (loaded is not null)
                    {
                        loaded.FanCurve ??= new FanCurveConfig();
                        return loaded;
                    }
                }
            }
            catch { }
        }
        return new AppSettings();
    }

    public void Save()
    {
        var json = JsonSerializer.Serialize(this, JsonOptions);
        foreach (var path in CandidatePaths())
        {
            try
            {
                var dir = Path.GetDirectoryName(path)!;
                Directory.CreateDirectory(dir);
                File.WriteAllText(path, json);
                return;
            }
            catch { }
        }
    }

    private static IEnumerable<string> CandidatePaths()
    {
        yield return SettingsPath;
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AlienControl", "settings.json");
    }
}
