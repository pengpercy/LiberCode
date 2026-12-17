using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Only the normal desktop's active private database determines this
    // root. UI-entered paths, previews and background workers cannot choose it.
    internal string? ManagedLocalProjectDatabasePath
    {
        get
        {
            if (!LinuxManagedProjectFolder.IsSupported || IsScheduledWorker ||
                PersistentEngine?.DatabasePath is not { } path || !Path.IsPathFullyQualified(path))
                return null;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.IsPathFullyQualified(home) &&
                string.Equals(path, Path.Combine(home, ".libercode", "libercode.db"), StringComparison.Ordinal)
                ? path : null;
        }
    }
}
