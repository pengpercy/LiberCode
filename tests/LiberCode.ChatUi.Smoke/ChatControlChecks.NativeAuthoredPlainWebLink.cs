using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen mobile-nitro userMessageText.test.ts:12 includes explicit links.
    // Only simple existing web destinations, not general Markdown or typed context.
    internal static async Task NativeAuthoredPlainWebLink()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string rawDisplay = "Read [docs](https://example.invalid/a) then [docs](https://example.invalid/b) now https://example.invalid/raw.";
        const string raw = rawDisplay + "\r\n \t";
        const string visible = "Read docs then docs now https://example.invalid/raw.";
        const string layout = "Read \uFFFC then \uFFFC now \uFFFC.";
        const string sentinel = "Original isolated authored clipboard";
        const string unsent = "Independent unsent draft";
        string[] targets = ["https://example.invalid/a", "https://example.invalid/b", "https://example.invalid/raw"];
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("native-authored-plain-web", "Fixture", "Authored link display", Selection);
        var turn = engine.AppendTurn(thread.ThreadId, raw, "Independent inert response.", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId), ComposerText = unsent };
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 1120, Height = 740, Content = timeline, DataContext = vm };
        var launched = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launched.Add);
        try
        {
            window.Show(); window.Activate();
            StackPanel? group = null;
            WaitFor(() => (group = timeline.GetVisualDescendants().OfType<StackPanel>().SingleOrDefault(parent =>
                parent.Classes.Contains("userMessageGroup") && parent.DataContext is ChatTurnViewModel owner &&
                owner.Record.TurnId == turn.TurnId)) is { IsEffectivelyVisible: true }, "actual settled authored user bubble mounts exact turn");
            var bubble = group!.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "SearchUserMessage");
            var block = group.GetVisualDescendants().OfType<FindTextBlock>().Single(control => control.Classes.Contains("sentMessageProse"));
            var rail = group.GetVisualDescendants().OfType<StackPanel>().Single(control => control.Classes.Contains("userMessageActions"));
            var copyAction = rail.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "CopyScheduledPrompt");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated native clipboard.");
            var copyModifier = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(x => x.Key == Key.C).KeyModifiers == KeyModifiers.Meta
                ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Button[] Links() => block.Inlines?.OfType<InlineUIContainer>().Select(item => item.Child).OfType<Button>()
                .Where(button => button.Classes.Contains("chatWebLink") && button.IsEffectivelyVisible).ToArray() ?? [];
            await clipboard.SetTextAsync(sentinel);
            WaitFor(() => block.ChatPlainText == rawDisplay && block.IsEffectivelyVisible && block.Bounds.Width > 0 &&
                Links().Length == 3 && Links().All(link => link.Bounds.Width > 0), "actual native exact existing web destinations mount in authored body");
            var buttons = Links();
            Require(buttons.Select(link => ToolTip.GetTip(link)?.ToString()).SequenceEqual(targets) &&
                !block.GetVisualDescendants().Any(child => child is MarkdownBody) &&
                launched.Count == 0 && await clipboard.TryGetTextAsync() == sentinel && Unchanged(),
                "existing exact web targets and raw owner are current; rendering alone never launches or writes");
            foreach (var link in buttons) Press(link);
            Require(launched.Select(uri => uri.AbsoluteUri).SequenceEqual(targets) &&
                await clipboard.TryGetTextAsync() == sentinel && Unchanged(),
                "actual explicit link clicks hand off exactly the already admitted destinations only to the inert local launcher");
            launched.Clear();
            Console.WriteLine("native authored web label preflight: actual settled user bubble, exact raw source and existing mounted web links, original clipboard and draft");

            var labels = buttons.Select(AutomationProperties.GetName).ToArray();
            if (labels.SequenceEqual(targets) && Displayed(block) == rawDisplay && Unchanged())
                Console.WriteLine("native authored web label old outcome: exact existing destinations are rendered instead of their authored explicit labels");
            Require(labels.SequenceEqual(["docs", "docs", targets[2]]) && Displayed(block) == visible && LayoutSource(block) == layout && Unchanged(),
                "native authored web label red: simple exact explicit links display their authored labels while existing bare URL and native layout slots remain");
            Require(await DragCopy(0, 7) == rawDisplay[..39], "actual forward selection crossing first label copies original Markdown token and adjacent text");
            Require(await DragCopy(16, 8) == rawDisplay[40..80], "actual reverse selection crossing second label copies its distinct authored raw token");
            Require(launched.Count == 0 && Unchanged(), "physical drag/copy never activates an embedded web link or mutates the original source");
            await clipboard.SetTextAsync(sentinel);
            window.KeyPress(Key.A, copyModifier, PhysicalKey.A, null);
            window.KeyRelease(Key.A, copyModifier, PhysicalKey.A, null);
            Pump(80);
            Require(block.IsFocused && Math.Min(block.SelectionStart, block.SelectionEnd) == 0 &&
                Math.Max(block.SelectionStart, block.SelectionEnd) == layout.Length, "actual native primary select-all covers complete projected layout");
            CopyKey();
            Require(await clipboard.TryGetTextAsync() == rawDisplay && launched.Count == 0 && Unchanged(),
                "actual selected whole displayed bubble copies original unmodified authored source");
            await clipboard.SetTextAsync(sentinel);
            window.MouseMove(Center(bubble, window));
            WaitFor(() => rail.Opacity > .95 && copyAction.IsEffectivelyVisible && copyAction.IsEffectivelyEnabled,
                "native hover exposes exact existing explicit message Copy rail");
            Press(copyAction);
            Require(await clipboard.TryGetTextAsync() == raw && Unchanged(), "explicit existing whole-message Copy retains trailing blanks and original syntax");

            vm.OpenThreadFindCommand.Execute(null);
            var field = timeline.FindControl<TextBox>("ThreadFindField")!;
            WaitFor(() => field.IsFocused && field.IsEffectivelyVisible, "real Thread Find field owns native focus");
            window.KeyTextInput("docs");
            WaitFor(() => !vm.IsThreadFindPending && vm.ThreadFindCount == "1/2" && vm.ActiveThreadFindHit?.Offset == 6,
                "actual Thread Find two visible labels and raw first occurrence offset");
            var findSpans = typeof(FindTextBlock).GetMethod("FindSpans", hidden)!;
            Require(findSpans.Invoke(block, null) is ValueTuple<int, int>[] spans && spans.SequenceEqual([(5, 1), (12, 1)]) &&
                block.TextLayout.HitTestTextPosition(5).Height > 0 && block.TextLayout.HitTestTextPosition(12).Height > 0,
                "actual Find highlight spans map to both visible one-slot labels in mounted native layout");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            WaitFor(() => vm.ThreadFindCount == "2/2" && vm.ActiveThreadFindHit?.Offset == 45,
                "actual native Find Next identifies second raw authored label offset");
            window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
            WaitFor(() => vm.ThreadFindCount == "1/2" && vm.ActiveThreadFindHit?.Offset == 6,
                "actual native Find Previous returns to first authored label");
            Require(field.IsFocused, "actual Find field still owns query replacement");
            TypeQuery("Read docs then");
            WaitFor(() => !vm.IsThreadFindPending && vm.ThreadFindCount == "1/1" && vm.ActiveThreadFindHit?.Offset == 0,
                "actual Thread Find phrase crosses ordinary prefix, first explicit label and ordinary suffix at raw offset zero");
            Require(findSpans.Invoke(block, null) is ValueTuple<int, int>[] firstPhrase && firstPhrase.SequenceEqual([(0, 11)]) && Unchanged(),
                "actual first phrase spans exact layout prefix, one embedded slot and adjacent prose");
            TypeQuery("docs now https://example.invalid/raw");
            WaitFor(() => !vm.IsThreadFindPending && vm.ThreadFindCount == "1/1" && vm.ActiveThreadFindHit?.Offset == 45,
                "actual Thread Find phrase crosses second explicit label, ordinary words and bare URL at the second raw label offset");
            Require(findSpans.Invoke(block, null) is ValueTuple<int, int>[] secondPhrase && secondPhrase.SequenceEqual([(12, 7)]) && Unchanged(),
                "actual second phrase spans exactly two embedded layout slots and intervening prose");
            TypeQuery("https://example.invalid/a");
            WaitFor(() => !vm.IsThreadFindPending && vm.HasNoThreadFindMatches && vm.ThreadFindCount == "0/0" &&
                findSpans.Invoke(block, null) is ValueTuple<int, int>[] empty && empty.Length == 0,
                "literal hidden destination is not a false visible label match");
            TypeQuery("https://example.invalid/raw");
            WaitFor(() => !vm.IsThreadFindPending && vm.ThreadFindCount == "1/1" && vm.ActiveThreadFindHit?.Offset == 82,
                "actual bare URL remains searchable at exact raw source offset");
            Require(findSpans.Invoke(block, null) is ValueTuple<int, int>[] bareSpans && bareSpans.SequenceEqual([(18, 1)]) &&
                launched.Count == 0 && Unchanged(), "bare highlight and recorded text remain intact");
            vm.CloseThreadFindCommand.Execute(null);
            Require(new ThreadSearchQuery("docs").FindMessages(engine.GetThread(thread.ThreadId)!).Any(hit => hit.IsUser && hit.TurnId == turn.TurnId) &&
                !new ThreadSearchQuery("https://example.invalid/a").FindMessages(engine.GetThread(thread.ThreadId)!).Any(hit => hit.IsUser),
                "existing sidebar matching still admits visible labels but not hidden simple destinations");
            Require(Unchanged(), "original transcript, unsent draft, and queue unchanged after native interaction");

            bool Unchanged() => engine.GetThread(thread.ThreadId)?.Turns is [var saved] && saved.TurnId == turn.TurnId &&
                saved.UserMessage == raw && vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == unsent && vm.QueuedPrompts.Count == 0;
            void TypeQuery(string query)
            {
                Require(field.IsFocused, "actual Find editor owns native query input");
                window.KeyPress(Key.A, copyModifier, PhysicalKey.A, null);
                window.KeyRelease(Key.A, copyModifier, PhysicalKey.A, null);
                window.KeyTextInput(query);
            }
            void CopyKey()
            {
                window.KeyPress(Key.C, copyModifier, PhysicalKey.C, null);
                window.KeyRelease(Key.C, copyModifier, PhysicalKey.C, null);
                Pump(80);
            }
            async Task<string?> DragCopy(int start, int end)
            {
                await clipboard.SetTextAsync(sentinel);
                Pump(520);
                var from = At(start); var to = At(end);
                Require(ReferenceEquals(window.InputHitTest(from), block) && ReferenceEquals(window.InputHitTest(to), block),
                    "actual physical drag begins and ends on native text rather than embedded link buttons");
                window.MouseMove(from); window.MouseDown(from, MouseButton.Left);
                window.MouseMove(to, RawInputModifiers.LeftMouseButton); window.MouseUp(to, MouseButton.Left);
                Pump(80);
                Require(block.IsFocused && Math.Min(block.SelectionStart, block.SelectionEnd) == Math.Min(start, end) &&
                    Math.Max(block.SelectionStart, block.SelectionEnd) == Math.Max(start, end),
                    "actual pointer drag selects exact projected boundaries across embedded link slot");
                CopyKey();
                return await clipboard.TryGetTextAsync();
            }
            Point At(int offset)
            {
                var caret = block.TextLayout.HitTestTextPosition(offset);
                var point = new Point(block.Padding.Left + caret.Left + (offset == 0 ? 1 : -.5), block.Padding.Top + caret.Center.Y);
                return block.TranslatePoint(point, window) ?? throw new InvalidOperationException("Detached native authored text.");
            }
            void Press(Button button)
            {
                Point? at = null;
                WaitFor(() =>
                {
                    if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || button.Bounds.Width <= 0 || button.Bounds.Height <= 0) return false;
                    foreach (var y in new[] { .5, .25, .75 })
                    foreach (var x in new[] { .5, .25, .75 })
                        if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window) is { } point &&
                            window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)))
                        { at = point; return true; }
                    return false;
                }, "actual currently mounted button owns physical pointer hit");
                window.MouseMove(at!.Value); window.MouseDown(at.Value, MouseButton.Left); window.MouseUp(at.Value, MouseButton.Left); Pump(120);
            }
        }
        finally { window.Close(); }

        Fallback("open `[docs](https://example.invalid/code)` and [docs](https://example.invalid/peer)",
            "open `[docs](https://example.invalid/code)` and [docs](https://example.invalid/peer)");
        Fallback("[a_b*.ts](t3-context://v1/mention/ctx1) then [docs](https://example.invalid/peer)",
            "[a_b*.ts](t3-context://v1/mention/ctx1) then [docs](https://example.invalid/peer)");
        Fallback("[unsafe](javascript:alert) then [docs](https://example.invalid/peer)",
            "[unsafe](javascript:alert) then [docs](https://example.invalid/peer)");
        Fallback("~~gone~~ then [docs](https://example.invalid/peer)", "gone then [docs](https://example.invalid/peer)", strike: true);
        Fallback("    [docs](https://example.invalid/peer)", "    [docs](https://example.invalid/peer)");
        Fallback("\t[docs](https://example.invalid/peer)", "\t[docs](https://example.invalid/peer)");
        Fallback("English words dominate this plain message שלום [docs](https://example.invalid/peer)",
            "English words dominate this plain message שלום [docs](https://example.invalid/peer)", expectedDirection: FlowDirection.LeftToRight);
        Fallback("مرحبا بالعالم هنا [docs](https://example.invalid/peer)", "مرحبا بالعالم هنا [docs](https://example.invalid/peer)", expectedDirection: FlowDirection.RightToLeft);
        Console.WriteLine("native authored web label accepted: exact labels and raw drag/copy, visible Find offsets, existing inert launcher, code/context/strike/RTL fallback unchanged");

        void Fallback(string source, string expected, bool strike = false, FlowDirection? expectedDirection = null)
        {
            var peerEngine = new InMemoryOrchestrationEngine();
            var peerThread = peerEngine.CreateThread("native-authored-link-fallback", "Fixture", "Fallback", Selection);
            var peerTurn = peerEngine.AppendTurn(peerThread.ThreadId, source, "Independent inert message.", Selection);
            var peerVm = new MainWindowViewModel(peerEngine, staticPreview: true) { ActiveThread = peerEngine.GetThread(peerThread.ThreadId) };
            var peerTimeline = new MessagesTimeline { DataContext = peerVm };
            var peerWindow = new Window { Width = 980, Height = 630, Content = peerTimeline, DataContext = peerVm };
            var peerLaunches = new List<Uri>();
            ChatBrowserLink.SetLauncher(peerWindow, peerLaunches.Add);
            try
            {
                peerWindow.Show(); peerWindow.Activate();
                FindTextBlock? block = null;
                WaitFor(() => (block = peerTimeline.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(text =>
                    text.Classes.Contains("sentMessageProse") && text.ChatPlainText == source && text.IsEffectivelyVisible)) is not null,
                    "actual peer authored fallback bubble mounts exact raw source");
                var links = block!.Inlines?.OfType<InlineUIContainer>().Select(container => container.Child).OfType<Button>().ToArray() ?? [];
                Require(Displayed(block) == expected && links.Length == 1 && AutomationProperties.GetName(links[0]) == "https://example.invalid/peer" &&
                    (expectedDirection is null || block.FlowDirection == expectedDirection) &&
                    (!strike || block.Inlines?.OfType<Run>().Any(run => run.Text == "gone" && run.TextDecorations == TextDecorations.Strikethrough) == true) &&
                    peerLaunches.Count == 0 && peerEngine.GetThread(peerThread.ThreadId)?.Turns is [var saved] &&
                    saved.TurnId == peerTurn.TurnId && saved.UserMessage == source && peerVm.QueuedPrompts.Count == 0,
                    "actual unsupported mixed code, context, unsafe, strike or RTL peer remains literal/strike flow with only prior bare URL");
            }
            finally { peerWindow.Close(); }
        }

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
