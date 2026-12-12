using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePalettePullRequest()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string url = "https://github.com/pingdotgg/t3code/pull/10839";
        const string raw = """
            [{"number":10839,"title":"Fixture PR","state":"OPEN","url":"https://github.com/pingdotgg/t3code/pull/10839"}]
            """;
        var temp = Directory.CreateTempSubdirectory("libercode-palette-pr-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.db"));
            store.WriteSetting("project.location:review-fixture", temp.FullName);
            var thread = store.CreateThread("review-fixture", "Fixture", "Implementation", Selection);
            var other = store.CreateThread("review-fixture", "Fixture", "Other work", Selection);
            store.WriteComposerDraft(thread.ThreadId, "Preserve this draft.");
            store.WriteComposerDraft(other.ThreadId, url);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new Window { Width = 710, Height = 760 };
            try
            {
                // Synthetic authenticated snapshot at the real presenter boundary; no gh or network.
                typeof(MainWindowViewModel).GetField("_activeRightPanelTab", hidden)!.SetValue(vm, "PR");
                vm.IsRightPanelOpen = true;
                var parse = typeof(GitHubSourceControlService).GetMethod("ParsePullRequestDetailsJson",
                    BindingFlags.Static | BindingFlags.NonPublic)!;
                var parsed = ((IReadOnlyList<PullRequestDetail>)parse.Invoke(null, [raw, "pingdotgg/t3code"])!).Single();
                var row = new PullRequestItemViewModel(parsed);
                typeof(MainWindowViewModel).GetMethod("BindInspectorReviewDraftSource", hidden)!
                    .Invoke(vm, [row, "github.com/pingdotgg/t3code", temp.FullName]);
                vm.InspectorRecentPullRequests.Add(row);
                vm.SelectedPullRequest = row;
                var panel = new RightPanelTabs { DataContext = vm };
                window.Content = panel;
                window.Show();
                Pump(220);
                Require(vm.ActiveThread?.ThreadId == thread.ThreadId && vm.IsPullRequestDetailVisible &&
                    panel.GetVisualDescendants().OfType<TextBlock>().Any(control => control.IsEffectivelyVisible && control.Text == parsed.Title) &&
                    parsed.Url == url && !row.OffersBodyReviewDraft && vm.Threads.Any(item => item.ThreadId == other.ThreadId),
                    "actual native panel shows the open PR without a review and both local threads are loaded");
                var link = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(control => control.Name == "TogglePrThreadLink");
                Require(link is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "a verified local PR offers manual conversation linking without any review body");
                Click(window, link!);
                CheckPalette(linked: true);
                Click(window, link!);
                CheckPalette(linked: false);
                Require(store.ReadComposerDraft(thread.ThreadId) == "Preserve this draft." &&
                    store.ReadComposerDraft(other.ThreadId) == url && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "the local link does not send, import or change any conversation draft");

                void CheckPalette(bool linked)
                {
                    var type = typeof(MainWindow).Assembly.GetType("LiberCode.Views.WorkspaceCommandPalette", true)!;
                    var palette = (Window)type.GetConstructors(hidden).Single(ctor => ctor.GetParameters().Length == 2)
                        .Invoke([vm, null]);
                    palette.Show();
                    try
                    {
                        Pump(90);
                        var input = palette.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "PaletteSearchBox");
                        var results = palette.GetVisualDescendants().OfType<ListBox>().Single(x => x.Name == "PaletteResults");
                        foreach (var query in new[] { "#10839", url, "#1083", ">#10839", "https://github.com/other/t3code/pull/10839" })
                        {
                            input.Text = query;
                            Pump(60);
                            var hits = results.Items.Cast<object>()
                                .Select(item => item.GetType().GetProperty("Label")!.GetValue(item) as string)
                                .Where(label => label == thread.Title || label == other.Title).ToArray();
                            var expected = linked && (query == "#10839" || query == url);
                            Require(expected ? hits.Length == 1 && hits[0] == thread.Title : hits.Length == 0,
                                $"only an explicitly linked thread matches {query}, linked={linked}");
                        }
                    }
                    finally { palette.Close(); Pump(60); }
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { temp.Delete(recursive: true); }
    }
}
