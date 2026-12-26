using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen mobile-nitro userMessageText.test.ts:12 relative file code path
    // becomes a filename pill. Open only an already recorded owned local reference.
    internal static async Task NativeAuthoredRecordedFileCode()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "authored-recorded-code", raw = "open `src/app.ts`";
        const string sentinel = "Original isolated file code clipboard";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout").FullName;
        Directory.CreateDirectory(Path.Combine(root, "src"));
        var source = Path.Combine(root, "src", "app.ts");
        var linkPath = Path.Combine(root, "src", "link.ts");
        var latePath = Path.Combine(root, "src", "late.ts");
        var outside = Path.Combine(fixture.Root.FullName, "outside.ts");
        const string authored = "const fromRecordedFile = 42;\n";
        File.WriteAllText(source, authored);
        File.WriteAllText(latePath, "const late = 1;\n");
        File.WriteAllText(outside, "outside forbidden source\n");
        Require(OperatingSystem.IsLinux(), "isolated Linux fixture requires a real symlink refusal");
        File.CreateSymbolicLink(linkPath, outside);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "local.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root);
        InlineFileReference app = new("app.ts", source, null, "", "TS");
        var recorded = Create("Recorded", raw, [app]);
        var drag = Create("Drag", "Read `src/app.ts` now.", [app]);
        var unlisted = Create("Unrecorded", raw, []);
        var duplicate = Create("Duplicate", raw, [app, app]);
        var symlink = Create("Symlink", "open `src/link.ts`", [new("link.ts", linkPath, null, "", "TS")]);
        var late = Create("Late", "open `src/late.ts`", [new("late.ts", latePath, null, "", "TS")]);
        var traversal = Create("Traversal", "open `../outside.ts`", [new("outside.ts", outside, null, "", "TS")]);
        var absolute = Create("Absolute", "open `/fixture/absolute.ts`", []);
        var mixed = Create("Mixed", "~~gone~~ then `src/app.ts`", [app]);
        var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(recorded.ThreadId),
            IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0 && Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "", "isolated local fixture disables provider, updates and Git egress");
        var verifier = typeof(MainWindowViewModel).GetProperty("EditorCitationVerifier", hidden)!;
        var originalVerifier = (Func<string, string, IReadOnlyList<string>, CancellationToken, Task<string?>>)verifier.GetValue(vm)!;
        var verified = new List<(string Path, string? Identity, string Checkout, string[] Roots)>();
        var requested = new List<string>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        verifier.SetValue(vm, (Func<string, string, IReadOnlyList<string>, CancellationToken, Task<string?>>)Observe);
        var timeline = new MessagesTimeline { DataContext = vm };
        var panel = new RightPanelTabs { DataContext = vm };
        var layout = new Grid { ColumnDefinitions = new("*,420"), Children = { timeline, panel } };
        Grid.SetColumn(panel, 1);
        var window = new Window { Width = 1280, Height = 740, Content = layout, DataContext = vm };
        var launched = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launched.Add);
        try
        {
            window.Show(); window.Activate(); vm.SelectInspectorTabCommand.Execute("Files");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated native clipboard");
            var mod = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(x => x.Key == Key.C).KeyModifiers == KeyModifiers.Meta
                ? RawInputModifiers.Meta : RawInputModifiers.Control;
            await clipboard.SetTextAsync(sentinel);
            var block = Bubble(recorded, raw);
            var actualTurn = vm.ActiveTurns.Single();
            var initialRecord = actualTurn.Record;
            var match = typeof(MainWindowViewModel).GetMethod("MatchRawEditorCitation", hidden)!.Invoke(vm, [actualTurn, "src/app.ts"]);
            var grant = typeof(MainWindowViewModel).GetMethod("BindLocalEditorCitation", hidden)!.Invoke(vm, [actualTurn, "src/app.ts", app, true]);
            Require(Equals(match, app) && grant is not null && requested.Count == 0 && vm.OpenFiles.Count == 0 &&
                launched.Count == 0 && await clipboard.TryGetTextAsync() == sentinel && Unchanged(),
                "actual native turn has exact recorded relative file admission through existing lexical grant, no verifier or open");
            Console.WriteLine("native authored file code preflight: actual settled raw user bubble, exact recorded relative file grant, no verifier or clipboard write");
            var pill = Pill(block);
            if (pill is null && (block.Text ?? block.Inlines?.Text) == raw && requested.Count == 0 && Unchanged())
                Console.WriteLine("native authored file code old outcome: exact recorded local path remains raw backtick text with no owned file pill");
            Require(pill is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true } &&
                AutomationProperties.GetName(pill) == "app.ts" && Displayed(block) == "open app.ts" && LayoutSource(block) == "open \uFFFC" &&
                pill.ContextMenu is null && requested.Count == 0,
                "native authored file code red: actual simple relative code is a filename pill only enabled by existing recorded grant");

            PressText(block, 0);
            PressKey(Key.A, PhysicalKey.A, mod);
            Require(block.IsFocused && Math.Min(block.SelectionStart, block.SelectionEnd) == 0 &&
                Math.Max(block.SelectionStart, block.SelectionEnd) == 6, "actual native select all includes exact atomic file label");
            PressKey(Key.C, PhysicalKey.C, mod);
            Require(await clipboard.TryGetTextAsync() == raw && requested.Count == 0 && vm.OpenFiles.Count == 0 && Unchanged(),
                "actual authored selection copies original backticks and relative path, without opening file");
            var messageScroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            var beforeFindBounds = messageScroll.Bounds;
            var beforeFindViewport = messageScroll.Viewport;
            var beforeFindPosition = messageScroll.TranslatePoint(new Point(0, 0), window);
            Require(beforeFindBounds.Height > 0 && beforeFindViewport.Height > 0 && beforeFindPosition is not null,
                "actual pre-Find native timeline geometry is measured");
            vm.OpenThreadFindCommand.Execute(null);
            var field = timeline.FindControl<TextBox>("ThreadFindField")!;
            WaitFor(() => field.IsFocused, "actual Thread Find field owns native input");
            window.KeyTextInput("app.ts");
            WaitFor(() => !vm.IsThreadFindPending && vm.ThreadFindCount == "1/1" && vm.ActiveThreadFindHit?.Offset == 10,
                "actual Find visible basename maps exact raw file name offset");
            var findSpans = typeof(FindTextBlock).GetMethod("FindSpans", hidden)!;
            Require(findSpans.Invoke(block, null) is ValueTuple<int, int>[] spans && spans.SequenceEqual([(5, 1)]) &&
                block.TextLayout.HitTestTextPosition(5).Height > 0, "actual mounted file pill occupies one exact Find layout slot");
            Require(field.IsFocused, "actual Find editor retains query ownership");
            PressKey(Key.A, PhysicalKey.A, mod); window.KeyTextInput("src/");
            WaitFor(() => !vm.IsThreadFindPending && vm.ThreadFindCount == "0/0" && vm.HasNoThreadFindMatches,
                "hidden directory spelling is not a false literal visible Find hit");
            var sourceRows = panel.FindControl<ItemsControl>("FileLines")!;
            var clickCount = 0;
            void LogClickState(string phase, RoutedEventArgs? click = null)
            {
                var mounted = Pill(block);
                var owner = block.DataContext as ChatTurnViewModel;
                var found = owner is null ? null : typeof(MainWindowViewModel).GetMethod("MatchRawEditorCitation", hidden)!
                    .Invoke(vm, [owner, "src/app.ts"]);
                var lexical = owner is null ? null : typeof(MainWindowViewModel).GetMethod("BindLocalEditorCitation", hidden)!
                    .Invoke(vm, [owner, "src/app.ts", app, true]);
                var owns = lexical?.GetType().GetProperty("Owns")?.GetValue(lexical) as Func<bool>;
                var modifiers = pill!.GetType().GetProperty("ActivationModifiers", hidden | BindingFlags.Public)?.GetValue(pill);
                var focus = window.FocusManager?.GetFocusedElement() as Visual;
                string rows = string.Join("|", sourceRows.GetVisualDescendants().OfType<FindTextBlock>().Select(row =>
                    $"visible={row.IsEffectivelyVisible},text={row.Text ?? row.Inlines?.Text}"));
                Console.WriteLine($"native authored file code click diagnostic: phase={phase}, actualClicks={clickCount}, modifiers={modifiers}, " +
                    $"eventHandled={click?.Handled}, windowActive={window.IsActive}, windowVisible={window.IsVisible}, focus={HitChain(focus)}, " +
                    $"pillEnabled={pill.IsEffectivelyEnabled}, pillVisible={pill.IsEffectivelyVisible}, pillAttached={pill.IsAttachedToVisualTree()}, " +
                    $"samePill={ReferenceEquals(mounted,pill)}, exactTop={ReferenceEquals(TopLevel.GetTopLevel(pill),window)}, " +
                    $"inlineMember={block.Inlines?.OfType<InlineUIContainer>().Any(slot => ReferenceEquals(slot.Child,pill)) == true}, " +
                    $"sameOwner={ReferenceEquals(owner,actualTurn)}, sameRecord={ReferenceEquals(owner?.Record,initialRecord)}, " +
                    $"sameRaw={block.ChatPlainText == raw}, sameThread={vm.ActiveThread?.ThreadId == recorded.ThreadId}, " +
                    $"findOpen={vm.IsThreadFindOpen}, exactMatch={Equals(found,app)}, lexicalGrant={lexical is not null}, lexicalOwns={owns?.Invoke()}, " +
                    $"requested={string.Join("|",requested)}, verified={string.Join("|",verified.Select(item => $"{item.Path};identity={item.Identity};checkout={item.Checkout};roots={string.Join(",",item.Roots)}"))}, " +
                    $"inspectorFile={vm.ActiveInspectorFile?.FullPath}, openFiles={string.Join("|",vm.OpenFiles.Select(file => file.FullPath))}, " +
                    $"viewerVisible={vm.IsFileViewerVisible}, attachmentFeedback={vm.AttachmentFeedback}, fileText={vm.InspectorFileText}, rowsVisible={sourceRows.IsEffectivelyVisible}, rows={rows}");
            }
            LogClickState("before-Find-close");
            vm.CloseThreadFindCommand.Execute(null);
            WaitFor(() => !vm.IsThreadFindOpen && !field.IsEffectivelyVisible &&
                messageScroll.IsHitTestVisible && messageScroll.Bounds == beforeFindBounds &&
                messageScroll.Viewport == beforeFindViewport &&
                messageScroll.TranslatePoint(new Point(0, 0), window) == beforeFindPosition &&
                ReferenceEquals(Pill(block), pill) && ReferenceEquals(block.DataContext, actualTurn) &&
                ReferenceEquals(actualTurn.Record, initialRecord) && block.ChatPlainText == raw,
                "actual Find close restores the exact pre-Find arranged viewport and same mounted authored owner");
            Console.WriteLine($"native authored file code returned viewport: bounds={messageScroll.Bounds}, viewport={messageScroll.Viewport}, " +
                $"position={messageScroll.TranslatePoint(new Point(0, 0), window)}, exact pre-Find geometry restored");
            Require(requested.Count == 0 && vm.OpenFiles.Count == 0, "copy and Find do not read or open recorded file");
            await clipboard.SetTextAsync(sentinel);
            LogClickState("after-Find-close-before-press");
            EventHandler<RoutedEventArgs> observeClick = (_, args) =>
            {
                clickCount++;
                LogClickState("real-routed-click", args);
            };
            void ObservePointer(string observer, PointerEventArgs args)
            {
                var point = args.GetPosition(window);
                var hit = window.InputHitTest(point) as Visual;
                var properties = args.GetCurrentPoint(window).Properties;
                Console.WriteLine($"native authored file code pointer diagnostic: observer={observer}, event={args.RoutedEvent.Name}, " +
                    $"route={args.Route}, handled={args.Handled}, pointer={args.Pointer.Id}, type={args.Pointer.Type}, " +
                    $"point={point}, kind={properties.PointerUpdateKind}, left={properties.IsLeftButtonPressed}, modifiers={args.KeyModifiers}, " +
                    $"source={HitChain(args.Source as Visual)}, hit={HitChain(hit)}, capture={HitChain(args.Pointer.Captured as Visual)}, " +
                    $"pillPressed={pill!.IsPressed}, pillOver={pill.IsPointerOver}, pillFocused={pill.IsFocused}, " +
                    $"focus={HitChain(window.FocusManager?.GetFocusedElement() as Visual)}");
            }
            EventHandler<PointerPressedEventArgs> rootDown = (_, args) => ObservePointer("window", args);
            EventHandler<PointerReleasedEventArgs> rootUp = (_, args) => ObservePointer("window", args);
            IPointer? actualPillPointer = null;
            int actualPillDown = 0, actualPillUp = 0;
            bool ActualPillSource(object? source) => source is Visual visual &&
                (ReferenceEquals(visual, pill) || pill!.IsVisualAncestorOf(visual));
            EventHandler<PointerPressedEventArgs> pillDown = (_, args) =>
            {
                ObservePointer("pill", args);
                if (args.Route == RoutingStrategies.Tunnel && ActualPillSource(args.Source) &&
                    args.GetCurrentPoint(window).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed &&
                    args.KeyModifiers == KeyModifiers.None && args.Pointer.Type == PointerType.Mouse)
                {
                    actualPillPointer = args.Pointer;
                    actualPillDown++;
                }
            };
            EventHandler<PointerReleasedEventArgs> pillUp = (_, args) =>
            {
                ObservePointer("pill", args);
                if (args.Route == RoutingStrategies.Tunnel && ReferenceEquals(args.Pointer, actualPillPointer) &&
                    ActualPillSource(args.Source) && args.InitialPressMouseButton == MouseButton.Left &&
                    args.KeyModifiers == KeyModifiers.None)
                    actualPillUp++;
            };
            pill!.AddHandler(Button.ClickEvent, observeClick, RoutingStrategies.Bubble, handledEventsToo: true);
            window.AddHandler(InputElement.PointerPressedEvent, rootDown, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            window.AddHandler(InputElement.PointerReleasedEvent, rootUp, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            pill.AddHandler(InputElement.PointerPressedEvent, pillDown, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            pill.AddHandler(InputElement.PointerReleasedEvent, pillUp, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
            try
            {
                Press(pill);
                LogClickState("after-physical-press");
                Require(actualPillDown == 1 && actualPillUp == 1 && clickCount == 1,
                    "actual same native pill receives exactly one physical unmodified paired press/release and click");
                try
                {
                    WaitFor(() => vm.ActiveInspectorFile?.FullPath == source && vm.IsFileViewerVisible &&
                        vm.InspectorFileText.Contains("const fromRecordedFile = 42;", StringComparison.Ordinal) &&
                        sourceRows.GetVisualDescendants().OfType<FindTextBlock>().Any(row => row.IsEffectivelyVisible && row.Text == "const fromRecordedFile = 42;"),
                        "actual physical authored file pill opens exact source in native Inspector");
                }
                catch (InvalidOperationException)
                {
                    LogClickState("after-exact-open-timeout");
                    throw;
                }
            }
            finally
            {
                pill.RemoveHandler(Button.ClickEvent, observeClick);
                window.RemoveHandler(InputElement.PointerPressedEvent, rootDown);
                window.RemoveHandler(InputElement.PointerReleasedEvent, rootUp);
                pill.RemoveHandler(InputElement.PointerPressedEvent, pillDown);
                pill.RemoveHandler(InputElement.PointerReleasedEvent, pillUp);
            }
            Require(requested.SequenceEqual([source]) && verified is [var one] && one.Path == source && one.Identity is not null &&
                one.Checkout == root && one.Roots.SequenceEqual([root]) && vm.OpenFiles.Count == 1 &&
                launched.Count == 0 && await clipboard.TryGetTextAsync() == sentinel && Unchanged(),
                "only the existing real local verifier and exact root-bound Inspector route were invoked");

            var dragBlock = Switch(drag, "Read `src/app.ts` now.");
            Require(Pill(dragBlock) is { IsEffectivelyEnabled: true } && LayoutSource(dragBlock) == "Read \uFFFC now.",
                "new exact owned file pill is mounted in adjacent ordinary prose");
            await clipboard.SetTextAsync(sentinel);
            LogTextPoint(dragBlock, 0, "drag-before-neutral");
            LogTextPoint(dragBlock, 9, "drag-before-neutral");
            MoveNeutral(dragBlock);
            dragBlock.BringIntoView();
            var from = AwaitOrdinaryPoint(dragBlock, 0);
            var to = AwaitOrdinaryPoint(dragBlock, 9);
            Require(ReferenceEquals(window.InputHitTest(from), dragBlock) && ReferenceEquals(window.InputHitTest(to), dragBlock),
                "physical drag begins and ends on ordinary prose, not pill");
            window.MouseMove(from); window.MouseDown(from, MouseButton.Left);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton); window.MouseUp(to, MouseButton.Left);
            Pump(80);
            Require(dragBlock.IsFocused && Math.Min(dragBlock.SelectionStart, dragBlock.SelectionEnd) == 0 &&
                Math.Max(dragBlock.SelectionStart, dragBlock.SelectionEnd) == 9, "actual drag selects exact projected file pill and adjacent text");
            PressKey(Key.C, PhysicalKey.C, mod);
            Require(await clipboard.TryGetTextAsync() == "Read `src/app.ts` no" && requested.Count == 1 && Unchanged(),
                "actual physical cross-pill drag copies raw authored spelling plus adjacent prose, no open");

            var unlistedBlock = Switch(unlisted, raw);
            await clipboard.SetTextAsync(sentinel);
            RefuseDisabled(unlistedBlock, "app.ts", "unrecorded existing file");
            var duplicateBlock = Switch(duplicate, raw);
            RefuseDisabled(duplicateBlock, "app.ts", "duplicate recorded evidence");
            Require(requested.Count == 1 && await clipboard.TryGetTextAsync() == sentinel && Unchanged(),
                "unrecorded and duplicate visual labels never enter the verifier or copy");
            var traversalBlock = Switch(traversal, "open `../outside.ts`");
            Require(Pill(traversalBlock) is null && Displayed(traversalBlock) == "open `../outside.ts`",
                "actual traversal spelling remains raw, never constructs a file pill even with a recorded outside reference");
            var absoluteBlock = Switch(absolute, "open `/fixture/absolute.ts`");
            Require(Pill(absoluteBlock) is null && Displayed(absoluteBlock) == "open `/fixture/absolute.ts`",
                "actual absolute spelling remains raw with no new authority");
            var mixedBlock = Switch(mixed, "~~gone~~ then `src/app.ts`");
            Require(Pill(mixedBlock) is null && Displayed(mixedBlock) == "gone then `src/app.ts`" &&
                mixedBlock.Inlines?.OfType<Run>().Any(run => run.Text == "gone") == true && requested.Count == 1 && Unchanged(),
                "existing authored strike plus code remains the prior independent raw/strike projection");

            var symlinkBlock = Switch(symlink, "open `src/link.ts`");
            var symlinkButton = Pill(symlinkBlock);
            Require(symlinkButton is { IsEffectivelyEnabled: true } && AutomationProperties.GetName(symlinkButton) == "link.ts",
                "recorded symlink spelling is only a lexical grant before explicit verifier");
            Press(symlinkButton!);
            WaitFor(() => verified.Count == 2 && verified[^1].Path == linkPath && verified[^1].Identity is null,
                "existing real verifier refuses recorded symlink after explicit click");
            Require(!vm.OpenFiles.Any(file => file.FullPath == linkPath || file.FullPath == outside) && launched.Count == 0,
                "symlink cannot open either target or outside file");

            var lateBlock = Switch(late, "open `src/late.ts`");
            var stale = Pill(lateBlock)!;
            Require(stale.IsEffectivelyEnabled, "actual recorded late file initially has exact mounted owner");
            Press(stale);
            WaitFor(() => verified.Count == 3 && verified[^1].Path == latePath && verified[^1].Identity is not null,
                "real late file identity checked but existing callback held");
            Switch(unlisted, raw);
            release.TrySetResult(); Pump(250);
            stale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(100);
            Require(requested.Count == 3 && !vm.OpenFiles.Any(file => file.FullPath == latePath) &&
                vm.ActiveThread?.ThreadId == unlisted.ThreadId && launched.Count == 0 &&
                await clipboard.TryGetTextAsync() == sentinel && Unchanged(),
                "old mounted or retired click after same-checkout peer switch cannot reopen or add a verifier call");

            bool Unchanged() => File.ReadAllText(source) == authored && File.ReadAllText(outside) == "outside forbidden source\n" &&
                File.ReadAllText(latePath) == "const late = 1;\n" &&
                new[] { recorded, drag, unlisted, duplicate, symlink, late, traversal, absolute, mixed }.All(owner =>
                    store.GetThread(owner.ThreadId)?.Turns.Count == 1 &&
                    store.ReadComposerDraft(owner.ThreadId) == "Draft:" + owner.Title) && store.ReadComposerQueue().Count == 0;
            void RefuseDisabled(FindTextBlock owner, string name, string reason)
            {
                var disabled = Pill(owner);
                Require(disabled is { IsEffectivelyVisible: true, IsEffectivelyEnabled: false } &&
                    AutomationProperties.GetName(disabled) == name && disabled.ContextMenu is null,
                    "actual " + reason + " displays same inert basename without a file grant");
                var at = Center(disabled!, window);
                Require(window.InputHitTest(at) is Visual hit && (ReferenceEquals(owner, hit) || owner.IsVisualAncestorOf(hit)),
                    "actual pointer position belongs to the inert authored text");
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left); Pump(90);
                disabled!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(65);
                Require(requested.Count == 1 && !vm.OpenFiles.Any(file => file.FullPath == linkPath || file.FullPath == latePath),
                    "actual inert click and forced stale notification cannot request file");
            }
            FindTextBlock Switch(ThreadRecord next, string text)
            {
                vm.ActiveThread = store.GetThread(next.ThreadId);
                return Bubble(next, text);
            }
            FindTextBlock Bubble(ThreadRecord owner, string text)
            {
                FindTextBlock? block = null;
                WaitFor(() => vm.ActiveThread?.ThreadId == owner.ThreadId && (block = timeline.GetVisualDescendants().OfType<FindTextBlock>().
                    SingleOrDefault(item => item.IsEffectivelyVisible && item.Bounds is { Width: > 0, Height: > 0 } &&
                        item.Classes.Contains("sentMessageProse") && item.ChatPlainText == text &&
                        item.DataContext is ChatTurnViewModel turn && turn.Record.TurnId == owner.Turns[0].TurnId)) is not null,
                    "actual native authored bubble mounts current exact thread/turn/source");
                return block!;
            }
            void PressKey(Key key, PhysicalKey physical, RawInputModifiers modifiers)
            {
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null); Pump(90);
            }
            Point TextPoint(FindTextBlock text, int offset)
            {
                var caret = text.TextLayout.HitTestTextPosition(offset);
                return text.TranslatePoint(new Point(text.Padding.Left + caret.Left + (offset == 0 ? 1 : -.5),
                    text.Padding.Top + caret.Center.Y), window) ?? throw new InvalidOperationException("Detached native prose");
            }
            string HitChain(Visual? visual) => visual is null ? "<none>" :
                string.Join(" > ", visual.GetVisualAncestors().Prepend(visual).Select(ancestor =>
                    $"{ancestor.GetType().Name}#{(ancestor as Control)?.Name}[{ancestor.Bounds}]"));
            void LogTextPoint(FindTextBlock text, int offset, string phase)
            {
                var caret = text.TextLayout.HitTestTextPosition(offset);
                var point = text.TranslatePoint(new Point(text.Padding.Left + caret.Left + (offset == 0 ? 1 : -.5),
                    text.Padding.Top + caret.Center.Y), window);
                var hit = point is { } at ? window.InputHitTest(at) as Visual : null;
                var scroll = timeline.FindControl<ScrollViewer>("MessageScroll");
                var turns = timeline.FindControl<ItemsControl>("TurnList");
                var opening = timeline.FindControl<Grid>("ConversationOpening");
                Console.WriteLine($"native authored file code opening diagnostic: phase={phase}, " +
                    $"scrollHit={scroll?.IsHitTestVisible}, scrollOpacity={scroll?.Opacity}, scrollOffset={scroll?.Offset}, " +
                    $"scrollViewport={scroll?.Viewport}, scrollBounds={scroll?.Bounds}, turnListVisible={turns?.IsVisible}, " +
                    $"turnListBounds={turns?.Bounds}, skeletonVisible={opening?.IsVisible}");
                Console.WriteLine($"native authored file code physical text diagnostic: phase={phase}, offset={offset}, caret={caret}, point={point}, " +
                    $"bounds={text.Bounds}, attached={text.IsAttachedToVisualTree()}, visible={text.IsEffectivelyVisible}, " +
                    $"layout={text.TextLayout.Width}x{text.TextLayout.Height}, owner={(text.DataContext as ChatTurnViewModel)?.Record.TurnId}, " +
                    $"actualHit={HitChain(hit)}, expectedOwner={HitChain(text)}");
            }
            void MoveNeutral(FindTextBlock target)
            {
                // Physical movement away from the actual authored target.
                // A transparent blank point legitimately has no InputHitTest hit.
                // This is only settling/diagnostic; the exact text hit below
                // remains mandatory, regardless of whether a neutral point exists.
                var candidates = new List<Point>();
                foreach (var x in new[] { .1, .5, .9 })
                foreach (var y in new[] { .1, .5, .9 })
                    if (panel.TranslatePoint(new Point(panel.Bounds.Width * x, panel.Bounds.Height * y), window) is { } p)
                        candidates.Add(p);
                candidates.AddRange([new Point(3, 3), new Point(10, 10), new Point(20, 10),
                    new Point(window.Bounds.Width - 3, 3), new Point(3, window.Bounds.Height - 3)]);
                foreach (var candidate in candidates)
                {
                    if (candidate.X <= 0 || candidate.Y <= 0 || candidate.X >= window.Bounds.Width ||
                        candidate.Y >= window.Bounds.Height) continue;
                    var hit = window.InputHitTest(candidate) as Visual;
                    Console.WriteLine($"native authored file code neutral diagnostic: point={candidate}, hit={HitChain(hit)}");
                    if (hit is not null && (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit) ||
                        hit.GetVisualAncestors().Prepend(hit).Any(ancestor => ancestor is Button or FindTextBlock ||
                            ancestor is Control control && ToolTip.GetTip(control) is not null))) continue;
                    window.MouseMove(candidate); Pump(520);
                    return;
                }
                Console.WriteLine("native authored file code neutral diagnostic: no non-target candidate, proceeding only under original exact physical hit gate");
                Pump(520);
            }
            Point AwaitOrdinaryPoint(FindTextBlock text, int offset)
            {
                Point? result = null;
                try
                {
                    WaitFor(() =>
                    {
                        if (!text.IsAttachedToVisualTree() || !text.IsEffectivelyVisible ||
                            text.Bounds is not { Width: > 0, Height: > 0 }) return false;
                        var point = TextPoint(text, offset);
                        if (!ReferenceEquals(window.InputHitTest(point), text)) return false;
                        result = point;
                        return true;
                    }, "actual physical point owns ordinary native text");
                    return result!.Value;
                }
                catch (InvalidOperationException)
                {
                    LogTextPoint(text, offset, "after-exact-hit-timeout");
                    throw;
                }
            }
            void PressText(FindTextBlock text, int offset)
            {
                LogTextPoint(text, offset, "before-neutral");
                MoveNeutral(text);
                text.BringIntoView();
                LogTextPoint(text, offset, "after-neutral-before-wait");
                var at = AwaitOrdinaryPoint(text, offset);
                LogTextPoint(text, offset, "exact-hit-after-wait");
                Require(ReferenceEquals(window.InputHitTest(at), text), "actual physical point owns ordinary native text");
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left); Pump(90);
            }
            void Press(Button button)
            {
                Point? at = null;
                WaitFor(() =>
                {
                    if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || button.Bounds.Width <= 0) return false;
                    foreach (var y in new[] { .5, .25, .75 })
                    foreach (var x in new[] { .5, .25, .75 })
                        if (button.TranslatePoint(new Point(button.Bounds.Width*x, button.Bounds.Height*y), window) is { } point &&
                            window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)))
                        { at = point; return true; }
                    return false;
                }, "actual recorded native file pill owns physical pointer hit");
                void LogPointerStep(string phase)
                {
                    if (!ReferenceEquals(button, pill)) return;
                    Console.WriteLine($"native authored file code pointer step: phase={phase}, point={at}, " +
                        $"hit={HitChain(window.InputHitTest(at!.Value) as Visual)}, pillBounds={button.Bounds}, " +
                        $"pillPressed={button.IsPressed}, pillOver={button.IsPointerOver}, pillFocused={button.IsFocused}, " +
                        $"focus={HitChain(window.FocusManager?.GetFocusedElement() as Visual)}");
                }
                LogPointerStep("before-move");
                window.MouseMove(at!.Value);
                Pump(80);
                LogPointerStep("after-move-before-down");
                Require(window.InputHitTest(at.Value) is Visual movedHit &&
                    (ReferenceEquals(movedHit, button) || button.IsVisualAncestorOf(movedHit)),
                    "actual post-move physical point still belongs to the same mounted file pill");
                window.MouseDown(at.Value, MouseButton.Left);
                LogPointerStep("after-down-before-up");
                Require(window.InputHitTest(at.Value) is Visual heldHit &&
                    (ReferenceEquals(heldHit, button) || button.IsVisualAncestorOf(heldHit)),
                    "actual physical release point still belongs to the same mounted file pill");
                window.MouseUp(at.Value, MouseButton.Left);
                LogPointerStep("after-up-before-pump");
                Pump(120);
            }
        }
        finally
        {
            release.TrySetResult();
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        await RemoteFallback();
        Console.WriteLine("native authored file code accepted: recorded local actual Inspector open, exact raw copy and Find, unrecorded duplicate symlink stale remote refusal");

        ThreadRecord Create(string title, string message, IReadOnlyList<InlineFileReference> files)
        {
            var thread = store.CreateThread(project, "Fixture", title, Selection);
            store.AppendTurn(thread.ThreadId, message, "Independent inert answer.", Selection, files: files);
            store.WriteComposerDraft(thread.ThreadId, "Draft:" + title);
            return store.GetThread(thread.ThreadId)!;
        }
        async Task<string?> Observe(string path, string checkout, IReadOnlyList<string> roots, CancellationToken token)
        {
            requested.Add(path);
            var identity = await originalVerifier(path, checkout, roots, token);
            verified.Add((path, identity, checkout, roots.ToArray()));
            if (path == latePath) await release.Task;
            return identity;
        }
        async Task RemoteFallback()
        {
            const string remoteProject = "remote-recorded-code-fixture";
            const string remoteHost = "offline-authored-code-fixture";
            const string remoteRoot = "/fixture/recorded-code-remote";
            var database = Path.Combine(fixture.Root.FullName, "remote.db");
            string threadId;
            using (var seed = new SqliteOrchestrationEngine(database))
            {
                seed.WriteSetting("providers.enableUpdateChecks", "false");
                seed.WriteSetting("providers.configured", "[]");
                threadId = seed.CreateThread(remoteProject, "Fixture", "Remote cached", Selection).ThreadId;
                seed.WriteSetting(ProjectConfiguration.SettingKey(remoteProject), new ProjectConfiguration { RemoteHost = remoteHost }.Serialize());
                seed.WriteSetting("project.location:" + remoteProject, remoteRoot);
                seed.WriteSetting("providers.devices", JsonSerializer.Serialize(new List<ProviderDevice> { new(remoteHost, "Fixture") },
                    LiberCodeJsonContext.Default.ListProviderDevice));
                seed.AppendTurn(threadId, raw, "Cached inert answer.", Selection,
                    files: [new("app.ts", remoteRoot + "/src/app.ts", null, "", "TS")]);
            }
            using var cached = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            // Existing production inventory-only constructor avoids SSH or checkout probes.
            var inventory = typeof(MainWindowViewModel).GetConstructors(hidden).Single(constructor =>
                constructor.GetParameters() is { Length: 7 } parameters && parameters[^1].Name == "scheduledWorker");
            var remote = (MainWindowViewModel)inventory.Invoke([cached, false, null, null, null, null, true]);
            remote.ActiveThread = remote.Threads.Single(item => item.ThreadId == threadId);
            var verifierCalls = 0;
            verifier.SetValue(remote, (Func<string, string, IReadOnlyList<string>, CancellationToken, Task<string?>>)((_, _, _, _) =>
            {
                verifierCalls++;
                return Task.FromResult<string?>(null);
            }));
            var remoteTimeline = new MessagesTimeline { DataContext = remote };
            var remoteWindow = new Window { Width = 980, Height = 640, Content = remoteTimeline, DataContext = remote };
            var remoteLaunches = new List<Uri>();
            ChatBrowserLink.SetLauncher(remoteWindow, remoteLaunches.Add);
            try
            {
                remoteWindow.Show(); remoteWindow.Activate();
                Require(remote.Projects.Single(item => item.Id == remoteProject).IsRemote && remote.ActiveThread?.ThreadId == threadId,
                    "actual persisted offline remote project and exact cached thread loaded without transport");
                var remoteScroll = remoteTimeline.FindControl<ScrollViewer>("MessageScroll")!;
                var remoteOpening = remoteTimeline.FindControl<Grid>("ConversationOpening")!;
                ChatTurnViewModel? remoteTurn = null;
                FindTextBlock? block = null;
                WaitFor(() => remoteWindow.IsActive && remoteWindow.IsVisible && remoteScroll.IsHitTestVisible &&
                    remoteScroll.Opacity == 1 && remoteScroll.Viewport is { Width: > 0, Height: > 0 } && !remoteOpening.IsVisible &&
                    remote.ActiveTurns is [var activeRemoteTurn] && (remoteTurn = activeRemoteTurn) is not null &&
                    (block = remoteTimeline.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(text =>
                        text.IsEffectivelyVisible && text.Bounds is { Width: > 0, Height: > 0 } &&
                        text.Classes.Contains("sentMessageProse") && text.ChatPlainText == raw &&
                        ReferenceEquals(text.DataContext, remoteTurn))) is not null,
                    "actual native remote cached authored bubble mounts in settled measured current timeline");
                var pill = Pill(block!);
                Require(pill is { IsEffectivelyVisible: true, IsEffectivelyEnabled: false } &&
                    Displayed(block!) == "open app.ts" && AutomationProperties.GetName(pill) == "app.ts",
                    "same stable visible remote basename is inert with no local file authority");
                var clipboard = remoteWindow.Clipboard!;
                await clipboard.SetTextAsync(sentinel);
                // Fresh transparent headless window may not initially have a
                // committed input hit scene. A physical non-target move and
                // actual render settle are legitimate; exact target hit remains required.
                foreach (var neutral in new[] { new Point(3, 3), new Point(10, 10), new Point(20, 10),
                    new Point(remoteWindow.Bounds.Width - 3, 3), new Point(3, remoteWindow.Bounds.Height - 3) })
                {
                    if (neutral.X <= 0 || neutral.Y <= 0 || neutral.X >= remoteWindow.Bounds.Width ||
                        neutral.Y >= remoteWindow.Bounds.Height) continue;
                    if (remoteWindow.InputHitTest(neutral) is Visual visual &&
                        (ReferenceEquals(visual, block) || block!.IsVisualAncestorOf(visual) ||
                            visual.GetVisualAncestors().Prepend(visual).Any(ancestor => ancestor is Button or FindTextBlock ||
                                ancestor is Control control && ToolTip.GetTip(control) is not null))) continue;
                    remoteWindow.MouseMove(neutral);
                    break;
                }
                Pump(520);
                block!.BringIntoView();
                Point? target = null;
                bool OwnsRemotePoint(Point point) => remoteWindow.IsActive && remoteScroll.IsHitTestVisible &&
                    !remoteOpening.IsVisible && remote.ActiveThread?.ThreadId == threadId &&
                    ReferenceEquals(block.DataContext, remoteTurn) && block.ChatPlainText == raw &&
                    ReferenceEquals(Pill(block), pill) && pill is { IsEffectivelyVisible: true, IsEffectivelyEnabled: false } &&
                    pill.IsAttachedToVisualTree() && ReferenceEquals(TopLevel.GetTopLevel(pill), remoteWindow) &&
                    remoteWindow.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(block, hit) || block.IsVisualAncestorOf(hit));
                try
                {
                    WaitFor(() =>
                    {
                        if (pill!.Bounds is not { Width: > 0, Height: > 0 }) return false;
                        var point = Center(pill, remoteWindow);
                        if (!OwnsRemotePoint(point)) return false;
                        target = point;
                        return true;
                    }, "actual remote pill pointer belongs to mounted inert bubble");
                }
                catch (InvalidOperationException)
                {
                    var center = Center(pill!, remoteWindow);
                    var hit = remoteWindow.InputHitTest(center) as Visual;
                    Console.WriteLine($"native authored remote pill diagnostic: center={center}, hit={hit?.GetType().Name}, " +
                        $"chain={string.Join(" > ",hit?.GetVisualAncestors().Prepend(hit).Select(ancestor => ancestor.GetType().Name) ?? [])}, " +
                        $"scrollHit={remoteScroll.IsHitTestVisible}, opacity={remoteScroll.Opacity}, viewport={remoteScroll.Viewport}, " +
                        $"skeleton={remoteOpening.IsVisible}, active={remoteWindow.IsActive}, pillBounds={pill!.Bounds}");
                    throw;
                }
                remoteWindow.MouseMove(target!.Value); Pump(80);
                Require(OwnsRemotePoint(target.Value), "actual remote inert bubble still owns physical post-move point");
                remoteWindow.MouseDown(target.Value, MouseButton.Left);
                Require(OwnsRemotePoint(target.Value), "actual remote inert bubble still owns physical release point");
                remoteWindow.MouseUp(target.Value, MouseButton.Left);
                pill!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(100);
                Require(verifierCalls == 0 && remote.OpenFiles.Count == 0 && remoteLaunches.Count == 0 &&
                    await clipboard.TryGetTextAsync() == sentinel && cached.GetThread(threadId)?.Turns.Single().UserMessage == raw,
                    "remote cached click cannot route to local verifier, open, launcher or clipboard");
            }
            finally
            {
                remoteWindow.Close();
                typeof(MainWindowViewModel).GetMethod("CloseScheduledWorkerOrchestration", hidden)!.Invoke(remote, []);
            }
        }
        static Button? Pill(FindTextBlock block) => block.Inlines?.OfType<InlineUIContainer>().Select(item => item.Child).OfType<Button>().
            SingleOrDefault(button => button.Name == "AuthoredRecordedFileCodePill");
        static string Displayed(FindTextBlock block) => block.Text ?? string.Concat(block.Inlines?.Select(inline => inline switch
        {
            Run run => run.Text,
            InlineUIContainer { Child: Button button } => AutomationProperties.GetName(button),
            _ => "\uFFFC"
        }) ?? []);
        static string LayoutSource(FindTextBlock block) => block.Text ?? string.Concat(block.Inlines?.Select(inline =>
            inline is Run run ? run.Text : "\uFFFC") ?? []);
    }
}
