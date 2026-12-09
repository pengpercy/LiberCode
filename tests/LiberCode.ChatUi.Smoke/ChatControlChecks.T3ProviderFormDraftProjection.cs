using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3ProviderFormDraftProjection()
    {
        var unused = Path.Combine(Path.GetTempPath(), "unused-provider-form-" + Guid.NewGuid().ToString("N"));
        var settings = new SettingsViewModel([], [], new ProviderSetup(unused), new ProviderSecrets(unused), []);
        const string endpoint = "https://fixture.invalid/open";
        var source = new ProviderInstanceInfo("draft-only", ProviderDriverKind.OpenCode, "Draft fixture",
            "", false, false, [], new(LaunchArguments: "--fixture", ServerUrl: endpoint, CustomModels: "model-fixture"));

        // Set the inert projection context directly. Opening the provider form
        // through its usual command would read secrets and trigger detection.
        settings.SelectedProvider = new SettingsProvider(source);
        settings.ProviderArguments = " --fixture ";
        settings.ProviderCustomModels = " model-fixture ";
        settings.ProviderServer = " " + endpoint + " ";

        var readDraft = typeof(SettingsViewModel).GetMethod("ReadProviderDraft", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Require(settings.ShowProviderServer && !settings.ShowProviderLocalPaths && settings.ShowProviderSecret &&
                Draft().ServerUrl == endpoint,
            "a typed OpenCode endpoint changes conditional form visibility and is trimmed in the in-memory draft");

        settings.ProviderServer = "  ";
        var draft = Draft();
        Require(settings.ShowProviderServer && settings.ShowProviderLocalPaths && !settings.ShowProviderSecret &&
                draft.ServerUrl == "" && draft.LaunchArguments == "--fixture" && draft.CustomModels == "model-fixture" &&
                source.Configuration!.ServerUrl == endpoint && !settings.IsDetectingProvider,
            "clearing one endpoint yields its typed empty value without disturbing unrelated fields or the original instance");

        ProviderConfiguration Draft() =>
            ((ProviderInstanceInfo)readDraft.Invoke(settings, [source])!).Configuration!;
    }
}
