using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Passive native overlap of frozen welcomeSetup.logic.test.ts:130, :234, :257.
    // Construct a form projection directly. Never open the provider overlay:
    // its existing commands would start detection.
    private static void T3NativePassiveProviderSetup()
    {
        var settings = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true).Settings;
        var codex = Select("codex-fixture", ProviderDriverKind.Codex, "managed");
        var browserHint = settings.ProviderSetupHint;
        Require(settings.IsManagedCodex && !settings.ShowProviderHome && !settings.ShowProviderBrowserLogin &&
            !settings.CanSignInToProvider && settings.ProviderFeedback.Length == 0,
            "a fresh managed form only presents its profile hint; no sign-in page or account request is started");
        Require(codex.Configuration?.LoginMethod == "managed", "passive form presentation retains the configured login mode");
        settings.ProviderLoginOption = new ProviderLoginOption("browser", "Existing CLI");
        Require(!settings.IsManagedCodex && settings.ShowProviderHome && browserHint != settings.ProviderSetupHint &&
            !settings.ShowProviderBrowserLogin && settings.ProviderFeedback.Length == 0 &&
            codex.Configuration?.LoginMethod == "managed",
            "the existing CLI draft shows a distinct hint and leaves the original account configuration intact");

        Select("claude-fixture", ProviderDriverKind.Claude, "api-key");
        Require(settings.ShowProviderSecret && settings.ShowProviderServer &&
            !settings.ShowProviderBrowserLogin && !settings.CanSignInToProvider,
            "Claude key mode exposes the manual fields, without an authorization page");
        Select("antigravity-fixture", ProviderDriverKind.Antigravity, "gemini-api-key");
        Require(settings.ShowProviderSecret && !settings.ShowProviderCloud &&
            !settings.ShowProviderBrowserLogin && !settings.CanSignInToProvider,
            "the Gemini key form stays distinct from browser and enterprise setup");

        ProviderInstanceInfo Select(string id, ProviderDriverKind driver, string method)
        {
            var instance = new ProviderInstanceInfo(id, driver, id, "", false, false, [], new(LoginMethod: method));
            settings.SelectedProvider = new SettingsProvider(instance);
            settings.ProviderLoginOption = new ProviderLoginOption(method, method);
            return instance;
        }
    }
}
