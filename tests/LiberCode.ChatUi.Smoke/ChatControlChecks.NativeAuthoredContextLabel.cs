using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen userMessageText.test.ts:18. Literal presentation only; no
    // typed context registry, lookup, navigation or provider call.
    internal static async Task NativeAuthoredContextLabel()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string raw = "look at [a_b*.ts](t3-context://v1/mention/ctx1) and https://example.com";
        const string visible = "look at a_b*.ts and https://example.com";
        const string layout = "look at a_b*.ts and \uFFFC";
        const string unsent = "Independent unsent draft";
        const string sentinel = "Isolated native context label clipboard";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("native-authored-context-label", "Fixture", "Literal context label", Selection);
        var turn = engine.AppendTurn(thread.ThreadId, raw, "Local inert response.", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId), ComposerText = unsent };
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 1120, Height = 740, Content = timeline, DataContext = vm };
        var launches = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launches.Add);
        try
        {
            window.Show(); window.Activate();
            FindTextBlock? block = null;
            WaitFor(() => (block = NativeContextBody(timeline, turn.TurnId)) is { IsEffectivelyVisible: true } &&
                block.ChatPlainText == raw && block.Bounds.Width > 0 && block.Bounds.Height > 0 &&
                ContextLinks(block).Length == 1 && ContextLinks(block)[0].Bounds.Width > 0,
                "actual mounted authored turn retains one ordinary external bare link and exact raw source");
            var body = block!;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated native clipboard.");
            var mod = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(x => x.Key == Key.C).KeyModifiers == KeyModifiers.Meta
                ? RawInputModifiers.Meta : RawInputModifiers.Control;
            await clipboard.SetTextAsync(sentinel);
            Require(ContextLinks(body).Single() is { } link &&
                Uri.TryCreate(ToolTip.GetTip(link)?.ToString(), UriKind.Absolute, out var destination) &&
                destination == new Uri("https://example.com") &&
                launches.Count == 0 && await clipboard.TryGetTextAsync() == sentinel && Unchanged(),
                "actual ordinary link is unchanged and no context authority, clipboard write or launch occurred");
            Console.WriteLine("native authored context preflight: exact mounted raw user turn and existing bare link, original draft and clipboard untouched");
            Require(ContextDisplayed(body) == visible && ContextLayout(body) == layout,
                "native authored context red: literal mention label must replace only the raw inert context reference");
            Require(body.TextLayout.HitTestTextPosition(8).Height > 0 &&
                body.TextLayout.HitTestTextPosition(14).Height > 0 && ContextLinks(body).Length == 1 &&
                !body.GetVisualDescendants().OfType<Button>().Any(button => button.Classes.Contains("inlineFileChip")),
                "actual literal label occupies seven text characters, not a clickable file or embedded link slot");
            var rawEnd = raw.IndexOf(" https", StringComparison.Ordinal);
            Require(await DragCopy(0, 19) == raw[..rawEnd],
                "physical forward drag covering whole literal label and surrounding prose copies exact original context token");
            Require(await DragCopy(14, 9) == "_b*.t",
                "physical reverse selection inside literal label copies only its exact authored selected characters");
            Require(launches.Count == 0 && Unchanged(), "actual selection never activates context or changes submitted raw source");
            await clipboard.SetTextAsync(sentinel);
            window.KeyPress(Key.A, mod, PhysicalKey.A, null);
            window.KeyRelease(Key.A, mod, PhysicalKey.A, null);
            Pump(80);
            Require(body.IsFocused && Math.Min(body.SelectionStart, body.SelectionEnd) == 0 &&
                Math.Max(body.SelectionStart, body.SelectionEnd) == layout.Length, "actual select-all covers literal native layout and bare link slot");
            CopyKey();
            Require(await clipboard.TryGetTextAsync() == raw && launches.Count == 0 && Unchanged(),
                "actual native selection copies full unmodified authored URI source without exposing it in the displayed label");

            vm.OpenThreadFindCommand.Execute(null);
            var field = timeline.FindControl<TextBox>("ThreadFindField")!;
            WaitFor(() => field.IsFocused && field.IsEffectivelyVisible, "actual Thread Find field owns query input");
            window.KeyTextInput("a_b*.ts");
            WaitFor(() => !vm.IsThreadFindPending && vm.ThreadFindCount == "1/1" &&
                vm.ActiveThreadFindHit?.Offset == raw.IndexOf("a_b*.ts", StringComparison.Ordinal),
                "actual search sees literal special-character label at exact raw authored offset");
            var findSpans = typeof(FindTextBlock).GetMethod("FindSpans", hidden)!;
            Require(findSpans.Invoke(body, null) is ValueTuple<int, int>[] labelSpans &&
                labelSpans.SequenceEqual([(8, 7)]) && body.TextLayout.HitTestTextPosition(8).Height > 0,
                "native Find highlight covers seven actual literal text positions without treating punctuation as markup");
            TypeQuery("ctx1");
            WaitFor(() => !vm.IsThreadFindPending && vm.ThreadFindCount == "0/0",
                "inert hidden context identifier is not a visible Find occurrence");
            TypeQuery("example.com");
            WaitFor(() => !vm.IsThreadFindPending && vm.ThreadFindCount == "1/1" &&
                vm.ActiveThreadFindHit?.Offset == raw.IndexOf("example.com", StringComparison.Ordinal),
                "unmodified external bare address remains searchable with exact authored offset");
            Require(findSpans.Invoke(body, null) is ValueTuple<int, int>[] urlSpans && urlSpans.SequenceEqual([(20, 1)]) &&
                launches.Count == 0 && Unchanged(), "actual existing bare link keeps one native visual slot, not a hidden context destination");
            vm.CloseThreadFindCommand.Execute(null);
            Require(Unchanged(), "literal presentation, native Find and selection never rewrite the conversation or unsent draft");

            bool Unchanged() => engine.GetThread(thread.ThreadId)?.Turns is [var saved] &&
                saved.TurnId == turn.TurnId && saved.UserMessage == raw &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == unsent && vm.QueuedPrompts.Count == 0;
            void TypeQuery(string text)
            {
                Require(field.IsFocused, "the same native Find editor owns replacement");
                window.KeyPress(Key.A, mod, PhysicalKey.A, null); window.KeyRelease(Key.A, mod, PhysicalKey.A, null);
                window.KeyTextInput(text);
            }
            void CopyKey()
            {
                window.KeyPress(Key.C, mod, PhysicalKey.C, null); window.KeyRelease(Key.C, mod, PhysicalKey.C, null);
                Pump(80);
            }
            async Task<string?> DragCopy(int start, int end)
            {
                await clipboard.SetTextAsync(sentinel); Pump(520);
                var from = At(start); var to = At(end);
                Require(ReferenceEquals(window.InputHitTest(from), body) && ReferenceEquals(window.InputHitTest(to), body),
                    "actual physical drag endpoints are owned by native literal text, not the existing bare link control");
                window.MouseMove(from); window.MouseDown(from, MouseButton.Left);
                window.MouseMove(to, RawInputModifiers.LeftMouseButton); window.MouseUp(to, MouseButton.Left);
                Pump(80);
                Require(body.IsFocused && Math.Min(body.SelectionStart, body.SelectionEnd) == Math.Min(start, end) &&
                    Math.Max(body.SelectionStart, body.SelectionEnd) == Math.Max(start, end),
                    "physical selection has exact native character range");
                CopyKey();
                return await clipboard.TryGetTextAsync();
            }
            Point At(int offset)
            {
                var caret = body.TextLayout.HitTestTextPosition(offset);
                return body.TranslatePoint(new Point(body.Padding.Left + caret.Left + (offset == 0 ? 1 : -.5),
                    body.Padding.Top + caret.Center.Y), window) ?? throw new InvalidOperationException("Detached native authored text.");
            }
        }
        finally { window.Close(); }

        await CheckCase("[---](t3-context://v1/mention/ctx2)", "---", 0, true);
        await CheckCase("[-config.ts](t3-context://v1/mention/ctx4) https://example.com", "-config.ts https://example.com", 1, true);
        await CheckCase("title\n[===](t3-context://v1/mention/ctx3)", "title\n===", 0, true);
        await CheckCase("\u0060[x](t3-context://v1/mention/a)\u0060", "\u0060[x](t3-context://v1/mention/a)\u0060", 0, false);
        await CheckCase("[x](t3-context://v1/mention/a) then [docs](https://example.com)",
            "[x](t3-context://v1/mention/a) then [docs](https://example.com)", 1, false);
        await CheckCase("[x](t3-context://v1/mention/a?hidden=1)", "[x](t3-context://v1/mention/a?hidden=1)", 0, false);
        await CheckCase("שלום [x](t3-context://v1/mention/a)", "שלום [x](t3-context://v1/mention/a)", 0, false);
        await CheckCase("[https://example.com](t3-context://v1/mention/a)",
            "[https://example.com](t3-context://v1/mention/a)", 1, false);
        Console.WriteLine("native authored context label accepted: exact frozen literal labels and bare URL, native geometry/Find/raw selection and inert malformed/mixed refusal");

        async Task CheckCase(string source, string display, int links, bool copy)
        {
            var e = new InMemoryOrchestrationEngine();
            var t = e.CreateThread("native-context-cases", "Fixture", "Bounded literal context", Selection);
            var r = e.AppendTurn(t.ThreadId, source, "Independent inert response.", Selection);
            var v = new MainWindowViewModel(e, staticPreview: true) { ActiveThread = e.GetThread(t.ThreadId), ComposerText = unsent };
            var content = new MessagesTimeline { DataContext = v };
            var host = new Window { Width = 1050, Height = 650, Content = content, DataContext = v };
            var opened = new List<Uri>();
            ChatBrowserLink.SetLauncher(host, opened.Add);
            try
            {
                host.Show(); host.Activate();
                FindTextBlock? block = null;
                WaitFor(() => (block = NativeContextBody(content, r.TurnId)) is { IsEffectivelyVisible: true } &&
                    block.ChatPlainText == source && block.Bounds.Height > 0 && ContextLinks(block).Length == links,
                    "actual native frozen or fallback authored row mounted");
                Require(ContextDisplayed(block!) == display && opened.Count == 0 &&
                    e.GetThread(t.ThreadId)?.Turns.Single().UserMessage == source,
                    "native literal context display or guarded fallback leaves exact authored raw source and zero activation");
                if (!copy) return;
                var exact = block!;
                host.MouseMove(new Point(4, 4));
                Pump(180);
                (Point TopLeft, Point BottomRight, Point Center)? last = null;
                var consecutive = 0;
                Point? point = null;
                bool Owns(Point candidate) => host.IsActive && exact.IsEffectivelyVisible &&
                    exact.IsMeasureValid && exact.IsArrangeValid && ReferenceEquals(TopLevel.GetTopLevel(exact), host) &&
                    ReferenceEquals(NativeContextBody(content, r.TurnId), exact) &&
                    ReferenceEquals(host.InputHitTest(candidate), exact);
                (Point TopLeft, Point BottomRight, Point Center)? Measure()
                {
                    var glyphs = exact.TextLayout.HitTestTextRange(0, 1)
                        .Where(rect => rect.Width > 0 && rect.Height > 0).ToArray();
                    if (glyphs.Length != 1) return null;
                    var glyph = glyphs[0];
                    var caret = exact.TextLayout.HitTestTextPosition(0);
                    if (caret.Height <= 0 ||
                        exact.TranslatePoint(new Point(glyph.Left + exact.Padding.Left, glyph.Top + exact.Padding.Top), host) is not { } topLeft ||
                        exact.TranslatePoint(new Point(glyph.Right + exact.Padding.Left, glyph.Bottom + exact.Padding.Top), host) is not { } bottomRight ||
                        exact.TranslatePoint(new Point(glyph.Center.X + exact.Padding.Left, glyph.Center.Y + exact.Padding.Top), host) is not { } center)
                        return null;
                    return (topLeft, bottomRight, center);
                }
                for (var attempt = 0; attempt < 60; attempt++)
                {
                    Pump(30);
                    var measured = Measure();
                    if (measured is null || measured != last || !Owns(measured.Value.Center))
                    {
                        last = measured;
                        consecutive = 0;
                        continue;
                    }
                    if (++consecutive < 3) continue;
                    var candidate = measured.Value.Center;
                    host.MouseMove(candidate);
                    Pump(80);
                    if (Measure() == measured && Owns(candidate))
                    {
                        point = candidate;
                        break;
                    }
                    Console.WriteLine($"native authored context first glyph moved: display={display}, before={measured}, after={Measure()}, hit={host.InputHitTest(candidate)?.GetType().Name}");
                    host.MouseMove(new Point(4, 4));
                    Pump(100);
                    last = null;
                    consecutive = 0;
                }
                if (point is null)
                    Console.WriteLine($"native authored context first glyph unsettled: display={display}, bounds={exact.Bounds}, glyph={Measure()}, hit={(Measure() is { } measured ? host.InputHitTest(measured.Center)?.GetType().Name : null)}, active={host.IsActive}, visible={exact.IsEffectivelyVisible}");
                Require(point is not null && Owns(point.Value), "actual literal first character owns physical selection input");
                host.MouseDown(point!.Value, MouseButton.Left); host.MouseUp(point.Value, MouseButton.Left);
                Pump(80);
                Require(exact.IsFocused && ReferenceEquals(host.FocusManager?.GetFocusedElement(), exact),
                    "physical measured literal glyph press focuses the exact authored text");
                var modifier = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(x => x.Key == Key.C).KeyModifiers == KeyModifiers.Meta
                    ? RawInputModifiers.Meta : RawInputModifiers.Control;
                var clipboard = host.Clipboard!;
                await clipboard.SetTextAsync(sentinel);
                host.KeyPress(Key.A, modifier, PhysicalKey.A, null); host.KeyRelease(Key.A, modifier, PhysicalKey.A, null);
                host.KeyPress(Key.C, modifier, PhysicalKey.C, null); host.KeyRelease(Key.C, modifier, PhysicalKey.C, null);
                Pump(80);
                Require(await clipboard.TryGetTextAsync() == source && opened.Count == 0 &&
                    e.GetThread(t.ThreadId)?.Turns.Single().UserMessage == source,
                    "actual literal-only or mixed bare-link select-all copies exact original authored source");
            }
            finally { host.Close(); }
        }
    }

    private static FindTextBlock? NativeContextBody(MessagesTimeline timeline, string turnId) =>
        timeline.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(control =>
            control.Classes.Contains("sentMessageProse") && control.DataContext is ChatTurnViewModel owner &&
            owner.Record.TurnId == turnId && control.IsEffectivelyVisible);

    private static Button[] ContextLinks(FindTextBlock block) =>
        block.Inlines?.OfType<InlineUIContainer>().Select(item => item.Child).OfType<Button>()
            .Where(button => button.Classes.Contains("chatWebLink") && button.IsEffectivelyVisible).ToArray() ?? [];
    private static string ContextDisplayed(FindTextBlock block) => block.Text ??
        string.Concat(block.Inlines?.Select(inline => inline switch
        {
            Run run => run.Text,
            InlineUIContainer { Child: Button button } => AutomationProperties.GetName(button),
            _ => ""
        }) ?? []);
    private static string ContextLayout(FindTextBlock block) => block.Text ??
        string.Concat(block.Inlines?.Select(inline => inline is Run run ? run.Text : "\uFFFC") ?? []);
}
