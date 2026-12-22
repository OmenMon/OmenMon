using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Win32;
using Microsoft.Windows.AppLifecycle;
using OmenMon.External;
using OmenMon.Library;
using OmenMon.WinUI.Services;

namespace OmenMon.WinUI;

public partial class App : Application {

    public static new App Current => (App) Application.Current;

    private readonly string[] startArgs;
    private PowrProf.DeviceNotifyCallbackRoutine? suspendCallback;
    private IntPtr suspendHandle;

    public HardwareService Hardware { get; private set; } = null!;
    public TrayController Tray { get; private set; } = null!;
    public MainWindow? Window { get; private set; }
    public DispatcherQueue Dispatcher { get; } = DispatcherQueue.GetForCurrentThread();
    public bool IsExiting { get; private set; }

    public App(string[] args) {
        startArgs = args;
        InitializeComponent();
        UnhandledException += (_, e) => {
            e.Handled = true;
            CrashLog.Write("XAML unhandled exception", e.Exception);
            ShowError("Unexpected error: " + e.Message);
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args) {

        // Route core errors to the UI instead of a console
        OmenMon.App.ErrorHandler = (message, _) => ShowError(message);
        OmenMon.App.ExitHandler = _ => Dispatcher.TryEnqueueSafe(() => Tray?.Dispose());

        Config.Initialize();
        Hw.Initialize();

        Hardware = new HardwareService();
        Tray = new TrayController(Hardware);

        // Redirected launches from a second copy (Omen key, autostart, double start)
        AppInstance.GetCurrent().Activated += (_, activation) => {
            string[] redirected = Program.GetArguments(activation);
            Dispatcher.TryEnqueueSafe(() => HandleArguments(redirected, true));
        };

        // Sleep and resume
        if(Config.FanProgramSuspend) {
            suspendCallback = (context, type, setting) => {
                if(type == PowrProf.PBT_APMSUSPEND)
                    Hardware.OnSuspend();
                else if(type == PowrProf.PBT_APMRESUMEAUTOMATIC)
                    Hardware.OnResume();
                return 0;
            };
            var recipient = new PowrProf.DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS { Callback = suspendCallback };
            PowrProf.PowerRegisterSuspendResumeNotification(PowrProf.DEVICE_NOTIFY_CALLBACK, ref recipient, ref suspendHandle);
        }

        // AC adapter plugged in or out
        SystemEvents.PowerModeChanged += (_, e) => {
            if(e.Mode == PowerModes.StatusChange)
                Hardware.OnPowerChange();
        };

        HandleArguments(startArgs, false);
    }

    // -Run Gui: autostart, stay in the tray; -Run Key: Omen key pressed
    private void HandleArguments(string[] args, bool redirected) {
        string? task = args.Length >= 2 && args[0].Equals("-Run", StringComparison.OrdinalIgnoreCase) ? args[1] : null;

        if(task != null && task.Equals("Key", StringComparison.OrdinalIgnoreCase))
            OnOmenKey();
        else if(task != null && task.Equals("Gui", StringComparison.OrdinalIgnoreCase)) {
            if(redirected)
                ShowWindow();
        } else
            ShowWindow();
    }

    public void ShowWindow() {
        if(Window == null) {
            Window = new MainWindow();
            Window.Closed += (_, _) => Window = null;
        }
        Window.BringToFront();
    }

    public void ToggleWindow() {
        if(Window != null && Window.IsShown)
            Window.HideToTray();
        else
            ShowWindow();
    }

    // Mirrors the WinForms GUI behaviour of the Omen key
    public void OnOmenKey() {
        if(Config.KeyToggleFanProgram) {
            if(Config.KeyToggleFanProgramShowGuiFirst && (Window == null || !Window.IsShown)) {
                ShowWindow();
                return;
            }
            Hardware.Post(() => {
                if(Config.KeyToggleFanProgramCycleAll && Config.FanProgram.Count > 0) {
                    string next = Config.FanProgram.Keys[0];
                    if(Hardware.Program.IsEnabled) {
                        int index = Config.FanProgram.IndexOfKey(Hardware.Program.GetName()) + 1;
                        if(index < Config.FanProgram.Count)
                            next = Config.FanProgram.Keys[index];
                    }
                    Hardware.RunProgram(next);
                } else if(Hardware.Program.IsEnabled)
                    Hardware.StopProgram();
                else if(!string.IsNullOrEmpty(Config.FanProgramDefault))
                    Hardware.RunProgram(Config.FanProgramDefault);

                if(!Config.KeyToggleFanProgramSilent)
                    Hardware.RaiseNotice(Hardware.Program.IsEnabled
                        ? "Fan program: " + Hardware.Program.GetName()
                        : "Fan program stopped");
            });
        } else if(Config.KeyCustomActionEnabled) {
            try {
                Process.Start(new ProcessStartInfo(Config.KeyCustomActionExecCmd, Config.KeyCustomActionExecArgs) {
                    UseShellExecute = false,
                    WindowStyle = Config.KeyCustomActionMinimized ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal
                });
            } catch(Exception e) {
                ShowError("Omen key action failed: " + e.Message);
            }
        } else
            ToggleWindow();
    }

    public void ShowError(string message) {
        Dispatcher.TryEnqueueSafe(() => {
            if(Window != null && Window.IsShown)
                Window.ShowError(message);
            else
                Tray?.Notify("OmenMon", message);
        });
    }

    public new void Exit() {
        IsExiting = true;
        if(suspendHandle != IntPtr.Zero)
            PowrProf.PowerUnregisterSuspendResumeNotification(suspendHandle);
        Window?.Close();
        Tray.Dispose();
        Hardware.Dispose();
        base.Exit();
    }

}
