using LiberCode.Core.Sync;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private void InitializeLocalDevicePairing()
    {
        if (IsStaticPreview || IsScheduledWorker || PersistentEngine is not { } store) return;
        Settings.DevicePairing.Initialize(() =>
        {
            if (ActiveThread is not { } thread) return null;
            return (new(ReadOnlyDevicePairing.LocalEnvironmentId, thread.ProjectId, thread.ThreadId),
                thread.Title, thread.ProjectName);
        }, store.ReadRegisteredLocalGuestRoute, store.ReadLocalGuestProjectAccess,
            store.TrySetLocalGuestProjectAccess, _hostLifetime.Token);
    }
}
