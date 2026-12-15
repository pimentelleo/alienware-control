using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using AlienControl.Core;

namespace AlienControl.UI;

public sealed class TrayIconManager : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _icon;
    private readonly HardwareController _hw;
    private readonly Action _toggleWindow;
    private readonly Action _exitApp;

    private readonly ToolStripMenuItem _headerItem;
    private readonly ToolStripMenuItem _gModeItem;
    private readonly ToolStripMenuItem _stealthItem;
    private readonly ToolStripMenuItem _muxHybridItem;
    private readonly ToolStripMenuItem _muxDiscreteItem;
    private readonly Dictionary<ThermalMode, ToolStripMenuItem> _modeItems = new();

    public TrayIconManager(HardwareController hw, Action toggleWindow, Action exitApp)
    {
        _hw = hw;
        _toggleWindow = toggleWindow;
        _exitApp = exitApp;

        _icon = CreateAlienIcon();
        var menu = new ContextMenuStrip
        {
            BackColor = Color.FromArgb(20, 24, 34),
            ForeColor = Color.FromArgb(230, 236, 245),
            ShowImageMargin = false
        };

        _headerItem = new ToolStripMenuItem("AlienControl — Abrir Painel")
        {
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(0, 212, 255)
        };
        _headerItem.Click += (_, _) => _toggleWindow();
        menu.Items.Add(_headerItem);
        menu.Items.Add(new ToolStripSeparator());

        // Thermal Modes
        foreach (var mode in new[]
        {
            ThermalMode.UsttQuiet,
            ThermalMode.UsttCool,
            ThermalMode.UsttBalanced,
            ThermalMode.UsttPerformance,
            ThermalMode.UsttFullSpeed,
            ThermalMode.Custom
        })
        {
            var m = mode;
            var item = new ToolStripMenuItem(mode.ToDisplayName());
            item.Click += (_, _) => _hw.SetThermalMode(m);
            _modeItems[mode] = item;
            menu.Items.Add(item);
        }

        menu.Items.Add(new ToolStripSeparator());

        _gModeItem = new ToolStripMenuItem("G-Mode (Fn+F1)");
        _gModeItem.Click += (_, _) => _hw.ToggleGMode();
        menu.Items.Add(_gModeItem);

        _stealthItem = new ToolStripMenuItem("Stealth Mode (Fn+F7)");
        _stealthItem.Click += (_, _) => _hw.ToggleStealthMode();
        menu.Items.Add(_stealthItem);

        menu.Items.Add(new ToolStripSeparator());

        // MUX Switch submenu
        var muxMenu = new ToolStripMenuItem("GPU / iGPU (MUX Switch)");
        _muxHybridItem = new ToolStripMenuItem("Híbrido — iGPU Habilitada (Intel + RTX)");
        _muxHybridItem.Click += (_, _) => HandleMuxClick(enableIGpu: true);
        _muxDiscreteItem = new ToolStripMenuItem("Dedicada — iGPU Desabilitada (Somente RTX)");
        _muxDiscreteItem.Click += (_, _) => HandleMuxClick(enableIGpu: false);
        muxMenu.DropDownItems.Add(_muxHybridItem);
        muxMenu.DropDownItems.Add(_muxDiscreteItem);
        menu.Items.Add(muxMenu);

        menu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("Sair do AlienControl");
        exitItem.Click += (_, _) => _exitApp();
        menu.Items.Add(exitItem);

        menu.Opening += (_, _) => RefreshMenuState();

        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = "AlienControl",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                _toggleWindow();
        };
    }

    public void ShowBalloon(string title, string text, ToolTipIcon icon = ToolTipIcon.Info)
    {
        try
        {
            _notifyIcon.ShowBalloonTip(2500, title, text, icon);
        }
        catch { }
    }

    public void UpdateTooltip(TelemetrySnapshot snap)
    {
        string tip = $"AlienControl — {snap.ActiveThermalMode.ToDisplayName()}\nCPU {snap.CpuTempC}°C | GPU {snap.GpuTempC}°C";
        if (tip.Length > 63) tip = tip[..63];
        _notifyIcon.Text = tip;
    }

    private void RefreshMenuState()
    {
        try
        {
            var snap = _hw.ReadTelemetry();
            foreach (var kv in _modeItems)
                kv.Value.Checked = snap.ActiveThermalMode == kv.Key;

            _gModeItem.Checked = snap.GModeActive;
            _stealthItem.Checked = snap.StealthModeActive;
            _muxHybridItem.Checked = snap.MuxState == MuxMode.HybridIGpuEnabled;
            _muxDiscreteItem.Checked = snap.MuxState == MuxMode.DiscreteGpuOnly;
            _muxHybridItem.Enabled = _hw.Capabilities.MuxSupported;
            _muxDiscreteItem.Enabled = _hw.Capabilities.MuxSupported;
        }
        catch { }
    }

    private void HandleMuxClick(bool enableIGpu)
    {
        string targetDesc = enableIGpu
            ? "Habilitar iGPU (Modo Híbrido: Intel + RTX 3050)"
            : "Desabilitar iGPU (Somente RTX 3050 / MUX ON)";

        var confirm = MessageBox.Show(
            $"Deseja alterar o MUX Switch no BIOS para:\n\n{targetDesc}?\n\nEssa alteração exige reiniciar o Windows para entrar em vigor.",
            "AlienControl — MUX Switch (iGPU)",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (confirm != DialogResult.Yes) return;

        var res = _hw.SetIGpuEnabled(enableIGpu);
        ShowBalloon("MUX Switch", res.Message, res.Success ? ToolTipIcon.Info : ToolTipIcon.Error);
    }

    private static Icon CreateAlienIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        // Dark hexagonal/shield badge
        using var bgBrush = new SolidBrush(Color.FromArgb(15, 22, 36));
        using var borderPen = new Pen(Color.FromArgb(0, 212, 255), 2.2f);
        g.FillEllipse(bgBrush, 2, 2, 28, 28);
        g.DrawEllipse(borderPen, 2, 2, 28, 28);

        // Stylized alien head / delta glyph in cyan
        using var glyphPath = new GraphicsPath();
        glyphPath.AddPolygon(new[]
        {
            new PointF(16, 6),
            new PointF(24, 15),
            new PointF(20, 25),
            new PointF(16, 27),
            new PointF(12, 25),
            new PointF(8, 15)
        });
        using var glyphBrush = new SolidBrush(Color.FromArgb(0, 212, 255));
        g.FillPath(glyphBrush, glyphPath);

        // Two angled dark eyes
        using var eyeBrush = new SolidBrush(Color.FromArgb(13, 16, 23));
        g.FillEllipse(eyeBrush, 10.5f, 14.5f, 4.5f, 3.0f);
        g.FillEllipse(eyeBrush, 17.0f, 14.5f, 4.5f, 3.0f);

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
    }
}
