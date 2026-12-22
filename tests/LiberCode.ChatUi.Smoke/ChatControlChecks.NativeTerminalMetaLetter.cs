using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Controls;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTerminalMetaLetter()
    {
        Require(OperatingSystem.IsLinux(), "Linux X11 keyboard routing only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var first = new TerminalTab("same-id", "Fixture A", "");
        using var second = new TerminalTab("same-id", "Fixture B", "");
        using var sinkA = new MetaLetterFrameSink();
        using var sinkB = new MetaLetterFrameSink();
        using var sessionA = Attach(first, sinkA);
        using var sessionB = Attach(second, sinkB);
        var a = new TerminalCanvas { Session = first };
        var b = new TerminalCanvas { Session = second };
        var editor = new TextBox();
        var panes = new Grid { RowDefinitions = new RowDefinitions("*,*,Auto"), Children = { a, b, editor } };
        Grid.SetRow(b, 1);
        Grid.SetRow(editor, 2);
        var window = new Window { Width = 700, Height = 560, Content = panes };
        window.Show();
        try
        {
            Pump(180);
            FocusByPointer(a);
            const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var top = (TopLevel)window;
            object? Read(object instance, string name) =>
                (instance.GetType().GetProperty(name, members) ??
                    instance.GetType().GetInterfaces().Select(t => t.GetProperty(name)).FirstOrDefault(p => p is not null))
                    ?.GetValue(instance);
            var platform = typeof(TopLevel).GetProperty("PlatformImpl", members | BindingFlags.DeclaredOnly)?.GetValue(top) ??
                throw new InvalidOperationException("The actual mounted platform did not provide its input implementation.");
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
            var p = raw.GetParameters();
            var handledProperty = typeof(RawInputEventArgs).GetProperty("Handled", members)!;
            var infoProperty = rawType.GetProperty("PlatformKeyInfo", members)!;
            var infoType = Nullable.GetUnderlyingType(infoProperty.PropertyType) ?? infoProperty.PropertyType;
            var infoCtor = infoType.GetConstructors(members)
                .Where(ctor => ctor.GetParameters() is [{ ParameterType: var format }, ..] && format == typeof(string))
                .OrderBy(ctor => ctor.GetParameters().Length).First();
            var keyTextProperty = rawType.GetProperty("KeyText", members)!;
            var alternateProperty = rawType.GetProperty("AlternateKeyText", members)!;
            var consumedProperty = rawType.GetProperty("ConsumedModifiers", members)!;
            Require(keyboard is not null && p[0].ParameterType.IsInstanceOfType(keyboard) &&
                p[2].ParameterType.IsInstanceOfType(root) && input is not null && handledProperty?.CanRead == true &&
                infoProperty.CanWrite && keyTextProperty.CanWrite && alternateProperty.CanWrite && consumedProperty.CanWrite,
                "The mounted raw input callback and exact key-event metadata are available.");
            Require(a.IsFocused && !b.IsFocused && sinkA.Text.Length == 0 && sinkB.Text.Length == 0 &&
                root is not null && keyboard is not null && input is not null,
                "Terminal Meta preflight: the first real canvas has focus and both same-ID inert endpoints are silent.");
            Console.WriteLine("Terminal Meta preflight: the first real canvas has focus and both same-ID inert endpoints are silent.");

            var claimed = Press(Key.A, RawInputModifiers.Alt, PhysicalKey.A, "a", "a", RawInputModifiers.None);
            WaitFor(() => sinkA.Text.Length != 0, "The owned local terminal received the input frame.");
            if (!claimed && sinkA.Text == "a" && sinkB.FrameCount == 0)
                Console.WriteLine("Terminal Meta old outcome: X11 Alt+a fell through to one plain a on the actual endpoint.");
            Require(claimed && sinkA.HasSingleMetaAFrame && sinkB.FrameCount == 0,
                "Terminal Meta red: an unconsumed Linux X11 Alt+a sends one ESC+a frame without duplicate native text.");

            // Repeated native KeyDown before key-up sends exactly one frame per repeat.
            Require(Press(Key.A, RawInputModifiers.Alt, PhysicalKey.A, "a", "a", RawInputModifiers.None) &&
                Press(Key.A, RawInputModifiers.Alt, PhysicalKey.A, "a", "a", RawInputModifiers.None),
                "Both repeated Alt key events are consumed.");
            window.KeyRelease(Key.A, RawInputModifiers.Alt, PhysicalKey.A, "a");
            window.KeyTextInput("a");
            window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            Require(!Press(Key.A, RawInputModifiers.Meta, PhysicalKey.A, "a", null, RawInputModifiers.None),
                "The Linux OS Meta modifier is not the terminal Alt chord.");
            Require(!Press(Key.A, RawInputModifiers.Alt, PhysicalKey.A, "a", null, null),
                "Missing layout metadata cannot be used to claim input.");
            Require(!Press(Key.A, RawInputModifiers.Alt, PhysicalKey.A, "a", "a", RawInputModifiers.None,
                KnownPlatformKeyInfoFormats.Wayland),
                "A platform without the X11 handled-to-text contract keeps its own text path.");
            Require(!Press(Key.Q, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.Q,
                "@", "@", RawInputModifiers.Control | RawInputModifiers.Alt),
                "AltGr composition belongs to the keyboard layout.");
            Require(!Press(Key.A, RawInputModifiers.Alt, PhysicalKey.A, "a", "å", RawInputModifiers.None),
                "A different composed payload is not replaced by the physical key character.");
            Require(!Press(Key.A, RawInputModifiers.Alt, PhysicalKey.A, "a", "a", RawInputModifiers.Alt),
                "Even an ASCII symbol remains layout text when Alt is consumed.");
            Require(!Press(Key.None, RawInputModifiers.Alt, PhysicalKey.A, "ф", "ф", RawInputModifiers.None),
                "A physical Latin-key position never rewrites a non-Latin layout.");
            Require(!Press(Key.ImeProcessed, RawInputModifiers.Alt, PhysicalKey.A, "a", null, null),
                "Avalonia IME processing is never claimed.");
            Require(!Press(Key.DeadCharProcessed, RawInputModifiers.Alt, PhysicalKey.A, "a", null, null),
                "An unresolved dead key is never claimed.");
            window.KeyTextInput("あ"); // A separate committed text event is never suppressed.
            const string expectedA = "\u001ba\u001ba\u001baa\u0001a@åaфあ";
            WaitFor(() => sinkA.Text.Length >= expectedA.Length, "The original owner delivered its guarded input.");
            Require(sinkA.Text == expectedA && sinkB.FrameCount == 0,
                "Native text, other modifiers, non-Latin layout, separate composition and repeat stay byte exact.");

            FocusByPointer(b);
            var hostActions = 0;
            var hostBinding = new KeyBinding
            {
                Gesture = new KeyGesture(Key.A, KeyModifiers.Alt),
                Command = new RelayCommand(() => hostActions++)
            };
            window.KeyBindings.Add(hostBinding);
            Require(Press(Key.A, RawInputModifiers.Alt, PhysicalKey.A, "a", "a", RawInputModifiers.None) &&
                hostActions == 1 && sinkB.FrameCount == 0,
                "The already claimed application shortcut still wins over the focused terminal.");
            window.KeyBindings.Remove(hostBinding);
            Require(Press(Key.A, RawInputModifiers.Alt, PhysicalKey.A, "a", "a", RawInputModifiers.None),
                "The newly focused terminal can now own the unclaimed chord.");
            WaitFor(() => sinkB.Text.Length != 0, "The independent second endpoint received its one frame.");
            Require(b.IsFocused && !a.IsFocused && sinkB.HasSingleMetaAFrame &&
                sinkA.Text == expectedA && hostActions == 1,
                "Changing physical focus, even between equal tab IDs, never reuses an earlier endpoint.");

            FocusByPointer(editor);
            Require(editor.IsFocused && !a.IsFocused && !b.IsFocused &&
                !Press(Key.A, RawInputModifiers.Alt, PhysicalKey.A, "a", null, RawInputModifiers.None) &&
                sinkA.Text == expectedA && sinkB.Text == "\u001ba",
                "A real nonterminal editor outside the canvases cannot send terminal input.");
            Console.WriteLine("Terminal Meta accepted: one X11 ESC+a frame, no duplicate text, layout guards and exact focus ownership.");

            bool Press(Key key, RawInputModifiers modifiers, PhysicalKey physical, string symbol, string? text,
                RawInputModifiers? consumed, string format = KnownPlatformKeyInfoFormats.X11)
            {
                var down = raw.Invoke([keyboard, 100UL, root, RawKeyEventType.KeyDown, key, modifiers,
                    physical, symbol, KeyDeviceType.Keyboard]);
                var infoArgs = infoCtor.GetParameters().Select((arg, index) => index == 0 ? (object?)format :
                    arg.HasDefaultValue ? arg.DefaultValue : arg.ParameterType.IsValueType
                        ? Activator.CreateInstance(arg.ParameterType) : null).ToArray();
                infoProperty.SetValue(down, infoCtor.Invoke(infoArgs));
                keyTextProperty.SetValue(down, text);
                alternateProperty.SetValue(down, symbol);
                consumedProperty.SetValue(down, consumed);
                // Route through the real mounted platform callback, emulating only X11's conditional derived text.
                input!((RawInputEventArgs)down);
                var handled = handledProperty.GetValue(down) is true;
                if (!handled && text is { Length: > 0 })
                    window.KeyTextInput(text);
                Pump(100);
                return handled;
            }
        }
        finally { window.Close(); }

        static InteractivePtySession Attach(TerminalTab tab, MetaLetterFrameSink sink)
        {
            // A descriptor and an injected in-memory transport only; never starts a process.
            var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
                "offline-fixture", "/fixture", registered: true)!;
            var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
                [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
            var session = (InteractivePtySession)ctor.Invoke([tab.Id, plan, sink, Array.Empty<byte>(), tab.ScreenBuffer]);
            typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(tab, Task.FromResult(session));
            return session;
        }

        void FocusByPointer(Control target)
        {
            var point = target.TranslatePoint(new Point(20, Math.Min(20, target.Bounds.Height / 2)), window)!.Value;
            Require(window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit)),
                "Measured pointer input belongs to the requested mounted control.");
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump(80);
        }
    }

    private sealed class MetaLetterFrameSink : ITerminalPtyTransport
    {
        private readonly TaskCompletionSource<int?> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<byte[]> _frames = [];

        public int FrameCount { get { lock (_frames) return _frames.Count; } }
        public string Text { get { lock (_frames) return Encoding.UTF8.GetString(_frames.SelectMany(frame => frame).ToArray()); } }
        public bool HasSingleMetaAFrame
        {
            get
            {
                lock (_frames)
                    return _frames.Count == 1 && _frames[0] is [0x1b, (byte)'a'];
            }
        }

        public Stream Output => Stream.Null;
        public Task<int?> Completion => _exit.Task;
        public ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock (_frames) _frames.Add(bytes.ToArray());
            return ValueTask.CompletedTask;
        }
        public void Resize(int columns, int rows) { }
        public void Dispose() => _exit.TrySetResult(null);
    }
}
