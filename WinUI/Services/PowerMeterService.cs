using System.Runtime.InteropServices;
using System.Text.Json;

namespace OmenMon.WinUI.Services;

// One power reading, all in watts
public sealed record PowerReading(
    DateTime Time,
    double Total,
    double? Cpu,         // CPU package incl. integrated graphics (Intel RAPL)
    double? Gpu,         // Discrete GPU board power (NVML); 0 while it sleeps
    double Rest,         // Display, memory, storage, board: measured on battery, learned for AC
    double Charging,     // Going into the battery
    bool OnBattery,
    bool Measured);      // True: battery discharge rate; false: estimate from parts

// Energy used over a period, and how much of the period was actually tracked
public sealed record EnergyTotal(double Wh, TimeSpan Tracked);

public sealed record EnergySummary(EnergyTotal Hour, EnergyTotal Day, EnergyTotal Week, EnergyTotal Month);

// Measures the laptop's power draw every couple of seconds and adds it up.
// On battery the discharge rate is the whole system and is exact. On AC no
// sensor sees the adapter, so the total is CPU + GPU + charging + the rest of
// the system as last measured on battery.
public sealed class PowerMeterService : IDisposable {

    private const int IntervalMs = 2000;
    private const double DefaultRest = 10.0;

    private sealed class Bucket {
        public DateTime T { get; set; }   // Start of the minute or hour, local time
        public double Wh { get; set; }
        public double S { get; set; }     // Seconds tracked
    }

    private sealed class Store {
        public double Rest { get; set; } = DefaultRest;
        public List<Bucket> Minutes { get; set; } = new();
        public List<Bucket> Hours { get; set; } = new();
    }

    private readonly object sync = new();
    private readonly System.Threading.Timer timer;
    private readonly string path = Path.Combine(AppContext.BaseDirectory, "OmenMon.Energy.json");
    private Store store = new();
    private DateTime lastSample;
    private DateTime lastSave = DateTime.Now;
    private bool disposed;

    private readonly RaplCounter rapl = new();
    private readonly NvidiaPower nvidia = new();

    public PowerReading? Last { get; private set; }
    public event Action<PowerReading>? Updated;

    public PowerMeterService() {
        Load();
        timer = new System.Threading.Timer(_ => Sample(), null, 1000, IntervalMs);
    }

    private void Sample() {
        if(!Monitor.TryEnter(sync))
            return;
        PowerReading reading;
        try {
            // A timer callback already queued when Dispose ran
            if(disposed)
                return;
            DateTime now = DateTime.Now;
            double? cpu = rapl.Read();
            double? gpu = nvidia.Read();
            var battery = Battery.Read();

            double charging = battery.Rate > 0 ? battery.Rate : 0;
            bool onBattery = battery.Rate < 0;
            double total, rest;
            if(onBattery) {
                total = -battery.Rate;
                rest = Math.Max(0, total - (cpu ?? 0) - (gpu ?? 0));
                // Learn the rest of the system slowly, for use on AC
                if(cpu != null)
                    store.Rest = store.Rest * 0.98 + rest * 0.02;
            } else {
                rest = store.Rest;
                total = (cpu ?? 0) + (gpu ?? 0) + rest + charging;
            }

            // Gaps longer than a few samples mean sleep or a stopped app: not counted
            // (and an AC estimate without the CPU reading would be far too low)
            if(lastSample != default && (onBattery || cpu != null)) {
                double seconds = (now - lastSample).TotalSeconds;
                if(seconds > 0 && seconds < 10)
                    Add(now, total * seconds / 3600.0, seconds);
            }
            lastSample = now;

            reading = new PowerReading(now, total, cpu, gpu, rest, charging, onBattery, onBattery);
            Last = reading;

            if((now - lastSave).TotalMinutes >= 5)
                Save();
        } catch {
            return;
        } finally {
            Monitor.Exit(sync);
        }
        Updated?.Invoke(reading);
    }

    private void Add(DateTime now, double wh, double seconds) {
        DateTime minute = new(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0);
        DateTime hour = minute.AddMinutes(-minute.Minute);
        AddTo(store.Minutes, minute, wh, seconds);
        AddTo(store.Hours, hour, wh, seconds);
        store.Minutes.RemoveAll(b => b.T < now.AddHours(-24));
        store.Hours.RemoveAll(b => b.T < now.AddDays(-31));
    }

    private static void AddTo(List<Bucket> list, DateTime t, double wh, double seconds) {
        Bucket? last = list.Count > 0 ? list[^1] : null;
        if(last == null || last.T != t)
            list.Add(last = new Bucket { T = t });
        last.Wh += wh;
        last.S += seconds;
    }

    public EnergySummary Summary() {
        lock(sync) {
            DateTime now = DateTime.Now;
            EnergyTotal Sum(List<Bucket> list, DateTime since) {
                var items = list.Where(b => b.T >= since).ToList();
                return new EnergyTotal(items.Sum(b => b.Wh), TimeSpan.FromSeconds(items.Sum(b => b.S)));
            }
            // Partial hour buckets at the start of a window are left out, so a
            // week is the last 7×24 full hours plus the current one
            DateTime thisHour = new(now.Year, now.Month, now.Day, now.Hour, 0, 0);
            return new EnergySummary(
                Sum(store.Minutes, now.AddMinutes(-60)),
                Sum(store.Minutes, now.AddHours(-24)),
                Sum(store.Hours, thisHour.AddDays(-7)),
                Sum(store.Hours, thisHour.AddDays(-30)));
        }
    }

    public void Reset() {
        lock(sync) {
            store.Minutes.Clear();
            store.Hours.Clear();
            Save();
        }
    }

    private void Load() {
        try {
            if(File.Exists(path))
                store = JsonSerializer.Deserialize<Store>(File.ReadAllText(path)) ?? new Store();
        } catch {
            store = new Store();
        }
    }

    private void Save() {
        try {
            File.WriteAllText(path, JsonSerializer.Serialize(store));
            lastSave = DateTime.Now;
        } catch {
        }
    }

    // After sleep the GPU handle NVML gave out may no longer be valid
    public void OnResume() {
        lock(sync)
            nvidia.Reset();
    }

    public void Dispose() {
        timer.Dispose();
        lock(sync) {
            disposed = true;
            Save();
            rapl.Dispose();
            nvidia.Dispose();
        }
    }

#region Battery
    private static class Battery {
        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_BATTERY_STATE {
            public byte AcOnLine, BatteryPresent, Charging, Discharging, Spare1, Spare2, Spare3, Tag;
            public uint MaxCapacity, RemainingCapacity;
            public int Rate;   // mW; negative while discharging
            public uint EstimatedTime, DefaultAlert1, DefaultAlert2;
        }

        private const int SystemBatteryState = 5;

        [DllImport("powrprof.dll")]
        private static extern uint CallNtPowerInformation(int level, IntPtr input, uint inputLength, out SYSTEM_BATTERY_STATE output, uint outputLength);

        // Rate in watts: negative while discharging, positive while charging
        public static (double Rate, bool Present) Read() {
            if(CallNtPowerInformation(SystemBatteryState, IntPtr.Zero, 0, out var s, (uint) Marshal.SizeOf<SYSTEM_BATTERY_STATE>()) != 0
                || s.BatteryPresent == 0)
                return (0, false);
            // 0x80000000 means unknown
            return (s.Rate == int.MinValue ? 0 : s.Rate / 1000.0, true);
        }
    }
#endregion

#region CPU package power (Windows Energy Meter counters, Intel RAPL)
    private sealed class RaplCounter : IDisposable {
        private IntPtr query;
        private IntPtr counter;
        private bool failed;

        public double? Read() {
            if(failed)
                return null;
            if(query == IntPtr.Zero) {
                if(PdhOpenQuery(null, IntPtr.Zero, out query) != 0
                    || PdhAddEnglishCounter(query, @"\Energy Meter(RAPL_Package0_PKG)\Power", IntPtr.Zero, out counter) != 0) {
                    failed = true;
                    return null;
                }
                PdhCollectQueryData(query);
                return null;
            }
            if(PdhCollectQueryData(query) != 0
                || PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE, IntPtr.Zero, out PDH_FMT_COUNTERVALUE value) != 0)
                return null;
            return value.Value / 1000.0;   // The counter is in milliwatts
        }

        public void Dispose() {
            if(query != IntPtr.Zero)
                PdhCloseQuery(query);
            query = IntPtr.Zero;
        }

        private const uint PDH_FMT_DOUBLE = 0x00000200;

        [StructLayout(LayoutKind.Sequential)]
        private struct PDH_FMT_COUNTERVALUE {
            public uint Status;
            public double Value;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out PDH_FMT_COUNTERVALUE value);
        [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
    }
#endregion

#region Discrete GPU power (NVML), only asked while the GPU is awake
    private sealed class NvidiaPower : IDisposable {
        private string? instanceId;
        private bool searched;
        private bool nvmlReady;
        private bool nvmlFailed;
        private IntPtr device;

        public double? Read() {
            if(!searched) {
                searched = true;
                instanceId = FindInstance();
            }
            if(instanceId == null)
                return null;

            // Asking NVML wakes a sleeping GPU, so check the device power state first.
            // A sleeping (or switched off, with Advanced Optimus) GPU also drops the
            // session: the old device handle points at freed driver memory, and using
            // it is an access violation .NET cannot catch. Start over once it wakes.
            if(!IsAwake(instanceId)) {
                Reset();
                return 0;
            }

            if(nvmlFailed)
                return null;
            try {
                if(!nvmlReady) {
                    if(nvmlInit_v2() != 0)
                        return Fail();
                    nvmlReady = true;
                    if(nvmlDeviceGetHandleByIndex_v2(0, out device) != 0)
                        return Fail();
                }
                int result = nvmlDeviceGetPowerUsage(device, out uint mw);
                if(result == NVML_SUCCESS)
                    return mw / 1000.0;
                // Lost GPU, uninitialised library or a stale handle: get a new one next time
                if(result != NVML_ERROR_NOT_SUPPORTED)
                    Reset();
                return null;
            } catch(DllNotFoundException) {
                nvmlFailed = true;
                return null;
            } catch(EntryPointNotFoundException) {
                nvmlFailed = true;
                return null;
            }
        }

        // NVML is there but has no usable GPU: stop asking
        private double? Fail() {
            Reset();
            nvmlFailed = true;
            return null;
        }

        // Ends the NVML session; the next reading opens a new one
        public void Reset() {
            if(nvmlReady)
                try { nvmlShutdown(); } catch { }
            nvmlReady = false;
            device = IntPtr.Zero;
        }

        // PCI\VEN_10DE... display adapter, if there is one
        private static string? FindInstance() {
            Guid display = new("4d36e968-e325-11ce-bfc1-08002be10318");
            uint size = 0;
            if(CM_Get_Device_ID_List_Size(out size, display.ToString("B"), CM_GETIDLIST_FILTER_CLASS | CM_GETIDLIST_FILTER_PRESENT) != 0 || size == 0)
                return null;
            var buffer = new char[size];
            if(CM_Get_Device_ID_List(display.ToString("B"), buffer, size, CM_GETIDLIST_FILTER_CLASS | CM_GETIDLIST_FILTER_PRESENT) != 0)
                return null;
            return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(id => id.StartsWith(@"PCI\VEN_10DE", StringComparison.OrdinalIgnoreCase));
        }

        // CM_POWER_DATA.PD_MostRecentPowerState: 1 is D0 (on), 4 is D3 (asleep)
        private static bool IsAwake(string id) {
            if(CM_Locate_DevNodeW(out uint node, id, 0) != 0)
                return true;
            var key = new DEVPROPKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 32 };
            var data = new byte[64];
            uint size = (uint) data.Length;
            if(CM_Get_DevNode_PropertyW(node, ref key, out _, data, ref size, 0) != 0 || size < 8)
                return true;
            return BitConverter.ToInt32(data, 4) == 1;
        }

        public void Dispose() => Reset();

        private const int NVML_SUCCESS = 0;
        private const int NVML_ERROR_NOT_SUPPORTED = 3;

        private const uint CM_GETIDLIST_FILTER_CLASS = 0x00000200;
        private const uint CM_GETIDLIST_FILTER_PRESENT = 0x00000100;

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVPROPKEY {
            public Guid fmtid;
            public uint pid;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern uint CM_Get_Device_ID_List_Size(out uint size, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern uint CM_Get_Device_ID_List(string filter, [Out] char[] buffer, uint length, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern uint CM_Get_DevNode_PropertyW(uint node, ref DEVPROPKEY key, out uint type, byte[] buffer, ref uint size, uint flags);

        [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
        [DllImport("nvml.dll")] private static extern int nvmlShutdown();
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    }
#endregion

}
