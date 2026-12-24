using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen mobile pullRequestStatus.test.ts:81 (755a21a3b420e3c7).
    // Existing observed native checks only, no remote action, merge/review decision or provider.
    internal static void NativePrCheckFailurePriority()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-pr-check-failure-priority";
        const string prefix = "https://github.com/acme/web/pull/";
        var mixed = new[]
        {
            new { name = "Passed CI", status = "COMPLETED", conclusion = "SUCCESS" },
            new { name = "Running CI", status = "IN_PROGRESS", conclusion = "" },
            new { name = "Failed CI", status = "COMPLETED", conclusion = "FAILURE" }
        };
        var cancelled = new[]
        {
            new { name = "Passed status", status = "SUCCESS", conclusion = "" },
            new { name = "Cancelled CI", status = "COMPLETED", conclusion = "CANCELLED" }
        };
        var pending = new[]
        {
            new { name = "Unknown CI", status = "UNKNOWN", conclusion = "" },
            new { name = "Queued CI", status = "QUEUED", conclusion = "" }
        };
        var data = new[]
        {
            new { number = 7, title = "Mixed local checks", state = "OPEN", url = prefix + "7", body = "Mixed check snapshot.", statusCheckRollup = mixed },
            new { number = 8, title = "Cancelled local checks", state = "OPEN", url = prefix + "8", body = "Cancelled check snapshot.", statusCheckRollup = cancelled },
            new { number = 9, title = "Unknown and queued checks", state = "OPEN", url = prefix + "9", body = "Unconfirmed check snapshot.", statusCheckRollup = pending }
        };
        var expected = new[] { "1 check failing · 1 of 3", "1 check failing · 1 of 2" };
        var raw = JsonSerializer.Serialize(data);
        var root = Directory.CreateTempSubdirectory("native-pr-check-priority-");
        var ui = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var language = ui.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var setLanguage = ui.GetMethod("SetLanguage")!;
        var previousLanguage = (string)language.GetValue(null)!;
        try
        {
            setLanguage.Invoke(null, ["English"]);
            Require(Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
                new[] { "GH_TOKEN", "GITHUB_TOKEN", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" }.All(key => Environment.GetEnvironmentVariable(key) is null),
                "offline synthetic fixture has no credentials, update work or outbound Git");
            var db = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var checkout = root.CreateSubdirectory("web").FullName;
            store.WriteSetting("project.location:" + project, checkout);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var owner = store.CreateThread(project, "Fixture", "Owned checks fixture", Selection);
            store.WriteComposerDraft(owner.ThreadId, "Keep local draft.");
            var vm = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(vm.Providers.Count == 0, "no configured provider can execute");
            setLanguage.Invoke(null, ["English"]);
            var reads = 0;
            var machine = new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
            {
                Require(directory == checkout, "only the exact private fixture checkout is observable");
                if (exe == "git" && args.SequenceEqual(["remote", "-v"]))
                    return Task.FromResult((0, "origin https://github.com/acme/web.git (fetch)", ""));
                if (exe == "git") return Task.FromResult((1, "", ""));
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                    args.TakeLast(2).SequenceEqual(["--repo", "github.com/acme/web"]),
                    "only the existing inert exact repository list observation is admitted");
                Interlocked.Increment(ref reads);
                return Task.FromResult((0, raw, ""));
            });
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, new GitHubSourceControlService(machine));
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 950, Height = 800, Content = panel };
            var launches = 0;
            ChatBrowserLink.SetLauncher(window, _ => Interlocked.Increment(ref launches));
            try
            {
                window.Show(); window.Activate();
                vm.SelectInspectorTabCommand.Execute("PR");
                WaitFor(() => Volatile.Read(ref reads) > 0 && vm.IsRightPanelOpen && vm.IsPullRequestTab &&
                    vm.InspectorRecentPullRequests.Count == 3 && data.All(d => vm.InspectorRecentPullRequests.Any(r =>
                        r.Number == d.number && r.Url == d.url && r.Model.Author == "" && r.Checks.Select(c => (c.Name,c.Status,c.Conclusion))
                            .SequenceEqual(d.statusCheckRollup.Select(c => (c.name,c.status,c.conclusion))))),
                    "exact canonical loaded PR snapshots retain verified local check status/conclusion and no avatar author");
                var rows = data.Select(d => vm.InspectorRecentPullRequests.Single(r => r.Number == d.number)).ToArray();
                var readCount = Volatile.Read(ref reads);
                var observed = new string[3];
                var danger = new bool[3];
                var dangerColor = Color.Parse(Application.Current!.RequestedThemeVariant == ThemeVariant.Dark ? "#FF9792" : "#B32226");
                for (var index = 0; index < rows.Length; index++)
                {
                    Select(rows[index]);
                    var row = rows[index];
                    var title = Header(row);
                    var summary = title.Text!;
                    observed[index] = summary;
                    danger[index] = title.Foreground is ISolidColorBrush brush && brush.Color == dangerColor;
                    // The exact actual checks are still visible through the real selected Summary disclosure.
                    if (!vm.IsPrChecksExpanded)
                        Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                            ReferenceEquals(b.Command, vm.TogglePrChecksExpandedCommand)));
                    WaitFor(() => row.Checks.All(check => panel.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                        block.IsAttachedToVisualTree() && block.IsEffectivelyVisible &&
                        ReferenceEquals(block.DataContext, check) && block.Text == check.Name && block.Bounds.Width > 0)),
                        "actual selected Summary mounts each exact existing check name");
                    Require(Immutable(), "displaying checks performs no mutation, extra observation or launch");
                }
                Console.WriteLine("native PR check priority preflight: three exact physically selected owned PRs with complete mounted check names, mixed success/pending/failure and success/cancelled, no extra read or action");
                Console.WriteLine("native PR check priority observed: " + string.Join(" | ", observed));
                if (observed[0] == "3 项检查" && observed[1] == "2 项检查" && !danger[0] && !danger[1])
                    throw new InvalidOperationException("native PR check priority red: mixed and cancelled check summaries lack failure priority and passed count");
                Require(observed[0] == expected[0] && observed[1] == expected[1] && danger[0] && danger[1],
                    "failed or cancelled checks take priority over pending with exact passed counts and theme danger ink");
                Require(!danger[2] && !observed[2].Contains("failing", StringComparison.Ordinal) &&
                    !observed[2].Contains("passed", StringComparison.OrdinalIgnoreCase),
                    "unknown/queued checks do not inherit failure or claim success");
                Select(rows[0]);
                Require(Header(rows[0]).Text == expected[0] &&
                    Header(rows[0]).Foreground is ISolidColorBrush returned && returned.Color == dangerColor && Immutable(),
                    "returning to exact earlier PR restores only its own failure summary, unchanged source and draft");
                Console.WriteLine("native PR check priority accepted: actual mixed and cancelled failure header, exact passed counts and theme danger ink, unknown/queued non-success, peer navigation no extra read or action");

                TextBlock Header(PullRequestItemViewModel row)
                {
                    TextBlock? title = null;
                    WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, row) && vm.IsPrSummarySubTab &&
                        (title = panel.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(b =>
                            b.IsAttachedToVisualTree() && b.IsEffectivelyVisible && b.Text == row.ChecksStatusSummary &&
                            b.GetVisualParent() is StackPanel p && p.Children.OfType<SymbolIcon>().Any())) is { Bounds: { Width: > 0, Height: > 0 } },
                        "exact selected mounted check header owns the native summary text and status glyph");
                    return title!;
                }
                bool Immutable() => vm.ActiveThread?.ThreadId == owner.ThreadId && Volatile.Read(ref reads) == readCount &&
                    Volatile.Read(ref launches) == 0 && observer.ReadComposerDraft(owner.ThreadId) == "Keep local draft." &&
                    observer.GetThread(owner.ThreadId)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0 &&
                    data.All(d => observer.FindLocalPullRequestThreadIds(d.url, project).Count == 0) &&
                    !Directory.EnumerateFileSystemEntries(checkout).Any();
                void Select(PullRequestItemViewModel value)
                {
                    if (ReferenceEquals(vm.SelectedPullRequest, value)) return;
                    if (vm.SelectedPullRequest is not null)
                    {
                        Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                            ReferenceEquals(b.Command, vm.BackToPullRequestListCommand)));
                        WaitFor(() => vm.SelectedPullRequest is null && vm.IsPullRequestListVisible, "physical Back restores the local list");
                    }
                    Button? button = null;
                    WaitFor(() => (button = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.SelectPullRequestCommand) && ReferenceEquals(b.CommandParameter, value))) is not null,
                        "actual list contains exact PR row to select");
                    Press(button!);
                    WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, value), "physical click selects exact PR row");
                }
                void Press(Control target)
                {
                    target.BringIntoView();
                    Point point = default;
                    WaitFor(() => target.IsEffectivelyVisible && target.IsEffectivelyEnabled && target.IsArrangeValid &&
                        target.Bounds.Width > 0 && target.Bounds.Height > 0 &&
                        window.InputHitTest(point = Center(target, window)) is Visual hit &&
                        (hit == target || target.IsVisualAncestorOf(hit)), "physical target owns exact native control");
                    window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump(100);
                }
            }
            finally
            {
                ChatBrowserLink.SetLauncher(window, null);
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { setLanguage.Invoke(null, [previousLanguage]); root.Delete(recursive: true); }
    }
}
