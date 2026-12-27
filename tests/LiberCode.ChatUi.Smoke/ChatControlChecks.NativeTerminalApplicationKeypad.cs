using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ghostty/core.test.ts:132 ordinary navigation and explicit
    // application-keypad numeric vector. Headless actual native input callback
    // with statically checked installed X11 metadata, not an OS keyboard event.
    internal static void NativeTerminalApplicationKeypad()
    {
        Require(OperatingSystem.IsLinux(), "Linux X11 metadata fixture only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        using var aTab = new TerminalTab("same-id", "First inert keypad", "");
        using var bTab = new TerminalTab("same-id", "Second inert keypad", "");
        using var aSink = new PasteFrameRecorder(); using var bSink = new PasteFrameRecorder();
        using var aSession = Attach(aTab, aSink); using var bSession = Attach(bTab, bSink);
        var a = new TerminalCanvas { Session = aTab };
        var b = new TerminalCanvas { Session = bTab };
        var editor = new TextBox();
        var panes = new Grid { RowDefinitions = new RowDefinitions("*,*,Auto"), Children = { a, b, editor } };
        Grid.SetRow(b, 1); Grid.SetRow(editor, 2);
        var window = new Window { Width = 700, Height = 570, Content = panes };
        window.Show(); window.Activate();
        try
        {
            Pump(180);
            Focus(a);
            var top = (TopLevel)window;
            object? Read(object instance, string name) =>
                (instance.GetType().GetProperty(name, members) ?? instance.GetType().GetInterfaces()
                    .Select(type => type.GetProperty(name)).FirstOrDefault(property => property is not null))?.GetValue(instance);
            var platform = typeof(TopLevel).GetProperty("PlatformImpl", members | BindingFlags.DeclaredOnly)?.GetValue(top) ??
                throw new InvalidOperationException("Missing actual mounted native input implementation");
            var input = Read(platform, "Input") as Action<RawInputEventArgs>;
            var root = Read(platform, "InputRoot") ?? Read(top, "InputRoot") ?? top;
            var keyboard = platform.GetType().GetField("_keyboard", hidden)?.GetValue(platform);
            var rawType = typeof(RawInputEventArgs).Assembly.GetType("Avalonia.Input.Raw.RawKeyEventArgs", throwOnError: true)!;
            var raw = rawType.GetConstructors(members).Single(ctor => ctor.GetParameters() is
                [{ }, { ParameterType: var stamp }, { }, { ParameterType: var rawKind }, { ParameterType: var rawKey },
                    { ParameterType: var rawMods }, { ParameterType: var rawPhysical }, { ParameterType: var rawSymbol },
                    { ParameterType: var device }] && stamp == typeof(ulong) && rawKind == typeof(RawKeyEventType) &&
                    rawKey == typeof(Key) && rawMods == typeof(RawInputModifiers) && rawPhysical == typeof(PhysicalKey) &&
                    rawSymbol == typeof(string) && device == typeof(KeyDeviceType));
            var parameters = raw.GetParameters();
            var handledProperty = typeof(RawInputEventArgs).GetProperty("Handled", members)!;
            var infoProperty = rawType.GetProperty("PlatformKeyInfo", members)!;
            var keyTextProperty = rawType.GetProperty("KeyText", members)!;
            var alternateProperty = rawType.GetProperty("AlternateKeyText", members)!;
            var consumedProperty = rawType.GetProperty("ConsumedModifiers", members)!;
            Require(keyboard is not null && parameters[0].ParameterType.IsInstanceOfType(keyboard) &&
                parameters[2].ParameterType.IsInstanceOfType(root) && input is not null && handledProperty.CanRead &&
                infoProperty.CanWrite && keyTextProperty.CanWrite && alternateProperty.CanWrite && consumedProperty.CanWrite &&
                Owns(a) && Inert(aTab) && Inert(bTab) && aSink.Frames.IsEmpty && bSink.Frames.IsEmpty,
                "real mounted native callback can carry the exact X11 keypad metadata and two silent inert owners");

            var expectedA = new List<string>();
            var expectedB = new List<string>();
            void Expect(PasteFrameRecorder sink, List<string> expected, string frame)
            {
                expected.Add(frame);
                WaitFor(() => sink.Frames.Count >= expected.Count, "actual inert endpoint receives the one expected frame");
                Pump(35);
                Require(Exact(sink, expected), "each native routed input sends exactly its original bytes once");
            }
            void A(string frame) => Expect(aSink, expectedA, frame);
            void B(string frame) => Expect(bSink, expectedB, frame);
            void Ordinary(Key key, PhysicalKey physical, string frame)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                A(frame);
            }
            // Existing frozen ordinary keys remain exact, including physical
            // remaps selected by the OS logical navigation result.
            Ordinary(Key.End, PhysicalKey.NumPad1, "\x1b[F");
            Ordinary(Key.Up, PhysicalKey.NumPad8, "\x1b[A");
            Ordinary(Key.Delete, PhysicalKey.NumPadDecimal, "\x1b[3~");
            aTab.ScreenBuffer.FeedText("\x1b[?1h");
            Ordinary(Key.Up, PhysicalKey.NumPad8, "\x1bOA");
            aTab.ScreenBuffer.FeedText("\x1b[?1l");
            Ordinary(Key.Back, PhysicalKey.None, "\x7f");
            Ordinary(Key.Back, PhysicalKey.Backspace, "\x7f");
            Ordinary(Key.Escape, PhysicalKey.CapsLock, "\x1b");
            window.KeyPress(Key.CapsLock, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.CapsLock, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyTextInput("a"); A("a");
            Require(!Digit(8), "ordinary numeric keypad input remains derived text"); A("8");
            aTab.ScreenBuffer.FeedText("\x1b=");
            Require(!Digit(8), "unproven default NumLock override remains conservative ordinary text"); A("8");
            Require(Exact(aSink, expectedA) && bSink.Frames.IsEmpty && Owns(a),
                "actual ordinary navigation and numeric route are byte exact; peer silent");
            Console.WriteLine("Native keypad preflight: mounted native callback, frozen ordinary navigation and numeric text exactly once, two independent inert endpoints.");

            // Explicit 1035 reset is the frozen numeric/NumLock opt-in.
            // Feed the control sequence in pieces through the actual VT parser.
            aTab.ScreenBuffer.FeedText("\x1b[?10");
            aTab.ScreenBuffer.FeedText("35l");
            var count = expectedA.Count;
            var claimed = Digit(8);
            WaitFor(() => aSink.Frames.Count > count, "actual application keypad digit is delivered");
            Pump(50);
            var latest = aSink.Frames.ToArray();
            if (!claimed && latest.Length == count + 1 && latest[^1].SequenceEqual("8"u8.ToArray()) &&
                ExactPrefix(aSink, expectedA) && bSink.Frames.IsEmpty && Owns(a))
                Console.WriteLine("Native keypad old outcome: explicit ESC=/1035l still falls through to one ordinary 8 frame.");
            Require(claimed && latest.Length == count + 1 && latest[^1].SequenceEqual("\x1bOx"u8.ToArray()) &&
                ExactPrefix(aSink, expectedA) && bSink.Frames.IsEmpty && Owns(a),
                "native keypad red: explicit application keypad numeric 8 must send exactly one SS3 x frame instead of ordinary derived text");
            A("\x1bOx");
            for (var digit = 0; digit <= 9; digit++)
            {
                Require(Digit(digit), "exact numeric keypad keysym and physical/logical metadata are handled");
                A("\x1bO" + (char)('p' + digit));
            }
            Require(Digit(8) && Digit(8), "held numeric keypad repeats retain one native frame per actual raw key callback");
            expectedA.Add("\x1bOx"); A("\x1bOx");
            Require(bSink.Frames.IsEmpty && Owns(a), "numeric application key encoding stays in the first exact owner");

            // Invalid/modifier/alternate metadata retain ordinary text. The
            // fixture emulates only installed X11 DispatchInput's documented
            // conditional derived text; no independent text event is dropped.
            Require(!PressRaw(Key.D8, PhysicalKey.Digit8, 0x38, "8", "8", "8"), "top row digit remains ordinary text"); A("8");
            Require(!PressRaw(Key.NumPad8, PhysicalKey.NumPad7, 0xffb8, "8", "8", "8"), "mismatched physical keypad key cannot acquire application encoding"); A("8");
            Require(!PressRaw(Key.NumPad8, PhysicalKey.NumPad8, 0xffb7, "8", "8", "8"), "mismatched keysym cannot acquire application encoding"); A("8");
            Require(!PressRaw(Key.NumPad8, PhysicalKey.NumPad8, 0xffb8, "8", "８", "８"), "different layout text is preserved"); A("８");
            Require(!PressRaw(Key.NumPad8, PhysicalKey.NumPad8, 0xffb8, "8", "8", "8", format: null), "missing X11 metadata remains native text"); A("8");
            Require(!PressRaw(Key.NumPad8, PhysicalKey.NumPad8, 0xffb8, "8", "8", "8", format: KnownPlatformKeyInfoFormats.Wayland), "unproven other platform does not claim keypad text"); A("8");
            Require(!PressRaw(Key.NumPad8, PhysicalKey.NumPad8, 0xffb8, "8", "8", "8", consumed: null), "unknown consumed modifiers do not claim numeric keypad"); A("8");
            Require(!PressRaw(Key.NumPad8, PhysicalKey.NumPad8, 0xffb8, "8", "8", "8", consumed: RawInputModifiers.Shift), "consumed layout Shift stays ordinary text"); A("8");
            Require(!PressRaw(Key.NumPad8, PhysicalKey.NumPad8, 0xffb8, "@", "@", "@", modifiers: RawInputModifiers.Control | RawInputModifiers.Alt,
                consumed: RawInputModifiers.Control | RawInputModifiers.Alt), "AltGr layout text stays ordinary input"); A("@");
            Require(!PressRaw(Key.ImeProcessed, PhysicalKey.NumPad8, 0xffb8, "8", null, null, consumed: null), "processed IME never synthesizes keypad input");
            Require(!PressRaw(Key.DeadCharProcessed, PhysicalKey.NumPad8, 0xffb8, "8", null, null, consumed: null), "dead char never synthesizes keypad input");
            window.KeyTextInput("あ"); A("あ");
            Console.WriteLine("Native keypad vectors: frozen SS3 x, all ten exact numeric keypad SS3 frames, repeats and ordinary/layout/IME text ownership preserved.");

            // DEC66 and the 1035 override are independent. No application
            // mode, restored 1035h or a true RIS may not retain old encoding.
            aTab.ScreenBuffer.FeedText("\x1b[?1035h"); Require(!Digit(8), "1035h restores ordinary numeric text"); A("8");
            aTab.ScreenBuffer.FeedText("\x1b[?1035l"); Require(Digit(8), "1035l re-enables explicit numeric override"); A("\x1bOx");
            aTab.ScreenBuffer.FeedText("\x1b>"); Require(!Digit(8), "DECKPNM disables application keypad"); A("8");
            aTab.ScreenBuffer.FeedText("\x1b[?66h"); Require(Digit(8), "ordinary DEC66h enables application keypad with the retained explicit override"); A("\x1bOx");
            aTab.ScreenBuffer.ClearAll(); Require(Digit(8), "local display clear retains terminal keypad modes"); A("\x1bOx");
            aTab.ScreenBuffer.FeedText("\x1b[?66l"); Require(!Digit(8), "DEC66l disables application keypad"); A("8");
            Require(PressRaw(Key.NumPad5, PhysicalKey.NumPad5, 0xff9d, null, null, null), "installed X11 KP_Begin logical fallback is plain keypad center"); A("\x1b[E");
            Require(PressRaw(Key.Clear, PhysicalKey.NumPad5, 0xff9d, null, null, null), "frozen logical Clear alias uses same exact keypad center route"); A("\x1b[E");
            Require(!PressRaw(Key.Clear, PhysicalKey.None, 0xff0b, null, null, null), "unrelated nonkeypad Clear stays unchanged");
            aTab.ScreenBuffer.FeedText("\x1b[?66h\x1b[?1035h\x1b[?1035:1l");
            Require(!Digit(8), "malformed DEC subparameter cannot erase ignore-keypad-with-NumLock guard"); A("8");
            aTab.ScreenBuffer.FeedText("\x1b[?1035l"); Require(Digit(8), "valid explicit reset restores application input"); A("\x1bOx");
            aTab.ScreenBuffer.FeedText("\x1b" + "c"); Require(!Digit(8), "RIS resets application and override"); A("8");
            aTab.ScreenBuffer.FeedText("\x1b="); Require(!Digit(8), "post-RIS application mode alone cannot reuse retired override"); A("8");
            aTab.ScreenBuffer.FeedText("\x1b[?1035l"); Require(Digit(8), "actual new explicit mode visit restores numeric application encoding"); A("\x1bOx");

            // Real mounted nonzero scrollback: the admitted raw key resets
            // position and synchronously publishes the viewport transition.
            // Replace with the independent same-ID tab inside that callback;
            // neither a stale SS3 nor derived digit may enter either endpoint.
            RetireOnScrollbackReset(restoreImmediately: false);
            Require(!Digit(8), "fresh replacement uses its own ordinary numeric mode"); B("8");
            a.Session = aTab; Pump(70);
            Require(Owns(a) && Digit(8), "fresh original attachment can use its admitted application mode"); A("\x1bOx");
            RetireOnScrollbackReset(restoreImmediately: true);
            Require(Owns(a) && Digit(8), "fresh input after exact same-session ABA is admitted once again"); A("\x1bOx");
            Console.WriteLine("Native keypad reentry vector: real nonzero history reset, synchronous same-ID replacement and attachment ABA consume old raw key without either byte route; fresh keys work.");
            RetireOnVisualReset(visibility: true);
            Require(Owns(a) && Digit(8), "fresh input after actual visibility ABA uses the exact original application mode"); A("\x1bOx");
            RetireOnVisualReset(visibility: false);
            Require(Owns(a) && Digit(8), "fresh input after actual focus ABA uses the exact original application mode"); A("\x1bOx");
            Console.WriteLine("Native keypad visual ABA vector: actual same-canvas visibility and focus loss/restore inside viewport notification refuse old raw key without fallback; fresh exact frames.");
            Focus(b);
            Require(!Digit(8), "same-ID different owner retains its independent normal numeric mode"); B("8");
            Require(Exact(aSink, expectedA) && Owns(b), "peer ordinary input cannot reuse first owner's application mode");
            Focus(a);
            Require(Digit(8), "return to original owner preserves its admitted mode"); A("\x1bOx");
            Focus(editor);
            Require(!PressRaw(Key.NumPad8, PhysicalKey.NumPad8, 0xffb8, "8", "8", "8") && editor.Text == "8" &&
                Exact(aSink, expectedA) && Exact(bSink, expectedB) && Inert(aTab) && Inert(bTab),
                "actual outside editor receives its own text, neither terminal claims it");
            Console.WriteLine("Native keypad accepted: exact Linux X11-metadata application digit and keypad center, normal and reset modes, no duplicate text or peer mutation.");

            void RetireOnScrollbackReset(bool restoreImmediately)
            {
                var rows = aTab.ScreenBuffer.GetSnapshot(0).Rows;
                aTab.ScreenBuffer.FeedText("\x1b[H" + string.Join("\r\n",
                    Enumerable.Range(0, rows + 12).Select(index => $"keypad-history-{index:D3}")));
                Pump(75);
                var offset = typeof(TerminalCanvas).GetField("_scrollOffset", hidden)!;
                var attachmentVisit = typeof(TerminalCanvas).GetField("_terminalAttachmentVisit", hidden)!;
                var point = a.TranslatePoint(new Point(30, 30), window)!.Value;
                Require(Owns(a) && ReferenceEquals(a.Session, aTab) && aTab.ScreenBuffer.ScrollbackCount >= 12 &&
                    window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, a) || a.IsVisualAncestorOf(hit)),
                    "actual owned terminal has nonzero real history and wheel hit");
                window.MouseWheel(point, new Vector(0, 1), default); Pump(70);
                Require((int)offset.GetValue(a)! > 0 && Owns(a), "physical scrollback is away from live position");
                var visit = (int)attachmentVisit.GetValue(a)!;
                var changed = typeof(TerminalCanvas).GetEvent("ScrollbackViewportChanged", hidden)!;
                var add = changed.GetAddMethod(true)!; var remove = changed.GetRemoveMethod(true)!;
                var reentered = 0;
                EventHandler onReset = (_, _) =>
                {
                    if (reentered != 0 || (int)offset.GetValue(a)! != 0 || !ReferenceEquals(a.Session, aTab)) return;
                    reentered++;
                    a.Session = bTab;
                    Require(ReferenceEquals(a.Session, bTab) && aTab.Id == bTab.Id &&
                        (int)attachmentVisit.GetValue(a)! > visit, "synchronous actual viewport callback replaces exact attachment with same-ID peer");
                    if (restoreImmediately) a.Session = aTab;
                };
                add.Invoke(a, [onReset]);
                try
                {
                    Require(Digit(8) && reentered == 1 && (int)offset.GetValue(a)! == 0 &&
                        (int)attachmentVisit.GetValue(a)! > visit && Owns(a) &&
                        ReferenceEquals(a.Session, restoreImmediately ? aTab : bTab) && Exact(aSink, expectedA) && Exact(bSink, expectedB),
                        "actual viewport publication retires old admitted key before queue handoff, no derived fallback or replacement bytes");
                }
                finally { remove.Invoke(a, [onReset]); }
            }

            void RetireOnVisualReset(bool visibility)
            {
                var rows = aTab.ScreenBuffer.GetSnapshot(0).Rows;
                aTab.ScreenBuffer.FeedText("\x1b[H" + string.Join("\r\n",
                    Enumerable.Range(0, rows + 12).Select(index => $"keypad-visual-history-{index:D3}")));
                Pump(70);
                var offset = typeof(TerminalCanvas).GetField("_scrollOffset", hidden)!;
                var attachmentVisit = typeof(TerminalCanvas).GetField("_terminalAttachmentVisit", hidden)!;
                var point = a.TranslatePoint(new Point(30, 30), window)!.Value;
                Require(Owns(a) && ReferenceEquals(a.Session, aTab) && aTab.ScreenBuffer.ScrollbackCount >= 12 &&
                    ReferenceEquals(window.InputHitTest(point), a), "actual same original canvas owns the visible wheel hit");
                window.MouseMove(point); window.MouseWheel(point, new Vector(0, 1), default);
                Pump(70);
                Require((int)offset.GetValue(a)! > 0 && Owns(a), "actual main history before admitted application key");
                var visit = (int)attachmentVisit.GetValue(a)!;
                var changed = typeof(TerminalCanvas).GetEvent("ScrollbackViewportChanged", hidden)!;
                var add = changed.GetAddMethod(true)!; var remove = changed.GetRemoveMethod(true)!;
                var reentered = 0;
                EventHandler onReset = (_, _) =>
                {
                    if (reentered != 0 || (int)offset.GetValue(a)! != 0 || !ReferenceEquals(a.Session, aTab)) return;
                    reentered++;
                    if (visibility)
                    {
                        a.IsVisible = false;
                        Require(!a.IsEffectivelyVisible, "actual synchronous same-canvas visibility loss");
                        a.IsVisible = true;
                    }
                    else
                    {
                        Require(editor.Focus() && editor.IsFocused && !a.IsFocused,
                            "actual synchronous unrelated editor takes focus from same mounted canvas");
                    }
                    Require(a.IsEffectivelyVisible && a.Focus() && Owns(a) && ReferenceEquals(a.Session, aTab) &&
                        (int)attachmentVisit.GetValue(a)! == visit && window.IsActive,
                        "actual same original owner/focus/attachment restored before old raw key resumes");
                };
                add.Invoke(a, [onReset]);
                try
                {
                    Require(Digit(8) && reentered == 1 && (int)offset.GetValue(a)! == 0 &&
                        (int)attachmentVisit.GetValue(a)! == visit && Owns(a) && ReferenceEquals(a.Session, aTab) &&
                        Exact(aSink, expectedA) && Exact(bSink, expectedB) && string.IsNullOrEmpty(editor.Text),
                        "retired exact visibility/focus ABA consumes old raw application key without either byte route or derived editor text");
                }
                finally { remove.Invoke(a, [onReset]); }
            }

            bool Digit(int digit)
            {
                var text = digit.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return PressRaw((Key)((int)Key.NumPad0 + digit), (PhysicalKey)((int)PhysicalKey.NumPad0 + digit),
                    (uint)(0xffb0 + digit), text, text, text);
            }
            bool PressRaw(Key key, PhysicalKey physical, uint keySym, string? symbol, string? text, string? alternate,
                RawInputModifiers modifiers = RawInputModifiers.None, RawInputModifiers? consumed = RawInputModifiers.None,
                string? format = KnownPlatformKeyInfoFormats.X11)
            {
                var down = raw.Invoke([keyboard, 100UL, root, RawKeyEventType.KeyDown, key, modifiers,
                    physical, symbol, KeyDeviceType.Keyboard]);
                uint[] scanCodes = [90, 87, 88, 89, 83, 84, 85, 79, 80, 81];
                var offset = (int)physical - (int)PhysicalKey.NumPad0;
                if (format is not null)
                    infoProperty.SetValue(down, new PlatformKeyInfo(format) { VirtualKey = keySym,
                        ScanCode = offset is >= 0 and < 10 ? scanCodes[offset] : null });
                keyTextProperty.SetValue(down, text); alternateProperty.SetValue(down, alternate);
                consumedProperty.SetValue(down, consumed);
                input!((RawInputEventArgs)down);
                var handled = handledProperty.GetValue(down) is true;
                // Installed X11 DispatchInput invokes RawTextInput only if
                // RawKeyEventArgs.Handled is false and the derived text exists.
                if (!handled && text is { Length: > 0 }) window.KeyTextInput(text);
                window.KeyRelease(key, modifiers, physical, symbol);
                Pump(70);
                return handled;
            }
        }
        finally { window.Close(); }

        bool Owns(Control control) => control.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), control);
        void Focus(Control control)
        {
            var point = control.TranslatePoint(new Point(20, Math.Min(20, control.Bounds.Height / 2)), window)!.Value;
            Require(window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)),
                "real mounted control owns physical focus hit");
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            Pump(80);
            Require(Owns(control), "exact mounted control owns native focus");
        }
        static bool Exact(PasteFrameRecorder sink, List<string> expected) => sink.Frames.Count == expected.Count && ExactPrefix(sink, expected);
        static bool ExactPrefix(PasteFrameRecorder sink, List<string> expected) => sink.Frames.Take(expected.Count)
            .Select((frame, index) => frame.SequenceEqual(Encoding.UTF8.GetBytes(expected[index]))).All(exact => exact);
        static bool Inert(TerminalTab tab) => tab.WorkingDirectory is null && tab.RemoteHost is null &&
            typeof(TerminalTab).GetField("_session", hidden)!.GetValue(tab) is null;
        static InteractivePtySession Attach(TerminalTab tab, PasteFrameRecorder sink)
        {
            // Existing inert constructor, fixed descriptor only; no process or
            // actual shell/SSH/provider is launched.
            var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
                "offline-fixture", "/fixture", registered: true)!;
            var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
                [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
            var session = (InteractivePtySession)ctor.Invoke([tab.Id, plan, sink, Array.Empty<byte>(), tab.ScreenBuffer]);
            typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(tab, Task.FromResult(session));
            return session;
        }
    }
}
