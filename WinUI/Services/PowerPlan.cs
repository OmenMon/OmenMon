using System.Runtime.InteropServices;

namespace OmenMon.WinUI.Services;

// How hard the CPU may work while a profile is active, set through the
// Windows power plan (no BIOS power limits)
public enum ProfileCpu { Leave, Performance, Balanced, Saver, Lowest }

// What the active power plan had before a profile changed it
public sealed class PowerPlanBackup {
    public Guid Scheme { get; set; }
    public Guid Overlay { get; set; }
    public uint MaxStateAc { get; set; }
    public uint MaxStateDc { get; set; }
    public uint BoostAc { get; set; }
    public uint BoostDc { get; set; }
}

// Reads and writes the processor settings of the active Windows power plan
// and the power mode slider (overlay scheme)
public static class PowerPlan {

    // Power mode slider in Settings › System › Power
    public static readonly Guid OverlayEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    public static readonly Guid OverlayBalanced = Guid.Empty;
    public static readonly Guid OverlayPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    private static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid MaxState = new("bc5038f7-23e0-4960-96da-33abaf5935ec");    // PROCTHROTTLEMAX, %
    private static readonly Guid BoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");   // PERFBOOSTMODE

    public const uint BoostDisabled = 0;
    public const uint BoostAggressive = 2;

    public const int MinPercent = 5;

    // Overlay, max processor state and turbo boost for each level
    public static (Guid Overlay, uint MaxPercent, uint Boost) Target(ProfileCpu level, int lowestPercent) => level switch {
        ProfileCpu.Performance => (OverlayPerformance, 100, BoostAggressive),
        ProfileCpu.Balanced => (OverlayBalanced, 100, BoostAggressive),
        ProfileCpu.Saver => (OverlayEfficiency, 100, BoostDisabled),
        _ => (OverlayEfficiency, (uint) Math.Clamp(lowestPercent, MinPercent, 100), BoostDisabled)
    };

    public static PowerPlanBackup Read() {
        Guid scheme = ActiveScheme();
        PowerGetActualOverlayScheme(out Guid overlay);
        return new PowerPlanBackup {
            Scheme = scheme,
            Overlay = overlay,
            MaxStateAc = ReadAc(scheme, MaxState),
            MaxStateDc = ReadDc(scheme, MaxState),
            BoostAc = ReadAc(scheme, BoostMode),
            BoostDc = ReadDc(scheme, BoostMode)
        };
    }

    public static void Apply(ProfileCpu level, int lowestPercent) {
        if(level == ProfileCpu.Leave)
            return;
        var (overlay, max, boost) = Target(level, lowestPercent);
        Guid scheme = ActiveScheme();
        Write(scheme, MaxState, max, max);
        Write(scheme, BoostMode, boost, boost);
        PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        PowerSetActiveOverlayScheme(overlay);
    }

    public static void Restore(PowerPlanBackup b) {
        Guid scheme = b.Scheme;
        Write(scheme, MaxState, b.MaxStateAc, b.MaxStateDc);
        Write(scheme, BoostMode, b.BoostAc, b.BoostDc);
        // Only re-activate the plan if it is still the active one
        if(ActiveScheme() == scheme)
            PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        PowerSetActiveOverlayScheme(b.Overlay);
    }

    public static string Label(ProfileCpu level, int lowestPercent) => level switch {
        ProfileCpu.Performance => "CPU performance",
        ProfileCpu.Balanced => "CPU balanced",
        ProfileCpu.Saver => "CPU saver",
        ProfileCpu.Lowest => $"CPU ≤{Math.Clamp(lowestPercent, MinPercent, 100)}%",
        _ => ""
    };

#region Native
    private static Guid ActiveScheme() {
        Check(PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr));
        try {
            return Marshal.PtrToStructure<Guid>(ptr);
        } finally {
            LocalFree(ptr);
        }
    }

    private static uint ReadAc(Guid scheme, Guid setting) {
        Guid sub = SubProcessor;
        Check(PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint value));
        return value;
    }

    private static uint ReadDc(Guid scheme, Guid setting) {
        Guid sub = SubProcessor;
        Check(PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint value));
        return value;
    }

    private static void Write(Guid scheme, Guid setting, uint ac, uint dc) {
        Guid sub = SubProcessor;
        Check(PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, ac));
        Check(PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, dc));
    }

    private static void Check(uint result) {
        if(result != 0)
            throw new System.ComponentModel.Win32Exception((int) result);
    }

    private const string Dll = "powrprof.dll";

    [DllImport(Dll)] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport(Dll)] private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport(Dll)] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport(Dll)] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport(Dll)] private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport(Dll)] private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport(Dll)] private static extern uint PowerGetActualOverlayScheme(out Guid overlay);
    [DllImport(Dll)] private static extern uint PowerSetActiveOverlayScheme(Guid overlay);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);
#endregion

}
