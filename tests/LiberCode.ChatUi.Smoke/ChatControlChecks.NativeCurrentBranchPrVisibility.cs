using System.Reflection;
using Avalonia.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCurrentBranchPrVisibility()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-branch-pr-visibility";
        const string branch = "feature/current";
        const string linkedUrl = "https://github.com/example/repo/pull/7";
        using var fixture = new TempInspectorFindDirectory();
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "branches.db"));
        store.WriteSetting("project.location:" + project, fixture.Root.FullName);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        var thread = store.CreateThread(project, "Fixture", "Feature branch", Selection);
        Require(store.SetLocalPullRequestLink(project, thread.ThreadId, linkedUrl, true),
            "independent explicit association is seeded locally without opening or fetching anything");
        var vm = new MainWindowViewModel(store, staticPreview: true) { ActiveThread = thread };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var details = new ThreadDetails { DataContext = vm };
        var window = new Window { Width = 440, Height = 860, Content = details };
        try
        {
            window.Show();
            window.Activate();
            Pump(120);
            vm.IsDetailsGitAvailable = true;
            vm.DetailsBranchName = branch;
            var open = Request("OPEN", branch);
            vm.CurrentDetailsBranchPullRequest = open;
            var card = details.FindControl<Button>("ThreadDetailsCurrentBranchPullRequest")!;
            WaitFor(() => card.IsEffectivelyVisible && card.Bounds.Height > 0 &&
                ReferenceEquals(card.DataContext, open) && ReferenceEquals(card.CommandParameter, open),
                "actual mounted branch details exposes the matching open current PR without navigation");
            var merged = Request("MERGED", branch);
            vm.CurrentDetailsBranchPullRequest = merged;
            Pump(110);
            Require(ReferenceEquals(vm.CurrentDetailsBranchPullRequest, merged) &&
                store.FindLocalPullRequestThreadIds(linkedUrl, project).SetEquals([thread.ThreadId]),
                "raw merged status remains available for its own logic while a separate durable PR link is unchanged");
            Console.WriteLine("Native current branch PR preflight: mounted open card, exact raw merged transition and unchanged linked PR.");
            Require(!card.IsEffectivelyVisible && card.DataContext is null,
                "W1191 red: native unlinked branch indicator must hide its own merged request");

            var foreign = Request("OPEN", "feature/other");
            vm.CurrentDetailsBranchPullRequest = foreign;
            WaitFor(() => !card.IsEffectivelyVisible && ReferenceEquals(vm.CurrentDetailsBranchPullRequest, foreign),
                "a different branch open PR never appears");
            vm.DetailsBranchName = "feature/other";
            WaitFor(() => card.IsEffectivelyVisible && ReferenceEquals(card.DataContext, foreign),
                "changing only branch ownership re-evaluates whether the same raw state may be shown");
            vm.DetailsBranchName = branch;
            vm.CurrentDetailsBranchPullRequest = open;
            WaitFor(() => card.IsEffectivelyVisible && ReferenceEquals(card.CommandParameter, open),
                "the same matching open branch row returns as an actual navigation affordance");
            Require(store.FindLocalPullRequestThreadIds(linkedUrl, project).SetEquals([thread.ThreadId]) &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0 && store.ReadComposerQueue().Count == 0,
                "visibility does not edit the explicit link or admit any provider work");
            Console.WriteLine("Native current branch PR accepted: Open only, exact branch, raw state and explicit association unchanged.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }

        static PullRequestItemViewModel Request(string state, string head) => new(new PullRequestDetail(
            13, "Unlinked fixture PR", state, "", "example/repo", head, "main", "", 0, 0, 0, "", null));
    }
}
