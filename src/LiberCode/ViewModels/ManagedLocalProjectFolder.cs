using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Only the normal desktop's active private database determines this
    // root. UI-entered paths, previews and background workers cannot choose it.
    internal sealed record ManagedFolderAdmission(MainWindowViewModel Owner, string Database, CancellationToken Shutdown)
    {
        // Closing is marked synchronously, before the lifetime token is canceled.
        internal bool IsOpen => !Shutdown.IsCancellationRequested && !Owner.IsOrchestrationClosing;
    }

    internal ManagedFolderAdmission? CaptureManagedFolderAdmission(string path) =>
        ManagedLocalProjectDatabasePath == path ? new(this, path, _hostLifetime.Token) : null;

    internal string? ManagedLocalProjectDatabasePath
    {
        get
        {
            if (IsOrchestrationClosing || !LinuxManagedProjectFolder.IsSupported || IsScheduledWorker ||
                PersistentEngine?.DatabasePath is not { } path || !Path.IsPathFullyQualified(path))
                return null;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.IsPathFullyQualified(home) &&
                string.Equals(path, Path.Combine(home, ".libercode", "libercode.db"), StringComparison.Ordinal)
                ? path : null;
        }
    }
}
