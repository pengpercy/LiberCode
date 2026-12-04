using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public static class ComposerProviderLock
{
    // T3 refuses handoff during run preparation, before a runtime attaches.
    // During an attached runtime only adapters with declared handoff may
    // switch instances; a compatible checkpoint is not permission to move a
    // live session or an open question to a different account.
    public static bool Allows(ModelSelection? running, string instanceId, ProviderDriverKind driver, bool preparing = false) =>
        running is null || running.InstanceId == instanceId && running.Driver == driver ||
        !preparing && SupportsAttachedHandoff(running.Driver);

    private static bool SupportsAttachedHandoff(ProviderDriverKind driver) =>
        driver is ProviderDriverKind.Codex or ProviderDriverKind.Claude or ProviderDriverKind.Cursor
            or ProviderDriverKind.Muse or ProviderDriverKind.Pi or ProviderDriverKind.AcpRegistry or ProviderDriverKind.OpenCode;
}
