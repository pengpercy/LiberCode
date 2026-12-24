using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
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
    // Product-quality native UI bug, based on frozen T3 pullRequestPresentation.tsx:116-125
    // and pullRequestIcons.tsx PULL_REQUEST_STATE_PRESENTATION. No frozen-test ledger credit.
    internal static void NativePrLiveDraftBadge()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-pr-live-draft-badge";
        const string prefix = "https://github.com/acme/web/pull/";
        var raw = JsonSerializer.Serialize(new object[]
        {
            new { number = 7, title = "Observed draft fixture", state = "OPEN", url = prefix + "7", isDraft = true },
            new { number = 8, title = "Observed ready fixture", state = "OPEN", url = prefix + "8", isDraft = false },
            new { number = 9, title = "Unknown draft fixture", state = "OPEN", url = prefix + "9" },
            new { number = 10, title = "Merged precedence fixture", state = "MERGED", url = prefix + "10", isDraft = true },
            new { number = 11, title = "Closed precedence fixture", state = "CLOSED", url = prefix + "11", isDraft = true }
        });
        var fixtures = new (int Number, string State, bool? Draft)[] { (7,"OPEN",true), (8,"OPEN",false),
            (9,"OPEN",(bool?)null), (10,"MERGED",(bool?)null), (11,"CLOSED",(bool?)null) };
        var root = Directory.CreateTempSubdirectory("native-pr-live-draft-badge-");
        var ui = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var language = ui.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var setLanguage = ui.GetMethod("SetLanguage")!;
        var priorLanguage = (string)language.GetValue(null)!;
        try
        {
            setLanguage.Invoke(null, ["English"]);
            Require(Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
                new[] { "GH_TOKEN", "GITHUB_TOKEN", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" }.All(key => Environment.GetEnvironmentVariable(key) is null),
                "synthetic draft fixture has no credentials, updates or outbound Git");
            var database = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var checkout = root.CreateSubdirectory("web").FullName;
            store.WriteSetting("project.location:" + project, checkout);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var owner = store.CreateThread(project, "Fixture", "Owned PR states", Selection);
            store.WriteComposerDraft(owner.ThreadId, "Retain original local draft.");
            var vm = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(vm.Providers.Count == 0, "no configured provider to execute");
            setLanguage.Invoke(null, ["English"]);
            var reads = 0;
            var machine = new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
            {
                Require(directory == checkout, "only exact private fixture checkout is observable");
                if (exe == "git" && args.SequenceEqual(["remote", "-v"]))
                    return Task.FromResult((0, "origin https://github.com/acme/web.git (fetch)", ""));
                if (exe == "git") return Task.FromResult((1, "", ""));
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                    args.TakeLast(2).SequenceEqual(["--repo", "github.com/acme/web"]) &&
                    args.Any(a => a.Split(',').Contains("isDraft", StringComparer.Ordinal)),
                    "only the existing inert list read with already requested draft metadata is admitted");
                Interlocked.Increment(ref reads);
                return Task.FromResult((0, raw, ""));
            });
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, new GitHubSourceControlService(machine));
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 950, Height = 850, Content = panel };
            var launches = 0;
            ChatBrowserLink.SetLauncher(window, _ => Interlocked.Increment(ref launches));
            try
            {
                window.Show(); window.Activate();
                vm.SelectInspectorTabCommand.Execute("PR");
                WaitFor(() => Volatile.Read(ref reads) > 0 && vm.IsRightPanelOpen && vm.IsPullRequestTab &&
                    vm.InspectorRecentPullRequests.Count == fixtures.Length && fixtures.All(f =>
                        vm.InspectorRecentPullRequests.Any(r => r.Number == f.Number && r.Url == prefix + f.Number &&
                            r.Model.State == f.State && r.Model.ObservedDraft == f.Draft && r.Model.Author == "")),
                    "existing selected canonical list has exactly observed live draft true/false/unknown and closed/merged precedence");
                var rows = fixtures.Select(f => vm.InspectorRecentPullRequests.Single(r => r.Number == f.Number)).ToArray();
                var readCount = Volatile.Read(ref reads);
                // The real row number label uses the existing theme's muted
                // SecondaryTextBrush. Observe its rendered ink, not a contextless
                // lookup of a theme dictionary or a guessed fallback color.
                Color? neutral = null;
                var listInk = new Color[rows.Length];
                var headerInk = new Color[rows.Length];
                var listGlyph = new string?[rows.Length];
                var headerGlyph = new string?[rows.Length];
                var labels = new string[rows.Length];
                for (var i = 0; i < rows.Length; i++)
                {
                    Back();
                    var row = rows[i];
                    Button? item = null;
                    WaitFor(() => (item = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                        b.IsAttachedToVisualTree() && b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.SelectPullRequestCommand) && ReferenceEquals(b.CommandParameter, row))) is not null,
                        "actual mounted list supplies exact observed PR row");
                    item!.BringIntoView(); Pump(80);
                    var mutedLabel = item.GetVisualDescendants().OfType<TextBlock>().Single(t =>
                        t.IsAttachedToVisualTree() && t.IsEffectivelyVisible && t.Bounds.Width > 0 && t.Bounds.Height > 0 &&
                        ReferenceEquals(t.DataContext, row) && t.Text == row.NumberLabel && t.Classes.Contains("muted"));
                    Require(mutedLabel.Foreground is ISolidColorBrush measured &&
                        measured.Color != Color.Parse("#16A34A") && measured.Color != Color.Parse("#7C3AED") &&
                        measured.Color != Color.Parse("#DC2626"), "actual mounted row number has the current native neutral secondary ink");
                    var mutedInk = ((ISolidColorBrush)mutedLabel.Foreground!).Color;
                    neutral ??= mutedInk;
                    Require(neutral == mutedInk, "the known native muted label uses the same measured neutral ink in every exact row");
                    var glyph = item.GetVisualDescendants().OfType<SymbolIcon>().Single(g =>
                        g.IsAttachedToVisualTree() && g.IsEffectivelyVisible && g.Bounds.Width > 0 &&
                        (g.IconKey == "GitPullRequestIcon" || g.IconKey == "CircleDashedIcon"));
                    Require(glyph.Stroke is ISolidColorBrush, "actual list status glyph has measured theme ink");
                    listInk[i] = ((ISolidColorBrush)glyph.Stroke!).Color;
                    listGlyph[i] = glyph.IconKey;
                    Press(item);
                    WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, row) && vm.IsPrSummarySubTab, "physical row click selects exact owned PR");
                    TextBlock? state = null;
                    WaitFor(() => (state = panel.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(t =>
                        t.IsAttachedToVisualTree() && t.IsEffectivelyVisible && ReferenceEquals(t.DataContext, row) &&
                        t.Text == row.StateLabel && t.GetVisualParent() is StackPanel sp &&
                        sp.Children.OfType<SymbolIcon>().Any(g => g.IconKey == "GitPullRequestIcon" || g.IconKey == "CircleDashedIcon"))) is
                        { Bounds: { Width: > 0, Height: > 0 } },
                        "selected native header has exact measured live state label and glyph");
                    var headerIcon = ((StackPanel)state!.GetVisualParent()!).Children.OfType<SymbolIcon>().Single();
                    Require(state.Foreground is ISolidColorBrush textBrush && headerIcon.Stroke is ISolidColorBrush iconBrush &&
                        textBrush.Color == iconBrush.Color && headerIcon.Bounds.Width > 0,
                        "actual selected state header label and glyph use the same measured ink");
                    headerInk[i] = ((ISolidColorBrush)state.Foreground!).Color;
                    labels[i] = state.Text!;
                    headerGlyph[i] = headerIcon.IconKey;
                    Require(Immutable(), "inspection cannot mutate source, draft, links or start an extra read");
                }
                var green = Color.Parse("#16A34A");
                Require(listInk[1] == green && headerInk[1] == green && listGlyph[1] == "GitPullRequestIcon" &&
                    headerGlyph[1] == "GitPullRequestIcon" && labels[1] is "开启中" or "Open",
                    "known non-draft open state retains original green Open presentation");
                Require(listInk[2] == green && headerInk[2] == green && listGlyph[2] == "GitPullRequestIcon" &&
                    headerGlyph[2] == "GitPullRequestIcon" && labels[2] == labels[1],
                    "missing draft observation retains previous ordinary open presentation, not inferred Draft");
                Require(listInk[3] == Color.Parse("#7C3AED") && headerInk[3] == Color.Parse("#7C3AED") &&
                    labels[3] is "已合并" or "Merged" && listInk[4] == Color.Parse("#DC2626") && headerInk[4] == Color.Parse("#DC2626") &&
                    labels[4] is "已关闭" or "Closed", "merged/closed state takes precedence over contradictory draft payload");
                Console.WriteLine("native PR live draft badge preflight: five exact physically selected current PRs retain observed draft true/false/null, merged/closed precedence and measured list/header state, no extra read or action");
                Console.WriteLine("native PR live draft badge observed: " + string.Join(" | ", labels));
                if (labels[0] == labels[1] && listInk[0] == green && headerInk[0] == green &&
                    listGlyph[0] == "GitPullRequestIcon" && headerGlyph[0] == "GitPullRequestIcon")
                    throw new InvalidOperationException("native PR live draft badge red: explicitly observed live draft is shown as ordinary green Open");
                Require(labels[0] == "Draft" && listInk[0] == neutral && headerInk[0] == neutral &&
                    listGlyph[0] == "CircleDashedIcon" && headerGlyph[0] == "CircleDashedIcon" && Immutable(),
                    "observed live draft alone has distinct neutral theme state in actual list and selected header");
                Console.WriteLine("native PR live draft badge accepted: observed Draft in native list/header with neutral theme glyph, false/unknown open unchanged and merged/closed precedence, no extra read or action");

                bool Immutable() => vm.ActiveThread?.ThreadId == owner.ThreadId && Volatile.Read(ref reads) == readCount &&
                    Volatile.Read(ref launches) == 0 && observer.ReadComposerDraft(owner.ThreadId) == "Retain original local draft." &&
                    observer.GetThread(owner.ThreadId)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0 &&
                    fixtures.All(f => observer.FindLocalPullRequestThreadIds(prefix + f.Number, project).Count == 0) &&
                    !Directory.EnumerateFileSystemEntries(checkout).Any();
                void Back()
                {
                    if (vm.SelectedPullRequest is null) return;
                    Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.BackToPullRequestListCommand)));
                    WaitFor(() => vm.SelectedPullRequest is null && vm.IsPullRequestListVisible, "physical Back restores actual known PR list");
                }
                void Press(Control target)
                {
                    target.BringIntoView();
                    Point point = default;
                    WaitFor(() => target.IsEffectivelyVisible && target.IsEffectivelyEnabled && target.IsArrangeValid &&
                        target.Bounds.Width > 0 && target.Bounds.Height > 0 &&
                        window.InputHitTest(point = Center(target, window)) is Visual hit &&
                        (hit == target || target.IsVisualAncestorOf(hit)), "actual native pointer targets exact control");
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
        finally { setLanguage.Invoke(null, [priorLanguage]); root.Delete(recursive: true); }
    }
}
