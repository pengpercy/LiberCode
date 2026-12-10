using System.Reflection;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeThreadDetailsRefreshOwnership()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var version = typeof(MainWindowViewModel).GetField("_detailsRefreshVersion", hidden)!;
        var publish = typeof(MainWindowViewModel).GetMethod("TryPublishThreadDetailsGitAvailability", hidden)!;
        int CurrentVersion() => (int)version.GetValue(workspace)!;
        bool Publish(int owner, bool available) => (bool)publish.Invoke(workspace, [owner, available])!;

        var earlier = CurrentVersion();
        Require(Publish(earlier, true) && workspace.IsDetailsGitAvailable,
            "the current owner can publish a synthetic successful Git availability result");

        // Refresh exits immediately for this static view: no Git, filesystem or network load.
        workspace.RefreshThreadDetails();
        var current = CurrentVersion();
        Require(current != earlier && !workspace.IsDetailsGitAvailable,
            "an unavailable view invalidates the old owner before returning");
        Require(!Publish(earlier, true) && !workspace.IsDetailsGitAvailable,
            "a delayed successful result from the earlier view cannot re-enable Git details");
        Require(Publish(current, false) && !workspace.IsDetailsGitAvailable,
            "an unavailable result for the current owner still applies");
    }
}
