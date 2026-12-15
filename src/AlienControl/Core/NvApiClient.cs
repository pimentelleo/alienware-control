using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AlienControl.Core;

/// <summary>
/// Direct P/Invoke client for NVIDIA NVML (telemetry) and NVAPI (GPU/VRAM clock offsets & thermal limit).
/// Uses system-installed nvml.dll and nvapi64.dll with zero third-party native dependencies.
/// </summary>
public sealed class NvApiClient : IDisposable
{
    private readonly object _sync = new();
    private bool _disposed;

    // --- NVML state ---
    private nint _nvmlLib;
    private bool _nvmlReady;
    private nint _nvmlDevice;
    private string _gpuName = "NVIDIA GPU";

    // --- NVAPI state ---
    private nint _nvapiLib;
    private bool _nvapiReady;
    private nint _nvapiGpuHandle;

    // NVAPI delegates
    private delegate nint QueryInterfaceDelegate(uint id);
    private delegate int NvApiSimpleDelegate();
    private delegate int EnumPhysicalGpusDelegate([Out] nint[] handles, out int count);
    private delegate int GetFullNameDelegate(nint gpuHandle, StringBuilder name);
    private delegate int GetPstates20V2Delegate(nint gpuHandle, ref NV_GPU_PERF_PSTATES20_INFO_V2 info);
    private delegate int SetPstates20V2Delegate(nint gpuHandle, ref NV_GPU_PERF_PSTATES20_INFO_V2 info);
    private delegate int GetThermalPoliciesInfoDelegate(nint gpuHandle, ref NV_GPU_THERMAL_POLICIES_INFO_V2 info);
    private delegate int GetThermalPoliciesStatusDelegate(nint gpuHandle, ref NV_GPU_THERMAL_POLICIES_STATUS_V2 status);
    private delegate int SetThermalPoliciesStatusDelegate(nint gpuHandle, ref NV_GPU_THERMAL_POLICIES_STATUS_V2 status);

    private GetPstates20V2Delegate? _getPstates20;
    private SetPstates20V2Delegate? _setPstates20;
    private GetThermalPoliciesInfoDelegate? _getThermalInfo;
    private GetThermalPoliciesStatusDelegate? _getThermalStatus;
    private SetThermalPoliciesStatusDelegate? _setThermalStatus;
    private NvApiSimpleDelegate? _nvapiUnload;

    // NVML delegates
    private delegate int NvmlInitDelegate();
    private delegate int NvmlShutdownDelegate();
    private delegate int NvmlDeviceGetHandleByIndexDelegate(uint index, out nint device);
    private delegate int NvmlDeviceGetNameDelegate(nint device, StringBuilder name, uint length);
    private delegate int NvmlDeviceGetTemperatureDelegate(nint device, uint sensorType, out uint temp);
    private delegate int NvmlDeviceGetPowerUsageDelegate(nint device, out uint milliwatts);
    private delegate int NvmlDeviceGetPowerMgmtDefaultLimitDelegate(nint device, out uint milliwatts);
    private delegate int NvmlDeviceGetPowerMgmtLimitConstraintsDelegate(nint device, out uint minMw, out uint maxMw);
    private delegate int NvmlDeviceGetClockInfoDelegate(nint device, uint clockType, out uint mhz);
    private delegate int NvmlDeviceGetUtilizationRatesDelegate(nint device, out NvmlUtilization util);

    private NvmlShutdownDelegate? _nvmlShutdown;
    private NvmlDeviceGetTemperatureDelegate? _nvmlGetTemp;
    private NvmlDeviceGetPowerUsageDelegate? _nvmlGetPower;
    private NvmlDeviceGetPowerMgmtDefaultLimitDelegate? _nvmlGetDefaultLimit;
    private NvmlDeviceGetPowerMgmtLimitConstraintsDelegate? _nvmlGetLimitConstraints;
    private NvmlDeviceGetClockInfoDelegate? _nvmlGetClock;
    private NvmlDeviceGetUtilizationRatesDelegate? _nvmlGetUtil;

    public bool IsTelemetryAvailable => _nvmlReady;
    public bool IsOcAvailable => _nvapiReady && _setPstates20 is not null;
    public string GpuName => _gpuName;

    public void Initialize()
    {
        lock (_sync)
        {
            InitNvml();
            InitNvApi();
        }
    }

    private void InitNvml()
    {
        try
        {
            if (!NativeLibrary.TryLoad("nvml.dll", out _nvmlLib))
            {
                var sysPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvml.dll");
                if (!File.Exists(sysPath) || !NativeLibrary.TryLoad(sysPath, out _nvmlLib))
                    return;
            }

            var init = GetExport<NvmlInitDelegate>(_nvmlLib, "nvmlInit_v2")
                    ?? GetExport<NvmlInitDelegate>(_nvmlLib, "nvmlInit");
            _nvmlShutdown = GetExport<NvmlShutdownDelegate>(_nvmlLib, "nvmlShutdown");
            var getHandle = GetExport<NvmlDeviceGetHandleByIndexDelegate>(_nvmlLib, "nvmlDeviceGetHandleByIndex_v2")
                         ?? GetExport<NvmlDeviceGetHandleByIndexDelegate>(_nvmlLib, "nvmlDeviceGetHandleByIndex");
            var getName = GetExport<NvmlDeviceGetNameDelegate>(_nvmlLib, "nvmlDeviceGetName");
            _nvmlGetTemp = GetExport<NvmlDeviceGetTemperatureDelegate>(_nvmlLib, "nvmlDeviceGetTemperature");
            _nvmlGetPower = GetExport<NvmlDeviceGetPowerUsageDelegate>(_nvmlLib, "nvmlDeviceGetPowerUsage");
            _nvmlGetDefaultLimit = GetExport<NvmlDeviceGetPowerMgmtDefaultLimitDelegate>(_nvmlLib, "nvmlDeviceGetPowerManagementDefaultLimit");
            _nvmlGetLimitConstraints = GetExport<NvmlDeviceGetPowerMgmtLimitConstraintsDelegate>(_nvmlLib, "nvmlDeviceGetPowerManagementLimitConstraints");
            _nvmlGetClock = GetExport<NvmlDeviceGetClockInfoDelegate>(_nvmlLib, "nvmlDeviceGetClockInfo");
            _nvmlGetUtil = GetExport<NvmlDeviceGetUtilizationRatesDelegate>(_nvmlLib, "nvmlDeviceGetUtilizationRates");

            if (init is null || getHandle is null) return;
            if (init() != 0) return;
            if (getHandle(0, out _nvmlDevice) != 0 || _nvmlDevice == 0) return;

            if (getName is not null)
            {
                var sb = new StringBuilder(128);
                if (getName(_nvmlDevice, sb, 128) == 0 && sb.Length > 0)
                    _gpuName = sb.ToString();
            }

            _nvmlReady = true;
        }
        catch
        {
            _nvmlReady = false;
        }
    }

    private void InitNvApi()
    {
        try
        {
            if (!NativeLibrary.TryLoad("nvapi64.dll", out _nvapiLib))
                return;

            var qi = GetExport<QueryInterfaceDelegate>(_nvapiLib, "nvapi_QueryInterface");
            if (qi is null) return;

            var init = QueryFn<NvApiSimpleDelegate>(qi, 0x0150E828); // NvAPI_Initialize
            _nvapiUnload = QueryFn<NvApiSimpleDelegate>(qi, 0xD22BDD7E); // NvAPI_Unload
            var enumGpus = QueryFn<EnumPhysicalGpusDelegate>(qi, 0xE5AC921F); // NvAPI_EnumPhysicalGPUs
            var getFullName = QueryFn<GetFullNameDelegate>(qi, 0xCEEE8E9F); // NvAPI_GPU_GetFullName

            _getPstates20 = QueryFn<GetPstates20V2Delegate>(qi, 0x6FF81213); // NvAPI_GPU_GetPstates20
            _setPstates20 = QueryFn<SetPstates20V2Delegate>(qi, 0x0F4DAE6B); // NvAPI_GPU_SetPstates20
            _getThermalInfo = QueryFn<GetThermalPoliciesInfoDelegate>(qi, 0x0D258BB5); // NvAPI_GPU_ClientThermalPoliciesGetInfo
            _getThermalStatus = QueryFn<GetThermalPoliciesStatusDelegate>(qi, 0xE9C425A1); // NvAPI_GPU_ClientThermalPoliciesGetStatus
            _setThermalStatus = QueryFn<SetThermalPoliciesStatusDelegate>(qi, 0xADBC5997); // NvAPI_GPU_ClientThermalPoliciesSetStatus

            if (init is null || enumGpus is null) return;
            if (init() != 0) return;

            var handles = new nint[64];
            if (enumGpus(handles, out int count) != 0 || count <= 0) return;
            _nvapiGpuHandle = handles[0];

            if (getFullName is not null)
            {
                var sb = new StringBuilder(128);
                if (getFullName(_nvapiGpuHandle, sb) == 0 && sb.Length > 0)
                    _gpuName = sb.ToString();
            }

            _nvapiReady = true;
        }
        catch
        {
            _nvapiReady = false;
        }
    }

    public GpuTelemetry ReadTelemetry()
    {
        lock (_sync)
        {
            var t = new GpuTelemetry
            {
                Available = _nvmlReady || _nvapiReady,
                OcAvailable = IsOcAvailable,
                Name = _gpuName
            };

            if (_nvmlReady && _nvmlDevice != 0)
            {
                if (_nvmlGetTemp is not null && _nvmlGetTemp(_nvmlDevice, 0, out uint temp) == 0)
                    t.TemperatureC = (int)temp;
                if (_nvmlGetPower is not null && _nvmlGetPower(_nvmlDevice, out uint mw) == 0)
                    t.PowerWatts = Math.Round(mw / 1000.0, 1);
                if (_nvmlGetDefaultLimit is not null && _nvmlGetDefaultLimit(_nvmlDevice, out uint defMw) == 0)
                    t.DefaultPowerLimitWatts = Math.Round(defMw / 1000.0, 0);
                if (_nvmlGetLimitConstraints is not null && _nvmlGetLimitConstraints(_nvmlDevice, out _, out uint maxMw) == 0)
                    t.MaxPowerLimitWatts = Math.Round(maxMw / 1000.0, 0);
                if (_nvmlGetClock is not null)
                {
                    if (_nvmlGetClock(_nvmlDevice, 0, out uint grClock) == 0) t.GraphicsClockMHz = (int)grClock;
                    if (_nvmlGetClock(_nvmlDevice, 2, out uint memClock) == 0) t.MemoryClockMHz = (int)memClock;
                }
                if (_nvmlGetUtil is not null && _nvmlGetUtil(_nvmlDevice, out var util) == 0)
                    t.UtilizationPercent = (int)util.Gpu;
            }

            if (_nvapiReady && _nvapiGpuHandle != 0)
            {
                if (TryGetClockOffsetsLocked(out int coreMhz, out int memMhz))
                {
                    t.CoreOffsetMHz = coreMhz;
                    t.MemoryOffsetMHz = memMhz;
                }

                if (TryGetThermalLimitLocked(out int curC, out int minC, out int maxC))
                {
                    t.ThermalLimitC = curC;
                    t.MinThermalLimitC = minC;
                    t.MaxThermalLimitC = maxC;
                }
            }

            return t;
        }
    }

    public OperationResult ApplyOverclock(int coreOffsetMHz, int memoryOffsetMHz, int? thermalLimitC = null)
    {
        lock (_sync)
        {
            if (!_nvapiReady || _nvapiGpuHandle == 0 || _setPstates20 is null)
                return new OperationResult(false, "NVAPI não disponível para esta GPU.");

            coreOffsetMHz = Math.Clamp(coreOffsetMHz, -300, 300);
            memoryOffsetMHz = Math.Clamp(memoryOffsetMHz, -500, 1000);

            // Set P0 Graphics (domain 0) and Memory (domain 4) frequency deltas (in kHz)
            int statusCore = SetSingleClockOffsetLocked(0, coreOffsetMHz * 1000);
            int statusMem = SetSingleClockOffsetLocked(4, memoryOffsetMHz * 1000);

            string thermalNote = string.Empty;
            if (thermalLimitC.HasValue && _setThermalStatus is not null)
            {
                int limit = Math.Clamp(thermalLimitC.Value, 65, 87);
                int tStatus = SetThermalLimitLocked(limit);
                thermalNote = tStatus == 0 ? $", Limite {limit}°C" : $" (ThermalLimit status {tStatus})";
            }

            if (statusCore == 0 && statusMem == 0)
                return new OperationResult(true, $"GPU OC aplicado: Core {coreOffsetMHz:+#;-#;0} MHz, VRAM {memoryOffsetMHz:+#;-#;0} MHz{thermalNote}.");

            return new OperationResult(false, $"NVAPI retornou erro (Core={statusCore}, VRAM={statusMem}).");
        }
    }

    private int SetSingleClockOffsetLocked(uint domainId, int deltaKHz)
    {
        var info = new NV_GPU_PERF_PSTATES20_INFO_V2
        {
            Version = MakeVersion(Marshal.SizeOf<NV_GPU_PERF_PSTATES20_INFO_V2>(), 2),
            NumPstates = 1,
            NumClocks = 1,
            Pstates = new NV_GPU_PSTATE20_ENTRY[16],
            OvVoltages = new NV_GPU_PSTATE20_BASE_VOLTAGE_ENTRY_V1[4]
        };

        info.Pstates[0].PstateId = 0; // P0
        info.Pstates[0].Clocks = new NV_GPU_PSTATE20_CLOCK_ENTRY_V1[8];
        info.Pstates[0].BaseVoltages = new NV_GPU_PSTATE20_BASE_VOLTAGE_ENTRY_V1[4];
        info.Pstates[0].Clocks[0].DomainId = domainId;
        info.Pstates[0].Clocks[0].TypeId = 0;
        info.Pstates[0].Clocks[0].FreqDeltaKHz.Value = deltaKHz;

        // Also initialize remaining Pstates arrays cleanly for marshaling
        for (int i = 1; i < 16; i++)
        {
            info.Pstates[i].Clocks = new NV_GPU_PSTATE20_CLOCK_ENTRY_V1[8];
            info.Pstates[i].BaseVoltages = new NV_GPU_PSTATE20_BASE_VOLTAGE_ENTRY_V1[4];
        }

        int status = _setPstates20!(_nvapiGpuHandle, ref info);
        if (status == -10) // NVAPI_INCOMPATIBLE_STRUCT_VERSION -> try V1
        {
            info.Version = MakeVersion(Marshal.SizeOf<NV_GPU_PERF_PSTATES20_INFO_V2>() - 100, 1);
            status = _setPstates20(_nvapiGpuHandle, ref info);
        }
        return status;
    }

    private bool TryGetClockOffsetsLocked(out int coreMHz, out int memMHz)
    {
        coreMHz = 0;
        memMHz = 0;
        if (_getPstates20 is null) return false;

        var info = CreateEmptyPstates20(2);
        int status = _getPstates20(_nvapiGpuHandle, ref info);
        if (status != 0)
        {
            info = CreateEmptyPstates20(1);
            status = _getPstates20(_nvapiGpuHandle, ref info);
            if (status != 0) return false;
        }

        uint numPstates = Math.Min(info.NumPstates, 16u);
        uint numClocks = Math.Min(info.NumClocks, 8u);
        for (int p = 0; p < numPstates; p++)
        {
            if (info.Pstates[p].PstateId != 0) continue;
            for (int c = 0; c < numClocks; c++)
            {
                var clk = info.Pstates[p].Clocks[c];
                if (clk.DomainId == 0) coreMHz = clk.FreqDeltaKHz.Value / 1000;
                else if (clk.DomainId == 4) memMHz = clk.FreqDeltaKHz.Value / 1000;
            }
            return true;
        }
        return false;
    }

    private bool TryGetThermalLimitLocked(out int currentC, out int minC, out int maxC)
    {
        currentC = 87;
        minC = 65;
        maxC = 87;
        bool ok = false;

        if (_getThermalInfo is not null)
        {
            var info = new NV_GPU_THERMAL_POLICIES_INFO_V2
            {
                Version = MakeVersion(Marshal.SizeOf<NV_GPU_THERMAL_POLICIES_INFO_V2>(), 2),
                Entries = new NV_GPU_THERMAL_POLICY_INFO_ENTRY[4]
            };
            if (_getThermalInfo(_nvapiGpuHandle, ref info) == 0 && info.ValidFlags != 0)
            {
                int min = (int)(info.Entries[0].MinTemp >> 8);
                int max = (int)(info.Entries[0].MaxTemp >> 8);
                if (min >= 50 && max <= 105 && min < max)
                {
                    minC = min;
                    maxC = max;
                }
            }
        }

        if (_getThermalStatus is not null)
        {
            var st = new NV_GPU_THERMAL_POLICIES_STATUS_V2
            {
                Version = MakeVersion(Marshal.SizeOf<NV_GPU_THERMAL_POLICIES_STATUS_V2>(), 2),
                Entries = new NV_GPU_THERMAL_POLICY_STATUS_ENTRY[4]
            };
            if (_getThermalStatus(_nvapiGpuHandle, ref st) == 0 && st.Count > 0)
            {
                int cur = (int)(st.Entries[0].Value >> 8);
                if (cur >= 50 && cur <= 105)
                {
                    currentC = cur;
                    ok = true;
                }
            }
        }

        return ok;
    }

    private int SetThermalLimitLocked(int targetC)
    {
        var st = new NV_GPU_THERMAL_POLICIES_STATUS_V2
        {
            Version = MakeVersion(Marshal.SizeOf<NV_GPU_THERMAL_POLICIES_STATUS_V2>(), 2),
            Count = 1,
            Entries = new NV_GPU_THERMAL_POLICY_STATUS_ENTRY[4]
        };
        st.Entries[0].Controller = 1; // Internal GPU controller
        st.Entries[0].Value = (uint)(targetC << 8);
        st.Entries[0].Flags = 0; // Performance priority (PreferAcoustics = false)
        return _setThermalStatus!(_nvapiGpuHandle, ref st);
    }

    private static NV_GPU_PERF_PSTATES20_INFO_V2 CreateEmptyPstates20(int ver)
    {
        int size = Marshal.SizeOf<NV_GPU_PERF_PSTATES20_INFO_V2>();
        if (ver == 1) size -= 100;
        var info = new NV_GPU_PERF_PSTATES20_INFO_V2
        {
            Version = MakeVersion(size, ver),
            Pstates = new NV_GPU_PSTATE20_ENTRY[16],
            OvVoltages = new NV_GPU_PSTATE20_BASE_VOLTAGE_ENTRY_V1[4]
        };
        for (int i = 0; i < 16; i++)
        {
            info.Pstates[i].Clocks = new NV_GPU_PSTATE20_CLOCK_ENTRY_V1[8];
            info.Pstates[i].BaseVoltages = new NV_GPU_PSTATE20_BASE_VOLTAGE_ENTRY_V1[4];
        }
        return info;
    }

    private static uint MakeVersion(int size, int ver) => (uint)(size | (ver << 16));

    private static T? GetExport<T>(nint lib, string name) where T : Delegate
    {
        return NativeLibrary.TryGetExport(lib, name, out nint addr) && addr != 0
            ? Marshal.GetDelegateForFunctionPointer<T>(addr)
            : null;
    }

    private static T? QueryFn<T>(QueryInterfaceDelegate qi, uint id) where T : Delegate
    {
        nint ptr = qi(id);
        return ptr != 0 ? Marshal.GetDelegateForFunctionPointer<T>(ptr) : null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            try { if (_nvapiReady) _nvapiUnload?.Invoke(); } catch { }
            try { if (_nvmlReady) _nvmlShutdown?.Invoke(); } catch { }
            if (_nvapiLib != 0) { NativeLibrary.Free(_nvapiLib); _nvapiLib = 0; }
            if (_nvmlLib != 0) { NativeLibrary.Free(_nvmlLib); _nvmlLib = 0; }
        }
    }

    // --- Native Structs ---

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NV_GPU_PERF_PSTATES20_PARAM_DELTA
    {
        public int Value;
        public int Min;
        public int Max;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NV_GPU_PSTATE20_CLOCK_ENTRY_V1
    {
        public uint DomainId;
        public uint TypeId;
        public uint IsEditableBitfield;
        public NV_GPU_PERF_PSTATES20_PARAM_DELTA FreqDeltaKHz;
        public uint Data0;
        public uint Data1;
        public uint Data2;
        public uint Data3;
        public uint Data4;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NV_GPU_PSTATE20_BASE_VOLTAGE_ENTRY_V1
    {
        public uint DomainId;
        public uint IsEditableBitfield;
        public uint VoltUV;
        public NV_GPU_PERF_PSTATES20_PARAM_DELTA VoltDeltaUV;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NV_GPU_PSTATE20_ENTRY
    {
        public uint PstateId;
        public uint IsEditableBitfield;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public NV_GPU_PSTATE20_CLOCK_ENTRY_V1[] Clocks;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
        public NV_GPU_PSTATE20_BASE_VOLTAGE_ENTRY_V1[] BaseVoltages;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NV_GPU_PERF_PSTATES20_INFO_V2
    {
        public uint Version;
        public uint IsEditableBitfield;
        public uint NumPstates;
        public uint NumClocks;
        public uint NumBaseVoltages;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public NV_GPU_PSTATE20_ENTRY[] Pstates;
        public uint OvNumVoltages;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
        public NV_GPU_PSTATE20_BASE_VOLTAGE_ENTRY_V1[] OvVoltages;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NV_GPU_THERMAL_POLICY_INFO_ENTRY
    {
        public uint Controller;
        public uint MinTemp;
        public uint DefaultTemp;
        public uint MaxTemp;
        public uint DefaultFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NV_GPU_THERMAL_POLICIES_INFO_V2
    {
        public uint Version;
        public uint ValidFlags;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
        public NV_GPU_THERMAL_POLICY_INFO_ENTRY[] Entries;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NV_GPU_THERMAL_POLICY_STATUS_ENTRY
    {
        public uint Controller;
        public uint Value;
        public uint Flags;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NV_GPU_THERMAL_POLICIES_STATUS_V2
    {
        public uint Version;
        public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
        public NV_GPU_THERMAL_POLICY_STATUS_ENTRY[] Entries;
    }
}
