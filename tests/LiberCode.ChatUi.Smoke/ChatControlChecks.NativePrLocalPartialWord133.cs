using System.Collections.Concurrent;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen pullRequestList.logic.test.ts:133: exact five title/author
    // vectors, but only the already-loaded native local filter. No host
    // answer, body-hit authority, provider action or list merge is implied.
    internal static void NativePrLocalPartialWord133()
    {
        Require(OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
            new[] { "GH_TOKEN", "GITHUB_TOKEN", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" }
                .All(key => Environment.GetEnvironmentVariable(key) is null),
            "isolated native passive PR fixture without credentials, updates or outbound Git");
        const string draft = "Independent unsent local PR search draft.";
        const string search = "author:bilal toa";
        const string repository = "pingdotgg/t3code";
        var instant = new DateTimeOffset(2026, 7, 2, 0, 0, 0, TimeSpan.Zero);
        PullRequestDetail[] models =
        [
            Item(1, "Notifications match the body text", "bilal"),
            Item(2, "Threads show a completed toast", "bilal"),
            Item(4, "Toasted sidebar", "octocat"),
            Item(5, "Cursor no longer adds attribution", "bilal"),
            Item(3, "Toaster fixtures cover retries", "bilal"),
        ];

        // Identical test-only offline avatar preparation already used by the
        // native-pr-list-query witness. Exact fresh local cache entries must
        // exist before constructing any row with a nonempty observed author.
        // No other private seam or network/API request is used.
        var avatars = (ConcurrentDictionary<string, Bitmap>)typeof(PullRequestItemViewModel)
            .GetField("AvatarCache", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        using var bilalAvatar = new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var octocatAvatar = new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Opaque);
        var bilalOwned = false;
        var octocatOwned = false;
        try
        {
            Require(bilalOwned = avatars.TryAdd("bilal", bilalAvatar),
                "exact fresh local bilal avatar cache entry exists before construction");
            Require(octocatOwned = avatars.TryAdd("octocat", octocatAvatar),
                "exact fresh local octocat avatar cache entry exists before construction");
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("pr-local-partial-word-133", "Fixture", "Passive native PR search", Selection);
            var vm = new MainWindowViewModel(engine, staticPreview: true)
            {
                ActiveThread = thread,
                ActiveRightPanelTab = "PR",
                IsRightPanelOpen = true,
                PullRequestQuery = "",
                OnlyPassingOrUnknownChecks = false
            };
            vm.Settings.StopProviderBackgroundRefresh();
            vm.ComposerText = draft;
            var record = engine.GetThread(thread.ThreadId);
            var events = engine.GetEvents(thread.ThreadId).ToArray();
            var context = vm.ComposerContextId;
            var visit = vm.ComposerDraftVisit;
            Require(vm.IsStaticPreview && !vm.IsImportedPreview && vm.Providers.Count == 0 &&
                record is { Turns.Count: 0 }, "the static passive native fixture has no provider or sent turn");

            // A single already-loaded list of five unique exact references,
            // known-first order as input, not a manufactured host merge.
            var loaded = models.Select(model => new PullRequestItemViewModel(model)).ToArray();
            foreach (var row in loaded) vm.InspectorRecentPullRequests.Add(row);
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 950, Height = 850, Content = panel };
            var launches = 0;
            ChatBrowserLink.SetLauncher(window, _ => Interlocked.Increment(ref launches));
            try
            {
                window.Show();
                window.Activate();
                var input = panel.FindControl<TextBox>("PrListQuery") ??
                    throw new InvalidOperationException("Missing actual native PR query.");
                var list = input.FindAncestorOfType<ScrollViewer>() ??
                    throw new InvalidOperationException("Missing mounted PR list scroll host.");
                var noMatches = panel.FindControl<TextBlock>("PrListNoMatches")!;
                WaitFor(() => vm.IsRightPanelOpen && vm.IsPullRequestTab && vm.IsPullRequestListVisible &&
                    loaded.All(row => ReferenceEquals(row.AuthorAvatar, Avatar(row))) &&
                    Rows().SequenceEqual(loaded), "actual native list mounts all original cached-author rows");
                Require(input.Text == "" && !noMatches.IsEffectivelyVisible &&
                    RowState(loaded) && Unchanged(), "exact initial visible PR state and independent draft remain intact");

                Press(input);
                Require(input.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), input),
                    "the actual physical native PR query owns focus");
                Console.WriteLine("Native PR local partial word 133 preflight: five exact frozen titles/author objects mounted with offline avatars, real focused query and original passive source unchanged.");
                window.KeyTextInput(search);
                ExpectQuery(search, 2, 3);
                Console.WriteLine("Native PR local partial word 133 accepted local matches: physical author:bilal toa shows exact original #2/#3; #1 has no loaded text authority, #4 author and #5 text are excluded.");

                var target = loaded.Single(row => row.Number == 2);
                Press(Buttons().Single(button => ReferenceEquals(button.CommandParameter, target)));
                WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, target) &&
                    vm.IsPullRequestDetailVisible && vm.IsPrSummarySubTab, "physical filtered result opens exact local original PR Summary");
                Require(Unchanged() && panel.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    text.IsEffectivelyVisible && text.Text == target.Title &&
                    ReferenceEquals(text.DataContext, target)), "passive selected detail keeps exact title, owner and draft");
                Press(panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    ReferenceEquals(button.Command, vm.BackToPullRequestListCommand)));
                WaitFor(() => vm.IsPullRequestListVisible && vm.SelectedPullRequest is null &&
                    input.IsEffectivelyVisible && Rows().SequenceEqual(Expect(2, 3)), "physical Back retains exact filtered original rows");
                Require(input.Text == search && vm.PullRequestQuery == search && RowState(Expect(2, 3)) && Unchanged(),
                    "passive Back preserves exact query and original native list ownership");

                // Native controls distinguish the two exclusion reasons. The
                // other author's title matches toa only without the explicit
                // author; the hosted body's title is not a text hit.
                Press(input);
                Replace("toa");
                ExpectQuery("toa", 2, 4, 3);
                Replace("author:bilal");
                ExpectQuery("author:bilal", 1, 2, 5, 3);
                Replace(search);
                ExpectQuery(search, 2, 3);
                SelectAllInput();
                window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                ExpectQuery("", 1, 2, 4, 5, 3);
                Require(!noMatches.IsEffectivelyVisible && RowState(loaded) && Unchanged(),
                    "physical clearing restores all original rows and exact order without changing their state");
                Console.WriteLine("Native PR local partial word 133 accepted: exact local partial title hits and explicit author isolation, physical detail/back and clearing restore all original passive rows; no host-result merge claimed.");

                Bitmap Avatar(PullRequestItemViewModel row) => row.Author == "bilal" ? bilalAvatar : octocatAvatar;
                bool Unchanged() => vm.IsStaticPreview && vm.Providers.Count == 0 &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerContextId == context &&
                    vm.ComposerDraftVisit == visit && vm.ComposerText == draft &&
                    ReferenceEquals(engine.GetThread(thread.ThreadId), record) &&
                    engine.GetEvents(thread.ThreadId).SequenceEqual(events) &&
                    engine.GetThread(thread.ThreadId) is { Turns.Count: 0 } &&
                    Volatile.Read(ref launches) == 0 && !vm.OnlyPassingOrUnknownChecks &&
                    !vm.HasPrNumberLookupPreview && !vm.IsThreadFindOpen &&
                    vm.InspectorRecentPullRequests.SequenceEqual(loaded) &&
                    loaded.Select((row, i) => ReferenceEquals(row.Model, models[i]) &&
                        row.State == "OPEN" && !row.HasChecks && row.Model.Additions == 1 &&
                        ReferenceEquals(row.AuthorAvatar, Avatar(row))).All(value => value) &&
                    avatars.TryGetValue("bilal", out var b) && ReferenceEquals(b, bilalAvatar) &&
                    avatars.TryGetValue("octocat", out var o) && ReferenceEquals(o, octocatAvatar);

                Button[] Buttons() => list.GetVisualDescendants().OfType<Button>().Where(button =>
                    button.IsEffectivelyVisible && button.IsAttachedToVisualTree() &&
                    ReferenceEquals(button.Command, vm.SelectPullRequestCommand) &&
                    button.CommandParameter is PullRequestItemViewModel).ToArray();
                PullRequestItemViewModel[] Rows() => Buttons()
                    .Select(button => (PullRequestItemViewModel)button.CommandParameter!).ToArray();
                PullRequestItemViewModel[] Expect(params int[] ids) =>
                    ids.Select(id => loaded.Single(row => row.Number == id)).ToArray();
                bool RowState(PullRequestItemViewModel[] rows) => rows.All(row =>
                {
                    var button = Buttons().Single(b => ReferenceEquals(b.CommandParameter, row));
                    var labels = button.GetVisualDescendants().OfType<TextBlock>().Where(text =>
                        text.IsEffectivelyVisible && ReferenceEquals(text.DataContext, row)).ToArray();
                    return button.IsArrangeValid && button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                        labels.Any(text => text.Text == row.NumberLabel) && labels.Any(text => text.Text == row.Title) &&
                        labels.Any(text => text.Text == row.Author) && labels.Any(text => text.Text == row.Repository) &&
                        button.GetVisualDescendants().OfType<SymbolIcon>().Any(icon =>
                            icon.IsEffectivelyVisible && icon.IconKey == "GitPullRequestIcon" &&
                            ReferenceEquals(icon.DataContext, row));
                });

                void ExpectQuery(string text, params int[] ids)
                {
                    var expected = Expect(ids);
                    WaitFor(() => input.Text == text && vm.PullRequestQuery == text &&
                        vm.IsPullRequestListVisible && Rows().SequenceEqual(vm.VisibleInspectorPullRequests) &&
                        Buttons().All(button => button.IsArrangeValid && button.Bounds.Width > 0),
                        "actual physical native query settles its current local projection for " + text);
                    Pump(150);
                    Require(input.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), input) &&
                        vm.SelectedPullRequest is null && input.Text == text && vm.PullRequestQuery == text &&
                        Rows().SequenceEqual(vm.VisibleInspectorPullRequests) && Unchanged(),
                        "actual native query and original passive source ownership are settled for " + text);
                    Console.WriteLine($"Native PR local partial word 133 measured [{text}]: {string.Join(",", Rows().Select(row => row.Number))}.");
                    Require(Rows().SequenceEqual(expected) &&
                        !noMatches.IsEffectivelyVisible && RowState(expected),
                        "the exact visible native query and original row state match the local subset for " + text);
                }

                void SelectAllInput()
                {
                    Require(input.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), input),
                        "the native local query owns the physical selection shortcut");
                    window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                    window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                    Pump(60);
                    Require(Math.Min(input.SelectionStart, input.SelectionEnd) == 0 &&
                        Math.Max(input.SelectionStart, input.SelectionEnd) == input.Text?.Length,
                        "actual primary-A selects the complete original native query");
                }

                void Replace(string text)
                {
                    SelectAllInput();
                    window.KeyTextInput(text);
                }

                void Press(Control control)
                {
                    control.BringIntoView();
                    Point point = default;
                    WaitFor(() => control.IsEffectivelyVisible && control.IsEffectivelyEnabled &&
                        control.IsArrangeValid && control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
                        window.InputHitTest(point = Center(control, window)) is Visual hit &&
                        (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)),
                        "actual measured local native control owns the physical pointer hit");
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                    Pump(100);
                }
            }
            finally
            {
                ChatBrowserLink.SetLauncher(window, null);
                window.Close();
                vm.CloseOrchestration();
            }
        }
        finally
        {
            if (bilalOwned && avatars.TryGetValue("bilal", out var b) && ReferenceEquals(b, bilalAvatar))
                avatars.TryRemove("bilal", out _);
            if (octocatOwned && avatars.TryGetValue("octocat", out var o) && ReferenceEquals(o, octocatAvatar))
                avatars.TryRemove("octocat", out _);
        }

        PullRequestDetail Item(int number, string title, string author) =>
            new(number, title, "OPEN", $"https://github.com/{repository}/pull/{number}", repository,
                $"feat/branch-{number}", "main", author, 1, 0, 1, "", instant, Labels: []);
    }
}
