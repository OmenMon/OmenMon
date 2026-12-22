using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using OmenMon.Library;
using OmenMon.WinUI.Services;

namespace OmenMon.WinUI;

public static class Program {

    public const string InstanceKey = "OmenMon-WinUI";

    [STAThread]
    public static int Main(string[] args) {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        // Leave a trace of anything that still gets through
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write("Unhandled exception", e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => {
            CrashLog.Write("Unobserved task exception", e.Exception);
            e.SetObserved();
        };

        // Headless task: Advanced Optimus fix, run by the registry-change trigger
        if(args.Length >= 2 && args[0].Equals("-Run", StringComparison.OrdinalIgnoreCase)
            && args[1].Equals("Mux", StringComparison.OrdinalIgnoreCase)) {
            Config.Initialize();
            Hw.Initialize();
            if(Hw.NvMuxGetState() == Hw.NvMuxState.Discrete && new OnlyOnce(Config.LockNameMux).Check()) {
                Os.ReloadColorSettings();
                Os.RestartShell();
                Os.RestartService(Config.NvDisplayContainerService);
            }
            return 0;
        }

        // Single instance: hand the arguments (e.g. "-Run Key") to the running copy
        AppInstance key = AppInstance.FindOrRegisterForKey(InstanceKey);
        if(!key.IsCurrent) {
            AppActivationArguments activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            Task.Run(() => key.RedirectActivationToAsync(activation).AsTask()).Wait();
            return 0;
        }

        Application.Start(p => {
            var context = new SafeSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App(args);
        });
        return 0;
    }

    // Extracts the command line from a (possibly redirected) activation
    public static string[] GetArguments(AppActivationArguments activation) {
        if(activation.Kind == ExtendedActivationKind.Launch
            && activation.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch)
            return SplitCommandLine(launch.Arguments);
        return Array.Empty<string>();
    }

    private static string[] SplitCommandLine(string? line) {
        if(string.IsNullOrWhiteSpace(line))
            return Array.Empty<string>();
        var parts = new List<string>();
        var current = new System.Text.StringBuilder();
        bool quoted = false;
        foreach(char c in line) {
            if(c == '"') { quoted = !quoted; continue; }
            if(char.IsWhiteSpace(c) && !quoted) {
                if(current.Length > 0) { parts.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(c);
        }
        if(current.Length > 0)
            parts.Add(current.ToString());
        // The first token is usually the executable path
        if(parts.Count > 0 && parts[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            parts.RemoveAt(0);
        return parts.ToArray();
    }

}
