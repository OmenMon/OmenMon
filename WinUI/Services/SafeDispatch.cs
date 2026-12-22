using Microsoft.UI.Dispatching;

namespace OmenMon.WinUI.Services;

// Appends unexpected errors to OmenMon.Crash.log next to the executable,
// so a crash in the tray (no window, no console) leaves a stack trace behind
public static class CrashLog {

    private const long MaxSize = 512 * 1024;
    private static readonly object sync = new();
    private static readonly string path = Path.Combine(AppContext.BaseDirectory, "OmenMon.Crash.log");

    public static void Write(string source, object? error) {
        try {
            lock(sync) {
                if(File.Exists(path) && new FileInfo(path).Length > MaxSize)
                    File.Move(path, path + ".old", true);
                File.AppendAllText(path,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source} (thread {Environment.CurrentManagedThreadId})"
                    + Environment.NewLine + error + Environment.NewLine + Environment.NewLine);
            }
        } catch { }
    }

}

public static class DispatcherQueueExtensions {

    // An exception thrown from a DispatcherQueue callback is not routed to
    // Application.UnhandledException: the process fails fast in CoreMessagingXP
    // (0xc000027b). Every callback the app queues goes through here instead.
    public static bool TryEnqueueSafe(this DispatcherQueue queue, Action action) =>
        queue.TryEnqueue(() => {
            try {
                action();
            } catch(Exception e) {
                CrashLog.Write("Dispatcher callback", e);
            }
        });

}

// Wraps the UI thread's synchronization context, so an exception that escapes
// an async void handler or an await continuation is logged instead of being
// rethrown in a DispatcherQueue callback, which would end the process
public sealed class SafeSynchronizationContext : SynchronizationContext {

    private readonly DispatcherQueue queue;

    public SafeSynchronizationContext(DispatcherQueue queue) => this.queue = queue;

    public override void Post(SendOrPostCallback callback, object? state) =>
        queue.TryEnqueueSafe(() => callback(state));

    public override void Send(SendOrPostCallback callback, object? state) {
        if(queue.HasThreadAccess) {
            callback(state);
            return;
        }
        Exception? error = null;
        using var done = new ManualResetEventSlim();
        bool queued = queue.TryEnqueue(() => {
            try {
                callback(state);
            } catch(Exception e) {
                error = e;
            } finally {
                done.Set();
            }
        });
        if(!queued)
            throw new InvalidOperationException("The UI thread is no longer running");
        done.Wait();
        if(error != null)
            throw new System.Reflection.TargetInvocationException(error);
    }

    public override SynchronizationContext CreateCopy() => new SafeSynchronizationContext(queue);

}
