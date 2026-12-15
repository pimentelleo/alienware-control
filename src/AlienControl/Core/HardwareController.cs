using System.Diagnostics;
using System.IO;
using System.Security.Principal;

namespace AlienControl.Core;

public sealed class HardwareController : IDisposable
{
    public const string ScheduledTaskName = "AlienControl";

    private readonly AwccWmiClient _wmi = new();
    private readonly NvApiClient _nvapi = new();
    private readonly PowerManagerHelper _power = new();
    private FanCurveController? _fanCurve;

    private ThermalMode _modeBeforeOverride = ThermalMode.UsttBalanced;
    private bool _gModeActive;
    private bool _stealthModeActive;
    private bool _muxRebootPending;
    private bool _disposed;

    public BiosCapabilities Capabilities { get; private set; } = new();
    public AppSettings Settings { get; private set; } = new();
    public bool IsElevated { get; } = CheckIsAdmin();

    public event Action<string>? StatusChanged;

    public void Initialize()
    {
        Settings = AppSettings.Load();
        _wmi.Connect();
        Capabilities = _wmi.ProbeCapabilities();
        _nvapi.Initialize();
        _fanCurve = new FanCurveController(_wmi, Capabilities);

        if (Capabilities.WmiAvailable)
        {
            var current = _wmi.GetCurrentThermalMode();
            if (current.HasValue && current.Value != ThermalMode.GMode)
                _modeBeforeOverride = current.Value;
            _gModeActive = Capabilities.GameShiftSupported && _wmi.GetGameShiftStatus();
        }

        _power.AcPowerStateChanged += OnAcPowerChanged;
        _power.SystemResumed += OnSystemResumed;
        _power.StartListening();
    }

    public void ApplySavedSettingsOnStartup()
    {
        if (!Capabilities.WmiAvailable || !Settings.ApplyOnStartup) return;

        var (_, onAc, _) = _power.GetPowerStatus();
        ThermalMode target = onAc ? Settings.PreferredAcMode : Settings.PreferredBatteryMode;

        SetThermalMode(target, saveAsPreferred: false);

        if (Capabilities.TccSupported && Settings.TccOffset > 0)
            SetTccOffset(Settings.TccOffset);

        if (_nvapi.IsOcAvailable)
            ApplyGpuOverclock(Settings.GpuOcPreset, Settings.GpuCoreOffsetMHz, Settings.GpuMemoryOffsetMHz, Settings.GpuThermalLimitC, save: false);

        RaiseStatus($"Perfil inicial aplicado: {target.ToDisplayName()}");
    }

    public TelemetrySnapshot ReadTelemetry()
    {
        var (hasBattery, onAc, batteryPct) = _power.GetPowerStatus();
        var snap = new TelemetrySnapshot
        {
            HasBattery = hasBattery,
            OnAcPower = onAc,
            BatteryPercent = batteryPct,
            MuxRebootPending = _muxRebootPending,
            StealthModeActive = _stealthModeActive,
            Gpu = _nvapi.ReadTelemetry()
        };

        using (var proc = Process.GetCurrentProcess())
            snap.AppMemoryMB = Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 1);

        if (Capabilities.WmiAvailable)
        {
            var activeMode = _wmi.GetCurrentThermalMode();
            if (activeMode.HasValue)
                snap.ActiveThermalMode = activeMode.Value;
            else
                snap.ActiveThermalMode = Capabilities.DefaultThermalMode;

            snap.GModeActive = _gModeActive || snap.ActiveThermalMode == ThermalMode.GMode;
            snap.CpuTempC = _wmi.GetSensorTemperature(Capabilities.CpuSensorId);
            snap.GpuTempC = _wmi.GetSensorTemperature(Capabilities.GpuSensorId);
            if (snap.GpuTempC <= 0 && snap.Gpu.Available)
                snap.GpuTempC = snap.Gpu.TemperatureC;

            snap.CpuFanRpm = _wmi.GetFanRpm(Capabilities.CpuFanId);
            snap.GpuFanRpm = _wmi.GetFanRpm(Capabilities.GpuFanId);
            snap.CpuFanPercent = Capabilities.CpuFanMaxRpm > 0
                ? Math.Clamp((int)Math.Round(snap.CpuFanRpm * 100.0 / Capabilities.CpuFanMaxRpm), 0, 100)
                : 0;
            snap.GpuFanPercent = Capabilities.GpuFanMaxRpm > 0
                ? Math.Clamp((int)Math.Round(snap.GpuFanRpm * 100.0 / Capabilities.GpuFanMaxRpm), 0, 100)
                : 0;

            if (Capabilities.MuxSupported)
                snap.MuxState = _wmi.GetMuxMode();

            if (Capabilities.TccSupported)
            {
                snap.TccOffset = _wmi.GetTccOffset();
                snap.TccEffectiveMaxC = Capabilities.TccTjMax - snap.TccOffset;
            }

            if (Capabilities.IntelBoostSupported)
                snap.IntelBoostEnabled = _wmi.GetIntelBoostEnabled();

            if (Capabilities.PowerAdapterSupported)
                snap.PowerAdapterWatts = _wmi.GetPowerAdapterWatts();
        }

        return snap;
    }

    public OperationResult SetThermalMode(ThermalMode mode, bool saveAsPreferred = true)
    {
        if (!Capabilities.WmiAvailable)
            return new OperationResult(false, "WMI-ACPI indisponível (execute como Administrador).");

        // Stop custom fan loop before switching away from Custom
        if (mode != ThermalMode.Custom)
            _fanCurve?.Stop();

        // Exit G-Mode flag if switching to another mode
        if (mode != ThermalMode.GMode && _gModeActive)
        {
            _gModeActive = false;
            if (Capabilities.GameShiftSupported)
                _wmi.SetGameShiftStatus(false);
        }

        // Exit Stealth flag if switching to non-Quiet mode
        if (mode != ThermalMode.UsttQuiet && mode != ThermalMode.Quiet)
            _stealthModeActive = false;

        bool ok = _wmi.ApplyThermalMode(mode);
        if (!ok)
            return new OperationResult(false, $"BIOS rejeitou o modo {mode.ToDisplayName()}.");

        if (mode == ThermalMode.Custom)
        {
            if (Settings.FanCurve.Enabled)
            {
                _fanCurve?.Start(Settings.FanCurve);
            }
            else
            {
                _wmi.SetFanBoostPercent(Capabilities.CpuFanId, Settings.FanCurve.CpuManualBoost);
                _wmi.SetFanBoostPercent(Capabilities.GpuFanId, Settings.FanCurve.GpuManualBoost);
            }
        }
        else if (mode != ThermalMode.GMode)
        {
            _modeBeforeOverride = mode;
        }

        if (Settings.SyncWindowsPowerMode)
            PowerManagerHelper.SetWindowsPowerOverlay(mode);

        if (saveAsPreferred && mode != ThermalMode.GMode)
        {
            var (_, onAc, _) = _power.GetPowerStatus();
            if (onAc) Settings.PreferredAcMode = mode;
            else Settings.PreferredBatteryMode = mode;
            Settings.Save();
        }

        var msg = $"Modo térmico: {mode.ToDisplayName()}";
        RaiseStatus(msg);
        return new OperationResult(true, msg);
    }

    public OperationResult ToggleGMode(bool? forceState = null)
    {
        if (!Capabilities.WmiAvailable)
            return new OperationResult(false, "WMI-ACPI indisponível.");

        bool target = forceState ?? !_gModeActive;
        if (target)
        {
            var current = _wmi.GetCurrentThermalMode();
            if (current.HasValue && current.Value != ThermalMode.GMode)
                _modeBeforeOverride = current.Value;

            _fanCurve?.Stop();
            _stealthModeActive = false;

            bool ok = Capabilities.GameShiftSupported
                ? _wmi.SetGameShiftStatus(true)
                : _wmi.ApplyThermalMode(ThermalMode.UsttFullSpeed);

            if (!ok) return new OperationResult(false, "Falha ao ativar G-Mode.");
            _gModeActive = true;
            if (Settings.SyncWindowsPowerMode)
                PowerManagerHelper.SetWindowsPowerOverlay(ThermalMode.GMode);

            RaiseStatus("G-Mode ATIVADO (potência máxima)");
            return new OperationResult(true, "G-Mode ATIVADO.");
        }
        else
        {
            _gModeActive = false;
            if (Capabilities.GameShiftSupported)
                _wmi.SetGameShiftStatus(false);

            var restore = _modeBeforeOverride == ThermalMode.GMode ? ThermalMode.UsttBalanced : _modeBeforeOverride;
            var res = SetThermalMode(restore, saveAsPreferred: false);
            RaiseStatus($"G-Mode desativado → {restore.ToDisplayName()}");
            return new OperationResult(res.Success, $"G-Mode desativado (restaurado {restore.ToDisplayName()}).");
        }
    }

    public OperationResult ToggleStealthMode(bool? forceState = null)
    {
        if (!Capabilities.WmiAvailable)
            return new OperationResult(false, "WMI-ACPI indisponível.");

        bool target = forceState ?? !_stealthModeActive;
        if (target)
        {
            var current = _wmi.GetCurrentThermalMode();
            if (current.HasValue && current.Value != ThermalMode.UsttQuiet && current.Value != ThermalMode.GMode)
                _modeBeforeOverride = current.Value;

            _gModeActive = false;
            if (Capabilities.GameShiftSupported) _wmi.SetGameShiftStatus(false);

            var res = SetThermalMode(ThermalMode.UsttQuiet, saveAsPreferred: false);
            if (!res.Success) return res;

            _stealthModeActive = true;
            RaiseStatus("Stealth Mode ATIVADO (Silencioso)");
            return new OperationResult(true, "Stealth Mode ATIVADO.");
        }
        else
        {
            _stealthModeActive = false;
            var restore = _modeBeforeOverride is ThermalMode.UsttQuiet or ThermalMode.GMode
                ? ThermalMode.UsttBalanced
                : _modeBeforeOverride;
            var res = SetThermalMode(restore, saveAsPreferred: false);
            RaiseStatus($"Stealth Mode desativado → {restore.ToDisplayName()}");
            return new OperationResult(res.Success, $"Stealth Mode desativado (restaurado {restore.ToDisplayName()}).");
        }
    }

    /// <summary>
    /// Controls MUX Switch (iGPU Enable/Disable).
    /// enableIGpu = true  -> Hybrid Graphics (Intel iGPU + RTX 3050)
    /// enableIGpu = false -> Discrete GPU Only (iGPU disabled, RTX 3050 wired directly)
    /// </summary>
    public OperationResult SetIGpuEnabled(bool enableIGpu)
    {
        if (!Capabilities.WmiAvailable || !Capabilities.MuxSupported)
            return new OperationResult(false, "MUX Switch (controle da iGPU) não suportado por este BIOS.");

        bool enableDiscreteOnly = !enableIGpu;
        var (ok, rebootRequired) = _wmi.SetMuxMode(enableDiscreteOnly);
        if (!ok)
            return new OperationResult(false, "Falha ao alterar o MUX Switch no BIOS.");

        if (rebootRequired)
            _muxRebootPending = true;

        string label = enableIGpu
            ? "Modo Híbrido (iGPU Habilitada)"
            : "Somente GPU Dedicada (iGPU Desabilitada / MUX ON)";
        string msg = rebootRequired
            ? $"{label} salvo no BIOS — reinicie o Windows para aplicar."
            : $"{label} aplicado.";

        RaiseStatus(msg);
        return new OperationResult(true, msg, rebootRequired);
    }

    public OperationResult SetTccOffset(int offset)
    {
        if (!Capabilities.WmiAvailable || !Capabilities.TccSupported)
            return new OperationResult(false, "TCC Offset não suportado por este BIOS.");

        offset = Math.Clamp(offset, 0, Capabilities.TccMaxOffset);
        bool ok = _wmi.SetTccOffset(offset, Capabilities.TccMaxOffset);
        if (!ok)
            return new OperationResult(false, "BIOS rejeitou o valor de TCC Offset.");

        Settings.TccOffset = offset;
        Settings.Save();

        int maxTemp = Capabilities.TccTjMax - offset;
        string msg = offset == 0
            ? $"TCC Offset desativado (teto padrão {Capabilities.TccTjMax}°C)"
            : $"TCC Offset: -{offset}°C (CPU limitada a {maxTemp}°C)";
        RaiseStatus(msg);
        return new OperationResult(true, msg);
    }

    public OperationResult SetManualFanBoost(int cpuPercent, int gpuPercent)
    {
        if (!Capabilities.WmiAvailable)
            return new OperationResult(false, "WMI-ACPI indisponível.");

        cpuPercent = Math.Clamp(cpuPercent, 0, 100);
        gpuPercent = Math.Clamp(gpuPercent, 0, 100);

        Settings.FanCurve.Enabled = false;
        Settings.FanCurve.CpuManualBoost = cpuPercent;
        Settings.FanCurve.GpuManualBoost = gpuPercent;
        Settings.Save();

        _fanCurve?.Stop();
        _wmi.ApplyThermalMode(ThermalMode.Custom);
        bool ok1 = _wmi.SetFanBoostPercent(Capabilities.CpuFanId, cpuPercent);
        bool ok2 = _wmi.SetFanBoostPercent(Capabilities.GpuFanId, gpuPercent);

        string msg = ok1 && ok2
            ? $"Boost manual: CPU {cpuPercent}%, GPU {gpuPercent}%"
            : "Falha ao aplicar boost manual das ventoinhas.";
        RaiseStatus(msg);
        return new OperationResult(ok1 && ok2, msg);
    }

    public OperationResult SetCustomFanCurveEnabled(bool enabled)
    {
        if (!Capabilities.WmiAvailable)
            return new OperationResult(false, "WMI-ACPI indisponível.");

        Settings.FanCurve.Enabled = enabled;
        Settings.Save();

        if (enabled)
        {
            _wmi.ApplyThermalMode(ThermalMode.Custom);
            _fanCurve?.Start(Settings.FanCurve);
            RaiseStatus("Curva customizada de ventoinhas ATIVADA");
            return new OperationResult(true, "Curva customizada de ventoinhas ativada.");
        }
        else
        {
            _fanCurve?.Stop();
            RaiseStatus("Curva customizada de ventoinhas desativada");
            return new OperationResult(true, "Curva customizada desativada.");
        }
    }

    public OperationResult ApplyGpuOverclock(GpuOcPreset preset, int customCoreMHz = 0, int customMemMHz = 0, int thermalLimitC = 87, bool save = true)
    {
        int core = preset switch
        {
            GpuOcPreset.Off => 0,
            GpuOcPreset.Overclock01 => 25,
            GpuOcPreset.Overclock02 => 50,
            _ => customCoreMHz
        };
        int mem = preset switch
        {
            GpuOcPreset.Off => 0,
            GpuOcPreset.Overclock01 => 50,
            GpuOcPreset.Overclock02 => 100,
            _ => customMemMHz
        };

        var res = _nvapi.ApplyOverclock(core, mem, thermalLimitC);
        if (res.Success && save)
        {
            Settings.GpuOcPreset = preset;
            Settings.GpuCoreOffsetMHz = core;
            Settings.GpuMemoryOffsetMHz = mem;
            Settings.GpuThermalLimitC = thermalLimitC;
            Settings.Save();
        }
        RaiseStatus(res.Message);
        return res;
    }

    public OperationResult SetIntelBoost(bool enabled)
    {
        if (!Capabilities.WmiAvailable || !Capabilities.IntelBoostSupported)
            return new OperationResult(false, "Intel Boost Switch não suportado por este BIOS.");

        var (ok, reboot) = _wmi.SetIntelBoostEnabled(enabled);
        string msg = ok
            ? $"Intel Boost {(enabled ? "habilitado" : "desabilitado")}{(reboot ? " (reinicie para aplicar)" : "")}."
            : "Falha ao alterar Intel Boost.";
        RaiseStatus(msg);
        return new OperationResult(ok, msg, reboot);
    }

    public static bool IsStartupTaskInstalled()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{ScheduledTaskName}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            p?.WaitForExit(3000);
            return p?.ExitCode == 0;
        }
        catch { return false; }
    }

    public static OperationResult SetStartupTask(bool enable)
    {
        try
        {
            string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "AlienControl.exe");
            string args = enable
                ? $"/Create /F /TN \"{ScheduledTaskName}\" /SC ONLOGON /RL HIGHEST /TR \"\\\"{exePath}\\\" --minimized\""
                : $"/Delete /F /TN \"{ScheduledTaskName}\"";

            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = args,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            p?.WaitForExit(5000);
            if (p?.ExitCode == 0)
                return new OperationResult(true, enable ? "Inicialização automática elevada configurada (sem UAC)." : "Inicialização automática removida.");

            var err = p?.StandardError.ReadToEnd()?.Trim();
            return new OperationResult(false, string.IsNullOrEmpty(err) ? "Falha ao configurar tarefa agendada." : err);
        }
        catch (Exception ex)
        {
            return new OperationResult(false, ex.Message);
        }
    }

    public static void RestartWindows()
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "shutdown.exe",
            Arguments = "/r /t 3 /c \"AlienControl: reiniciando para aplicar configuração do MUX Switch (iGPU)\"",
            CreateNoWindow = true,
            UseShellExecute = false
        });
    }

    private void OnAcPowerChanged(bool onAc)
    {
        if (!Settings.AutoSwitchOnPowerChange || !Capabilities.WmiAvailable || _gModeActive || _stealthModeActive)
            return;

        ThermalMode target = onAc ? Settings.PreferredAcMode : Settings.PreferredBatteryMode;
        SetThermalMode(target, saveAsPreferred: false);
        RaiseStatus(onAc
            ? $"Conectado na tomada → {target.ToDisplayName()}"
            : $"Na bateria → {target.ToDisplayName()}");
    }

    private void OnSystemResumed()
    {
        if (!Settings.ReapplyOnResume || !Capabilities.WmiAvailable) return;
        Task.Delay(2500).ContinueWith(_ =>
        {
            if (_disposed) return;
            var (_, onAc, _) = _power.GetPowerStatus();
            ThermalMode target = onAc ? Settings.PreferredAcMode : Settings.PreferredBatteryMode;
            SetThermalMode(target, saveAsPreferred: false);
            if (Capabilities.TccSupported && Settings.TccOffset > 0)
                SetTccOffset(Settings.TccOffset);
        });
    }

    private void RaiseStatus(string message) => StatusChanged?.Invoke(message);

    private static bool CheckIsAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _fanCurve?.Dispose();
        _power.Dispose();
        _nvapi.Dispose();
        _wmi.Dispose();
    }
}
