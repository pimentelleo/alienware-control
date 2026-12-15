using System.Management;

namespace AlienControl.Core;

/// <summary>
/// Thread-safe, leak-free WMI-ACPI client for Alienware BIOS (root\WMI -> AWCCWmiMethodFunction).
/// Every ManagementBaseObject parameter/result is deterministically disposed to avoid COM/LOH leaks.
/// </summary>
public sealed class AwccWmiClient : IDisposable
{
    private const string WmiNamespace = @"\\.\root\WMI";
    private const string WmiClassName = "AWCCWmiMethodFunction";
    private const string PreferredInstance = @"ACPI\PNP0C14\AWCC_0";

    private readonly object _sync = new();
    private ManagementObject? _instance;
    private HashSet<string> _methods = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public bool IsConnected { get; private set; }
    public string? LastError { get; private set; }

    public bool Connect()
    {
        lock (_sync)
        {
            if (_disposed) return false;
            DisposeInstanceLocked();

            try
            {
                var scope = new ManagementScope(WmiNamespace);
                scope.Connect();

                using var wmiClass = new ManagementClass(scope, new ManagementPath(WmiClassName), null);
                _methods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (MethodData m in wmiClass.Methods)
                {
                    if (!string.IsNullOrEmpty(m.Name))
                        _methods.Add(m.Name);
                }

                using var instances = wmiClass.GetInstances();
                ManagementObject? fallback = null;
                foreach (ManagementObject obj in instances)
                {
                    var name = obj["InstanceName"]?.ToString() ?? string.Empty;
                    if (string.Equals(name, PreferredInstance, StringComparison.OrdinalIgnoreCase))
                    {
                        _instance = obj;
                        fallback?.Dispose();
                        fallback = null;
                        break;
                    }
                    if (fallback is null)
                        fallback = obj;
                    else
                        obj.Dispose();
                }

                _instance ??= fallback;
                IsConnected = _instance is not null;
                LastError = IsConnected ? null : "Instância AWCCWmiMethodFunction não encontrada.";
                return IsConnected;
            }
            catch (Exception ex)
            {
                IsConnected = false;
                LastError = ex.Message;
                return false;
            }
        }
    }

    public bool HasMethod(string methodName)
    {
        lock (_sync) return _methods.Contains(methodName);
    }

    public bool Invoke(string methodName, uint arg2, out int result)
    {
        result = -1;
        lock (_sync)
        {
            if (_disposed) return false;
            if (_instance is null && !Connect()) return false;
            if (!_methods.Contains(methodName)) return false;

            try
            {
                using var inParams = _instance!.GetMethodParameters(methodName);
                if (inParams is not null)
                    inParams["arg2"] = arg2;

                using var outParams = _instance.InvokeMethod(methodName, inParams, null);
                if (outParams?["argr"] is null) return false;

                var raw = Convert.ToUInt32(outParams["argr"]);
                result = unchecked((int)raw);
                return true;
            }
            catch (ManagementException ex)
            {
                LastError = ex.Message;
                // Reconnect once if WMI provider reset
                if (Connect() && _instance is not null)
                {
                    try
                    {
                        using var inParams = _instance.GetMethodParameters(methodName);
                        if (inParams is not null) inParams["arg2"] = arg2;
                        using var outParams = _instance.InvokeMethod(methodName, inParams, null);
                        if (outParams?["argr"] is null) return false;
                        result = unchecked((int)Convert.ToUInt32(outParams["argr"]));
                        return true;
                    }
                    catch (Exception retryEx)
                    {
                        LastError = retryEx.Message;
                    }
                }
                return false;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }
    }

    public BiosCapabilities ProbeCapabilities()
    {
        var caps = new BiosCapabilities
        {
            PlatformName = ReadSystemModel()
        };

        if (!IsConnected && !Connect())
        {
            caps.WmiAvailable = false;
            caps.ErrorMessage = LastError ?? "Sem acesso ao WMI (execute como Administrador).";
            return caps;
        }

        caps.WmiAvailable = true;

        // Default thermal mode
        if (Invoke("Thermal_Information", 0x0A, out var defMode) && defMode >= 150 && defMode <= 199)
            caps.DefaultThermalMode = (ThermalMode)defMode;

        // Fan max RPMs (CPU=50, GPU=51)
        if (Invoke("Thermal_Information", ((uint)caps.CpuFanId << 8) | 0x09, out var cpuMax) && cpuMax > 0)
            caps.CpuFanMaxRpm = cpuMax;
        if (Invoke("Thermal_Information", ((uint)caps.GpuFanId << 8) | 0x09, out var gpuMax) && gpuMax > 0)
            caps.GpuFanMaxRpm = gpuMax;

        // MUX Switch (1 = Hybrid / iGPU ON, 2 = dGPU only / iGPU OFF)
        if (Invoke("MUXSwitch", 0x01, out var mux) && (mux == 1 || mux == 2))
            caps.MuxSupported = true;

        // TCC Activation Offset
        if (Invoke("TccControl", 0x01, out var tjMax) && tjMax > 50 && tjMax <= 120)
            caps.TccTjMax = tjMax;
        if (Invoke("TccControl", 0x02, out var maxOffset) && maxOffset > 0 && maxOffset <= 50)
        {
            caps.TccSupported = true;
            caps.TccMaxOffset = maxOffset;
        }

        // GameShiftStatus (G-Mode)
        if (Invoke("GameShiftStatus", 0x02, out var gs) && (gs == 0 || gs == 1))
            caps.GameShiftSupported = true;

        // Intel 200S Boost
        if (Invoke("IntelBoostSwitch", 0x01, out var ib) && (ib == 1 || ib == 2))
            caps.IntelBoostSupported = true;

        // Power adapter wattage
        if (Invoke("PowerInformation", 0x02, out var pwr) && pwr > 0 && pwr < 1000)
            caps.PowerAdapterSupported = true;

        // Touchpad backlight & Bootup sound
        if (Invoke("TouchpadBacklightStatus", 0x01, out var tp) && tp >= 0 && (tp & 0xFF) == 1)
            caps.TouchpadBacklightSupported = true;
        if (Invoke("SystemSoundBootupAnimationStatus", 0x01, out var bs) && bs >= 0 && (bs & 0xFF) == 1)
            caps.BootupSoundSupported = true;

        return caps;
    }

    // --- Thermal ---

    public ThermalMode? GetCurrentThermalMode()
    {
        if (Invoke("Thermal_Information", 0x0B, out var mode) && (mode == 0 || (mode >= 150 && mode <= 199)))
            return (ThermalMode)mode;
        return null;
    }

    public bool ApplyThermalMode(ThermalMode mode)
    {
        uint arg = ((uint)(int)mode << 8) | 0x01u;
        return Invoke("Thermal_Control", arg, out var res) && res == 0;
    }

    public bool SetFanBoostPercent(int fanId, int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        uint arg = ((uint)percent << 16) | ((uint)fanId << 8) | 0x02u;
        return Invoke("Thermal_Control", arg, out var res) && res == 0;
    }

    public int GetSensorTemperature(int sensorId)
    {
        uint arg = ((uint)sensorId << 8) | 0x04u;
        return Invoke("Thermal_Information", arg, out var temp) && temp > 0 && temp < 150 ? temp : 0;
    }

    public int GetFanRpm(int fanId)
    {
        uint arg = ((uint)fanId << 8) | 0x05u;
        return Invoke("Thermal_Information", arg, out var rpm) && rpm >= 0 && rpm < 20000 ? rpm : 0;
    }

    // --- G-Mode / GameShift ---

    public bool GetGameShiftStatus()
    {
        return Invoke("GameShiftStatus", 0x02, out var val) && val == 1;
    }

    public bool SetGameShiftStatus(bool enabled)
    {
        // Notify BIOS GameShift state AND apply thermal mode when enabling
        uint arg = ((enabled ? 1u : 0u) << 8) | 0x01u;
        bool ok = Invoke("GameShiftStatus", arg, out _);
        if (enabled)
            ok = ApplyThermalMode(ThermalMode.GMode) || ok;
        return ok;
    }

    // --- MUX Switch (iGPU Enable/Disable) ---

    public MuxMode GetMuxMode()
    {
        if (!Invoke("MUXSwitch", 0x01, out var val)) return MuxMode.Unsupported;
        return val switch
        {
            1 => MuxMode.HybridIGpuEnabled,
            2 => MuxMode.DiscreteGpuOnly,
            _ => MuxMode.Unsupported
        };
    }

    /// <summary>
    /// Sets MUX Switch state.
    /// enableDiscreteOnly = false -> Hybrid Graphics (iGPU ENABLED, arg 0x0102)
    /// enableDiscreteOnly = true  -> Discrete GPU Only (iGPU DISABLED / MUX ON, arg 0x0202)
    /// Returns (success, rebootRequired).
    /// </summary>
    public (bool Success, bool RebootRequired) SetMuxMode(bool enableDiscreteOnly)
    {
        uint modeVal = enableDiscreteOnly ? 2u : 1u;
        uint arg = (modeVal << 8) | 0x02u;
        if (!Invoke("MUXSwitch", arg, out var res))
            return (false, false);

        return res switch
        {
            0 => (true, false),
            1 => (true, true),
            _ => (false, false)
        };
    }

    // --- TCC Activation Offset ---

    public int GetTccOffset()
    {
        return Invoke("TccControl", 0x03, out var val) && val >= 0 && val <= 50 ? val : 0;
    }

    public bool SetTccOffset(int offset, int maxOffset = 25)
    {
        offset = Math.Clamp(offset, 0, Math.Max(0, maxOffset));
        uint arg = ((uint)offset << 8) | 0x04u;
        return Invoke("TccControl", arg, out var res) && res >= 0;
    }

    // --- Intel Boost ---

    public bool GetIntelBoostEnabled()
    {
        return Invoke("IntelBoostSwitch", 0x01, out var val) && val == 2;
    }

    public (bool Success, bool RebootRequired) SetIntelBoostEnabled(bool enabled)
    {
        uint arg = ((enabled ? 2u : 1u) << 8) | 0x02u;
        if (!Invoke("IntelBoostSwitch", arg, out var res))
            return (false, false);
        return res switch
        {
            0 => (true, false),
            1 => (true, true),
            _ => (false, false)
        };
    }

    // --- Power Adapter ---

    public int GetPowerAdapterWatts(int adapterIndex = 0)
    {
        uint arg = ((uint)adapterIndex << 8) | 0x02u;
        return Invoke("PowerInformation", arg, out var watts) && watts > 0 && watts < 1000 ? watts : 0;
    }

    private static string ReadSystemModel()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Model FROM Win32_ComputerSystem");
            using var results = searcher.Get();
            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    var model = obj["Model"]?.ToString()?.Trim();
                    if (!string.IsNullOrEmpty(model)) return model;
                }
            }
        }
        catch { }
        return "Alienware";
    }

    private void DisposeInstanceLocked()
    {
        if (_instance is not null)
        {
            try { _instance.Dispose(); } catch { }
            _instance = null;
        }
        IsConnected = false;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            DisposeInstanceLocked();
        }
    }
}
