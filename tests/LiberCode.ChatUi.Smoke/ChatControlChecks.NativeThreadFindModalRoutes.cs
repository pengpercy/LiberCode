using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen threadFindStore.test.ts:72, 6aec50614c0ec305: preserve Find on
    // current thread and settings/usage; close on another or absent thread.
    internal static void NativeThreadFindModalRoutes()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "find-modal-routes", query = "x", answer = "x appears once.";
        const string homeDraft = "Keep the first unsent draft.", peerDraft = "Keep the second unsent draft.";
        const string startDraft = "Keep the separate project start draft.";
        var requestedTheme = Application.Current!.RequestedThemeVariant;
        Require(requestedTheme == ThemeVariant.Light || requestedTheme == ThemeVariant.Dark,
            "the actual runner selected one concrete Light or Dark theme");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSettings([("project.location:" + project, checkout.FullName),
            ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
        store.WriteSetting(ProjectConfiguration.SettingKey(project), new ProjectConfiguration { Pinned = true }.Serialize());
        var home = store.CreateThread(project, project, "Home", Selection);
        var peer = store.CreateThread(project, project, "Peer", Selection);
        var homeTurn = store.AppendTurn(home.ThreadId, "First question.", answer, Selection);
        var peerTurn = store.AppendTurn(peer.ThreadId, "Second question.", "Separate reply.", Selection);
        store.WriteComposerDraft(home.ThreadId, homeDraft);
        store.WriteComposerDraft(peer.ThreadId, peerDraft);
        Require(store.WriteProjectComposerDraft(project, startDraft, previousRevision: null) is not null,
            "third non-thread route owns a separate durable project start draft");
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(home.ThreadId),
            IsRightPanelOpen = false, IsTerminalOpen = false, IsSidebarOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        vm.Settings.ShowSidebarUsage = true;
        var window = new MainWindow { Width = 1280, Height = 800, DataContext = vm, RequestedThemeVariant = requestedTheme };
        try
        {
            window.Show(); window.Activate(); Pump(150);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var input = composer.FindControl<TextBox>("MessageInput")!;
            var find = timeline.FindControl<TextBox>("ThreadFindField")!;
            var settings = sidebar.FindControl<Button>("SidebarSettingsButton")!;
            var start = sidebar.FindControl<Button>("NewConversationButton")!;
            // Chat draws FindSpans() backgrounds; ActiveFindOffset is an
            // additional underline used only by Files preview.
            var findSpans = typeof(FindTextBlock).GetMethod("FindSpans", hidden)!;
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            WaitFor(() => window.IsActive && input.Text == homeDraft && ThreadButton(home.ThreadId) is not null &&
                ThreadButton(peer.ThreadId) is not null && settings.IsEffectivelyVisible &&
                start.IsEffectivelyVisible && UsageButton() is not null && !vm.IsThreadFindOpen &&
                timeline.GetVisualDescendants().OfType<FindTextBlock>().Any(block =>
                    block.IsEffectivelyVisible && (block.Text ?? block.Inlines?.Text) == answer),
                "real home transcript and both sidebar thread destinations are mounted");
            OpenFind();
            VerifyLiveThemeFlip();
            Console.WriteLine("native thread Find modal routes preflight: physical Find typed x, actual home hit and both owned thread destinations mounted");

            // Selecting the current real row again is still the same route.
            Click(window, ThreadButton(home.ThreadId)!);
            AwaitFind("same real thread route leaves original Find and active hit intact");
            WaitFor(() => PaintedWarningPixels() > 1, "the actual same-thread match stays painted after row reselection");

            // The native counterpart of modalPage=true is an actual owned
            // Settings window. Usage has a distinct physical sidebar entry
            // and selects its real AccountUsageSettingsView in that window.
            VisitSettings(settings, usage: false);
            VisitSettings(UsageButton()!, usage: true);
            Require(SameFind() && Original(), "both actual Settings and Usage visits leave the same home Find and original bytes");

            Click(window, ThreadButton(peer.ThreadId)!);
            WaitFor(() => vm.ActiveThread?.ThreadId == peer.ThreadId && input.Text == peerDraft &&
                !vm.IsThreadFindOpen && !find.IsEffectivelyVisible && vm.ThreadFindQuery == "" &&
                vm.ActiveThreadFindHit is null && !vm.IsThreadFindPending,
                "actual other thread route closes and clears Find");
            Require(Original(), "switching the real thread does not submit or mutate either conversation");
            Click(window, ThreadButton(home.ThreadId)!);
            WaitFor(() => vm.ActiveThread?.ThreadId == home.ThreadId && input.Text == homeDraft &&
                !vm.IsThreadFindOpen && !find.IsEffectivelyVisible,
                "return to the original thread, with no incorrectly restored stale Find");
            // The actual sidebar pointer normally stays on the row after a
            // click. Move it to an inert, non-tooltip title-bar surface before
            // the second keyboard Find gesture. The diagnostic run confirmed
            // that the delayed sidebar hover tooltip obscures the returned
            // glyph, not that the transcript failed to reveal or paint it.
            MovePointerOffSidebarHover();
            // Search itself must reveal the exact new x match before sampling.
            OpenFind(verifyInitialBaseline: false);

            Click(window, start);
            WaitFor(() => vm.ActiveThread is null && vm.IsProjectDraftOpen && vm.DraftProject?.Id == project &&
                input.Text == startDraft && composer.FindControl<Button>("DraftProjectTrigger") is { IsEffectivelyVisible: true } &&
                !vm.IsThreadFindOpen && !find.IsEffectivelyVisible && vm.ThreadFindQuery == "" &&
                vm.ActiveThreadFindHit is null && !vm.IsThreadFindPending,
                "real one-project New Conversation route has no thread and clears Find");
            Require(Original() && window.OwnedWindows.All(child => !child.IsVisible),
                "all route vectors preserve both stored turns and all three drafts, with no sends or new thread");
            Console.WriteLine("native thread Find modal routes accepted: exact x survives current thread, actual Settings and Usage; peer and no-thread draft routes close and clear Find; persisted turns and drafts unchanged");

            Button? ThreadButton(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Height > 0 &&
                button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
            Button? UsageButton() => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Height > 0 &&
                ReferenceEquals(button.Command, vm.ShowToolCommand) && button.CommandParameter is string tool && tool == "用量");
            SettingsWindow[] SettingsWindows() => window.OwnedWindows.OfType<SettingsWindow>()
                .Where(child => child.IsVisible).ToArray();
            void VisitSettings(Button button, bool usage)
            {
                Click(window, button);
                WaitFor(() => vm.IsSettingsOpen && SettingsWindows() is { Length: 1 } windows &&
                    windows[0].IsEffectivelyVisible && ReferenceEquals(windows[0].DataContext, vm.Settings) &&
                    (!usage || vm.Settings.SelectedPage?.Name == "Usage" &&
                     windows[0].GetVisualDescendants().OfType<AccountUsageSettingsView>().Any(view => view.IsEffectivelyVisible)),
                    usage ? "real native Usage page is actually mounted in owned Settings window" :
                        "real native Settings window is actually visible");
                Require(vm.ActiveThread?.ThreadId == home.ThreadId && vm.IsThreadFindOpen &&
                    vm.ThreadFindQuery == query && vm.ActiveThreadFindHit is { TurnId: var id, IsUser: false, Offset: 0 } &&
                    id == homeTurn.TurnId && Original(), "modal route preserves exact query and hit while open");
                SettingsWindows().Single().Close();
                WaitFor(() => !vm.IsSettingsOpen && SettingsWindows().Length == 0 && window.IsActive && SameFind(),
                    "closing real modal returns to still-highlighted original Find");
                WaitFor(() => PaintedWarningPixels() > 1, "returning from the actual modal restores the rendered Find pixels");
            }
            FindTextBlock? HomeReply() => timeline.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(block =>
                block.IsEffectivelyVisible && (block.Text ?? block.Inlines?.Text) == answer &&
                block.FindAncestorOfType<MarkdownBody>() is { Name: "SettledAssistantMessage" } body &&
                body.SourceText == answer && body.Turn?.Record.TurnId == homeTurn.TurnId);

            bool SameFind() => vm.ActiveThread?.ThreadId == home.ThreadId && vm.IsThreadFindOpen &&
                find.IsEffectivelyVisible && find.Text == query && vm.ThreadFindQuery == query &&
                vm.ThreadFindCount == "1/1" && !vm.IsThreadFindPending &&
                vm.ActiveThreadFindHit is { TurnId: var id, IsUser: false, Occurrence: 0, Offset: 0 } &&
                id == homeTurn.TurnId && HomeReply() is { } block &&
                block.FindQuery == query && ChatSpans(block).SequenceEqual(new[] { (0, 1) }) &&
                block.TextLayout.HitTestTextRange(0, 1).Any(rect => rect.Width > 0 && rect.Height > 0);

            // Sample only interior pixels in the exact measured x glyph
            // range, using the actual mounted and visibly hit-tested reply.
            int PaintedWarningPixels(ThemeVariant? expectedVariant = null)
            {
                var block = HomeReply() ?? throw new InvalidOperationException("missing mounted exact Markdown owner");
                var theme = block.ActualThemeVariant;
                var expected = Color.Parse(theme == ThemeVariant.Dark ? "#443322" : "#FFF2DC");
                Require(theme == (expectedVariant ?? requestedTheme) &&
                    block.TryFindResource("WarningSurfaceBrush", theme, out var resource) &&
                    resource is ISolidColorBrush localBrush && localBrush.Color == expected &&
                    Application.Current!.TryFindResource("WarningSurfaceBrush", theme, out var appResource) &&
                    appResource is ISolidColorBrush appBrush && appBrush.Color == expected,
                    "real mounted control and actual application resolve the exact requested theme token");
                var rect = block.TextLayout.HitTestTextRange(0, 1).Single(r => r.Width > 0 && r.Height > 0);
                var topLeft = block.TranslatePoint(new Point(rect.X + block.Padding.Left, rect.Y + block.Padding.Top), window);
                var bottomRight = block.TranslatePoint(new Point(rect.Right + block.Padding.Left, rect.Bottom + block.Padding.Top), window);
                Require(topLeft is { } && bottomRight is { }, "measured x range translates to the actual window");
                var first = topLeft!.Value;
                var last = bottomRight!.Value;
                var center = new Point((first.X + last.X) / 2, (first.Y + last.Y) / 2);
                Require(window.InputHitTest(center) is Visual hit && (ReferenceEquals(hit, block) || block.IsVisualAncestorOf(hit)),
                    "sampled glyph region is visibly owned by the actual home reply");
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no native rendered frame");
                using var bytes = new MemoryStream();
                frame.Save(bytes, PngBitmapEncoderOptions.Default);
                using var pixels = SKBitmap.Decode(bytes.ToArray()) ?? throw new InvalidOperationException("no native rendered pixels");
                var scaleX = pixels.Width / window.ClientSize.Width;
                var scaleY = pixels.Height / window.ClientSize.Height;
                var left = (int)Math.Ceiling(first.X * scaleX) + 1;
                var right = (int)Math.Floor(last.X * scaleX) - 1;
                var top = (int)Math.Ceiling(first.Y * scaleY) + 1;
                var bottom = (int)Math.Floor(last.Y * scaleY) - 1;
                Require(left >= 0 && top >= 0 && right < pixels.Width && bottom < pixels.Height &&
                    right > left && bottom > top, "the interior measured glyph rectangle has real in-frame sample pixels");
                var color = new SKColor(expected.R, expected.G, expected.B, expected.A);
                var count = 0;
                for (var y = top; y <= bottom; y++)
                    for (var x = left; x <= right; x++)
                        if (pixels.GetPixel(x, y) == color) count++;
                return count;
            }
            Point? GlyphCenter(FindTextBlock? block)
            {
                if (block is null) return null;
                var rect = block.TextLayout.HitTestTextRange(0, 1).SingleOrDefault(r => r.Width > 0 && r.Height > 0);
                return rect.Width > 0 && rect.Height > 0
                    ? block.TranslatePoint(new Point(rect.Center.X + block.Padding.Left, rect.Center.Y + block.Padding.Top), window)
                    : null;
            }

            bool GlyphIsHitOwned() => HomeReply() is { } block && GlyphCenter(block) is { } center &&
                window.InputHitTest(center) is Visual hit && (ReferenceEquals(hit, block) || block.IsVisualAncestorOf(hit));

            void MovePointerOffSidebarHover()
            {
                var header = window.FindControl<Grid>("AppUpdateToolbarAnchor")!;
                Require(header.IsEffectivelyVisible && header.Bounds.Width > 0 && header.Bounds.Height > 0,
                    "actual workspace header is mounted before moving away from sidebar hover");
                Point? neutral = null;
                Border? owner = null;
                // Use existing title-bar background (not a button or resize
                // handle); exclude any target/ancestor with a tooltip.
                foreach (var fraction in new[] { .5, .6, .4, .7, .3 })
                {
                    if (header.TranslatePoint(new Point(header.Bounds.Width * fraction, header.Bounds.Height / 2), window) is not { } point ||
                        window.InputHitTest(point) is not Border hit || !hit.IsEffectivelyVisible ||
                        WindowDecorationProperties.GetElementRole(hit) != WindowDecorationsElementRole.TitleBar ||
                        hit.Background is null || ToolTip.GetTip(hit) is not null ||
                        hit.GetVisualAncestors().OfType<Control>().Any(control => ToolTip.GetTip(control) is not null)) continue;
                    neutral = point;
                    owner = hit;
                    break;
                }
                Require(neutral is not null && owner is not null, "actual neutral title-bar background is visible and hit-owned, without a tooltip");
                var location = neutral!.Value;
                window.MouseMove(location);
                WaitFor(() => ReferenceEquals(window.InputHitTest(location), owner) && owner!.IsPointerOver &&
                    !window.GetVisualDescendants().OfType<ToolTip>().Any(tip => tip.IsEffectivelyVisible && tip.Classes.Contains(":open")) &&
                    ThreadButton(home.ThreadId) is { } homeRow && !ToolTip.GetIsOpen(homeRow),
                    "real pointer leaves sidebar hover and the actual tooltip overlay is closed");
                Require(vm.ActiveThread?.ThreadId == home.ThreadId && !vm.IsThreadFindOpen &&
                    vm.ThreadFindQuery == "" && vm.ActiveThreadFindHit is null && Original(),
                    "neutral pointer movement changes neither route nor persisted conversation, and Find remains fresh");
                Console.WriteLine("native thread Find returned hover cleared: real pointer on non-tooltip title-bar background, no open sidebar tooltip, original route and data unchanged");
            }

            // Failure-only, disposable-fixture diagnostics: never change the
            // viewport, focus, input, resources, acceptance predicate or route.
            void DescribeReturnedGlyphFailure()
            {
                var block = HomeReply();
                var center = GlyphCenter(block);
                var rawHit = center is { } location ? window.InputHitTest(location) as Visual : null;
                var scroll = timeline.FindControl<ScrollViewer>("MessageScroll");
                var turns = timeline.FindControl<ItemsControl>("TurnList");
                var skeleton = timeline.FindControl<Grid>("ConversationOpening");
                var openingExtent = timeline.FindControl<Border>("ConversationOpeningExtent");
                var viewport = scroll?.GetVisualDescendants().OfType<ScrollContentPresenter>()
                    .FirstOrDefault(presenter => ReferenceEquals(presenter.FindAncestorOfType<ScrollViewer>(), scroll));
                Console.WriteLine($"native thread Find returned glyph detail: center={center} active={window.IsActive} sameFind={SameFind()} hitOwner={block is not null && rawHit is not null && (ReferenceEquals(rawHit, block) || block.IsVisualAncestorOf(rawHit))} " +
                    $"hitIsBlockAncestor={block is not null && rawHit is not null && rawHit.IsVisualAncestorOf(block)} " +
                    $"scrollOffset={scroll?.Offset} viewportSize={scroll?.Viewport} extent={scroll?.Extent} " +
                    $"openingThread={ReadTimelineState("_openingThreadId")} presentation={ReadTimelineState("_conversationPresentation")} " +
                    $"jumpIndex={ReadTimelineState("_jumpIndex")} jumpIsFind={ReadTimelineState("_jumpIsThreadFind")} scrollAnimating={ReadTimelineState("_scrollAnimating")}");
                Console.WriteLine($"native thread Find returned layout: scroll={Describe(scroll)} turns={Describe(turns)} skeleton={Describe(skeleton)} openingExtent={Describe(openingExtent)} viewport={Describe(viewport)}");
                Console.WriteLine("native thread Find returned glyph chain: " + Chain(block));
                Console.WriteLine("native thread Find returned hit chain: " + Chain(rawHit));
                if (block is null || center is null) return;
                var range = block.TextLayout.HitTestTextRange(0, 1).Single(r => r.Width > 0 && r.Height > 0);
                var localStart = new Point(range.Left + block.Padding.Left, range.Top + block.Padding.Top);
                var localEnd = new Point(range.Right + block.Padding.Left, range.Bottom + block.Padding.Top);
                Console.WriteLine($"native thread Find returned glyph geometry: range={range} localStart={localStart} localEnd={localEnd} " +
                    $"viewportStart={(viewport is null ? null : block.TranslatePoint(localStart, viewport))} " +
                    $"viewportEnd={(viewport is null ? null : block.TranslatePoint(localEnd, viewport))} " +
                    $"windowStart={block.TranslatePoint(localStart, window)} windowEnd={block.TranslatePoint(localEnd, window)}");
                // Independent framebuffer diagnostic, even when pointer ownership
                // failed. This is deliberately not a substitute for the gate.
                var first = block.TranslatePoint(localStart, window);
                var last = block.TranslatePoint(localEnd, window);
                if (first is null || last is null) return;
                using var frame = window.CaptureRenderedFrame();
                if (frame is null) { Console.WriteLine("native thread Find returned pixel diagnostic: no frame"); return; }
                using var bytes = new MemoryStream();
                frame.Save(bytes, PngBitmapEncoderOptions.Default);
                using var pixels = SKBitmap.Decode(bytes.ToArray());
                if (pixels is null) { Console.WriteLine("native thread Find returned pixel diagnostic: no pixels"); return; }
                var scaleX = pixels.Width / window.ClientSize.Width;
                var scaleY = pixels.Height / window.ClientSize.Height;
                var left = (int)Math.Ceiling(first.Value.X * scaleX) + 1;
                var right = (int)Math.Floor(last.Value.X * scaleX) - 1;
                var top = (int)Math.Ceiling(first.Value.Y * scaleY) + 1;
                var bottom = (int)Math.Floor(last.Value.Y * scaleY) - 1;
                if (left < 0 || top < 0 || right >= pixels.Width || bottom >= pixels.Height || right <= left || bottom <= top)
                {
                    Console.WriteLine($"native thread Find returned pixel diagnostic: sample outside frame [{left},{top}..{right},{bottom}] frame={pixels.Width}x{pixels.Height}");
                    return;
                }
                var expected = Color.Parse(block.ActualThemeVariant == ThemeVariant.Dark ? "#443322" : "#FFF2DC");
                var expectedColor = new SKColor(expected.R, expected.G, expected.B, expected.A);
                var counts = new Dictionary<SKColor, int>();
                for (var y = top; y <= bottom; y++)
                    for (var x = left; x <= right; x++)
                    {
                        var color = pixels.GetPixel(x, y);
                        counts[color] = counts.GetValueOrDefault(color) + 1;
                    }
                Console.WriteLine($"native thread Find returned pixel diagnostic: expected={expectedColor} count={counts.GetValueOrDefault(expectedColor)} total={counts.Values.Sum()} colors=" +
                    string.Join(",", counts.OrderByDescending(pair => pair.Value).Take(4).Select(pair => $"{pair.Key}:{pair.Value}")));

                object? ReadTimelineState(string name) => typeof(MessagesTimeline).GetField(name, hidden)?.GetValue(timeline);
                string Chain(Visual? visual) => visual is null ? "<null>" : string.Join(" <- ",
                    new[] { visual }.Concat(visual.GetVisualAncestors()).Select(Describe));
                string Describe(Visual? visual)
                {
                    if (visual is null) return "<null>";
                    var control = visual as Control;
                    var element = visual as InputElement;
                    var background = visual is Border border && border.Background is ISolidColorBrush brush ? brush.Color.ToString() : "-";
                    return $"{visual.GetType().Name}#{control?.Name}[{(control is null ? "" : string.Join(",", control.Classes))}] " +
                        $"bounds={visual.Bounds} origin={visual.TranslatePoint(default, window)} visible={visual.IsVisible}/{visual.IsEffectivelyVisible} " +
                        $"hit={element?.IsHitTestVisible} opacity={visual.Opacity} clip={visual.ClipToBounds} arranged={control?.IsArrangeValid} background={background}";
                }
            }

            void VerifyLiveThemeFlip()
            {
                var hitBefore = vm.ActiveThreadFindHit;
                var originalBlock = HomeReply()!;
                var rangeBefore = originalBlock.TextLayout.HitTestTextRange(0, 1).Single(r => r.Width > 0 && r.Height > 0);
                var other = requestedTheme == ThemeVariant.Dark ? ThemeVariant.Light : ThemeVariant.Dark;
                foreach (var variant in new[] { other, requestedTheme })
                {
                    window.RequestedThemeVariant = variant;
                    WaitFor(() => ReferenceEquals(HomeReply(), originalBlock) && originalBlock.ActualThemeVariant == variant && SameFind(),
                        "live theme flip preserves the exact mounted query, owner, VM hit and chat span");
                    WaitFor(() => PaintedWarningPixels(variant) > 1,
                        "the actual retained match repaints using the switched theme token");
                    var range = HomeReply()!.TextLayout.HitTestTextRange(0, 1).Single(r => r.Width > 0 && r.Height > 0);
                    Require(ReferenceEquals(HomeReply(), originalBlock) && vm.ActiveThreadFindHit == hitBefore &&
                        Math.Abs(range.X - rangeBefore.X) < .5 && Math.Abs(range.Y - rangeBefore.Y) < .5 &&
                        Math.Abs(range.Width - rangeBefore.Width) < .5 && Math.Abs(range.Height - rangeBefore.Height) < .5 &&
                        SameFind() && Original(),
                        "live theme paint changes only color, preserving the actual x geometry, hit, source and durable drafts");
                }
                Console.WriteLine("native thread Find themed redraw accepted: live opposite-theme and original-theme glyph fills, exact query/hit/geometry and persisted source preserved");
            }

            (int Offset, int Length)[] ChatSpans(FindTextBlock block) =>
                ((int Offset, int Length)[])findSpans.Invoke(block, null)!;
            void AwaitFind(string description)
            {
                try { WaitFor(SameFind, description); }
                catch (InvalidOperationException)
                {
                    // Exact predicate diagnostics use only this disposable
                    // fixture's own locally displayed text and route state.
                    Console.WriteLine($"native thread Find route diagnostic: home={vm.ActiveThread?.ThreadId == home.ThreadId} " +
                        $"open={vm.IsThreadFindOpen} visible={find.IsEffectivelyVisible} field={find.Text} " +
                        $"query={vm.ThreadFindQuery} count={vm.ThreadFindCount} pending={vm.IsThreadFindPending} " +
                        $"hit={vm.ActiveThreadFindHit} turnMatches={vm.ActiveThreadFindHit?.TurnId == homeTurn.TurnId}");
                    foreach (var block in timeline.GetVisualDescendants().OfType<FindTextBlock>()
                                 .Where(block => (block.Text ?? block.Inlines?.Text) == answer))
                    {
                        var body = block.FindAncestorOfType<MarkdownBody>();
                        var hasBrush = block.TryFindResource("WarningSurfaceBrush", out var brush) && brush is IBrush;
                        var themedBrush = block.TryFindResource("WarningSurfaceBrush", block.ActualThemeVariant, out var explicitBrush) && explicitBrush is IBrush;
                        var appBrush = Application.Current!.TryFindResource("WarningSurfaceBrush", block.ActualThemeVariant, out var applicationBrush) && applicationBrush is IBrush;
                        Console.WriteLine($"native thread Find route diagnostic block: visible={block.IsEffectivelyVisible} " +
                            $"body={body?.Name} exactSource={body?.SourceText == answer} " +
                            $"ownerMatches={body?.Turn?.Record.TurnId == homeTurn.TurnId} brush={hasBrush} " +
                            $"themedBrush={themedBrush} appBrush={appBrush} theme={block.ActualThemeVariant} " +
                            $"query={block.FindQuery} spans={string.Join(",", ChatSpans(block))} geometry=" +
                            block.TextLayout.HitTestTextRange(0, 1).Count(rect => rect.Width > 0 && rect.Height > 0));
                    }
                    throw;
                }
            }
            void OpenFind(bool verifyInitialBaseline = true)
            {
                Require(input.Focus(), "actual main composer owns the next physical Find shortcut");
                window.KeyPress(Key.F, primary, PhysicalKey.F, "f");
                window.KeyRelease(Key.F, primary, PhysicalKey.F, "f");
                WaitFor(() => find.IsEffectivelyVisible && find.IsFocused && vm.IsThreadFindOpen,
                    "physical Mod+F opens actual transcript Find");
                Require(vm.ThreadFindQuery == "" && string.IsNullOrEmpty(find.Text) &&
                    string.IsNullOrEmpty(HomeReply()?.FindQuery), "fresh Find opens with no previous match decoration");
                if (verifyInitialBaseline)
                {
                    Pump(120);
                    Require(PaintedWarningPixels() == 0, "unqueried glyph has no themed warning background pixels");
                }
                window.KeyTextInput(query);
                AwaitFind("single literal x is actually found in the mounted home reply");
                if (!verifyInitialBaseline)
                {
                    // This is a different route vector, not a second old-red
                    // baseline. Require real post-search viewport ownership
                    // and actual paint after the navigation settles.
                    try
                    {
                        WaitFor(GlyphIsHitOwned, "reopened home exact x is visibly hit-owned after actual search navigation");
                    }
                    catch (InvalidOperationException)
                    {
                        var block = HomeReply();
                        var point = GlyphCenter(block);
                        var rawHit = point is { } location ? window.InputHitTest(location) : null;
                        Console.WriteLine($"native thread Find reopened glyph diagnostic: block={block is not null} center={point} " +
                            $"hit={rawHit?.GetType().Name} hitName={(rawHit as Control)?.Name} active={window.IsActive} sameFind={SameFind()}");
                        try { DescribeReturnedGlyphFailure(); }
                        catch (Exception diagnostic) { Console.WriteLine($"native thread Find reopened diagnostic failed: {diagnostic.GetType().Name}: {diagnostic.Message}"); }
                        throw;
                    }
                    WaitFor(() => GlyphIsHitOwned() && PaintedWarningPixels() > 1,
                        "reopened exact x paints actual warning pixels before no-thread route");
                    Require(SameFind() && Original(), "reopened x retains exact state, glyph and persisted data");
                    Console.WriteLine("native thread Find reopened paint accepted: exact returned-home x is visibly hit-owned and painted before no-thread route");
                    return;
                }
                var row = HomeReply()!;
                var implicitBrush = row.TryFindResource("WarningSurfaceBrush", out var unthemed) && unthemed is IBrush;
                Console.WriteLine($"native thread Find themed paint preflight: actual owner and exact x span, explicit mounted and application theme tokens resolve, implicit={implicitBrush}, theme={row.ActualThemeVariant}, unqueried background absent");
                var painted = 0;
                for (var pass = 0; pass < 4 && painted <= 1; pass++)
                {
                    Pump(100);
                    painted = PaintedWarningPixels();
                }
                Console.WriteLine($"native thread Find themed paint measured: queried warning pixels={painted}, implicit={implicitBrush}, theme={row.ActualThemeVariant}");
                if (painted == 0 && !implicitBrush)
                    throw new InvalidOperationException("native thread Find theme red: actual matched glyph lacks themed warning fill");
                Require(painted > 1, "actual queried glyph must have multiple exact warning pixels; ambiguous sampling is not an old-red witness");
                Console.WriteLine($"native thread Find themed paint accepted: actual warning fill in matched glyph, pixels={painted}, theme={row.ActualThemeVariant}");
            }
            bool Original() => observer.ListThreads().Count == 2 &&
                observer.GetThread(home.ThreadId)!.Turns is [var a] && a.TurnId == homeTurn.TurnId &&
                a.UserMessage == "First question." && a.AssistantMarkdown == answer &&
                observer.GetThread(peer.ThreadId)!.Turns is [var b] && b.TurnId == peerTurn.TurnId &&
                b.UserMessage == "Second question." && b.AssistantMarkdown == "Separate reply." &&
                observer.ReadComposerDraft(home.ThreadId) == homeDraft &&
                observer.ReadComposerDraft(peer.ThreadId) == peerDraft &&
                observer.ReadProjectComposerDraft(project)?.Body == startDraft &&
                observer.ReadComposerQueue().Count == 0;
        }
        finally
        {
            foreach (var child in window.OwnedWindows.ToArray()) child.Close();
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
