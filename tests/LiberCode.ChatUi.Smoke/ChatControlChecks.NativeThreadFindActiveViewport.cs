using System.Reflection;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen threadFindHighlights.browser.test.tsx:56–82. The native
    // counterpart uses virtualized mounted text and a separate model hit,
    // rather than a browser CSS highlight registry.
    internal static void NativeThreadFindActiveViewport()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "find-active-viewport";
        const string nearText = "e e e", farText = "e e";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSettings([("project.location:" + project, checkout.FullName),
            ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
        var thread = store.CreateThread(project, project, "Viewport", Selection);
        var near = store.AppendTurn(thread.ThreadId, "xxx", nearText, Selection);
        var spacer = string.Join("\n\n", Enumerable.Repeat("zzz", 35));
        for (var i = 0; i < 12; i++) store.AppendTurn(thread.ThreadId, "xxx", spacer, Selection);
        var far = store.AppendTurn(thread.ThreadId, "xxx", farText, Selection);
        var oldHistory = store.GetThread(thread.ThreadId)!.Turns.Select(t => (t.TurnId, t.AssistantMarkdown)).ToArray();
        var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId),
            IsRightPanelOpen = false, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1200, Height = 700, DataContext = vm };
        var findSpans = typeof(FindTextBlock).GetMethod("FindSpans", hidden)!;
        var mark = typeof(FindTextBlock).GetProperty("ActiveFindOffset", hidden)!;
        try
        {
            window.Show();
            window.Activate();
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            var list = timeline.FindControl<ItemsControl>("TurnList")!;
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            var field = timeline.FindControl<TextBox>("ThreadFindField")!;
            var composer = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            WaitFor(() => window.IsActive && viewport() is not null && composer.IsEffectivelyVisible &&
                visible(far.TurnId, farText) && scroll.ScrollBarMaximum.Y > 5000 && body(near.TurnId) is null,
                "real native virtualized timeline starts at the far reply with the near reply unrealized");
            Require(composer.Focus(), "the real ordinary composer receives the physical Find shortcut");
            Press(Key.F, PhysicalKey.F, "f", mod);
            WaitFor(() => field.IsFocused && vm.IsThreadFindOpen, "physical Mod+F opens conversation Find");
            window.KeyTextInput("e");
            WaitFor(() => !vm.IsThreadFindPending && vm.ActiveThreadFindHit is not null &&
                vm.ThreadFindCount.EndsWith("/5", StringComparison.Ordinal),
                "the real search finds exactly five literal occurrences across the two replies");
            for (var step = 0; step < 5 && !activeFar(); step++)
            {
                var former = vm.ActiveThreadFindHit;
                Press(Key.Enter, PhysicalKey.Enter, "\r", RawInputModifiers.None);
                WaitFor(() => vm.ActiveThreadFindHit != former && !vm.IsThreadFindPending,
                    "physical Enter selects the next real occurrence");
            }
            WaitFor(() => activeFar() && visible(far.TurnId, farText) && vm.ThreadFindCount == "5/5",
                "physical Find navigation reaches exact far occurrence 1 at offset 2");
            var active = block(far.TurnId, farText)!;
            Require(spans(active).SequenceEqual(new[] { (0, 1), (2, 1) }) &&
                body(near.TurnId) is null && active.FindQuery == "e" &&
                active.TextLayout.HitTestTextRange(2, 1).Any(r => r.Width > 0 && r.Height > 0),
                "frozen far layout has two paintable occurrences and near row has no mounted text");
            Console.WriteLine("native thread Find active mark preflight: physical query, two far spans, exact second active hit, near unrealized.");
            if (mark.GetValue(active) is null)
            {
                const string red = "native thread Find active mark red: exact second occurrence has no distinct native underline";
                Console.WriteLine(red);
                throw new InvalidOperationException(red);
            }
            Require(mark.GetValue(active) is int selected && selected == 2,
                "only the exact second native glyph is the active occurrence");
            WaitFor(() => paintedAccent(active, 2) > 0 && paintedAccent(active, 0) == 0,
                "real rendered second occurrence has the accent underline, first has none");

            ScrollTo(near.TurnId, nearText, 1);
            WaitFor(() => body(far.TurnId) is null && visible(near.TurnId, nearText) && activeFar(),
                "actual scroll evicts the active far reply without changing its owned model occurrence");
            Require(mark.GetValue(active) is null,
                "the previous detached or recycled text has no retained active underline");
            var nearBody = body(near.TurnId)!;
            var nearBlock = block(near.TurnId, nearText)!;
            Require(spans(nearBlock).SequenceEqual(new[] { (0, 1), (2, 1), (4, 1) }) &&
                mark.GetValue(nearBlock) is null,
                "only the three ordinary near glyph ranges remain mounted");
            // The frozen browser fixture appends literal text directly to its
            // mounted presentation. The native analogue changes that exact
            // control's styled source, without mutating the stored transcript
            // or forcing a private search/hit setting.
            nearBody.SetCurrentValue(MarkdownBody.SourceTextProperty, "e e e e");
            WaitFor(() => ReferenceEquals(body(near.TurnId), nearBody) && block(near.TurnId, "e e e e") is { } updated &&
                spans(updated).SequenceEqual(new[] { (0, 1), (2, 1), (4, 1), (6, 1) }) &&
                mark.GetValue(updated) is null && activeFar(),
                "same mounted near source changes from three to four ordinary glyph ranges");
            Console.WriteLine("native thread Find active mark near: three ordinary spans, source update to four, far hit retained and old underline cleared.");
            nearBody.SetCurrentValue(MarkdownBody.SourceTextProperty, nearText);
            WaitFor(() => visible(near.TurnId, nearText), "the disposable source projection reverts before scrolling");

            ScrollTo(far.TurnId, farText, -1);
            WaitFor(() => body(near.TurnId) is null && activeFar() && visible(far.TurnId, farText) &&
                block(far.TurnId, farText) is { } fresh && mark.GetValue(fresh) is int offset && offset == 2,
                "returning by actual scroll remounts just the exact second far active glyph");
            var returned = block(far.TurnId, farText)!;
            Require(spans(returned).SequenceEqual(new[] { (0, 1), (2, 1) }),
                "the remounted far reply contains the two exact layout ranges");
            WaitFor(() => paintedAccent(returned, 2) > 0 && paintedAccent(returned, 0) == 0,
                "the remounted far reply contains one ordinary plus one active occurrence with actual accent pixels");
            // A mismatched source cannot inherit an exact settled occurrence,
            // even when the visual row is unchanged.
            var returnedBody = body(far.TurnId)!;
            returnedBody.SetCurrentValue(MarkdownBody.SourceTextProperty, "e e e");
            WaitFor(() => block(far.TurnId, "e e e") is { } changed && mark.GetValue(changed) is null &&
                spans(changed).Length == 3 && mark.GetValue(returned) is null,
                "a same-owner source change clears the active mark and keeps ordinary spans");
            returnedBody.SetCurrentValue(MarkdownBody.SourceTextProperty, farText);
            WaitFor(() => block(far.TurnId, farText) is { } restored && mark.GetValue(restored) is int offset && offset == 2,
                "the exact current stored source and owned query restore the active occurrence");
            // The existing native settled model replacement can retain the
            // same exact assistant text yet revoke ordinary-reply eligibility.
            // Observe the actual Record notification, before any queued
            // timeline refresh, not a manufactured marker or private flag.
            var farModel = vm.ActiveTurns.Single(turn => turn.Record.TurnId == far.TurnId);
            var originalRecord = farModel.Record;
            var complete = typeof(ChatTurnViewModel).GetMethod("Complete", hidden)!;
            var retainedMarked = block(far.TurnId, farText)!;
            var sawIneligibleRecord = false;
            PropertyChangedEventHandler recordObserver = (_, args) =>
            {
                if (args.PropertyName == nameof(ChatTurnViewModel.Record) && farModel.Record.IsInherited)
                {
                    sawIneligibleRecord = true;
                    Require(farModel.AssistantDisplayMarkdown == farText && activeFar() &&
                        mark.GetValue(retainedMarked) is null &&
                        (block(far.TurnId, farText) is not { } mounted || mark.GetValue(mounted) is null),
                        "same-source inherited replacement retires the exact old mark synchronously at Record publication");
                }
            };
            farModel.PropertyChanged += recordObserver;
            try { complete.Invoke(farModel, [originalRecord with { IsInherited = true }]); }
            finally { farModel.PropertyChanged -= recordObserver; }
            Require(sawIneligibleRecord && vm.ActiveThreadFindHit is { Occurrence: 1, Offset: 2 } &&
                mark.GetValue(retainedMarked) is null,
                "existing current Find hit does not authorize an ineligible same-source model");
            Console.WriteLine("native thread Find active mark record: same-source inherited owner synchronously retires the underline at Record publication.");
            complete.Invoke(farModel, [originalRecord]);
            WaitFor(() => visible(far.TurnId, farText), "the disposable model returns to its original eligible stored source");
            Require(field.Focus(), "the actual Find field owns Escape");
            Press(Key.Escape, PhysicalKey.Escape, "\u001b", RawInputModifiers.None);
            WaitFor(() => !vm.IsThreadFindOpen && vm.ActiveThreadFindHit is null &&
                block(far.TurnId, farText) is { } cleared && mark.GetValue(cleared) is null && spans(cleared).Length == 0,
                "real Escape retires the query, ordinary spans and active occurrence");
            // A stale async search result has the same hit offsets but its
            // captured source no longer owns the mounted display. Drive a
            // real search and the native model's existing completion path;
            // observe pending before injecting a synthetic replacement.
            Require(composer.Focus(), "the composer owns the next real Find shortcut");
            Press(Key.F, PhysicalKey.F, "f", mod);
            WaitFor(() => field.IsFocused && vm.IsThreadFindOpen, "native Find reopens after Escape");
            window.KeyTextInput("e");
            Require(vm.IsThreadFindPending,
                "source divergence preflight: real query snapshot was captured before a pending search completion");
            complete.Invoke(farModel, [originalRecord with { AssistantMarkdown = "e e z" }]);
            WaitFor(() => !vm.IsThreadFindPending && vm.ActiveThreadFindHit is { } stale &&
                stale.TurnId == far.TurnId && block(far.TurnId, "e e z") is { } revised &&
                spans(revised).SequenceEqual(new[] { (0, 1), (2, 1) }) && mark.GetValue(revised) is null,
                "the old hit offsets survived but a different mounted exact source cannot inherit their active underline");
            Require(vm.ThreadFindCount.EndsWith("/5", StringComparison.Ordinal),
                "the original captured search count still belongs to the earlier exact source");
            Console.WriteLine("native thread Find active mark snapshot: pending earlier source with unchanged offsets does not mark a different replacement.");
            complete.Invoke(farModel, [originalRecord]);
            WaitFor(() => visible(far.TurnId, farText), "restore the disposable model snapshot");
            Require(field.Focus(), "the real query accepts a replacement before the reentrant case");
            field.SelectAll();
            window.KeyTextInput("z");
            WaitFor(() => !vm.IsThreadFindPending && vm.ThreadFindQuery == "z", "the replacement query settles");
            Require(field.Focus(), "the real field owns the next literal search");
            var closedByObserver = 0;
            var receipt = typeof(ChatTurnViewModel).GetProperty("SettledAssistantFindMark");
            PropertyChangedEventHandler observer = (_, args) =>
            {
                if (args.PropertyName == "SettledAssistantFindMark" && receipt?.GetValue(farModel) is not null && closedByObserver == 0)
                {
                    closedByObserver++;
                    vm.CloseThreadFindCommand.Execute(null);
                }
            };
            farModel.PropertyChanged += observer;
            try
            {
                field.SelectAll();
                window.KeyTextInput("e");
                WaitFor(() => closedByObserver != 0 ||
                    !vm.IsThreadFindPending && vm.ActiveThreadFindHit is not null,
                    "the real replacement query either reaches the observer or has settled");
                for (var step = 0; step < 5 && closedByObserver == 0; step++)
                {
                    Require(field.Focus(), "physical Find navigation remains available before reentrant retirement");
                    var former = vm.ActiveThreadFindHit;
                    Press(Key.Enter, PhysicalKey.Enter, "\r", RawInputModifiers.None);
                    WaitFor(() => closedByObserver != 0 || vm.ActiveThreadFindHit != former,
                        "physical navigation reaches next actual hit or the reentrant close");
                }
            }
            finally { farModel.PropertyChanged -= observer; }
            WaitFor(() => closedByObserver == 1 && !vm.IsThreadFindOpen && vm.ActiveThreadFindHit is null &&
                receipt?.GetValue(farModel) is null && timeline.GetVisualDescendants().OfType<FindTextBlock>()
                    .All(text => mark.GetValue(text) is null && string.IsNullOrEmpty(text.FindQuery)),
                "synchronous actual Find close during mark publication retires the exact receipt and every visual underline");
            Console.WriteLine("native thread Find active mark reentry: synchronous actual Close clears the live receipt and old visual marks.");
            Require(store.GetThread(thread.ThreadId)!.Turns.Select(t => (t.TurnId, t.AssistantMarkdown)).SequenceEqual(oldHistory) &&
                store.ReadComposerQueue().Count == 0,
                "all durable transcript and queue state are untouched by display-only find");
            Console.WriteLine("native thread Find active viewport accepted: exact far accent, virtual eviction, near three-to-four, remount and source/query retirement, durable source unchanged.");

            ScrollContentPresenter? viewport() => scroll.GetVisualDescendants().OfType<ScrollContentPresenter>()
                .FirstOrDefault(p => ReferenceEquals(p.FindAncestorOfType<ScrollViewer>(), scroll) && p.Bounds.Height > 0);
            MarkdownBody? body(string id) => list.GetRealizedContainers().SelectMany(row => row.GetVisualDescendants().OfType<MarkdownBody>())
                .SingleOrDefault(item => item.Name == "SettledAssistantMessage" && item.Turn?.Record.TurnId == id && item.IsEffectivelyVisible);
            FindTextBlock? block(string id, string text) => body(id)?.GetVisualDescendants().OfType<FindTextBlock>()
                .SingleOrDefault(item => (item.Text ?? item.Inlines?.Text) == text && item.IsEffectivelyVisible);
            bool visible(string id, string text) => block(id, text) is { } target && viewport() is { } clip &&
                target.TranslatePoint(default, clip) is { } pt && pt.Y >= 0 && pt.Y + target.Bounds.Height <= clip.Bounds.Height;
            (int Offset, int Length)[] spans(FindTextBlock target) =>
                ((int Offset, int Length)[])findSpans.Invoke(target, null)!;
            bool activeFar() => vm.IsThreadFindOpen && vm.ActiveThreadFindHit is { IsUser: false, Occurrence: 1, Offset: 2 } hit &&
                hit.TurnId == far.TurnId && field.Text == "e";
            void ScrollTo(string id, string text, int direction)
            {
                for (var step = 0; step < 200 && !visible(id, text); step++)
                {
                    window.MouseWheel(Center(viewport()!, window), new Vector(0, direction * 4), RawInputModifiers.None);
                    Pump(80);
                }
                Pump(300);
                Require(visible(id, text), "actual wheel reached the requested exact native reply");
            }
            void Press(Key key, PhysicalKey physical, string symbol, RawInputModifiers mods)
            {
                window.KeyPress(key, mods, physical, symbol);
                window.KeyRelease(key, mods, physical, symbol);
            }
            int paintedAccent(FindTextBlock target, int offset)
            {
                if (!target.TryFindResource("AccentBrush", target.ActualThemeVariant, out var resource) ||
                    resource is not ISolidColorBrush accent) return -1;
                var r = target.TextLayout.HitTestTextRange(offset, 1).Single(rect => rect.Width > 0 && rect.Height > 0);
                var lo = target.TranslatePoint(new Point(r.X + target.Padding.Left, r.Bottom - 2 + target.Padding.Top), window);
                var hi = target.TranslatePoint(new Point(r.Right + target.Padding.Left, r.Bottom + target.Padding.Top), window);
                if (lo is not { } a || hi is not { } b) return -1;
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("missing native rendered frame");
                using var bytes = new MemoryStream();
                frame.Save(bytes, PngBitmapEncoderOptions.Default);
                using var bitmap = SKBitmap.Decode(bytes.ToArray()) ?? throw new InvalidOperationException("missing actual rendered pixels");
                var sx = bitmap.Width / window.ClientSize.Width;
                var sy = bitmap.Height / window.ClientSize.Height;
                // Pixel centers strictly inside the measured text range.
                // Do not sample the whole-row AccentBrush border or fringe
                // pixels beyond the underline rectangle.
                int left = (int)Math.Floor(a.X * sx + .5) + 1, right = (int)Math.Ceiling(b.X * sx - .5) - 1;
                int top = (int)Math.Floor(a.Y * sy + .5), bottom = (int)Math.Ceiling(b.Y * sy - .5);
                if (left < 0 || top < 0 || right > bitmap.Width || bottom > bitmap.Height ||
                    right <= left || bottom <= top) return -1;
                var color = new SKColor(accent.Color.R, accent.Color.G, accent.Color.B, accent.Color.A);
                var count = 0;
                for (var y = top; y < bottom; y++)
                    for (var x = left; x < right; x++)
                        if (bitmap.GetPixel(x, y) == color) count++;
                return count;
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
