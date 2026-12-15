using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AlienControl.Core;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using MessageBox = System.Windows.MessageBox;

namespace AlienControl.UI;

public partial class MainWindow : Window
{
    private readonly HardwareController _hw;
    private readonly Action _exitApp;
    private readonly DispatcherTimer _pollTimer;
    private bool _suppressUiEvents;
    private bool _closingForReal;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;

    private readonly Brush _bgDefault;
    private readonly Brush _borderDefault;
    private readonly Brush _bgCyan;
    private readonly Brush _borderCyan;
    private readonly Brush _bgRed;
    private readonly Brush _borderRed;
    private readonly Brush _bgGreen;
    private readonly Brush _borderGreen;

    private sealed record ModeComboItem(ThermalMode Mode, string Label)
    {
        public override string ToString() => Label;
    }

    public MainWindow(HardwareController hw, Action exitApp)
    {
        InitializeComponent();
        _hw = hw;
        _exitApp = exitApp;

        _bgDefault = (Brush)Resources["BgBtn"];
        _borderDefault = (Brush)Resources["BorderSubtle"];
        _bgCyan = (Brush)Resources["AccentCyanBg"];
        _borderCyan = (Brush)Resources["AccentCyan"];
        _bgRed = (Brush)Resources["AccentRedBg"];
        _borderRed = (Brush)Resources["AccentRed"];
        _bgGreen = (Brush)Resources["AccentGreenBg"];
        _borderGreen = (Brush)Resources["AccentGreen"];

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _pollTimer.Tick += (_, _) => RefreshTelemetry();

        _hw.StatusChanged += msg => Dispatcher.BeginInvoke(() => StatusFooterText.Text = msg);

        InitializeStaticUi();
    }

    private void InitializeStaticUi()
    {
        _suppressUiEvents = true;
        try
        {
            PlatformText.Text = _hw.Capabilities.PlatformName;

            if (!_hw.IsElevated || !_hw.Capabilities.WmiAvailable)
            {
                ElevationBanner.Visibility = Visibility.Visible;
                AdminBadge.Background = _bgRed;
                AdminBadge.BorderBrush = _borderRed;
                AdminBadgeText.Text = _hw.IsElevated ? "SEM WMI" : "SEM ADMIN";
                AdminBadgeText.Foreground = _borderRed;
            }

            MuxCard.Visibility = _hw.Capabilities.MuxSupported ? Visibility.Visible : Visibility.Collapsed;
            TccCard.Visibility = _hw.Capabilities.TccSupported ? Visibility.Visible : Visibility.Collapsed;

            if (_hw.Capabilities.TccSupported)
                SliderTcc.Maximum = _hw.Capabilities.TccMaxOffset;

            var items = new[]
            {
                new ModeComboItem(ThermalMode.UsttQuiet, "Silencioso"),
                new ModeComboItem(ThermalMode.UsttCool, "Frio"),
                new ModeComboItem(ThermalMode.UsttBalanced, "Equilibrado"),
                new ModeComboItem(ThermalMode.UsttPerformance, "Desempenho"),
                new ModeComboItem(ThermalMode.UsttFullSpeed, "Overdrive")
            };
            CmbAcMode.ItemsSource = items;
            CmbBatteryMode.ItemsSource = items;

            CmbAcMode.SelectedItem = items.FirstOrDefault(i => i.Mode == _hw.Settings.PreferredAcMode) ?? items[3];
            CmbBatteryMode.SelectedItem = items.FirstOrDefault(i => i.Mode == _hw.Settings.PreferredBatteryMode) ?? items[0];

            ChkAutoSwitchAc.IsChecked = _hw.Settings.AutoSwitchOnPowerChange;
            ChkSyncWinPower.IsChecked = _hw.Settings.SyncWindowsPowerMode;
            ChkApplyStartup.IsChecked = _hw.Settings.ApplyOnStartup;
            ChkHotkeys.IsChecked = _hw.Settings.CaptureHardwareHotkeys;
            ChkStartWithWindows.IsChecked = HardwareController.IsStartupTaskInstalled();

            SliderCpuBoost.Value = _hw.Settings.FanCurve.CpuManualBoost;
            SliderGpuBoost.Value = _hw.Settings.FanCurve.GpuManualBoost;
            ChkCustomCurve.IsChecked = _hw.Settings.FanCurve.Enabled;
            CpuBoostLabel.Text = $"{_hw.Settings.FanCurve.CpuManualBoost}%";
            GpuBoostLabel.Text = $"{_hw.Settings.FanCurve.GpuManualBoost}%";

            SliderGpuCore.Value = _hw.Settings.GpuCoreOffsetMHz;
            SliderGpuMem.Value = _hw.Settings.GpuMemoryOffsetMHz;
            SliderGpuLimit.Value = _hw.Settings.GpuThermalLimitC;
            UpdateGpuOcLabels();
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    public void ShowNearTray()
    {
        RefreshTelemetry();
        PositionBottomRight();
        Show();
        Activate();
        _pollTimer.Start();
    }

    public void HideToTray()
    {
        _pollTimer.Stop();
        Hide();
    }

    public void ToggleVisibility()
    {
        if (IsVisible)
        {
            HideToTray();
        }
        else if ((DateTime.UtcNow - _lastDeactivatedUtc).TotalMilliseconds > 250)
        {
            ShowNearTray();
        }
    }

    public void ForceClose()
    {
        _closingForReal = true;
        _pollTimer.Stop();
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_closingForReal)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        base.OnClosing(e);
    }

    private void PositionBottomRight()
    {
        UpdateLayout();
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - ActualWidth - 4;
        Top = workArea.Bottom - ActualHeight - 4;
        if (Top < workArea.Top + 4) Top = workArea.Top + 4;
    }

    public TelemetrySnapshot RefreshTelemetry()
    {
        var snap = _hw.ReadTelemetry();
        _suppressUiEvents = true;
        try
        {
            SelfRamText.Text = $"RAM: {snap.AppMemoryMB:F0} MB";
            PowerBadgeText.Text = snap.HasBattery
                ? (snap.OnAcPower ? $"⚡ AC {snap.BatteryPercent}%" : $"🔋 {snap.BatteryPercent}%")
                : "⚡ AC";

            CpuTempText.Text = snap.CpuTempC > 0 ? $"{snap.CpuTempC}°C" : "--°C";
            CpuFanText.Text = $"Fan: {snap.CpuFanRpm} RPM ({snap.CpuFanPercent}%)";
            CpuTccText.Text = _hw.Capabilities.TccSupported
                ? $"Teto TCC: {snap.TccEffectiveMaxC}°C (Offset -{snap.TccOffset}°C)"
                : "TCC não suportado";

            GpuLabelText.Text = string.IsNullOrWhiteSpace(snap.Gpu.Name) ? "GPU" : snap.Gpu.Name.Replace("NVIDIA GeForce ", "").Replace(" Laptop GPU", "");
            GpuTempText.Text = snap.GpuTempC > 0 ? $"{snap.GpuTempC}°C" : "--°C";
            GpuFanText.Text = $"Fan: {snap.GpuFanRpm} RPM ({snap.GpuFanPercent}%)";
            GpuPowerClockText.Text = snap.Gpu.Available
                ? $"{snap.Gpu.PowerWatts:F0}W / {snap.Gpu.MaxPowerLimitWatts:F0}W · {snap.Gpu.GraphicsClockMHz} MHz"
                : "GPU em repouso (Optimus)";

            ActiveModeText.Text = snap.GModeActive
                ? "G-Mode"
                : snap.StealthModeActive
                    ? "Stealth"
                    : snap.ActiveThermalMode.ToDisplayName();

            HighlightModeButton(BtnQuiet, snap.ActiveThermalMode == ThermalMode.UsttQuiet && !snap.StealthModeActive, _bgCyan, _borderCyan);
            HighlightModeButton(BtnCool, snap.ActiveThermalMode == ThermalMode.UsttCool, _bgCyan, _borderCyan);
            HighlightModeButton(BtnBalanced, snap.ActiveThermalMode == ThermalMode.UsttBalanced, _bgCyan, _borderCyan);
            HighlightModeButton(BtnPerformance, snap.ActiveThermalMode == ThermalMode.UsttPerformance, _bgCyan, _borderCyan);
            HighlightModeButton(BtnFullSpeed, snap.ActiveThermalMode == ThermalMode.UsttFullSpeed, _bgRed, _borderRed);
            HighlightModeButton(BtnCustom, snap.ActiveThermalMode == ThermalMode.Custom, _bgCyan, _borderCyan);

            HighlightModeButton(BtnGMode, snap.GModeActive, _bgRed, _borderRed);
            HighlightModeButton(BtnStealth, snap.StealthModeActive, _bgGreen, _borderGreen);

            // MUX / iGPU state
            if (_hw.Capabilities.MuxSupported)
            {
                bool hybrid = snap.MuxState == MuxMode.HybridIGpuEnabled;
                bool discrete = snap.MuxState == MuxMode.DiscreteGpuOnly;
                MuxStatusText.Text = hybrid ? "iGPU Ativa (Híbrido)"
                    : discrete ? "iGPU Off (Somente RTX)"
                    : "Desconhecido";
                MuxStatusText.Foreground = hybrid ? _borderGreen : _borderCyan;
                HighlightModeButton(BtnMuxHybrid, hybrid, _bgGreen, _borderGreen);
                HighlightModeButton(BtnMuxDiscrete, discrete, _bgCyan, _borderCyan);
                MuxRebootBanner.Visibility = snap.MuxRebootPending ? Visibility.Visible : Visibility.Collapsed;
            }

            // TCC Slider sync (only when not dragging)
            if (_hw.Capabilities.TccSupported && !SliderTcc.IsMouseCaptureWithin)
            {
                SliderTcc.Value = snap.TccOffset;
                TccValueText.Text = $"Máx {snap.TccEffectiveMaxC}°C (Offset -{snap.TccOffset}°C)";
            }

            // GPU OC highlight
            GpuOcCard.Visibility = snap.Gpu.Available ? Visibility.Visible : Visibility.Collapsed;
            if (snap.Gpu.Available && snap.Gpu.OcAvailable)
            {
                HighlightModeButton(BtnOcOff, snap.Gpu.CoreOffsetMHz == 0 && snap.Gpu.MemoryOffsetMHz == 0, _bgCyan, _borderCyan);
                HighlightModeButton(BtnOc1, snap.Gpu.CoreOffsetMHz == 25 && snap.Gpu.MemoryOffsetMHz == 50, _bgCyan, _borderCyan);
                HighlightModeButton(BtnOc2, snap.Gpu.CoreOffsetMHz == 50 && snap.Gpu.MemoryOffsetMHz == 100, _bgRed, _borderRed);
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }
        return snap;
    }

    private void HighlightModeButton(Button btn, bool active, Brush activeBg, Brush activeBorder)
    {
        btn.Background = active ? activeBg : _bgDefault;
        btn.BorderBrush = active ? activeBorder : _borderDefault;
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        // Hide flyout when clicking outside (G-Helper style), except when a confirmation dialog is open
        if (IsVisible && OwnedWindows.Count == 0)
        {
            _lastDeactivatedUtc = DateTime.UtcNow;
            HideToTray();
        }
    }

    private void BtnHide_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void BtnExit_Click(object sender, RoutedEventArgs e) => _exitApp();

    private void BtnMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<ThermalMode>(tag, out var mode))
        {
            _hw.SetThermalMode(mode);
            if (mode == ThermalMode.Custom)
                FanExpander.IsExpanded = true;
            RefreshTelemetry();
        }
    }

    private void BtnGMode_Click(object sender, RoutedEventArgs e)
    {
        _hw.ToggleGMode();
        RefreshTelemetry();
    }

    private void BtnStealth_Click(object sender, RoutedEventArgs e)
    {
        _hw.ToggleStealthMode();
        RefreshTelemetry();
    }

    private void BtnMuxHybrid_Click(object sender, RoutedEventArgs e) => ConfirmAndApplyMux(enableIGpu: true);

    private void BtnMuxDiscrete_Click(object sender, RoutedEventArgs e) => ConfirmAndApplyMux(enableIGpu: false);

    private void ConfirmAndApplyMux(bool enableIGpu)
    {
        string desc = enableIGpu
            ? "HABILITAR a iGPU Intel (Modo Híbrido: Intel Graphics + RTX 3050)"
            : "DESABILITAR a iGPU Intel (Somente RTX 3050 dedicada / MUX ON)";

        var answer = MessageBox.Show(this,
            $"Alterar o MUX Switch no BIOS para:\n\n{desc}?\n\nEssa configuração é gravada no BIOS e exige reiniciar o Windows para entrar em vigor.",
            "AlienControl — MUX Switch (iGPU)",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        var res = _hw.SetIGpuEnabled(enableIGpu);
        StatusFooterText.Text = res.Message;
        RefreshTelemetry();
    }

    private void BtnRestartNow_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            "Reiniciar o Windows agora para aplicar a mudança da iGPU / MUX Switch?",
            "AlienControl — Reiniciar",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (answer == MessageBoxResult.Yes)
            HardwareController.RestartWindows();
    }

    private void SliderTcc_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TccValueText is null) return;
        int offset = (int)Math.Round(SliderTcc.Value);
        int maxC = _hw.Capabilities.TccTjMax - offset;
        TccValueText.Text = $"Máx {maxC}°C (Offset -{offset}°C)";
    }

    private void BtnApplyTcc_Click(object sender, RoutedEventArgs e)
    {
        int offset = (int)Math.Round(SliderTcc.Value);
        _hw.SetTccOffset(offset);
        RefreshTelemetry();
    }

    private void BtnOcPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<GpuOcPreset>(tag, out var preset))
        {
            int limit = (int)Math.Round(SliderGpuLimit.Value);
            var res = _hw.ApplyGpuOverclock(preset, 0, 0, limit);
            StatusFooterText.Text = res.Message;
            _suppressUiEvents = true;
            SliderGpuCore.Value = _hw.Settings.GpuCoreOffsetMHz;
            SliderGpuMem.Value = _hw.Settings.GpuMemoryOffsetMHz;
            UpdateGpuOcLabels();
            _suppressUiEvents = false;
            RefreshTelemetry();
        }
    }

    private void SliderGpuOc_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressUiEvents) return;
        UpdateGpuOcLabels();
    }

    private void UpdateGpuOcLabels()
    {
        if (GpuCoreOffsetLabel is null) return;
        int core = (int)Math.Round(SliderGpuCore.Value);
        int mem = (int)Math.Round(SliderGpuMem.Value);
        int lim = (int)Math.Round(SliderGpuLimit.Value);
        GpuCoreOffsetLabel.Text = $"{core:+#;-#;0} MHz";
        GpuMemOffsetLabel.Text = $"{mem:+#;-#;0} MHz";
        GpuLimitLabel.Text = $"{lim}°C";
    }

    private void BtnApplyCustomOc_Click(object sender, RoutedEventArgs e)
    {
        int core = (int)Math.Round(SliderGpuCore.Value);
        int mem = (int)Math.Round(SliderGpuMem.Value);
        int lim = (int)Math.Round(SliderGpuLimit.Value);
        var res = _hw.ApplyGpuOverclock(GpuOcPreset.Custom, core, mem, lim);
        StatusFooterText.Text = res.Message;
        RefreshTelemetry();
    }

    private void SliderFanBoost_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (CpuBoostLabel is null || GpuBoostLabel is null) return;
        CpuBoostLabel.Text = $"{(int)Math.Round(SliderCpuBoost.Value)}%";
        GpuBoostLabel.Text = $"{(int)Math.Round(SliderGpuBoost.Value)}%";
    }

    private void BtnApplyFanBoost_Click(object sender, RoutedEventArgs e)
    {
        int cpu = (int)Math.Round(SliderCpuBoost.Value);
        int gpu = (int)Math.Round(SliderGpuBoost.Value);
        _suppressUiEvents = true;
        ChkCustomCurve.IsChecked = false;
        _suppressUiEvents = false;
        _hw.SetManualFanBoost(cpu, gpu);
        RefreshTelemetry();
    }

    private void ChkCustomCurve_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _hw.SetCustomFanCurveEnabled(ChkCustomCurve.IsChecked == true);
        RefreshTelemetry();
    }

    private void SettingCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _hw.Settings.AutoSwitchOnPowerChange = ChkAutoSwitchAc.IsChecked == true;
        _hw.Settings.SyncWindowsPowerMode = ChkSyncWinPower.IsChecked == true;
        _hw.Settings.ApplyOnStartup = ChkApplyStartup.IsChecked == true;
        _hw.Settings.CaptureHardwareHotkeys = ChkHotkeys.IsChecked == true;
        _hw.Settings.Save();
        StatusFooterText.Text = "Preferências salvas.";
    }

    private void ChkStartWithWindows_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        bool want = ChkStartWithWindows.IsChecked == true;
        var res = HardwareController.SetStartupTask(want);
        StatusFooterText.Text = res.Message;
        if (!res.Success)
        {
            _suppressUiEvents = true;
            ChkStartWithWindows.IsChecked = !want;
            _suppressUiEvents = false;
        }
    }

    private void PowerModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (CmbAcMode.SelectedItem is ModeComboItem ac)
            _hw.Settings.PreferredAcMode = ac.Mode;
        if (CmbBatteryMode.SelectedItem is ModeComboItem bat)
            _hw.Settings.PreferredBatteryMode = bat.Mode;
        _hw.Settings.Save();
        StatusFooterText.Text = "Perfis AC/Bateria atualizados.";
    }
}
