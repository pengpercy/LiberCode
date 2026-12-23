using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteLinkedPrStatus()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "palette-pr-fixture";
        const string url = "https://github.com/example/repo/pull/7";
        const string merged = "PR #7 - Merged: Linked change";
        const string pending = "PR #7, status pending";
        const string draft = "PR #7 - Draft: Linked change";
        var root = Directory.CreateTempSubdirectory("lc-palette-linked-status-");
        var localization = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText", true)!;
        var languageProperty = localization.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var changeLanguage = localization.GetMethod("SetLanguage", BindingFlags.Public | BindingFlags.Static)!;
        var priorLanguage = languageProperty.GetValue(null);
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            store.WriteSetting("project.location:" + project, root.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(project, "Fixture", "Linked fixture conversation", Selection);
            var neighbor = store.CreateThread(project, "Fixture", "Unlinked conversation", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetField("_activeRightPanelTab", hidden)!.SetValue(vm, "PR");
            typeof(MainWindowViewModel).GetField("_isRightPanelOpen", hidden)!.SetValue(vm, true);

            // Synthetic provider JSON enters the actual current local PR list only; no provider is launched.
            var parse = typeof(GitHubSourceControlService).GetMethod("ParsePullRequestDetailsJson",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            var bind = typeof(MainWindowViewModel).GetMethod("BindPalettePullRequestSnapshot", hidden);
            var mergedRow = Snapshot("MERGED", isDraft: false);
            vm.InspectorRecentPullRequests.Add(mergedRow);
            var paletteType = typeof(MainWindow).Assembly.GetType("LiberCode.Views.WorkspaceCommandPalette", true)!;
            var palette = (Window)paletteType.GetConstructors(hidden).Single(ctor => ctor.GetParameters().Length == 3)
                .Invoke([vm, null, null]);
            changeLanguage.Invoke(null, ["English"]);
            palette.Show();
            palette.Activate();
            try
            {
                var input = palette.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
                var results = palette.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "PaletteResults");
                input.Text = "#7";
                WaitFor(() => input.IsFocused, "the actual palette owns keyboard focus before the association");
                Pump(120);
                Require(store.FindLocalPullRequestThreadIds("#7", project).Count == 0 &&
                    results.Items.Cast<object>().All(item => ItemThreadId(item) != thread.ThreadId) &&
                    LinkedContainer() is null,
                    "the exact merged inventory alone does not make an unlinked conversation match #7");
                Require(store.SetLocalPullRequestLink(project, thread.ThreadId, url, true) &&
                    store.FindLocalPullRequestThreadIds(url, project).SetEquals([thread.ThreadId]) &&
                    store.FindLocalPullRequestThreadIds("#7", project).SetEquals([thread.ThreadId]),
                    "only the durable canonical local link makes this thread the exact #7 lookup");
                input.Text = "#799";
                Pump(70);
                input.Text = "#7";
                WaitFor(() => LinkedContainer() is not null && input.IsFocused &&
                    ItemThreadId(results.SelectedItem) == thread.ThreadId,
                    "the actual palette realized and selected the exact linked row without losing search focus");
                Require(vm.InspectorRecentPullRequests.Count == 1 && mergedRow.Model is
                    { Number: 7, State: "MERGED", Title: "Linked change", Url: url, HeadRefName: "deleted-branch" } &&
                    results.Items.Cast<object>().Count(item => ItemThreadId(item) == thread.ThreadId) == 1 &&
                    results.Items.Cast<object>().All(item => ItemLabel(item) != neighbor.Title) &&
                    IsDurableLinkResult(LinkedContainer()?.DataContext),
                    "real offline PR inventory has exact merged snapshot and none of its neighbors are the linked result");
                Console.WriteLine("W1100 native preflight: #7 matches the exact durable local thread and its current merged PR snapshot.");
                Require(StatusInLinkedRow(merged),
                    "W1100 red: the actual linked palette row needs the current merged PR accessible label.");
                var originalSelected = results.SelectedItem;
                var originalRow = LinkedContainer();
                var originalCaret = input.CaretIndex;
                Require(!StatusInLinkedRow(pending) && !StatusInLinkedRow(draft) && OwnsSearchSelection(),
                    "merged is the only status on the keyboard-selected row");
                vm.InspectorRecentPullRequests.Clear();
                WaitFor(() => StatusInLinkedRow(pending) && !StatusInLinkedRow(merged) && OwnsSearchSelection(),
                    "the same open palette shows pending and removes the prior merged label on snapshot withdrawal");
                vm.InspectorRecentPullRequests.Add(Snapshot("MERGED", isDraft: false, "other/repo"));
                Pump(70);
                Require(StatusInLinkedRow(pending) && !StatusInLinkedRow(merged) && OwnsSearchSelection(),
                    "another repository's same PR number cannot supply this durable link's status");
                vm.InspectorRecentPullRequests.Clear();
                vm.InspectorRecentPullRequests.Add(Snapshot("OPEN", isDraft: true));
                WaitFor(() => StatusInLinkedRow(draft) && !StatusInLinkedRow(pending) && !StatusInLinkedRow(merged) &&
                    OwnsSearchSelection(),
                    "actual palette accessible status changes from pending to draft without reopening or executing the row");
                Require(input.Text == "#7" && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                    store.FindLocalPullRequestThreadIds(url, project).SetEquals([thread.ThreadId]) &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "passive status display never rewrites association, navigates or starts a turn");
                input.Text = thread.Title;
                WaitFor(() => StatusInLinkedRow(draft),
                    "ordinary conversation-title search also has the exact linked PR badge");
                vm.ActiveRightPanelTab = "Files";
                WaitFor(() => StatusInLinkedRow(pending) && !StatusInLinkedRow(draft),
                    "a different inspector request invalidates the mounted draft label without a new palette query");
                Console.WriteLine("W1100 native linked PR palette status: merged, pending, draft; wrong repository excluded.");

                bool OwnsSearchSelection() => input.IsFocused && input.Text == "#7" &&
                    ItemThreadId(results.SelectedItem) == thread.ThreadId && LinkedContainer() is { IsSelected: true } row &&
                    ReferenceEquals(results.SelectedItem, originalSelected) && ReferenceEquals(row, originalRow) &&
                    input.CaretIndex == originalCaret;

                ListBoxItem? LinkedContainer() => results.GetVisualDescendants().OfType<ListBoxItem>()
                    .SingleOrDefault(row => row.IsEffectivelyVisible && ItemThreadId(row.DataContext) == thread.ThreadId &&
                        ItemLabel(row.DataContext) == thread.Title);

                bool StatusInLinkedRow(string exact) => LinkedContainer() is { } row &&
                    (AutomationProperties.GetName(row) == exact || row.GetVisualDescendants().OfType<Control>()
                        .Any(control => control.IsEffectivelyVisible && AutomationProperties.GetName(control) == exact));
            }
            finally
            {
                palette.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            PullRequestItemViewModel Snapshot(string state, bool isDraft, string repository = "example/repo")
            {
                var json = $$"""
                    [{"number":7,"title":"Linked change","state":"{{state}}","isDraft":{{(isDraft ? "true" : "false")}},"url":"https://github.com/{{repository}}/pull/7","headRefName":"deleted-branch","baseRefName":"main"}]
                    """;
                var model = ((IReadOnlyList<PullRequestDetail>)parse.Invoke(null, [json, repository])!).Single();
                var row = new PullRequestItemViewModel(model);
                bind?.Invoke(vm, [row, "github.com/" + repository, root.FullName]);
                return row;
            }

            static string? ItemLabel(object? item) => item?.GetType().GetProperty("Label")?.GetValue(item) as string;

            static string? ItemThreadId(object? item) =>
                item?.GetType().GetProperty("ThreadId", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(item) as string;

            static bool IsDurableLinkResult(object? item) =>
                item?.GetType().GetProperty("MatchesLinkedPullRequest", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(item) is true;
        }
        finally
        {
            changeLanguage.Invoke(null, [priorLanguage]);
            root.Delete(recursive: true);
        }
    }
}
