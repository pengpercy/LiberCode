using System.Reflection;
using Avalonia;
using Avalonia.Controls;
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
    // Native rendering regression only: actual themed glyph fill and live
    // same-control redraw. No route parity or frozen-ledger claim.
    internal static void NativeThreadFindThemedHighlight()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "find-themed-highlight", query = "x", answer = "x appears once.";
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
            "an additional durable unsent project draft belongs to its own owner");
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(home.ThreadId),
            IsRightPanelOpen = false, IsTerminalOpen = false, IsSidebarOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        vm.Settings.ShowSidebarUsage = true;
        var window = new MainWindow { Width = 1280, Height = 800, DataContext = vm, RequestedThemeVariant = requestedTheme };
        try
        {
            window.Show(); window.Activate(); Pump(150);
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var input = composer.FindControl<TextBox>("MessageInput")!;
            var find = timeline.FindControl<TextBox>("ThreadFindField")!;
            // Chat draws FindSpans() backgrounds; ActiveFindOffset is an
            // additional underline used only by Files preview.
            var findSpans = typeof(FindTextBlock).GetMethod("FindSpans", hidden)!;
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            WaitFor(() => window.IsActive && input.Text == homeDraft && !vm.IsThreadFindOpen &&
                HomeReply() is not null, "the exact actual home transcript and independent unsent composer mount");
            Require(Original(), "initial native view retains both stored turns and all three independent drafts");
            OpenFind();
            VerifyLiveThemeFlip();
            Require(SameFind() && Original() && input.Text == homeDraft,
                "actual painting and same-control theme redraw preserve the exact active query and durable data");
            Console.WriteLine("native thread Find themed highlight accepted: actual themed warning pixels, same mounted live opposite/back redraw, exact query/hit/geometry and persisted source preserved");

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
                    // fixture's own locally displayed text and Find state.
                    Console.WriteLine($"native thread Find themed highlight diagnostic: home={vm.ActiveThread?.ThreadId == home.ThreadId} " +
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
                        Console.WriteLine($"native thread Find themed highlight diagnostic block: visible={block.IsEffectivelyVisible} " +
                            $"body={body?.Name} exactSource={body?.SourceText == answer} " +
                            $"ownerMatches={body?.Turn?.Record.TurnId == homeTurn.TurnId} brush={hasBrush} " +
                            $"themedBrush={themedBrush} appBrush={appBrush} theme={block.ActualThemeVariant} " +
                            $"query={block.FindQuery} spans={string.Join(",", ChatSpans(block))} geometry=" +
                            block.TextLayout.HitTestTextRange(0, 1).Count(rect => rect.Width > 0 && rect.Height > 0));
                    }
                    throw;
                }
            }
            void OpenFind()
            {
                Require(input.Focus(), "actual main composer owns the next physical Find shortcut");
                window.KeyPress(Key.F, primary, PhysicalKey.F, "f");
                window.KeyRelease(Key.F, primary, PhysicalKey.F, "f");
                WaitFor(() => find.IsEffectivelyVisible && find.IsFocused && vm.IsThreadFindOpen,
                    "physical Mod+F opens actual transcript Find");
                Require(vm.ThreadFindQuery == "" && string.IsNullOrEmpty(find.Text) &&
                    string.IsNullOrEmpty(HomeReply()?.FindQuery), "fresh Find opens with no previous match decoration");
                Pump(120);
                Require(PaintedWarningPixels() == 0, "unqueried glyph has no themed warning background pixels");
                window.KeyTextInput(query);
                AwaitFind("single literal x is actually found in the mounted home reply");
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
