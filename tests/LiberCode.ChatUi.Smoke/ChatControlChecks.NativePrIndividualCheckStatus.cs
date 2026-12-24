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
    // Product-quality native UI gap; frozen T3 pullRequestPresentation.tsx:218-281
    // resolves actual per-check status label, icon and tone. No frozen ledger credit.
    internal static void NativePrIndividualCheckStatus()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-pr-individual-check-status";
        const string prefix = "https://github.com/acme/web/pull/";
        var cases = new (string Name, string Status, string Conclusion, string Label, string Glyph, string Tone)[]
        {
            ("Completed pass", "COMPLETED", "SUCCESS", "Passed", "CheckIcon", "success"),
            ("Status-only pass", "SUCCESS", "", "Passed", "CheckIcon", "success"),
            ("Running check", "IN_PROGRESS", "", "Running", "ClockIcon", "warning"),
            ("Pending status", "PENDING", "", "Running", "ClockIcon", "warning"),
            ("Failed check", "COMPLETED", "FAILURE", "Failed", "CircleAlertIcon", "danger"),
            ("Status-only error", "ERROR", "", "Failed", "CircleAlertIcon", "danger"),
            ("Cancelled check", "COMPLETED", "CANCELLED", "Cancelled", "CloseIcon", "neutral"),
            ("Unknown check", "UNKNOWN", "", "Unknown", "CircleDashedIcon", "neutral"),
            ("Conflicting check", "IN_PROGRESS", "SUCCESS", "Unknown", "CircleDashedIcon", "neutral")
        };
        var raw = JsonSerializer.Serialize(new[]
        {
            new { number = 7, title = "Native individual check statuses", state = "OPEN", url = prefix + "7",
                body = "Local synthetic snapshot.", statusCheckRollup = cases.Select(c => new { name = c.Name, status = c.Status, conclusion = c.Conclusion }).ToArray() },
            new { number = 8, title = "Peer with no checks", state = "OPEN", url = prefix + "8",
                body = "Inert peer.", statusCheckRollup = cases.Take(0).Select(c => new { name = c.Name, status = c.Status, conclusion = c.Conclusion }).ToArray() }
        });
        var root = Directory.CreateTempSubdirectory("native-pr-individual-check-status-");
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
                "offline check fixture has no credentials, update work or outbound Git");
            var db = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var checkout = root.CreateSubdirectory("web").FullName;
            store.WriteSetting("project.location:" + project, checkout);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(project, "Fixture", "Owned individual PR checks", Selection);
            store.WriteComposerDraft(thread.ThreadId, "Keep local unsent draft.");
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(vm.Providers.Count == 0, "no configured provider can execute");
            setLanguage.Invoke(null, ["English"]);
            var reads = 0;
            var machine = new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
            {
                Require(directory == checkout, "only exact local fixture checkout may be observed");
                if (exe == "git" && args.SequenceEqual(["remote", "-v"]))
                    return Task.FromResult((0, "origin https://github.com/acme/web.git (fetch)", ""));
                if (exe == "git") return Task.FromResult((1, "", ""));
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                    args.TakeLast(2).SequenceEqual(["--repo", "github.com/acme/web"]),
                    "only existing inert exact repository list observation is admitted");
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
                    vm.InspectorRecentPullRequests.Count == 2 && vm.InspectorRecentPullRequests.Any(p =>
                        p.Number == 7 && p.Url == prefix + "7" && p.Model.Author == "" &&
                        p.Checks.Select(c => (c.Name,c.Status,c.Conclusion)).SequenceEqual(cases.Select(c => (c.Name,c.Status,c.Conclusion)))) &&
                    vm.InspectorRecentPullRequests.Any(p => p.Number == 8 && p.Url == prefix + "8" && p.Model.Author == "" && p.Checks.Count == 0),
                    "exact current canonical local PRs own all nine observed check values and empty peer");
                var owner = vm.InspectorRecentPullRequests.Single(r => r.Number == 7);
                var peer = vm.InspectorRecentPullRequests.Single(r => r.Number == 8);
                var readCount = Volatile.Read(ref reads);
                Select(owner);
                if (!vm.IsPrChecksExpanded)
                    Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.TogglePrChecksExpandedCommand)));
                WaitFor(() => owner.Checks.All(c => FindName(c) is { Bounds.Width: > 0 }),
                    "real selected Summary disclosure contains one measured check name per exact observed input");
                var dark = Application.Current!.RequestedThemeVariant == ThemeVariant.Dark;
                var tones = new Dictionary<string, Color>
                {
                    ["success"] = Color.Parse(dark ? "#83D89B" : "#1D7436"),
                    ["warning"] = Color.Parse(dark ? "#FFBD66" : "#8F5000"),
                    ["danger"] = Color.Parse(dark ? "#FF9792" : "#B32226"),
                    ["neutral"] = Color.Parse(dark ? "#B7B7BC" : "#545458")
                };
                Require(Header(owner).Text == "3 checks failing · 2 of 9" &&
                    Header(owner).Foreground is ISolidColorBrush summaryInk && summaryInk.Color == tones["danger"],
                    "already accepted aggregate check priority remains exact with cancelled and status-only values");
                var labels = new string?[cases.Length];
                var glyphs = new string?[cases.Length];
                var ink = new Color[cases.Length];
                for (var i = 0; i < cases.Length; i++)
                {
                    var check = owner.Checks[i];
                    var name = FindName(check) ?? throw new InvalidOperationException("Missing exact mounted check name.");
                    name.BringIntoView(); Pump(80);
                    Require(name.IsEffectivelyVisible && name.IsAttachedToVisualTree() && name.Bounds.Width > 0 &&
                        name.TranslatePoint(new Point(name.Bounds.Width / 2, name.Bounds.Height / 2), window) is { } point &&
                        point.X >= 0 && point.X <= window.Bounds.Width && point.Y >= 0 && point.Y <= window.Bounds.Height,
                        "actual exact check name is visible inside the mounted native scroll viewport");
                    var row = name.GetVisualParent() as Grid ?? throw new InvalidOperationException("Missing actual native row grid.");
                    var icon = row.Children.OfType<SymbolIcon>().Single(c => c.IsEffectivelyVisible && c.Bounds.Width > 0 && c.Bounds.Height > 0);
                    var status = row.Children.OfType<TextBlock>().Single(t => t.IsEffectivelyVisible && Grid.GetColumn(t) == 2);
                    Require(ReferenceEquals(row.DataContext, check) && ReferenceEquals(name.DataContext, check) &&
                        ReferenceEquals(status.DataContext, check) && icon.Stroke is ISolidColorBrush,
                        "actual measured glyph and visible status text belong to exact same loaded row");
                    labels[i] = status.Text;
                    glyphs[i] = icon.IconKey;
                    ink[i] = ((ISolidColorBrush)icon.Stroke!).Color;
                }
                Require(Immutable(), "reading every check retains exact loaded values, local draft and no extra read/action");
                Console.WriteLine("native PR individual check state preflight: exact nine mounted current check rows from inert local snapshot, physical disclosure and aggregate priority retained, no extra read or action");
                Console.WriteLine("native PR individual check state observed: " + string.Join(" | ", cases.Select((c,i) => glyphs[i] + ":" + labels[i])));
                if (glyphs.All(g => g == "CheckIcon") && labels.Select(l => l ?? "").SequenceEqual(cases.Select(c => c.Conclusion)))
                    throw new InvalidOperationException("native PR individual check state red: all existing native check rows have the same check glyph and raw or empty conclusion");
                for (var i = 0; i < cases.Length; i++)
                    Require(labels[i] == cases[i].Label && glyphs[i] == cases[i].Glyph && ink[i] == tones[cases[i].Tone],
                        "exact native status label, glyph and theme tone for " + cases[i].Name);
                Select(peer);
                WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, peer) && peer.Checks.Count == 0 &&
                    owner.Checks.All(c => FindName(c) is null), "empty peer never retains previous mounted check rows");
                Select(owner);
                if (!vm.IsPrChecksExpanded)
                    Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.TogglePrChecksExpandedCommand)));
                WaitFor(() => owner.Checks.All(c => FindName(c) is not null) && Header(owner).Text == "3 checks failing · 2 of 9",
                    "returning to exact PR restores only its existing check statuses and unchanged aggregate");
                Require(Immutable(), "all selected/current rows, source values and local draft remain unchanged");
                Console.WriteLine("native PR individual check state accepted: exact passed/running/failed/cancelled/unknown labels and native theme glyphs, conflicting incomplete check not success, aggregate and peer ownership retained, no extra read or action");

                TextBlock? FindName(PullRequestCheckItem check) => panel.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(t =>
                    t.IsAttachedToVisualTree() && t.IsEffectivelyVisible && ReferenceEquals(t.DataContext, check) &&
                    t.Text == check.Name && Grid.GetColumn(t) == 1);
                TextBlock Header(PullRequestItemViewModel row)
                {
                    TextBlock? result = null;
                    WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, row) &&
                        (result = panel.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(t => t.IsAttachedToVisualTree() &&
                            t.IsEffectivelyVisible && t.Text == row.ChecksStatusSummary &&
                            t.GetVisualParent() is StackPanel p && p.Children.OfType<SymbolIcon>().Any())) is { Bounds.Width: > 0 },
                        "existing exact selected aggregate status header remains mounted");
                    return result!;
                }
                bool Immutable() => vm.ActiveThread?.ThreadId == thread.ThreadId && Volatile.Read(ref reads) == readCount &&
                    Volatile.Read(ref launches) == 0 && observer.ReadComposerDraft(thread.ThreadId) == "Keep local unsent draft." &&
                    observer.GetThread(thread.ThreadId)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0 &&
                    observer.FindLocalPullRequestThreadIds(prefix + "7", project).Count == 0 &&
                    observer.FindLocalPullRequestThreadIds(prefix + "8", project).Count == 0 &&
                    !Directory.EnumerateFileSystemEntries(checkout).Any() &&
                    owner.Checks.Select(c => (c.Name,c.Status,c.Conclusion)).SequenceEqual(cases.Select(c => (c.Name,c.Status,c.Conclusion)));
                void Select(PullRequestItemViewModel value)
                {
                    if (ReferenceEquals(vm.SelectedPullRequest, value)) return;
                    if (vm.SelectedPullRequest is not null)
                    {
                        Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                            ReferenceEquals(b.Command, vm.BackToPullRequestListCommand)));
                        WaitFor(() => vm.SelectedPullRequest is null && vm.IsPullRequestListVisible, "actual physical Back restores list");
                    }
                    Button? row = null;
                    WaitFor(() => (row = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.SelectPullRequestCommand) && ReferenceEquals(b.CommandParameter,value))) is not null,
                        "actual native list contains exact selected PR target");
                    Press(row!);
                    WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, value), "physical click selects exact PR row");
                }
                void Press(Control target)
                {
                    target.BringIntoView();
                    Point point = default;
                    WaitFor(() => target.IsEffectivelyVisible && target.IsEffectivelyEnabled && target.IsArrangeValid &&
                        target.Bounds.Width > 0 && target.Bounds.Height > 0 &&
                        window.InputHitTest(point = Center(target, window)) is Visual hit &&
                        (hit == target || target.IsVisualAncestorOf(hit)), "physical native pointer targets exact mounted control");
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
