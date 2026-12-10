using LiberCode.Contracts;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Passive native subset of T3 WelcomePage.agents.browser.test.tsx:603, :652, :712.
    // No detector, installer, browser, credentials, or process is used.
    private static void T3NativeProviderStatusProjection()
    {
        var models = BuiltInProviderCatalog.GetDefaultInstances()
            .First(instance => instance.Driver == ProviderDriverKind.Codex).Models;
        var instance = new ProviderInstanceInfo("codex-fixture", ProviderDriverKind.Codex, "Codex Fixture",
            "", true, true, models, new(LoginMethod: "managed"));
        var ready = new SettingsProvider(instance, ProviderHealth.Ready);
        var signedOut = ready with { Health = ProviderHealth.SignedOut };
        var missing = ready with { Health = ProviderHealth.Missing };
        Require(ready.IsConnected && !signedOut.IsConnected && !missing.IsConnected,
            "a later account or installation observation supersedes cached account status in the passive provider row");
        Require(!ReferenceEquals(ready.StatusDotBrush, signedOut.StatusDotBrush) &&
            ReferenceEquals(signedOut.StatusDotBrush, missing.StatusDotBrush) &&
            signedOut.StatusText != missing.StatusText &&
            signedOut.Instance.Configuration?.LoginMethod == "managed",
            "the actual status badge distinguishes missing and signed-out without automatically switching Codex setup modes");

        // T3 settings/providerStatus.test.ts:21,34 use an error with stale or
        // missing auth. These are passive snapshots, never requests to the provider.
        const string failureDetail = "Fixture provider process failed to start.";
        var broken = ready with { Health = ProviderHealth.Unverified, Detail = failureDetail };
        Require(!broken.IsConnected && !ReferenceEquals(ready.StatusDotBrush, broken.StatusDotBrush) &&
            broken.DetectionFeedback.Contains(failureDetail, StringComparison.Ordinal),
            "a newer failure keeps its diagnostic and never presents cached authentication");

        const string setupDetail = "Fixture authentication required.";
        var rejected = signedOut with { Detail = setupDetail };
        Require(rejected.StatusText is "未认证" or "Not authenticated" &&
            rejected.DetectionFeedback == rejected.StatusText + "\n" + setupDetail && !rejected.IsConnected,
            "Codex Settings uses the upstream signed-out heading and retains the diagnostic");

        var antigravity = ready with
        {
            Instance = new("antigravity-fixture", ProviderDriverKind.Antigravity, "Antigravity Fixture", "", true, true, []),
            Health = ProviderHealth.InstalledWithUncheckedLogin
        };
        Require(!antigravity.IsConnected && ReferenceEquals(antigravity.StatusDotBrush, missing.StatusDotBrush) &&
            antigravity.StatusText != (antigravity with { Health = ProviderHealth.Ready }).StatusText &&
            ready.IsConnected, "installed-only Antigravity is not presented as an authenticated connection or applied to other rows");
    }
}
