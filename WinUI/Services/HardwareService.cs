using System.Collections.Concurrent;
using OmenMon.External;
using OmenMon.Hardware.Bios;
using OmenMon.Hardware.Platform;
using OmenMon.Library;

namespace OmenMon.WinUI.Services;

// Whether fans follow the BIOS, a constant level, max, off, or a fan program
public enum FanControlState { Auto, Constant, Max, Off, Program }

// Immutable picture of the hardware state, published once per monitor tick
public sealed record HardwareSnapshot(
    DateTime Time,
    IReadOnlyList<SensorReading> Sensors,
    byte MaxTemperature,
    FanReading[] Fans,
    BiosData.FanMode FanMode,
    bool FanMax,
    bool FanOff,
    int Countdown,
    FanControlState Control,
    string? ProgramName,
    bool ProgramAlternate,
    bool FullPower,
    string? GameName,
    string? ProfileName,
    string ProfileReason);

public sealed record SensorReading(string Name, int Value, PlatformData.ValueTrend Trend, bool Used);

public sealed record FanReading(BiosData.FanType Type, int Speed, int Level, int Rate);

// Owns the Platform and FanProgram objects. Every BIOS and Embedded Controller
// call runs on one dedicated thread, so that the UI thread never blocks on
// hardware and the EC transactions never interleave.
public sealed class HardwareService : IDisposable {

    private readonly BlockingCollection<Action> queue = new();
    private readonly Thread worker;
    private readonly System.Threading.Timer timer;
    private int tick;

    // Set when the user picked a constant fan level, so the
    // countdown can be extended the same way the WinForms GUI did
    private bool constantLevel;

    public Platform Platform { get; private set; } = null!;
    public FanProgram Program { get; private set; } = null!;
    public GameModeService Games { get; }
    public ProfileService Profiles { get; }
    public PowerMeterService Power { get; } = new();

    public HardwareSnapshot? Last { get; private set; }

    // Cached so the tray menu never has to call the BIOS from the UI thread
    public bool KbdBacklightSupported { get; private set; }
    public bool KbdBacklightOn { get; private set; }
    public bool IsReady { get; private set; }
    public bool FullPower { get; private set; }

    public event Action<HardwareSnapshot>? Updated;
    public event Action<FanProgram.Severity, string>? ProgramStatus;
    public event Action<string>? Notice;

    // Monitoring is only needed at full rate while the window is visible
    public bool MonitorActive { get; set; }

    public HardwareService() {
        Games = new GameModeService(this);
        Profiles = new ProfileService(this);
        worker = new Thread(Run) { IsBackground = true, Name = "OmenMon hardware" };
        worker.Start();
        Post(Initialize);
        timer = new System.Threading.Timer(_ => Post(Tick), null, 1000, 1000);
    }

    private void Run() {
        foreach(Action action in queue.GetConsumingEnumerable()) {
            try {
                action();
            } catch(Exception e) {
                CrashLog.Write("Hardware thread", e);
                OmenMon.App.Error("ErrUnexpected|EXCEPTION", e);
            }
        }
    }

    // Queues an action on the hardware thread
    public void Post(Action action) {
        // The timer can still fire while the queue is being closed on exit
        try {
            queue.Add(action);
        } catch(InvalidOperationException) {   // Also ObjectDisposedException
        }
    }

    // Runs a function on the hardware thread and awaits its result
    public Task<T> InvokeAsync<T>(Func<T> function) {
        var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() => {
            try {
                source.SetResult(function());
            } catch(Exception e) {
                source.SetException(e);
            }
        });
        return source.Task;
    }

    public Task InvokeAsync(Action action) => InvokeAsync(() => { action(); return true; });

    private void Initialize() {
        Hw.BiosInit();
        Hw.EcInit();
        Platform = new Platform();
        Program = new FanProgram(Platform, (severity, message) => ProgramStatus?.Invoke(severity, message));
        FullPower = Platform.System.IsFullPower();
        RefreshKeyboard();
        RestoreKbdColor();
        IsReady = true;

        if(Config.AutoConfig)
            AutoConfig();

        Games.Load();
        Profiles.Load();
        Publish(true);
        Games.CheckNow();
    }

    // Applies the configured defaults, as the WinForms GUI did on start
    private void AutoConfig() {
        // Registering the task again on every start wipes its run history,
        // so only fix it when it is missing, unwanted or runs another copy
        try {
            bool current = Config.AutoStartup
                ? string.Equals(Os.GetTaskCommand(Config.TaskFolder, Config.Task[Config.TaskId.Gui][0]),
                    Config.AppFile, StringComparison.OrdinalIgnoreCase)
                : !Hw.TaskGet(Config.TaskId.Gui);
            if(!current)
                Hw.TaskSet(Config.TaskId.Gui, Config.AutoStartup);
        } catch { }

        try {
            Platform.System.SetGpuPower(new BiosData.GpuPowerData(
                Enum.Parse<BiosData.GpuPowerLevel>(Config.GpuPowerDefault)));
        } catch { }

        if(FullPower && !string.IsNullOrEmpty(Config.FanProgramDefault))
            Program.Run(Config.FanProgramDefault);
        else if(!FullPower && !string.IsNullOrEmpty(Config.FanProgramDefaultAlt))
            Program.Run(Config.FanProgramDefaultAlt, true);
    }

    private void Tick() {
        if(!IsReady)
            return;

        tick++;

        // Fan program, or keep a constant-speed setting alive
        if(tick % Math.Max(1, Config.UpdateProgramInterval) == 0) {
            if(Program.IsEnabled)
                Program.Update();
            else if(Config.FanCountdownExtendAlways)
                Program.UpdateCountdown(false, true);
        }

        if(constantLevel && !Program.IsEnabled) {
            int countdown = Platform.Fans.GetCountdown();
            if(countdown > 0 && countdown < Config.UpdateMonitorInterval + Config.FanCountdownExtendThreshold) {
                Platform.Fans.SetMode(Platform.Fans.GetMode());
                Platform.Fans.SetCountdown(Config.FanCountdownExtendInterval);
            }
        }

        // Games are polled on their own, slower, schedule
        Games.Tick(tick);
        Profiles.Tick();

        // Monitoring: the window and the tray icon want fresh readings
        int interval = MonitorActive ? Math.Max(1, Config.UpdateMonitorInterval) : Math.Max(1, Config.UpdateIconInterval);
        if(tick % interval == 0)
            Publish(!Program.IsEnabled || tick % Math.Max(1, Config.UpdateProgramInterval) != 0);
    }

    // Reads everything once and raises Updated
    public void Publish(bool updateTemperature) {
        if(!IsReady)
            return;

        byte max = Platform.GetMaxTemperature(updateTemperature);
        Platform.UpdateFans();

        var sensors = new List<SensorReading>(Platform.Temperature.Length);
        for(int i = 0; i < Platform.Temperature.Length; i++)
            sensors.Add(new SensorReading(
                Platform.Temperature[i].GetName(),
                Platform.Temperature[i].GetValue(),
                Platform.Temperature[i].GetValueTrend(),
                Platform.TemperatureUse[i]));

        var fans = Platform.Fans.Fan.Select(f =>
            new FanReading(f.GetFanType(), f.GetSpeed(), f.GetLevel(), f.GetRate())).ToArray();

        bool fanMax = Platform.Fans.GetMax();
        bool fanOff = Platform.Fans.GetOff();

        FanControlState control =
            Program.IsEnabled ? FanControlState.Program
            : fanOff ? FanControlState.Off
            : fanMax ? FanControlState.Max
            : constantLevel ? FanControlState.Constant
            : FanControlState.Auto;

        var snapshot = new HardwareSnapshot(
            DateTime.Now, sensors, max, fans,
            Platform.Fans.GetMode(), fanMax, fanOff,
            Platform.Fans.GetCountdown(),
            control,
            Program.IsEnabled ? Program.GetName() : null,
            Program.IsAlternate,
            FullPower,
            Games.ActiveGame,
            Profiles.Active?.Name,
            Profiles.ReasonText);

        Last = snapshot;
        Updated?.Invoke(snapshot);
    }

#region Fan Control (hardware thread only)
    // Automatic (BIOS-controlled) fans in the given mode
    public void SetAuto(BiosData.FanMode mode) {
        Profiles.OnFanChanged();
        Program.Terminate();
        constantLevel = false;
        if(Platform.Fans.GetOff())
            Platform.Fans.SetOff(false);
        if(Platform.Fans.GetMax())
            Platform.Fans.SetMax(false);
        Platform.Fans.SetLevels(new byte[] { byte.MaxValue, byte.MaxValue });
        Platform.Fans.SetMode(mode);
        Publish(false);
    }

    public void SetMax(bool flag) {
        Profiles.OnFanChanged();
        Program.Terminate();
        constantLevel = false;
        if(flag && Platform.Fans.GetOff())
            Platform.Fans.SetOff(false);
        Platform.Fans.SetMax(flag);
        Publish(false);
    }

    public void SetOff(bool flag) {
        Profiles.OnFanChanged();
        Program.Terminate();
        constantLevel = false;
        if(flag && Platform.Fans.GetMax())
            Platform.Fans.SetMax(false);
        Platform.Fans.SetOff(flag);
        Publish(false);
    }

    // Constant levels in krpm; the minimum slider position means zero
    public void SetConstant(int cpu, int gpu) {
        Profiles.OnFanChanged();
        Program.Terminate();
        bool max = Platform.Fans.GetMax();
        bool off = Platform.Fans.GetOff();

        if(cpu <= Config.FanLevelMin && gpu <= Config.FanLevelMin) {
            // The BIOS needs one fan running; switch them off another way
            constantLevel = false;
            if(!off)
                Platform.Fans.SetOff(true);
        } else if(cpu >= Config.FanLevelMax && gpu >= Config.FanLevelMax) {
            constantLevel = false;
            if(!max)
                Platform.Fans.SetMax(true);
        } else {
            if(max)
                Platform.Fans.SetMax(false);
            if(off)
                Platform.Fans.SetOff(false);
            Platform.Fans.SetLevels(new byte[] {
                cpu <= Config.FanLevelMin ? (byte) 0 : (byte) cpu,
                gpu <= Config.FanLevelMin ? (byte) 0 : (byte) gpu });
            Platform.Fans.SetMode(Platform.Fans.GetMode());
            constantLevel = true;
        }
        Publish(false);
    }

    public bool RunProgram(string name, bool alternate = false) {
        Profiles.OnFanChanged();
        constantLevel = false;
        if(Platform.Fans.GetOff())
            Platform.Fans.SetOff(false);
        if(Platform.Fans.GetMax())
            Platform.Fans.SetMax(false);
        bool result = Program.Run(name, alternate);
        Publish(false);
        return result;
    }

    public void StopProgram() {
        Profiles.OnFanChanged();
        Program.Terminate();
        Publish(false);
    }
#endregion

    public void RefreshKeyboard() {
        KbdBacklightSupported = Platform.System.GetKbdBacklightSupport();
        KbdBacklightOn = KbdBacklightSupported && Platform.System.GetKbdBacklight() == BiosData.Backlight.On;
    }

    public void SetKbdBacklight(bool on) {
        Platform.System.SetKbdBacklight(on);
        RefreshKeyboard();
    }

    // Applies a keyboard color and remembers it, since the BIOS
    // can lose it on reboot or resume (hardware thread only)
    public void SetKbdColor(BiosData.ColorTable table, string param) {
        Platform.System.SetKbdColor(table);
        if(Config.KbdColorLast != param) {
            Config.KbdColorLast = param;
            Config.Save();
        }
    }

    // Puts back the last color the user applied, if any
    private void RestoreKbdColor() {
        if(string.IsNullOrEmpty(Config.KbdColorLast))
            return;
        try {
            if(Platform.System.GetKbdColorSupport())
                Platform.System.SetKbdColor(new BiosData.ColorTable(Config.KbdColorLast));
        } catch { }
    }

#region Events from the OS
    // AC adapter plugged in or out
    public void OnPowerChange() => Post(() => {
        bool now = Platform.System.IsFullPower();
        if(now == FullPower)
            return;
        FullPower = now;

        if(Config.AutoConfig && Program.IsEnabled && !Profiles.IsActive) {
            if(FullPower && !string.IsNullOrEmpty(Config.FanProgramDefault))
                Program.Run(Config.FanProgramDefault);
            else if(!FullPower && !string.IsNullOrEmpty(Config.FanProgramDefaultAlt))
                Program.Run(Config.FanProgramDefaultAlt, true);
        }
        Publish(false);
    });

    public void OnSuspend() => Post(() => Program.Suspend());

    public void OnResume() => Post(() => {
        Power.OnResume();
        Program.Resume();
        RestoreKbdColor();
        Profiles.Reapply();
    });

    public void RaiseNotice(string text) => Notice?.Invoke(text);
#endregion

    public void Dispose() {
        timer.Dispose();
        Power.Dispose();
        var done = new ManualResetEventSlim();
        Post(() => {
            try {
                Profiles.Restore();
                if(Program?.IsEnabled == true)
                    Program.Terminate();
                Hw.Close();
            } catch { }
            done.Set();
        });
        done.Wait(TimeSpan.FromSeconds(5));
        queue.CompleteAdding();
    }

}
