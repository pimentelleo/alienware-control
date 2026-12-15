using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AlienControl.Core;

public sealed class PowerManagerHelper : IDisposable
{
    public event Action<bool>? AcPowerStateChanged;
    public event Action? SystemResumed;

    private bool _lastOnAc = true;
    private bool _subscribed;

    public PowerManagerHelper()
    {
        var (_, onAc, _) = GetPowerStatus();
        _lastOnAc = onAc;
    }

    public void StartListening()
    {
        if (_subscribed) return;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _subscribed = true;
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            SystemResumed?.Invoke();
            return;
        }

        if (e.Mode == PowerModes.StatusChange)
        {
            var (_, onAc, _) = GetPowerStatus();
            if (onAc != _lastOnAc)
            {
                _lastOnAc = onAc;
                AcPowerStateChanged?.Invoke(onAc);
            }
        }
    }

    public (bool HasBattery, bool OnAcPower, int BatteryPercent) GetPowerStatus()
    {
        if (GetSystemPowerStatus(out var st))
        {
            bool hasBattery = (st.BatteryFlag & 128) == 0 && st.BatteryFlag != 255;
            bool onAc = st.ACLineStatus != 0;
            int pct = st.BatteryLifePercent <= 100 ? st.BatteryLifePercent : 100;
            return (hasBattery, onAc, pct);
        }
        return (true, true, 100);
    }

    /// <summary>
    /// Sets Windows 11 Power Mode Overlay (Better Battery / Balanced / Best Performance).
    /// </summary>
    public static void SetWindowsPowerOverlay(ThermalMode mode)
    {
        try
        {
            Guid overlay = mode switch
            {
                ThermalMode.UsttQuiet or ThermalMode.Quiet or ThermalMode.UsttBatterySaver => PowerOverlayBetterBattery,
                ThermalMode.UsttPerformance or ThermalMode.Performance or ThermalMode.UsttFullSpeed or ThermalMode.FullSpeed or ThermalMode.GMode => PowerOverlayBestPerformance,
                _ => PowerOverlayBalanced
            };
            PowerSetActiveOverlayScheme(overlay);
        }
        catch { }
    }

    private static readonly Guid PowerOverlayBetterBattery = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    private static readonly Guid PowerOverlayBalanced = new("00000000-0000-0000-0000-000000000000");
    private static readonly Guid PowerOverlayBestPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    [DllImport("powrprof.dll", EntryPoint = "PowerSetActiveOverlayScheme")]
    private static extern uint PowerSetActiveOverlayScheme(Guid overlaySchemeGuid);

    public void Dispose()
    {
        if (_subscribed)
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _subscribed = false;
        }
    }
}
