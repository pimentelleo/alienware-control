using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using AlienControl.Core;
using AlienControl.UI;

namespace AlienControl;

public partial class App : System.Windows.Application
{
    private const string MutexName = "Local\\AlienControl_SingleInstance_Mutex";
    private const string PipeName = "AlienControl_SingleInstance_Pipe";

    private Mutex? _singleInstanceMutex;
    private CancellationTokenSource? _pipeCts;
    private HardwareController? _hw;
    private MainWindow? _mainWindow;
    private TrayIconManager? _tray;
    private RawInputHotkeyListener? _hotkeys;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // CLI mode: run headless command and exit immediately without disturbing a running tray instance
        if (CliRunner.IsCliCommand(e.Args))
        {
            int code = CliRunner.Run(e.Args);
            Shutdown(code);
            return;
        }

        // Single-instance guard: if already running (even elevated), signal existing tray instance to toggle its window
        bool createdNew;
        try
        {
            _singleInstanceMutex = new Mutex(true, MutexName, out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            createdNew = false;
        }

        if (!createdNew)
        {
            SignalExistingInstance();
            Shutdown(0);
            return;
        }

        _hw = new HardwareController();
        _hw.Initialize();

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (startMinimized)
            _hw.ApplySavedSettingsOnStartup();

        _mainWindow = new MainWindow(_hw, ExitApplication);
        _tray = new TrayIconManager(_hw, ToggleMainWindow, ExitApplication);

        _hotkeys = new RawInputHotkeyListener();
        _hotkeys.HighPerformanceKeyPressed += OnGModeHotkey;
        _hotkeys.StealthKeyPressed += OnStealthHotkey;

        StartPipeListener();

        if (!startMinimized)
            _mainWindow.ShowNearTray();
    }

    private void OnGModeHotkey()
    {
        if (_hw is null || !_hw.Settings.CaptureHardwareHotkeys) return;
        Dispatcher.BeginInvoke(() =>
        {
            var res = _hw.ToggleGMode();
            _tray?.ShowBalloon("G-Mode (Fn+F1)", res.Message);
            if (_mainWindow?.IsVisible == true)
                _mainWindow.RefreshTelemetry();
        });
    }

    private void OnStealthHotkey()
    {
        if (_hw is null || !_hw.Settings.CaptureHardwareHotkeys) return;
        Dispatcher.BeginInvoke(() =>
        {
            var res = _hw.ToggleStealthMode();
            _tray?.ShowBalloon("Stealth Mode (Fn+F7)", res.Message);
            if (_mainWindow?.IsVisible == true)
                _mainWindow.RefreshTelemetry();
        });
    }

    private void ToggleMainWindow() => Dispatcher.BeginInvoke(() => _mainWindow?.ToggleVisibility());

    private void StartPipeListener()
    {
        _pipeCts = new CancellationTokenSource();
        var token = _pipeCts.Token;
        Task.Run(async () =>
        {
            var pipeSecurity = new PipeSecurity();
            var userSid = WindowsIdentity.GetCurrent().User;
            if (userSid is not null)
                pipeSecurity.AddAccessRule(new PipeAccessRule(userSid, PipeAccessRights.ReadWrite, AccessControlType.Allow));
            pipeSecurity.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));

            while (!token.IsCancellationRequested)
            {
                try
                {
                    await using var server = NamedPipeServerStreamAcl.Create(
                        PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, pipeSecurity);
                    await server.WaitForConnectionAsync(token);
                    ToggleMainWindow();
                }
                catch (OperationCanceledException) { break; }
                catch { await Task.Delay(500, token); }
            }
        }, token);
    }

    private static void SignalExistingInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(800);
            client.WriteByte(1);
        }
        catch { }
    }

    private void ExitApplication()
    {
        _pipeCts?.Cancel();
        _hotkeys?.Dispose();
        _tray?.Dispose();
        _mainWindow?.ForceClose();
        _hw?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Shutdown(0);
    }
}
