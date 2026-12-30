using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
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
    // Frozen PullRequestTimelineTab.browser.test.tsx:82, bounded native
    // commit-only Activity slice. No provider mutation or new data route.
    internal static void NativePrActivityVirtualCommits()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "pr-virtual-commits", draft = "Keep exact unsent virtual Activity draft";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        var oldRepo = Environment.GetEnvironmentVariable("GH_REPO");
        var oldHost = Environment.GetEnvironmentVariable("GH_HOST");
        Environment.SetEnvironmentVariable("GH_REPO", null);
        Environment.SetEnvironmentVariable("GH_HOST", null);
        Git("init", "-q", "-b", "main");
        Git("remote", "add", "origin", "https://github.com/owner/virtual.git");
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout);
        var thread = store.CreateThread(project, "Fixture", "Virtual PR activity", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        const int count = 220;
        var created = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);
        object Pr(int number, int size) => new
        {
            number, title = "Local observed commits", state = "OPEN", url = $"https://github.com/owner/virtual/pull/{number}",
            createdAt = created.ToString("O"), mergedAt = (string?)null, closedAt = (string?)null,
            commits = Enumerable.Range(0, size).Select(i => new
            {
                oid = Id(i), messageHeadline = $"Commit number {i} " + (i % 5 == 0 ? new string('x', 160) : ""),
                committedDate = created.AddMinutes(i + 1).ToString("O")
            }).ToArray(),
            comments = Array.Empty<object>(), reviews = Array.Empty<object>()
        };
        var response = JsonSerializer.Serialize(new[] { Pr(11, count), Pr(22, 4) });
        var reads = 0;
        var fake = new GitHubSourceControlService(new ProjectMachine(command: (directory, exe, args, input, env, token) =>
        {
            Require(directory == checkout, "only existing local bound checkout");
            if (exe == "git")
            {
                Require(args.SequenceEqual(["remote", "-v"]) || args.SequenceEqual(["rev-parse", "--show-toplevel"]) ||
                    args.Count == 3 && args[0] == "config" && args[1] == "--get-regexp", "only existing local metadata probes");
                return ProjectMachine.Local.RunAsync(directory, exe, args, token, input, env);
            }
            Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                args.Zip(args.Skip(1)).Any(pair => pair.First == "--repo" && pair.Second == "github.com/owner/virtual"),
                "only existing inert verified repository PR list read");
            Interlocked.Increment(ref reads);
            return Task.FromResult((0, response, ""));
        }));
        typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 800, Height = 800, Content = panel };
        var launches = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launches.Add);
        try
        {
            window.Show(); window.Activate(); Pump(140);
            Click(window, Button(button => Equals(button.CommandParameter, "PR")));
            WaitFor(() => vm.SelectedPullRequest is not null, "actual native bound PR");
            if (vm.SelectedPullRequest?.Number != 11) Open(11);
            var selected = vm.SelectedPullRequest!;
            Activity();
            var list = panel.FindControl<ItemsControl>("PrActivityTimelineRows")!;
            var scroll = panel.FindControl<ScrollViewer>("InspectorPullRequestScroll")!;
            var expected = vm.VisiblePrActivityTimeline.SelectMany(section => section.Events).ToArray();
            Require(expected.Length == count + 1 && expected[0].Id == Id(count - 1) && expected[^1].IsOpened && reads == 1,
                "complete already admitted exact native commit-only observation below provider cap");
            WaitFor(() => Visible().Any(row => ReferenceEquals(row.Event, expected[0])), "actual first commit in viewport");
            var mountedBefore = Mounted();
            Require(mountedBefore.Length > 0 && mountedBefore.All(row => expected.Contains(row.Event, ReferenceEqualityComparer.Instance)),
                "actual mounted exact observed event references, not a synthetic display list");
            Console.WriteLine("Native PR virtual preflight: exact 220 observed commits plus creation, visible first commit, one inert read.");
            if (mountedBefore.Length >= count / 3)
                Console.WriteLine("Native PR virtual OLD red: long native Activity must mount only the bounded viewport neighborhood.");
            Require(mountedBefore.Length < count / 3,
                "Native PR virtual OLD red: long native Activity must mount only the bounded viewport neighborhood.");
            Require(list.ItemsPanelRoot is VirtualizingStackPanel, "actual Avalonia virtualizing panel, no clipped full realization");

            WheelUntil(() => First().Event is { } item && Index(item.Id) is >= 85 and <= 135, -12,
                "native wheel advances into exact middle observed commits");
            var middle = First();
            var middleId = middle.Event.Id;
            var middleY = middle.Y;
            CheckMounted(expected);
            // A route command is necessary while header subtabs are offscreen;
            // the return Activity subtab is then physically clicked from Summary.
            vm.SelectPullRequestSubTabCommand.Execute("Summary");
            WaitFor(() => vm.IsPrSummarySubTab && scroll.Offset.Y < 1, "summary has independent ordinary position");
            Activity();
            WaitFor(() => Visible().Any(row => row.Event.Id == middleId && Math.Abs(row.Y - middleY) <= 2),
                "same exact commit and viewport Y restored after Summary return");
            Require(ReferenceEquals(vm.SelectedPullRequest, selected), "same selected source on Activity return");
            CheckMounted(expected);

            WheelUntil(() => Visible().Any(row => row.Event.IsOpened), -20, "native wheel reaches exact oldest creation");
            CheckMounted(expected);
            WheelUntil(() => scroll.Offset.Y < 1 && Visible().Any(row => row.Event.Id == Id(count - 1)), 20,
                "native wheel returns to newest first commit");
            CheckMounted(expected);
            Click(window, Button(button => button.Name == "PrActivitySortButton"));
            WaitFor(() => !vm.IsPrActivityNewestFirst && Visible().Any(row => row.Event.IsOpened),
                "physical sort button opens exact independent oldest top");
            var sorted = vm.VisiblePrActivityTimeline.SelectMany(section => section.Events).ToArray();
            Require(sorted[0].IsOpened && sorted[^1].Id == Id(count - 1), "full observed order unchanged by virtualization");
            CheckMounted(sorted);
            Click(window, Button(button => button.Name == "PrActivitySortButton"));
            WaitFor(() => vm.IsPrActivityNewestFirst && scroll.Offset.Y < 1 && Visible().Any(row => row.Event.Id == Id(count - 1)),
                "newest sort has independent restored top");

            // Real user wheel while the same exact return is awaiting passive
            // repair retires that repair before its queued callback can move.
            WheelUntil(() => First().Event is { } item && Index(item.Id) is >= 85 and <= 135, -12, "second real middle visit");
            var cancelledId = First().Event.Id;
            Console.WriteLine($"Virtual cancel diagnostic middle: id={cancelledId}; y={First().Y}; offset={scroll.Offset.Y}; extent={scroll.Extent.Height}");
            vm.SelectPullRequestSubTabCommand.Execute("Summary");
            WaitFor(() => vm.IsPrSummarySubTab && scroll.Offset.Y < 1, "second summary return starts independently");
            var pendingField = typeof(RightPanelTabs).GetField("_virtualPrActivityRestore", hidden)!;
            var userField = typeof(RightPanelTabs).GetField("_virtualPrActivityUserInput", hidden)!;
            var restoredField = typeof(RightPanelTabs).GetField("_pullRequestReadingRestored", hidden)!;
            void Diagnostic(string phase)
            {
                var pending = pendingField.GetValue(panel);
                Console.WriteLine($"Virtual cancel diagnostic {phase}: pending={pending is not null}; attempts={pending?.GetType().GetProperty("Attempts")?.GetValue(pending)}; " +
                    $"user={userField.GetValue(panel)}; restored={restoredField.GetValue(panel)}; offset={scroll.Offset.Y}; extent={scroll.Extent.Height}; " +
                    $"viewport={scroll.Viewport.Height}; visible={string.Join(',', Visible().Select(row => row.Event.Id + ":" + row.Y))}");
            }
            Diagnostic("summary-before-return");
            var interrupted = false;
            var posted = false;
            var inputAttempted = false;
            var preWheel = false;
            var routedWheel = false;
            var armed = false;
            object? firstRestore = null;
            Point wheelPoint = default;
            var beforeWheelOffset = double.NaN;
            bool UntouchedSeek(object? pending) => pending is not null && ReferenceEquals(pending, firstRestore) &&
                Equals(pending.GetType().GetProperty("Attempts")?.GetValue(pending), 0) &&
                scroll.Offset.Y <= 1 && Visible().Any(row => row.Event.Id == Id(count - 1));
            void BeforeRoutedWheel(object? _, Avalonia.Input.PointerWheelEventArgs args)
            {
                if (!armed) return;
                Diagnostic("actual-window-wheel-before-panel");
                var position = args.GetPosition(window);
                routedWheel = args.Source is Visual source &&
                    (ReferenceEquals(source, scroll) || scroll.IsVisualAncestorOf(source)) && UntouchedSeek(pendingField.GetValue(panel)) &&
                    args.Delta.X == 0 && args.Delta.Y == -1 && args.KeyModifiers == Avalonia.Input.KeyModifiers.None &&
                    Math.Abs(position.X - wheelPoint.X) < .5 && Math.Abs(position.Y - wheelPoint.Y) < .5;
                Console.WriteLine($"Virtual cancel diagnostic actual wheel delta={args.Delta}; modifiers={args.KeyModifiers}; position={position}; exact={routedWheel}");
            }
            EventHandler OnLayout = (_, _) =>
            {
                if (posted || !vm.IsPrActivitySubTab || pendingField.GetValue(panel) is not { } pending) return;
                posted = true;
                firstRestore = pending;
                Diagnostic("layout-pending");
                Dispatcher.UIThread.Post(() =>
                {
                    Diagnostic("input-before-wheel");
                    preWheel = UntouchedSeek(pendingField.GetValue(panel));
                    if (preWheel)
                    {
                        wheelPoint = Center(scroll, window);
                        beforeWheelOffset = scroll.Offset.Y;
                        armed = true;
                        try
                        {
                            // Existing NativeTerminalStandaloneSource harness pattern:
                            // the public Headless extension pumps queued dispatcher work
                            // before input. Deliver only the actual backend wheel through
                            // this SAME mounted Headless window and normal raw input route.
                            RawHeadlessInput("MouseWheel", [typeof(Point), typeof(Vector), typeof(Avalonia.Input.RawInputModifiers)],
                                [wheelPoint, new Vector(0, -1), Avalonia.Input.RawInputModifiers.None]);
                        }
                        finally { armed = false; }
                        interrupted = routedWheel && pendingField.GetValue(panel) is null && Equals(userField.GetValue(panel), true);
                        Diagnostic("input-after-wheel");
                    }
                    inputAttempted = true;
                }, DispatcherPriority.Input);
            };
            scroll.LayoutUpdated += OnLayout;
            window.AddHandler(Avalonia.Input.InputElement.PointerWheelChangedEvent, BeforeRoutedWheel,
                Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            try
            {
                Click(window, Button(button => Equals(button.CommandParameter, "Activity")));
                WaitFor(() => inputAttempted, "actual pending restore reached first input turn");
                Require(preWheel && routedWheel, "physical wheel reached exact unopened seek at actual near-top viewport, before any passive attempt");
                Require(interrupted && pendingField.GetValue(panel) is null,
                    "actual wheel input retires queued same-source passive restore");
                Pump(150);
                Diagnostic("after-settle");
                Require(scroll.Offset.Y > beforeWheelOffset + .5,
                    "real routed wheel actually advances the native viewport after retiring repair");
                Require(Visible().All(row => row.Event.Id != cancelledId) && scroll.Offset.Y < scroll.Extent.Height / 4,
                    "cancelled passive callback does not jump back to remembered middle");
            }
            finally
            {
                scroll.LayoutUpdated -= OnLayout;
                window.RemoveHandler(Avalonia.Input.InputElement.PointerWheelChangedEvent, BeforeRoutedWheel);
            }
            void RawHeadlessInput(string name, Type[] parameters, object?[] arguments)
            {
                var platform = window.PlatformImpl ?? throw new InvalidOperationException("Missing mounted Headless platform.");
                var headless = platform.GetType().GetInterfaces().SingleOrDefault(type =>
                    type.FullName == "Avalonia.Headless.IHeadlessWindow")
                    ?? throw new InvalidOperationException("Missing exact mounted Headless input interface.");
                var method = headless.GetMethod(name, parameters)
                    ?? throw new InvalidOperationException($"Missing real Headless platform {name} input.");
                // Same previously reviewed harness helper. Invoke only the
                // Headless raw input backend, never a product handler/state.
                method.Invoke(platform, arguments);
            }
            WheelUntil(() => scroll.Offset.Y < 1, 20, "actual return to header before another PR");
            Open(22); Activity();
            WaitFor(() => Mounted().Length == 5 && list.ItemsPanelRoot is not VirtualizingStackPanel,
                "small new exact PR keeps ordinary full-mounted Activity");
            Require(vm.SelectedPullRequest?.Number == 22 && scroll.Offset.Y < 1 && reads == 1 && launches.Count == 0 &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "other PR has independent ordinary top, one inert read, no link, send or durable draft change");
            Console.WriteLine("Native PR virtual Activity accepted: actual bounded viewport rows, real wheel endpoints, exact middle anchor, user cancellation and small PR unchanged.");

            (PullRequestActivityEvent Event, double Y)[] Mounted() => list.GetVisualDescendants().OfType<StackPanel>()
                .Where(row => row.Name == "PrActivityTimelineEvent" && row.IsEffectivelyVisible && row.Bounds.Height > 0 &&
                    row.DataContext is PullRequestActivityEvent && row.TranslatePoint(default, scroll) is not null)
                .Select(row => (Event: (PullRequestActivityEvent)row.DataContext!, Y: row.TranslatePoint(default, scroll)!.Value.Y)).ToArray();
            (PullRequestActivityEvent Event, double Y)[] Visible() => list.GetVisualDescendants().OfType<StackPanel>()
                .Where(row => row.Name == "PrActivityTimelineEvent" && row.IsEffectivelyVisible && row.Bounds.Height > 0 &&
                    row.DataContext is PullRequestActivityEvent && row.TranslatePoint(default, scroll) is { } point &&
                    point.Y < scroll.Viewport.Height && point.Y + row.Bounds.Height > 0)
                .Select(row => (Event: (PullRequestActivityEvent)row.DataContext!, Y: row.TranslatePoint(default, scroll)!.Value.Y))
                .OrderBy(row => row.Y).ToArray();
            (PullRequestActivityEvent Event, double Y) First() => Visible().FirstOrDefault();
            void CheckMounted(PullRequestActivityEvent[] roster)
            {
                var rows = Mounted();
                Require(rows.Length > 0 && rows.Length < count / 3 &&
                    rows.Select(row => row.Event).Distinct(ReferenceEqualityComparer.Instance).Count() == rows.Length &&
                    rows.All(row => roster.Contains(row.Event, ReferenceEqualityComparer.Instance)) && Visible().Length > 0,
                    "actual bounded unique mounted rows always belong to exact current observation");
            }
            void WheelUntil(Func<bool> done, int steps, string description)
            {
                for (var attempt = 0; attempt < 100 && !done(); attempt++)
                {
                    window.MouseWheel(Center(scroll, window), new Vector(0, steps), default);
                    Pump(50);
                }
                Require(done(), description);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            Environment.SetEnvironmentVariable("GH_REPO", oldRepo);
            Environment.SetEnvironmentVariable("GH_HOST", oldHost);
        }
        static string Id(int index) => index.ToString("x7") + new string('0', 33);
        static int Index(string id) => id == "created" ? -1 : Convert.ToInt32(id[..7], 16);
        Button Button(Func<Button, bool> predicate) => panel.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && predicate(button));
        void Activity()
        {
            if (!vm.IsPrActivitySubTab) Click(window, Button(button => Equals(button.CommandParameter, "Activity")));
            WaitFor(() => vm.IsPrActivitySubTab, "actual Activity selected");
        }
        void Open(int number)
        {
            if (vm.SelectedPullRequest is not null)
                Click(window, Button(button => ReferenceEquals(button.Command, vm.BackToPullRequestListCommand)));
            WaitFor(() => vm.SelectedPullRequest is null, "native PR list restored");
            Click(window, Button(button => ReferenceEquals(button.Command, vm.SelectPullRequestCommand) &&
                button.CommandParameter is PullRequestItemViewModel row && row.Number == number));
            WaitFor(() => vm.SelectedPullRequest?.Number == number && vm.IsPrSummarySubTab, "actual exact PR opens Summary");
        }
        void Git(params string[] args)
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(checkout, "git", args, budget.Token))
                .WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "local inert git fixture");
        }
    }
}
