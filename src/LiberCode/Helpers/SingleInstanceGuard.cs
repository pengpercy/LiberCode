namespace LiberCode.Helpers;

/// <summary>
/// Cross-platform single-instance lock:
/// - Windows: named Mutex ("Local\LiberCode.SingleInstance")
/// - macOS / Linux: exclusive FileStream (FileShare.None, kernel flock) on {ApplicationData}/LiberCode/instance.lock
/// Must be acquired in Program.Main BEFORE Avalonia starts.
/// </summary>
internal sealed class SingleInstanceGuard : IDisposable
{
    private readonly Mutex? _mutex;
    private readonly FileStream? _lockStream;

    public bool IsPrimaryInstance { get; }

    private SingleInstanceGuard(bool isPrimary, Mutex? mutex = null, FileStream? lockStream = null)
    {
        IsPrimaryInstance = isPrimary;
        _mutex = mutex;
        _lockStream = lockStream;
    }

    public static SingleInstanceGuard Acquire()
    {
        if (OperatingSystem.IsWindows())
        {
            var mutex = new Mutex(initiallyOwned: true, name: @"Local\LiberCode.SingleInstance", out var createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                return new SingleInstanceGuard(false);
            }
            return new SingleInstanceGuard(true, mutex: mutex);
        }

        try
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var dir = Path.Combine(appData, "LiberCode");
            Directory.CreateDirectory(dir);
            var lockPath = Path.Combine(dir, "instance.lock");
            var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return new SingleInstanceGuard(true, lockStream: stream);
        }
        catch (IOException exception)
        {
            AppDiagnostics.Event("single-instance.lock-io", exception);
            return new SingleInstanceGuard(false);
        }
        catch (Exception exception)
        {
            AppDiagnostics.Event("single-instance.lock-unavailable", exception);
            return new SingleInstanceGuard(true);
        }
    }

    public void Dispose()
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        _lockStream?.Dispose();
    }
}
