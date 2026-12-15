using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AlienControl.Core;

/// <summary>
/// Listens for native Alienware hardware hotkeys via Win32 Raw Input (WM_INPUT):
/// - Fn+F1 / G-Key (High Performance / G-Mode): VK 0x80 (128)
/// - Fn+F7 (Stealth Mode): VK 0x83 (131) or VK 0xFF with MakeCode 0x12 (18)
/// </summary>
public sealed class RawInputHotkeyListener : NativeWindow, IDisposable
{
    private const int WM_INPUT = 0x00FF;
    private const uint RID_INPUT = 0x10000003;
    private const uint RIM_TYPEKEYBOARD = 1;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const ushort RI_KEY_BREAK = 0x0001;

    private const ushort VK_HIGH_PERFORMANCE = 0x80; // 128 (Fn+F1 / G-Key)
    private const ushort VK_STEALTH_PRIMARY = 0x83;  // 131 (Fn+F7)
    private const ushort VK_STEALTH_VENDOR = 0xFF;   // 255 + MakeCode 18
    private const ushort MAKECODE_STEALTH = 18;

    private DateTime _lastGKeyTime = DateTime.MinValue;
    private DateTime _lastStealthTime = DateTime.MinValue;
    private bool _disposed;

    public bool Enabled { get; set; } = true;

    public event Action? HighPerformanceKeyPressed;
    public event Action? StealthKeyPressed;

    public RawInputHotkeyListener()
    {
        CreateHandle(new CreateParams
        {
            Caption = "AlienControlRawInputSink",
            Parent = new nint(-3) // HWND_MESSAGE
        });

        var rid = new RAWINPUTDEVICE[]
        {
            new()
            {
                UsagePage = 0x01, // Generic Desktop
                Usage = 0x06,     // Keyboard
                Flags = RIDEV_INPUTSINK,
                Target = Handle
            }
        };

        RegisterRawInputDevices(rid, (uint)rid.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_INPUT && Enabled)
        {
            ProcessRawInput(m.LParam);
        }
        base.WndProc(ref m);
    }

    private void ProcessRawInput(nint hRawInput)
    {
        uint size = 0;
        uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        if (GetRawInputData(hRawInput, RID_INPUT, 0, ref size, headerSize) != 0 || size == 0 || size > 512)
            return;

        nint buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(hRawInput, RID_INPUT, buffer, ref size, headerSize) != size)
                return;

            var header = Marshal.PtrToStructure<RAWINPUTHEADER>(buffer);
            if (header.Type != RIM_TYPEKEYBOARD) return;

            var kb = Marshal.PtrToStructure<RAWKEYBOARD>(buffer + (int)headerSize);
            // Trigger on key-down only
            if ((kb.Flags & RI_KEY_BREAK) != 0) return;

            var now = DateTime.UtcNow;
            if (kb.VKey == VK_HIGH_PERFORMANCE)
            {
                if ((now - _lastGKeyTime).TotalMilliseconds > 400)
                {
                    _lastGKeyTime = now;
                    HighPerformanceKeyPressed?.Invoke();
                }
            }
            else if (kb.VKey == VK_STEALTH_PRIMARY || (kb.VKey == VK_STEALTH_VENDOR && kb.MakeCode == MAKECODE_STEALTH))
            {
                if ((now - _lastStealthTime).TotalMilliseconds > 400)
                {
                    _lastStealthTime = now;
                    StealthKeyPressed?.Invoke();
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Handle != 0)
            DestroyHandle();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER
    {
        public uint Type;
        public uint Size;
        public nint Device;
        public nint WParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWKEYBOARD
    {
        public ushort MakeCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort VKey;
        public uint Message;
        public uint ExtraInformation;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(nint hRawInput, uint uiCommand, nint pData, ref uint pcbSize, uint cbSizeHeader);
}
