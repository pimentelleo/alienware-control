using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AlienControl.Core;

public static class CliRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static bool IsCliCommand(string[] args)
    {
        if (args.Length == 0) return false;
        return args.Any(a => a is "--status" or "--json" or "--mode" or "--mux" or "--tcc"
            or "--gpu-oc" or "--fan-boost" or "--gmode" or "--stealth" or "--apply-saved"
            or "--install-startup" or "--uninstall-startup" or "--help" or "-h");
    }

    public static int Run(string[] args)
    {
        if (!Console.IsOutputRedirected)
            AttachConsole(-1);

        if (args.Contains("--help") || args.Contains("-h"))
        {
            PrintHelp();
            return 0;
        }

        if (args.Contains("--install-startup"))
        {
            var r = HardwareController.SetStartupTask(true);
            Console.WriteLine(r.Message);
            return r.Success ? 0 : 1;
        }

        if (args.Contains("--uninstall-startup"))
        {
            var r = HardwareController.SetStartupTask(false);
            Console.WriteLine(r.Message);
            return r.Success ? 0 : 1;
        }

        using var hw = new HardwareController();
        hw.Initialize();

        bool json = args.Contains("--json");
        int exitCode = 0;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--status":
                    PrintStatus(hw, json);
                    break;

                case "--apply-saved":
                    hw.ApplySavedSettingsOnStartup();
                    Console.WriteLine("Configurações salvas aplicadas.");
                    break;

                case "--mode" when i + 1 < args.Length:
                    if (TryParseMode(args[++i], out var mode))
                    {
                        var r = hw.SetThermalMode(mode);
                        Console.WriteLine(r.Message);
                        if (!r.Success) exitCode = 1;
                    }
                    else
                    {
                        Console.Error.WriteLine($"Modo inválido: {args[i]}");
                        exitCode = 1;
                    }
                    break;

                case "--mux" when i + 1 < args.Length:
                    var mArg = args[++i].ToLowerInvariant();
                    if (mArg is "hybrid" or "igpu-on" or "on")
                    {
                        var r = hw.SetIGpuEnabled(true);
                        Console.WriteLine(r.Message);
                        if (!r.Success) exitCode = 1;
                    }
                    else if (mArg is "discrete" or "dgpu" or "igpu-off" or "off")
                    {
                        var r = hw.SetIGpuEnabled(false);
                        Console.WriteLine(r.Message);
                        if (!r.Success) exitCode = 1;
                    }
                    else
                    {
                        Console.Error.WriteLine("Use: --mux hybrid|discrete");
                        exitCode = 1;
                    }
                    break;

                case "--tcc" when i + 1 < args.Length && int.TryParse(args[++i], out var offset):
                    {
                        var r = hw.SetTccOffset(offset);
                        Console.WriteLine(r.Message);
                        if (!r.Success) exitCode = 1;
                    }
                    break;

                case "--gpu-oc" when i + 2 < args.Length && int.TryParse(args[i + 1], out var core) && int.TryParse(args[i + 2], out var mem):
                    {
                        i += 2;
                        int limit = 87;
                        if (i + 1 < args.Length && int.TryParse(args[i + 1], out var lim))
                        {
                            limit = lim;
                            i++;
                        }
                        var preset = (core, mem) switch
                        {
                            (0, 0) => GpuOcPreset.Off,
                            (25, 50) => GpuOcPreset.Overclock01,
                            (50, 100) => GpuOcPreset.Overclock02,
                            _ => GpuOcPreset.Custom
                        };
                        var r = hw.ApplyGpuOverclock(preset, core, mem, limit);
                        Console.WriteLine(r.Message);
                        if (!r.Success) exitCode = 1;
                    }
                    break;

                case "--fan-boost" when i + 2 < args.Length && int.TryParse(args[i + 1], out var cpuB) && int.TryParse(args[i + 2], out var gpuB):
                    {
                        i += 2;
                        var r = hw.SetManualFanBoost(cpuB, gpuB);
                        Console.WriteLine(r.Message);
                        if (!r.Success) exitCode = 1;
                    }
                    break;

                case "--gmode" when i + 1 < args.Length:
                    {
                        bool on = args[++i].Equals("on", StringComparison.OrdinalIgnoreCase);
                        var r = hw.ToggleGMode(on);
                        Console.WriteLine(r.Message);
                        if (!r.Success) exitCode = 1;
                    }
                    break;

                case "--stealth" when i + 1 < args.Length:
                    {
                        bool on = args[++i].Equals("on", StringComparison.OrdinalIgnoreCase);
                        var r = hw.ToggleStealthMode(on);
                        Console.WriteLine(r.Message);
                        if (!r.Success) exitCode = 1;
                    }
                    break;
            }
        }

        return exitCode;
    }

    private static void PrintStatus(HardwareController hw, bool json)
    {
        var snap = hw.ReadTelemetry();
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { hw.IsElevated, hw.Capabilities, Telemetry = snap }, JsonOptions));
            return;
        }

        Console.WriteLine($"AlienControl — {hw.Capabilities.PlatformName} (Admin={hw.IsElevated}, WMI={hw.Capabilities.WmiAvailable})");
        Console.WriteLine($"  Thermal Mode : {snap.ActiveThermalMode.ToDisplayName()} ({(int)snap.ActiveThermalMode}) | G-Mode={snap.GModeActive} | Stealth={snap.StealthModeActive}");
        Console.WriteLine($"  MUX / iGPU   : {snap.MuxState} (Supported={hw.Capabilities.MuxSupported})");
        Console.WriteLine($"  TCC Limit    : Offset={snap.TccOffset}°C -> Max={snap.TccEffectiveMaxC}°C (Range: {hw.Capabilities.TccTjMax - hw.Capabilities.TccMaxOffset}..{hw.Capabilities.TccTjMax}°C)");
        Console.WriteLine($"  CPU          : {snap.CpuTempC}°C | Fan {snap.CpuFanRpm} RPM ({snap.CpuFanPercent}%)");
        Console.WriteLine($"  GPU          : {snap.Gpu.Name} | {snap.GpuTempC}°C | Fan {snap.GpuFanRpm} RPM ({snap.GpuFanPercent}%)");
        Console.WriteLine($"  GPU Telemetry: {snap.Gpu.PowerWatts:F1} W (Default {snap.Gpu.DefaultPowerLimitWatts:F0}W / Max {snap.Gpu.MaxPowerLimitWatts:F0}W) | Core {snap.Gpu.GraphicsClockMHz} MHz | VRAM {snap.Gpu.MemoryClockMHz} MHz | Load {snap.Gpu.UtilizationPercent}%");
        Console.WriteLine($"  GPU OC       : Core {snap.Gpu.CoreOffsetMHz:+#;-#;0} MHz | VRAM {snap.Gpu.MemoryOffsetMHz:+#;-#;0} MHz | Thermal Limit {snap.Gpu.ThermalLimitC}°C (OcAvail={snap.Gpu.OcAvailable})");
        Console.WriteLine($"  Power        : {(snap.OnAcPower ? "AC" : "Bateria")} ({snap.BatteryPercent}%) | App RAM: {snap.AppMemoryMB:F1} MB");
    }

    private static bool TryParseMode(string value, out ThermalMode mode)
    {
        mode = value.ToLowerInvariant() switch
        {
            "quiet" or "silencioso" => ThermalMode.UsttQuiet,
            "cool" or "frio" => ThermalMode.UsttCool,
            "balanced" or "equilibrado" => ThermalMode.UsttBalanced,
            "performance" or "desempenho" => ThermalMode.UsttPerformance,
            "fullspeed" or "overdrive" or "max" or "maximo" => ThermalMode.UsttFullSpeed,
            "gmode" or "g-mode" => ThermalMode.GMode,
            "custom" => ThermalMode.Custom,
            _ => (ThermalMode)(-1)
        };
        return (int)mode >= 0;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("AlienControl CLI:");
        Console.WriteLine("  --status [--json]                   Exibe telemetria e capacidades do BIOS/GPU");
        Console.WriteLine("  --mode <quiet|cool|balanced|performance|fullspeed|gmode|custom>");
        Console.WriteLine("  --mux <hybrid|discrete>             Habilita (hybrid) ou desabilita (discrete) a iGPU");
        Console.WriteLine("  --tcc <0..25>                       Define TCC Offset da CPU (ex: 15 = max 85°C)");
        Console.WriteLine("  --gpu-oc <coreMHz> <vramMHz> [limC] Aplica overclock e limite térmico na NVIDIA GPU");
        Console.WriteLine("  --fan-boost <cpu%> <gpu%>           Define boost manual nas ventoinhas (modo Custom)");
        Console.WriteLine("  --gmode <on|off>                    Alterna G-Mode");
        Console.WriteLine("  --stealth <on|off>                  Alterna Stealth Mode");
        Console.WriteLine("  --apply-saved                       Aplica perfil/TCC/OC salvos");
        Console.WriteLine("  --install-startup / --uninstall-startup");
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);
}
