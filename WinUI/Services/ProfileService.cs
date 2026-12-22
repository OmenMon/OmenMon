using System.Text.Json;
using System.Text.Json.Serialization;
using OmenMon.Hardware.Bios;
using OmenMon.Library;

namespace OmenMon.WinUI.Services;

// How the fans behave while a profile is active
public enum ProfileFans { Auto, Max, Program, Constant }

// Display refresh rate a profile switches to
public enum ProfileRefresh { Leave, High, Standard }

// A named set of hardware settings: Gaming, Work, Chill, ...
public sealed class PowerProfile {
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Glyph { get; set; } = "";
    public BiosData.FanMode ThermalMode { get; set; } = BiosData.FanMode.Default;
    public ProfileFans Fans { get; set; } = ProfileFans.Auto;
    public string? FanProgram { get; set; }
    public int CpuLevel { get; set; } = 30;
    public int GpuLevel { get; set; } = 30;
    public string? GpuPower { get; set; }        // null: leave as is; else Minimum, Medium, Maximum
    public bool? Backlight { get; set; }         // null: leave as is
    public string? ColorPreset { get; set; }     // null: leave as is
    public ProfileRefresh Refresh { get; set; } = ProfileRefresh.Leave;
    public ProfileCpu Cpu { get; set; } = ProfileCpu.Leave;
    public int CpuMaxPercent { get; set; } = 30;   // Max processor state for ProfileCpu.Lowest
}

// "On these days, between these times, use this profile"
public sealed class ScheduleRule {
    public bool Enabled { get; set; } = true;
    public List<DayOfWeek> Days { get; set; } = new();
    public TimeSpan Start { get; set; } = new(9, 0, 0);
    public TimeSpan End { get; set; } = new(17, 0, 0);
    public string ProfileId { get; set; } = "";

    // Start == End covers the whole day; Start > End runs past midnight
    public bool Matches(DateTime now) {
        if(!Enabled || Days.Count == 0)
            return false;
        TimeSpan t = now.TimeOfDay;
        DayOfWeek today = now.DayOfWeek;
        DayOfWeek yesterday = (DayOfWeek) (((int) today + 6) % 7);
        if(Start == End)
            return Days.Contains(today);
        if(Start < End)
            return Days.Contains(today) && t >= Start && t < End;
        return (Days.Contains(today) && t >= Start) || (Days.Contains(yesterday) && t < End);
    }
}

public sealed class ProfileSettings {
    public const int CurrentVersion = 2;
    public int Version { get; set; }
    public bool ScheduleEnabled { get; set; }
    public string? DefaultProfileId { get; set; } = "chill";   // Outside every schedule rule
    public string? GameProfileId { get; set; } = "gaming";     // While a game runs
    public List<PowerProfile> Profiles { get; set; } = new();
    public List<ScheduleRule> Rules { get; set; } = new();

    // Power plan values from before a profile changed them; kept on disk so
    // they can still be put back if OmenMon did not close cleanly
    public PowerPlanBackup? PowerPlanBackup { get; set; }
}

// Why a profile is active
public enum ProfileReason { None, Manual, Game, Schedule, Default }

// Picks the profile that should be active (manual choice, running game,
// schedule, default) and applies it when that changes.
// Evaluate and Apply run on the hardware thread.
public sealed class ProfileService {

    public const string NoSwitch = "none";

    private static readonly JsonSerializerOptions Json = new() {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly HardwareService hw;
    private readonly object sync = new();

    // Fan state from before automation took over, put back when nothing applies any more
    private sealed record Previous(BiosData.FanMode Mode, bool Max, string? Program, bool ProgramAlternate);
    private Previous? previous;

    // A manual choice lasts until the game or schedule situation changes
    private string? manualId;
    private string? manualBase;

    private DateTime lastApply;
    private bool applying;
    private bool userTookOver;

    public ProfileSettings Settings { get; private set; } = new();
    public string FilePath { get; } = Path.Combine(AppContext.BaseDirectory, "OmenMon.Profiles.json");

    public PowerProfile? Active { get; private set; }
    public ProfileReason Reason { get; private set; }
    public string ReasonText { get; private set; } = "";
    public bool IsActive => Active != null;
    public bool IsManual => manualId != null;

    public event Action? Changed;

    public ProfileService(HardwareService hw) {
        this.hw = hw;
    }

#region Settings
    public void Load() {
        lock(sync) {
            try {
                Settings = File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<ProfileSettings>(File.ReadAllText(FilePath), Json) ?? CreateDefaults()
                    : CreateDefaults();
            } catch {
                Settings = CreateDefaults();
            }
            Migrate(Settings);
        }
        // Left over from a session that did not end cleanly
        RestorePowerPlan();
        Save();
    }

    // Adds what newer versions bring to an existing settings file
    private static void Migrate(ProfileSettings s) {
        if(s.Version < 2) {
            if(!s.Profiles.Any(p => p.Id == "night"))
                s.Profiles.Add(NightProfile());
            if(!s.Rules.Any(r => r.ProfileId == "night"))
                s.Rules.Add(NightRule());
        }
        s.Version = ProfileSettings.CurrentVersion;
    }

    // As quiet and frugal as possible while staying on: Cool thermal policy with
    // BIOS fans (they idle or stop at this load), CPU capped through the power plan
    private static PowerProfile NightProfile() => new() {
        Id = "night", Name = "Night", Glyph = "",
        ThermalMode = BiosData.FanMode.Cool, Fans = ProfileFans.Auto,
        Cpu = ProfileCpu.Lowest, CpuMaxPercent = 30,
        Backlight = false, Refresh = ProfileRefresh.Standard
    };

    private static ScheduleRule NightRule() => new() {
        Days = Enum.GetValues<DayOfWeek>().ToList(),
        Start = new TimeSpan(23, 0, 0), End = new TimeSpan(7, 0, 0), ProfileId = "night"
    };

    public void Save() {
        lock(sync) {
            try {
                File.WriteAllText(FilePath, JsonSerializer.Serialize(Settings, Json));
            } catch(Exception e) {
                OmenMon.App.Error("ErrFileSave|EXCEPTION", e);
            }
        }
        Changed?.Invoke();
    }

    public static ProfileSettings CreateDefaults() => new() {
        Version = ProfileSettings.CurrentVersion,
        ScheduleEnabled = false,
        DefaultProfileId = "chill",
        GameProfileId = "gaming",
        Profiles = {
            new PowerProfile {
                Id = "gaming", Name = "Gaming", Glyph = "",
                ThermalMode = BiosData.FanMode.Performance, Fans = ProfileFans.Max, GpuPower = "Maximum"
            },
            new PowerProfile {
                Id = "work", Name = "Work", Glyph = "",
                ThermalMode = BiosData.FanMode.Default, Fans = ProfileFans.Auto
            },
            new PowerProfile {
                Id = "chill", Name = "Chill", Glyph = "",
                ThermalMode = BiosData.FanMode.Cool, Fans = ProfileFans.Auto
            },
            NightProfile()
        },
        Rules = {
            NightRule(),
            new ScheduleRule {
                Days = { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday },
                Start = new TimeSpan(9, 0, 0), End = new TimeSpan(17, 0, 0), ProfileId = "work"
            }
        }
    };

    public PowerProfile? Find(string? id) =>
        id == null ? null : Settings.Profiles.FirstOrDefault(p => p.Id == id);

    public static string Describe(PowerProfile p) {
        string fans = p.Fans switch {
            ProfileFans.Max => "max fans",
            ProfileFans.Program => $"program {p.FanProgram}",
            ProfileFans.Constant => $"fans {p.CpuLevel}/{p.GpuLevel}",
            _ => "auto fans"
        };
        string text = p.Fans == ProfileFans.Program ? fans : $"{p.ThermalMode} · {fans}";
        return p.Cpu == ProfileCpu.Leave ? text : $"{text} · {PowerPlan.Label(p.Cpu, p.CpuMaxPercent)}";
    }
#endregion

#region Decision
    private string? GameKey => hw.Games.Current is { } g ? g.Exe : null;

    // What the schedule alone asks for, ignoring games and manual choices
    private (string? Id, string Text) Scheduled(DateTime now) {
        if(!Settings.ScheduleEnabled)
            return (null, "");
        foreach(ScheduleRule rule in Settings.Rules)
            if(rule.Matches(now))
                return (rule.ProfileId, $"schedule {rule.Start:hh\\:mm}–{rule.End:hh\\:mm}");
        return (Settings.DefaultProfileId, "outside schedule");
    }

    private string Situation(DateTime now) => $"{GameKey}|{Scheduled(now).Id}";

    private (PowerProfile? Profile, ProfileReason Reason, string Text) Target(DateTime now) {
        // A manual choice holds until a game starts or stops or the schedule moves on
        if(manualId != null && manualBase != Situation(now))
            manualId = manualBase = null;
        if(manualId != null && Find(manualId) is { } manual)
            return (manual, ProfileReason.Manual, "chosen manually");

        if(hw.Games.Current is { } game) {
            string? id = game.Profile?.ProfileId is { Length: > 0 } own ? own : Settings.GameProfileId;
            if(id != NoSwitch && Find(id) is { } gaming)
                return (gaming, ProfileReason.Game, $"{game.Name} is running");
        }

        var (scheduledId, text) = Scheduled(now);
        if(Find(scheduledId) is { } scheduled)
            return (scheduled, text == "outside schedule" ? ProfileReason.Default : ProfileReason.Schedule, text);

        return (null, ProfileReason.None, "");
    }

    // Called every second from the hardware thread
    public void Tick() {
        Evaluate(false);

        // Max fan and the fan mode can time out in the BIOS; keep them alive
        if(Active is { Fans: ProfileFans.Max } p && !userTookOver && (DateTime.Now - lastApply).TotalSeconds >= 120)
            Apply(p, true);
    }

    public void Evaluate(bool force) {
        var (profile, reason, text) = Target(DateTime.Now);
        bool same = profile?.Id == Active?.Id;
        bool reasonChanged = reason != Reason || text != ReasonText;
        Reason = reason;
        ReasonText = text;

        if(same && !force) {
            if(reasonChanged)
                Changed?.Invoke();
            return;
        }

        if(profile != null) {
            if(Active == null && previous == null)
                previous = new Previous(
                    hw.Platform.Fans.GetMode(),
                    hw.Platform.Fans.GetMax(),
                    hw.Program.IsEnabled ? hw.Program.GetName() : null,
                    hw.Program.IsAlternate);
            Active = profile;
            Apply(profile, false);
            hw.RaiseNotice($"{profile.Name} profile · {text}");
        } else if(Active != null) {
            string was = Active.Name;
            Active = null;
            Restore();
            hw.RaiseNotice($"{was} profile off");
        }

        hw.Publish(false);
        Changed?.Invoke();
    }

    // Manual choice from the UI or the tray; null goes back to automatic
    public void Choose(string? id) => hw.Post(() => {
        manualId = id;
        manualBase = id == null ? null : Situation(DateTime.Now);
        Evaluate(true);
    });

    public void EvaluateNow(bool force = false) => hw.Post(() => Evaluate(force));

    // Fan controls touched by hand: stop re-applying until the profile changes
    public void OnFanChanged() {
        if(!applying)
            userTookOver = true;
    }
#endregion

#region Actions (hardware thread)
    private void Apply(PowerProfile p, bool refresh) {
        lastApply = DateTime.Now;
        applying = true;
        try {
            if(refresh) {
                hw.Platform.Fans.SetMode(p.ThermalMode);
                if(!hw.Platform.Fans.GetMax())
                    hw.Platform.Fans.SetMax(true);
                return;
            }

            userTookOver = false;
            switch(p.Fans) {
                case ProfileFans.Auto:
                    hw.SetAuto(p.ThermalMode);
                    break;
                case ProfileFans.Max:
                    hw.SetAuto(p.ThermalMode);
                    hw.SetMax(true);
                    break;
                case ProfileFans.Program:
                    if(p.FanProgram != null && Config.FanProgram.ContainsKey(p.FanProgram))
                        hw.RunProgram(p.FanProgram, !hw.FullPower);
                    else
                        hw.SetAuto(p.ThermalMode);
                    break;
                case ProfileFans.Constant:
                    hw.SetAuto(p.ThermalMode);
                    hw.SetConstant(p.CpuLevel, p.GpuLevel);
                    break;
            }

            if(p.GpuPower != null)
                Try(() => hw.Platform.System.SetGpuPower(new BiosData.GpuPowerData(Enum.Parse<BiosData.GpuPowerLevel>(p.GpuPower))));
            if(p.Backlight is bool on && hw.KbdBacklightSupported)
                Try(() => hw.SetKbdBacklight(on));
            if(p.ColorPreset != null && Config.ColorPreset.TryGetValue(p.ColorPreset, out BiosData.ColorTable table))
                Try(() => {
                    if(hw.Platform.System.GetKbdColorSupport())
                        hw.Platform.System.SetKbdColor(table);
                });
            if(p.Refresh != ProfileRefresh.Leave)
                Try(() => Os.SetRefreshRate(p.Refresh == ProfileRefresh.High ? Config.PresetRefreshRateHigh : Config.PresetRefreshRateLow));
            ApplyPowerPlan(p);
        } finally {
            applying = false;
        }
    }

    private static void Try(Action action) {
        try { action(); } catch { }
    }

    // CPU limits through the Windows power plan; the plan's own values are
    // saved the first time and put back once no profile asks for a CPU level
    private void ApplyPowerPlan(PowerProfile p) {
        if(p.Cpu == ProfileCpu.Leave) {
            RestorePowerPlan();
            return;
        }
        try {
            if(Settings.PowerPlanBackup == null) {
                Settings.PowerPlanBackup = PowerPlan.Read();
                Save();
            }
            PowerPlan.Apply(p.Cpu, p.CpuMaxPercent);
        } catch(Exception e) {
            hw.RaiseNotice($"Could not change the power plan: {e.Message}");
        }
    }

    private void RestorePowerPlan() {
        PowerPlanBackup? backup = Settings.PowerPlanBackup;
        if(backup == null)
            return;
        try {
            PowerPlan.Restore(backup);
        } catch {
        }
        Settings.PowerPlanBackup = null;
        Save();
    }

    // Puts back the fan state and power plan from before any profile was applied
    public void Restore() {
        RestorePowerPlan();
        Previous? state = previous;
        previous = null;
        Active = null;
        if(state == null)
            return;
        applying = true;
        try {
            if(state.Program != null && Config.FanProgram.ContainsKey(state.Program))
                hw.RunProgram(state.Program, state.ProgramAlternate);
            else {
                hw.SetAuto(state.Mode);
                if(state.Max)
                    hw.SetMax(true);
            }
        } catch {
        } finally {
            applying = false;
        }
    }

    // After resume from sleep the BIOS forgets max fan
    public void Reapply() {
        if(Active is { Fans: ProfileFans.Max } p)
            Apply(p, true);
    }
#endregion

}
