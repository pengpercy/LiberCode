using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFindSwitchRememberedRow()
    {
        // Frozen T3 MessagesTimeline.browser.test.tsx:1760 / 40bca472aca67b35.
        // The web route carries an active Find hit into a remembered thread.
        // Native entry point is the real command-palette transcript result.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "find-switch-remembered-row";
        const string needle = "Needle";
        const string matchHeading = "Needle here";
        var fixture = Directory.CreateTempSubdirectory("find-switch-remembered-row-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.sqlite"));
            store.WriteSettings([("project.location:" + project, fixture.CreateSubdirectory("checkout").FullName),
                ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
            var home = store.CreateThread(project, "Fixture", "Short home", Selection);
            store.AppendTurn(home.ThreadId, "Home question", "Short thread", Selection);
            var target = store.CreateThread(project, "Fixture", "Long conversation", Selection);
            var ids = new string[40];
            for (var i = 0; i < ids.Length; i++)
            {
                var heading = i == 5 ? matchHeading : $"Reply {i}";
                var turn = store.AppendTurn(target.ThreadId, $"Question {i}",
                    heading + "\n\n" + string.Concat(Enumerable.Repeat("line\n\n", 8)), Selection);
                ids[i] = turn.TurnId;
            }

            var before = History();
            var picks = store.ReadSetting("palette.thread-picks.v1");
            var vm = new MainWindowViewModel(store) { IsRightPanelOpen = false };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = vm.Threads.Single(row => row.ThreadId == home.ThreadId);
            var window = new MainWindow { Width = 1120, Height = 640, DataContext = vm };
            var paletteField = typeof(MainWindow).GetField("_commandPalette", hidden)!;
            try
            {
                window.Show();
                window.Activate();
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
                var list = timeline.FindControl<ItemsControl>("TurnList")!;
                var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
                var opening = timeline.FindControl<Grid>("ConversationOpening")!;
                var field = timeline.FindControl<TextBox>("ThreadFindField")!;
                var paletteButton = window.FindControl<Button>("CommandPaletteButton")!;
                var policy = (TimelineFollowPolicy)typeof(MessagesTimeline).GetField("_follow", hidden)!.GetValue(timeline)!;

                WaitFor(() => IsOpen(home.ThreadId) && SidebarButton(target.ThreadId) is not null,
                    "the real home and visible destination sidebar row are mounted");
                OpenSidebar(target.ThreadId);
                WaitFor(() => IsOpen(target.ThreadId) && scroll.ScrollBarMaximum.Y > 100,
                    "the long saved destination has a measurable native viewport");
                WaitFor(() => scroll.ScrollBarMaximum.Y - scroll.Offset.Y <= 2 &&
                    policy.Peek(target.ThreadId) is { AtEnd: true },
                    "ordinary initial opening follows the exact destination tail");

                // Use only actual wheel input. Never assign Offset, mutate the
                // policy, call a private jump, or install a remembered position.
                for (var step = 0; step < 180; step++)
                {
                    if (policy.Peek(target.ThreadId) is { AtEnd: false, TurnId: var rowId } &&
                        rowId == ids[20] && RowY(rowId) is not null) break;
                    var previous = policy.Peek(target.ThreadId);
                    var index = previous is not null ? Array.IndexOf(ids, previous.TurnId) : -1;
                    var delta = index >= 0 && index < 20 ? -1 : index > 22 || index < 0 ? 4 : 1;
                    var viewport = Viewport() ?? throw new InvalidOperationException("native timeline has no measured scroll presenter");
                    window.MouseWheel(Center(viewport, window), new Vector(0, delta), RawInputModifiers.None);
                    Pump(220);
                }
                Pump(300);
                var remembered = policy.Peek(target.ThreadId);
                Require(remembered is { AtEnd: false } && remembered.TurnId == ids[20] &&
                    policy.Mode == TimelineFollowMode.FreeScrolling && RowY(ids[20]) is { } oldY &&
                    Math.Abs(oldY - remembered.RowY) <= 3 &&
                    scroll.ScrollBarMaximum.Y - scroll.Offset.Y > 100 && !GlyphVisible(),
                    "actual wheel owns exact row 20's off-tail native remembered position without exposing row 5");
                var oldPosition = remembered!;

                OpenSidebar(home.ThreadId);
                WaitFor(() => IsOpen(home.ThreadId), "actual sidebar pointer returns to short home");
                Require(policy.Peek(target.ThreadId) == oldPosition && !vm.IsThreadFindOpen,
                    "the retired destination retains its genuine off-tail position");
                OpenSidebar(target.ThreadId);
                WaitFor(() => IsOpen(target.ThreadId) && RowY(ids[20]) is { } y &&
                    Math.Abs(y - oldPosition.RowY) <= 3 && policy.Mode == TimelineFollowMode.FreeScrolling,
                    "ordinary sidebar reopening really restores row 20 before any search");
                Pump(300);
                Require(!GlyphVisible() && policy.Peek(target.ThreadId) is { AtEnd: false, TurnId: var restored } &&
                    restored == ids[20] && RowY(ids[20]) is { } restoredY &&
                    Math.Abs(restoredY - oldPosition.RowY) <= 3,
                    "ordinary stable reading restoration competes with the earlier match");
                var beforeSearch = policy.Peek(target.ThreadId)!;
                OpenSidebar(home.ThreadId);
                WaitFor(() => IsOpen(home.ThreadId) && paletteButton.IsEffectivelyVisible && paletteButton.IsEffectivelyEnabled,
                    "short home owns the actual command palette entry");
                Require(policy.Peek(target.ThreadId) == beforeSearch && !vm.IsThreadFindOpen,
                    "the off-tail destination is still remembered while the home is visible");

                Click(window, paletteButton);
                WaitFor(() => paletteField.GetValue(window) is Window { IsVisible: true },
                    "the command palette is opened by the real MainWindow button");
                var popup = (Window)paletteField.GetValue(window)!;
                var input = popup.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
                var results = popup.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "PaletteResults");
                WaitFor(() => input.IsFocused,
                    "the command palette's real search input accepts physical keyboard text");
                popup.KeyTextInput(needle);
                WaitFor(() => input.Text == needle && results.ItemCount == 1 &&
                    results.Items.Cast<object>().Select(Label).SequenceEqual([target.Title]) &&
                    results.SelectedIndex == 0,
                    "the one exact assistant-body result belongs to the stored destination");
                Require(vm.ActiveThread?.ThreadId == home.ThreadId && policy.Peek(target.ThreadId) == beforeSearch &&
                    !vm.IsThreadFindOpen && before.SequenceEqual(History()),
                    "querying the real palette does not change home ownership, the saved destination, or source turns");
                popup.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                if (popup.IsVisible) popup.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);

                WaitFor(() => !popup.IsVisible && IsOpen(target.ThreadId) && ExactHit(),
                    "the actual selected transcript result opens the exact earlier assistant hit");
                Require(vm.IsThreadFindOpen && !vm.IsThreadFindPending && vm.ThreadFindCount == "1/1" &&
                    field.IsEffectivelyVisible && string.Equals(field.Text, needle, StringComparison.OrdinalIgnoreCase),
                    "the exact search term and result count are present in the mounted native Find field");
                Console.WriteLine("Native Find switch preflight: physical sidebar restored row 20; actual palette activated exact assistant row 5.");

                // Let real navigation and virtualized measurement finish, then
                // require the actual glyph (not merely the selected hit model).
                for (var pass = 0; pass < 150 && !GlyphVisible(); pass++) Pump(20);
                Pump(750);
                var visible = GlyphVisible();
                var rememberedVisible = RowVisible(ids[20]);
                Console.WriteLine($"Native Find switch viewport: match={visible}; oldRow={rememberedVisible}; offset={scroll.Offset.Y:F1}.");
                Require(visible && !rememberedVisible,
                    "Find switch red: the exact earlier match must visibly override the remembered row 20 after settling.");
                Pump(300);
                Require(IsOpen(target.ThreadId) && ExactHit() && GlyphVisible() && !RowVisible(ids[20]) &&
                    vm.ThreadFindCount == "1/1" && vm.SearchQuery == "" &&
                    before.SequenceEqual(History()) && store.ReadSetting("palette.thread-picks.v1") == picks,
                    "the visible hit survives later layout without changing the transcript, sidebar search, or ranking memory");
                Console.WriteLine("Native Find switch accepted: actual earlier match visible, remembered row superseded, source unchanged.");

                bool IsOpen(string threadId) => window.IsActive && vm.ActiveThread?.ThreadId == threadId &&
                    policy.ThreadId == threadId && !opening.IsVisible && list.IsEffectivelyVisible && Viewport() is not null;

                Button? SidebarButton(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Height > 0 &&
                    button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row && row.Thread.ThreadId == id);

                void OpenSidebar(string id)
                {
                    WaitFor(() => SidebarButton(id) is not null, "the requested real sidebar row can be clicked");
                    Click(window, SidebarButton(id)!);
                }

                ScrollContentPresenter? Viewport() =>
                    scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault(p =>
                        ReferenceEquals(p.FindAncestorOfType<ScrollViewer>(), scroll) && p.Bounds.Height > 0 && p.Bounds.Width > 0);

                Control? Row(string turnId) => list.GetRealizedContainers().FirstOrDefault(row =>
                    row.DataContext is ChatTurnViewModel turn && turn.Record.TurnId == turnId);

                double? RowY(string turnId) => Row(turnId)?.TranslatePoint(default, scroll)?.Y;

                bool RowVisible(string turnId) => Row(turnId) is { } row && Viewport() is { } clip &&
                    row.TranslatePoint(default, clip) is { } pt && pt.Y < clip.Bounds.Height && pt.Y + row.Bounds.Height > 0;

                bool GlyphVisible()
                {
                    var clip = Viewport();
                    var block = timeline.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(text =>
                        text.IsEffectivelyVisible && (text.Text ?? text.Inlines?.Text) == matchHeading &&
                        text.FindAncestorOfType<MarkdownBody>() is { } body &&
                        body.SourceText.StartsWith(matchHeading + "\n\n", StringComparison.Ordinal));
                    if (clip is null || block is null) return false;
                    var hit = block.TextLayout.HitTestTextPosition(0);
                    var point = block.TranslatePoint(new Point(block.Padding.Left + hit.Center.X,
                        block.Padding.Top + hit.Center.Y), clip);
                    return point is { } p && p.X >= 0 && p.X < clip.Bounds.Width && p.Y >= 0 && p.Y < clip.Bounds.Height;
                }

                bool ExactHit() => vm.ActiveThreadFindHit is { IsUser: false, Offset: 0, Occurrence: 0 } hit &&
                    hit.TurnId == ids[5] && vm.IsThreadFindOpen && !vm.IsThreadFindPending;

                static string Label(object item) => (string)item.GetType().GetProperty("Label")!.GetValue(item)!;
            }
            finally
            {
                if (paletteField.GetValue(window) is Window { IsVisible: true } popup) popup.Close();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            (string Id, string Turn, string User, string Assistant)[] History() =>
                new[] { home.ThreadId, target.ThreadId }.SelectMany(id => store.GetThread(id)!.Turns.Select(turn =>
                    (id, turn.TurnId, turn.UserMessage, turn.AssistantMarkdown))).ToArray();
        }
        finally { fixture.Delete(recursive: true); }
    }
}
