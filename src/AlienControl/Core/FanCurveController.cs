namespace AlienControl.Core;

/// <summary>
/// Lightweight background fan curve controller.
/// Runs ONLY when ThermalMode.Custom + FanCurveConfig.Enabled is active (0% CPU/WMI overhead in BIOS preset modes).
/// </summary>
public sealed class FanCurveController : IDisposable
{
    private readonly AwccWmiClient _wmi;
    private readonly BiosCapabilities _caps;
    private readonly object _sync = new();
    private System.Threading.Timer? _timer;
    private FanCurveConfig _config = new();
    private int _lastCpuBoost = -1;
    private int _lastGpuBoost = -1;
    private bool _running;

    public FanCurveController(AwccWmiClient wmi, BiosCapabilities caps)
    {
        _wmi = wmi;
        _caps = caps;
    }

    public bool IsRunning => _running;

    public void Start(FanCurveConfig config)
    {
        lock (_sync)
        {
            _config = config;
            _lastCpuBoost = -1;
            _lastGpuBoost = -1;
            _running = true;
            _timer?.Dispose();
            _timer = new System.Threading.Timer(Tick, null, TimeSpan.Zero, TimeSpan.FromSeconds(3));
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            _running = false;
            _timer?.Dispose();
            _timer = null;
            _lastCpuBoost = -1;
            _lastGpuBoost = -1;
        }
    }

    private void Tick(object? state)
    {
        lock (_sync)
        {
            if (!_running || !_wmi.IsConnected) return;
            try
            {
                int cpuTemp = _wmi.GetSensorTemperature(_caps.CpuSensorId);
                int gpuTemp = _wmi.GetSensorTemperature(_caps.GpuSensorId);

                int cpuTarget = Interpolate(_config.CpuCurve, cpuTemp);
                int gpuTarget = Interpolate(_config.GpuCurve, gpuTemp);

                if (_lastCpuBoost < 0 || Math.Abs(cpuTarget - _lastCpuBoost) >= 4)
                {
                    if (_wmi.SetFanBoostPercent(_caps.CpuFanId, cpuTarget))
                        _lastCpuBoost = cpuTarget;
                }

                if (_lastGpuBoost < 0 || Math.Abs(gpuTarget - _lastGpuBoost) >= 4)
                {
                    if (_wmi.SetFanBoostPercent(_caps.GpuFanId, gpuTarget))
                        _lastGpuBoost = gpuTarget;
                }
            }
            catch { }
        }
    }

    public static int Interpolate(List<FanPoint> points, int tempC)
    {
        if (points.Count == 0) return 0;
        var ordered = points.OrderBy(p => p.TempC).ToList();
        if (tempC <= ordered[0].TempC) return Math.Clamp(ordered[0].BoostPercent, 0, 100);
        if (tempC >= ordered[^1].TempC) return Math.Clamp(ordered[^1].BoostPercent, 0, 100);

        for (int i = 0; i < ordered.Count - 1; i++)
        {
            var a = ordered[i];
            var b = ordered[i + 1];
            if (tempC >= a.TempC && tempC <= b.TempC)
            {
                if (b.TempC == a.TempC) return Math.Clamp(b.BoostPercent, 0, 100);
                double t = (double)(tempC - a.TempC) / (b.TempC - a.TempC);
                return Math.Clamp((int)Math.Round(a.BoostPercent + t * (b.BoostPercent - a.BoostPercent)), 0, 100);
            }
        }
        return 0;
    }

    public void Dispose() => Stop();
}
