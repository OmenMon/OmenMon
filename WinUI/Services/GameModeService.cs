using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using OmenMon.Hardware.Bios;
using OmenMon.Library;

namespace OmenMon.WinUI.Services;

public sealed class GameProfile {
    public string Name { get; set; } = "";
    public string Executable { get; set; } = "";   // File name, e.g. TDUSC.exe
    public bool Enabled { get; set; } = true;
    public string? ProfileId { get; set; }          // null: the gaming profile; "none": don't switch
}

public sealed class GameSettings {
    public bool Enabled { get; set; } = true;
    public int PollSeconds { get; set; } = 60;
    public List<string> Folders { get; set; } = new();
    public List<string> Ignore { get; set; } = new();
    public List<GameProfile> Profiles { get; set; } = new();
    public List<SeenGame> Seen { get; set; } = new();
}

public sealed record DetectedGame(string Name, string Exe, string Path, GameProfile? Profile);

public sealed class SeenGame {
    public string Executable { get; set; } = "";
    public string Path { get; set; } = "";
    public DateTime LastSeen { get; set; }
}

// Finds a running game. ProfileService decides what to do about it.
// Runs on the hardware thread (called from HardwareService.Tick).
public sealed class GameModeService {

    private static readonly JsonSerializerOptions Json = new() {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly HardwareService hw;
    private readonly object sync = new();


    public GameSettings Settings { get; private set; } = new();
    public string FilePath { get; } = Path.Combine(AppContext.BaseDirectory, "OmenMon.Games.json");

    public DetectedGame? Current { get; private set; }
    public string? ActiveGame => Current?.Name;

    public event Action? Changed;

    public GameModeService(HardwareService hw) {
        this.hw = hw;
    }

#region Settings
    public void Load() {
        lock(sync) {
            try {
                if(File.Exists(FilePath)) {
                    Settings = JsonSerializer.Deserialize<GameSettings>(File.ReadAllText(FilePath), Json) ?? new();
                    return;
                }
            } catch {
            }
            Settings = CreateDefaults();
            Save();
        }
    }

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

    // Steam libraries, Epic, Xbox, EA, Ubisoft and GOG folders that exist on this PC
    public static GameSettings CreateDefaultsPublic() => CreateDefaults();

    private static GameSettings CreateDefaults() {
        var folders = new List<string>();
        void Add(string path) {
            if(Directory.Exists(path) && !folders.Contains(path, StringComparer.OrdinalIgnoreCase))
                folders.Add(path);
        }

        foreach(string library in SteamLibraries())
            Add(Path.Combine(library, "steamapps", "common"));

        foreach(DriveInfo drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)) {
            string root = drive.RootDirectory.FullName;
            Add(Path.Combine(root, "XboxGames"));
            Add(Path.Combine(root, "Games"));
            Add(Path.Combine(root, "Epic"));
            Add(Path.Combine(root, "SteamLibrary", "steamapps", "common"));
        }
        Add(@"C:\Program Files\Epic Games");
        Add(@"C:\Program Files\EA Games");
        Add(@"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\games");
        Add(@"C:\Program Files (x86)\GOG Galaxy\Games");

        return new GameSettings {
            Folders = folders,
            Ignore = new() {
                "CrashSender*", "UnityCrashHandler*", "crashpad_handler", "CrashReport*", "*CrashReporter*",
                "EpicGamesLauncher", "EpicWebHelper", "EpicOnlineServices*", "EasyAntiCheat*", "BEService*",
                "vc_redist*", "dxsetup", "UE4PrereqSetup*", "UEPrereqSetup*", "IntegrityChecker", "steamerrorreporter*"
            }
        };
    }

    private static IEnumerable<string> SteamLibraries() {
        string? steam = null;
        try {
            steam = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        } catch { }
        steam ??= @"C:\Program Files (x86)\Steam";
        string vdf = Path.Combine(steam.Replace('/', '\\'), "steamapps", "libraryfolders.vdf");
        if(!File.Exists(vdf))
            yield break;
        foreach(string line in File.ReadLines(vdf)) {
            string trimmed = line.Trim();
            if(trimmed.StartsWith("\"path\"", StringComparison.OrdinalIgnoreCase)) {
                string[] parts = trimmed.Split('"', StringSplitOptions.RemoveEmptyEntries);
                if(parts.Length >= 3)
                    yield return parts[^1].Replace(@"\\", @"\");
            }
        }
    }
#endregion

#region Detection
    // Called every second from the hardware thread
    public void Tick(int tick) {
        if(tick % Math.Max(5, Settings.PollSeconds) == 0)
            Check();
    }

    // Checks right away (e.g. after a settings change)
    public void CheckNow() => hw.Post(() => {
        Check();
        hw.Profiles.Evaluate(false);
    });

    private void Check() {
        GameSettings settings;
        lock(sync)
            settings = Settings;

        DetectedGame? game = null;
        if(settings.Enabled) {
            try {
                if(FindGame(settings) is { } found) {
                    string name = found.Profile?.Name is { Length: > 0 } n ? n : System.IO.Path.GetFileNameWithoutExtension(found.Exe);
                    game = new DetectedGame(name, found.Exe, found.Path, found.Profile);
                }
            } catch(InvalidOperationException) {
                // The UI may be editing the lists at the same time; just try again next tick
                return;
            }
        }

        if(game?.Exe != Current?.Exe || game?.Profile != Current?.Profile) {
            Current = game;
            Changed?.Invoke();
        }
    }

    private (string Exe, string Path, GameProfile? Profile)? FindGame(GameSettings settings) {
        var roots = settings.Folders
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.TrimEnd('\\') + "\\")
            .ToArray();
        var profiles = settings.Profiles.Where(p => p.Enabled && p.Executable.Length > 0).ToArray();

        (string, string, GameProfile?)? folderMatch = null;

        foreach(Process process in Process.GetProcesses()) {
            using(process) {
                string? path = null;
                try {
                    path = process.MainModule?.FileName;
                } catch { }
                if(path == null)
                    continue;

                string exe = System.IO.Path.GetFileName(path);

                // An explicit profile always wins
                GameProfile? profile = profiles.FirstOrDefault(p =>
                    string.Equals(p.Executable, exe, StringComparison.OrdinalIgnoreCase));
                if(profile != null) {
                    Remember(settings, exe, path);
                    return (exe, path, profile);
                }

                if(folderMatch != null || IsIgnored(settings, process.ProcessName))
                    continue;

                foreach(string root in roots)
                    if(path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                        && !path.Contains(@"\Epic Games\Launcher\", StringComparison.OrdinalIgnoreCase)) {
                        folderMatch = (exe, path, null);
                        break;
                    }
            }
        }

        if(folderMatch is { } match)
            Remember(settings, match.Item1, match.Item2);
        return folderMatch;
    }

    private static bool IsIgnored(GameSettings settings, string processName) {
        foreach(string pattern in settings.Ignore) {
            if(pattern.EndsWith('*') && pattern.StartsWith('*')) {
                if(processName.Contains(pattern.Trim('*'), StringComparison.OrdinalIgnoreCase))
                    return true;
            } else if(pattern.EndsWith('*')) {
                if(processName.StartsWith(pattern.TrimEnd('*'), StringComparison.OrdinalIgnoreCase))
                    return true;
            } else if(pattern.StartsWith('*')) {
                if(processName.EndsWith(pattern.TrimStart('*'), StringComparison.OrdinalIgnoreCase))
                    return true;
            } else if(string.Equals(processName, pattern, StringComparison.OrdinalIgnoreCase)
                || string.Equals(processName + ".exe", pattern, StringComparison.OrdinalIgnoreCase)) {
                return true;
            }
        }
        return false;
    }

    // Keeps a short list of detected games so they can be turned into profiles
    private void Remember(GameSettings settings, string exe, string path) {
        lock(sync) {
            SeenGame? seen = settings.Seen.FirstOrDefault(s => string.Equals(s.Executable, exe, StringComparison.OrdinalIgnoreCase));
            bool isNew = seen == null;
            if(isNew) {
                seen = new SeenGame { Executable = exe };
                settings.Seen.Add(seen);
                if(settings.Seen.Count > 50)
                    settings.Seen.RemoveAt(0);
            }
            seen!.Path = path;
            seen.LastSeen = DateTime.Now;
            if(isNew)
                Save();
        }
    }
#endregion

}
