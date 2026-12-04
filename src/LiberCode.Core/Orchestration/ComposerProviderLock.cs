using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public static class ComposerProviderLock
{
    // Match the explicit handoff declarations in the pinned T3 adapters.
    // LiberCode has no continuation-group metadata, so an unknown running
    // adapter may continue only its own exact instance, not another account.
    public static bool Allows(ModelSelection? running, string instanceId, ProviderDriverKind driver) =>
        running is null || running.InstanceId == instanceId && running.Driver == driver ||
        running.Driver is ProviderDriverKind.Codex or ProviderDriverKind.Claude or ProviderDriverKind.Cursor
            or ProviderDriverKind.Muse or ProviderDriverKind.Pi or ProviderDriverKind.AcpRegistry or ProviderDriverKind.OpenCode;
}
