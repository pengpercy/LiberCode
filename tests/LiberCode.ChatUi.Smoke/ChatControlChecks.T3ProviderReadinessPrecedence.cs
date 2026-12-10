using LiberCode.Contracts;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3ProviderReadinessPrecedence()
    {
        // A cached positive authentication bit never overrides a newer error
        // or warning in the passive native Settings status row.
        var models = BuiltInProviderCatalog.GetDefaultInstances()
            .First(instance => instance.Driver == ProviderDriverKind.Codex).Models;
        var cached = new ProviderInstanceInfo("readiness-fixture", ProviderDriverKind.Codex,
            "Readiness fixture", "", true, true, models);
        var ready = new SettingsProvider(cached, ProviderHealth.Ready);
        var error = ready with { Health = ProviderHealth.ModelCatalogUnavailable };
        var warning = ready with { Health = ProviderHealth.ReadyWithUnknownLogin };
        Require(ready.IsConnected && !error.IsConnected && !warning.IsConnected &&
            error.StatusText != ready.StatusText && warning.StatusText != ready.StatusText &&
            ReferenceEquals(error.StatusDotBrush, warning.StatusDotBrush),
            "newer provider health takes precedence over cached positive authentication in the status row");
    }
}
