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
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Views;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTerminalMetaLetter(bool verifyRetirement = false)
    {
        Require(OperatingSystem.IsLinux(), "Linux X11 keyboard routing only");
        if (verifyRetirement) CheckNativeDraftMetaLetter();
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
        window.Show(); window.Activate();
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
            Require(window.IsActive && window.IsVisible && a.IsFocused &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), a) && !b.IsFocused &&
                sinkA.Text.Length == 0 && sinkB.Text.Length == 0 && root is not null && keyboard is not null && input is not null,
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
            if (verifyRetirement)
            {
                // Prove the admitted old raw event cannot cross a synchronous
                // actual scrollback reset publication, even for equal tab IDs.
                FocusByPointer(a);
                var baseA = sinkA.Text;
                var baseB = sinkB.Text;
                Console.WriteLine("Terminal Meta retirement preflight: original guarded X11 route and independent same-ID endpoints passed.");
                RetireOnReset(restore: false);
                Require(MetaPress() && sinkA.Text == baseA && sinkB.Text == baseB + "\u001ba",
                    "fresh physical Meta press belongs only to the replacement tab");
                baseB = sinkB.Text;
                a.Session = first;
                Pump(70);
                Require(a.IsFocused && ReferenceEquals(a.Session, first) && MetaPress() &&
                    sinkA.Text == baseA + "\u001ba" && sinkB.Text == baseB,
                    "fresh exact original route resumes after ordinary replacement");
                baseA = sinkA.Text;
                RetireOnReset(restore: true);
                Require(MetaPress() && sinkA.Text == baseA + "\u001ba" && sinkB.Text == baseB,
                    "fresh exact original route resumes after same-owner attachment ABA");
                Console.WriteLine("Terminal Meta retirement accepted: real scrollback reset, same-ID replacement and attachment ABA consume old raw key without fallback or terminal bytes; fresh exact owner works.");

                bool MetaPress() => Press(Key.A, RawInputModifiers.Alt, PhysicalKey.A, "a", "a", RawInputModifiers.None);

                void RetireOnReset(bool restore)
                {
                    var rows = first.ScreenBuffer.GetSnapshot(0).Rows;
                    first.ScreenBuffer.FeedText("\x1b[H" + string.Join("\r\n",
                        Enumerable.Range(0, rows + 12).Select(index => $"meta-history-{index:D3}")));
                    Pump(75);
                    var offset = typeof(TerminalCanvas).GetField("_scrollOffset", hidden)!;
                    var attachmentVisit = typeof(TerminalCanvas).GetField("_terminalAttachmentVisit", hidden)!;
                    var point = a.TranslatePoint(new Point(30, 30), window)!.Value;
                    Require(window.IsActive && a.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), a) &&
                        ReferenceEquals(a.Session, first) && first.ScreenBuffer.ScrollbackCount >= 12 &&
                        window.InputHitTest(point) is Visual hit &&
                        (ReferenceEquals(hit, a) || a.IsVisualAncestorOf(hit)),
                        "actual mounted original terminal owns real history and wheel hit");
                    window.MouseMove(point);
                    window.MouseWheel(point, new Vector(0, 1), default);
                    Pump(70);
                    Require((int)offset.GetValue(a)! > 0 && a.IsFocused,
                        "physical wheel leaves the actual live scrollback position");
                    var visit = (int)attachmentVisit.GetValue(a)!;
                    var changed = typeof(TerminalCanvas).GetEvent("ScrollbackViewportChanged", hidden)!;
                    var add = changed.GetAddMethod(true)!; var remove = changed.GetRemoveMethod(true)!;
                    var reentered = 0;
                    EventHandler onReset = (_, _) =>
                    {
                        if (reentered != 0 || (int)offset.GetValue(a)! != 0 || !ReferenceEquals(a.Session, first)) return;
                        reentered++;
                        a.Session = second;
                        Require(ReferenceEquals(a.Session, second) && first.Id == second.Id &&
                            (int)attachmentVisit.GetValue(a)! > visit,
                            "synchronous actual reset replaces old attachment with the independent same-ID endpoint");
                        if (restore) a.Session = first;
                    };
                    add.Invoke(a, [onReset]);
                    try
                    {
                        var claimed = MetaPress();
                        Require(claimed && reentered == 1 && (int)offset.GetValue(a)! == 0 &&
                            (int)attachmentVisit.GetValue(a)! > visit && window.IsActive && a.IsFocused &&
                            ReferenceEquals(window.FocusManager?.GetFocusedElement(), a) &&
                            ReferenceEquals(a.Session, restore ? first : second),
                            "actual admitted raw Meta key synchronously crossed the exact requested attachment change");
                        if (!restore && sinkA.Text == baseA && sinkB.Text == baseB + "\u001ba")
                            Console.WriteLine("Terminal Meta retirement OLD red: old raw X11 ESC+a entered the independent same-ID replacement endpoint after real scrollback reset.");
                        Require(sinkA.Text == baseA && sinkB.Text == baseB,
                            "retired exact raw Meta input never enters either old or replacement terminal");
                    }
                    finally { remove.Invoke(a, [onReset]); }
                }
            }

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

    private static void CheckNativeDraftMetaLetter(bool controlVertical = false)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const string project = "meta-letter-local-draft";
        const string draft = "Unsent exact local draft";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.sqlite"));
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("project.location:" + project, checkout);
        store.WriteSetting(ProjectConfiguration.SettingKey(project), new ProjectConfiguration { OverridesActions = true }.Serialize());
        Require(store.WriteProjectComposerDraft(project, draft, null) is not null, "exact independent unsent draft exists");
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        typeof(MainWindowViewModel).GetMethod("OpenProjectDraft", hidden)!.Invoke(vm,
            [vm.Projects.Single(item => item.Id == project)]);
        var actual = ((ProjectActionRoute Route, long Visit))typeof(MainWindowViewModel)
            .GetMethod("CaptureInspectorTerminalFocusOwner", hidden)!.Invoke(vm, null)!;
        Require(actual.Route == new ProjectActionRoute(project, null, checkout, null) &&
            vm.ActiveThread is null && vm.IsProjectDraftOpen && vm.DraftProject?.Id == project &&
            vm.ComposerText == draft && reader.ListThreads().Count == 0,
            "actual VM owns the ordinary named local draft route before any thread exists");
        using var terminal = new TerminalTab("meta-draft-inert", "Exact draft terminal", "");
        using var sink = new MetaLetterFrameSink();
        var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
            "offline-fixture", "/fixture", registered: true)!;
        var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
            [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
        using var session = (InteractivePtySession)ctor.Invoke([terminal.Id, plan, sink, Array.Empty<byte>(), terminal.ScreenBuffer]);
        typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(terminal, Task.FromResult(session));
        typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!.SetValue(terminal, actual.Route);
        vm.Terminals.Add(terminal);
        vm.ActiveTerminal = terminal;
        vm.IsRightPanelOpen = false;
        vm.IsTerminalOpen = true;
        var window = new MainWindow { Width = 1260, Height = 850, DataContext = vm };
        try
        {
            window.Show(); window.Activate();
            var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            WaitFor(() => window.IsActive && canvas.IsEffectivelyVisible && canvas.IsEffectivelyEnabled &&
                canvas.Bounds.Width > 0 && canvas.Bounds.Height > 0 && ReferenceEquals(canvas.Session, terminal),
                "actual mounted draft drawer owns this exact inert terminal");
            var point = canvas.TranslatePoint(new Point(25, 25), window)!.Value;
            Require(window.InputHitTest(point) is Visual hit &&
                (ReferenceEquals(hit, canvas) || canvas.IsVisualAncestorOf(hit)),
                "physical draft terminal pointer owns the mounted hit");
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left); Pump(80);
            WaitFor(() => window.IsActive && canvas.IsFocused &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), canvas), "actual draft terminal owns focus");
            Require(ReferenceEquals(vm.ActiveTerminal, terminal) && vm.Terminals.SequenceEqual([terminal]) &&
                vm.ActiveThread is null && vm.IsProjectDraftOpen && vm.DraftProject?.Id == project &&
                ReferenceEquals(canvas.DataContext, vm) && sink.FrameCount == 0,
                "no real process, no thread and exact current mounted local draft owner");
            var beforeDraft = reader.ReadProjectComposerDraft(project) ??
                throw new InvalidOperationException("Missing actual mounted draft receipt.");
            Require(beforeDraft.Body == draft && beforeDraft.Revision.Length > 0 && beforeDraft.Attachments.Count == 0,
                "exact durable draft body, revision and attachment roster before the physical terminal key");
            if (controlVertical)
            {
                // Same actual mounted draft owner and inert transport, but use
                // the existing physical Ctrl+Up cursor gesture, not X11 text.
                window.KeyPress(Key.Up, RawInputModifiers.Control, PhysicalKey.ArrowUp, null);
                window.KeyRelease(Key.Up, RawInputModifiers.Control, PhysicalKey.ArrowUp, null);
                Pump(100);
                WaitFor(() => sink.Text.Length != 0, "actual mounted draft terminal receives its existing Ctrl+Up frame");
                Require(sink.FrameCount == 1 && sink.Text == "\u001b[1;5A" && canvas.IsFocused &&
                    ReferenceEquals(window.FocusManager?.GetFocusedElement(), canvas) &&
                    ((ProjectActionRoute Route, long Visit))typeof(MainWindowViewModel)
                        .GetMethod("CaptureInspectorTerminalFocusOwner", hidden)!.Invoke(vm, null)! == actual &&
                    vm.ActiveThread is null && vm.DraftProject?.Id == project && vm.ComposerText == draft &&
                    reader.ReadProjectComposerDraft(project) is { } currentDraft &&
                    currentDraft.Body == beforeDraft.Body && currentDraft.Revision == beforeDraft.Revision &&
                    currentDraft.Attachments.SequenceEqual(beforeDraft.Attachments) &&
                    reader.ListThreads().Count == 0 && reader.ReadComposerQueue().Count == 0,
                    "existing local pre-thread draft Ctrl+Up remains exactly one CSI frame without draft or queue change");
                Console.WriteLine("Native Ctrl vertical draft vector: actual mounted local pre-thread owner receives exact CSI 1;5A, durable draft unchanged.");
                return;
            }

            var top = (TopLevel)window;
            object? Read(object instance, string name) =>
                (instance.GetType().GetProperty(name, members) ??
                    instance.GetType().GetInterfaces().Select(t => t.GetProperty(name)).FirstOrDefault(p => p is not null))
                    ?.GetValue(instance);
            var platform = typeof(TopLevel).GetProperty("PlatformImpl", members | BindingFlags.DeclaredOnly)?.GetValue(top)
                ?? throw new InvalidOperationException("Missing mounted raw input implementation.");
            var input = Read(platform, "Input") as Action<RawInputEventArgs>;
            var inputRoot = Read(platform, "InputRoot") ?? Read(top, "InputRoot") ?? top;
            var keyboard = platform.GetType().GetField("_keyboard", hidden)?.GetValue(platform);
            var rawType = typeof(RawInputEventArgs).Assembly.GetType("Avalonia.Input.Raw.RawKeyEventArgs", throwOnError: true)!;
            var raw = rawType.GetConstructors(members).Single(candidate => candidate.GetParameters() is
                [{ }, { ParameterType: var stamp }, { }, { ParameterType: var rawKind }, { ParameterType: var rawKey },
                    { ParameterType: var rawMods }, { ParameterType: var rawPhysical }, { ParameterType: var rawSymbol },
                    { ParameterType: var device }] && stamp == typeof(ulong) && rawKind == typeof(RawKeyEventType) &&
                    rawKey == typeof(Key) && rawMods == typeof(RawInputModifiers) && rawPhysical == typeof(PhysicalKey) &&
                    rawSymbol == typeof(string) && device == typeof(KeyDeviceType));
            var p = raw.GetParameters();
            Require(input is not null && keyboard is not null && p[0].ParameterType.IsInstanceOfType(keyboard) &&
                p[2].ParameterType.IsInstanceOfType(inputRoot), "exact mounted native raw keyboard device and root");
            var handled = typeof(RawInputEventArgs).GetProperty("Handled", members)!;
            var infoProperty = rawType.GetProperty("PlatformKeyInfo", members)!;
            var infoType = Nullable.GetUnderlyingType(infoProperty.PropertyType) ?? infoProperty.PropertyType;
            var infoCtor = infoType.GetConstructors(members)
                .Where(candidate => candidate.GetParameters() is [{ ParameterType: var format }, ..] && format == typeof(string))
                .OrderBy(candidate => candidate.GetParameters().Length).First();
            var infoArgs = infoCtor.GetParameters().Select((arg, index) => index == 0 ? (object?)KnownPlatformKeyInfoFormats.X11 :
                arg.HasDefaultValue ? arg.DefaultValue : arg.ParameterType.IsValueType
                    ? Activator.CreateInstance(arg.ParameterType) : null).ToArray();
            var down = (RawInputEventArgs)raw.Invoke([keyboard, 200UL, inputRoot, RawKeyEventType.KeyDown, Key.B,
                RawInputModifiers.Alt, PhysicalKey.B, "b", KeyDeviceType.Keyboard]);
            infoProperty.SetValue(down, infoCtor.Invoke(infoArgs));
            rawType.GetProperty("KeyText", members)!.SetValue(down, "b");
            rawType.GetProperty("AlternateKeyText", members)!.SetValue(down, "b");
            rawType.GetProperty("ConsumedModifiers", members)!.SetValue(down, RawInputModifiers.None);
            input!(down);
            var claimed = handled.GetValue(down) is true;
            if (!claimed) window.KeyTextInput("b");
            Pump(100);
            WaitFor(() => sink.Text.Length != 0, "the actual owned draft terminal receives its one key frame");
            Require(claimed && sink.FrameCount == 1 && sink.Text == "\u001bb" &&
                ((ProjectActionRoute Route, long Visit))typeof(MainWindowViewModel)
                    .GetMethod("CaptureInspectorTerminalFocusOwner", hidden)!.Invoke(vm, null)! == actual &&
                vm.ActiveThread is null && vm.DraftProject?.Id == project && vm.ComposerText == draft &&
                reader.ReadProjectComposerDraft(project) is { } afterDraft &&
                afterDraft.Body == beforeDraft.Body && afterDraft.Revision == beforeDraft.Revision &&
                afterDraft.Attachments.SequenceEqual(beforeDraft.Attachments) &&
                reader.ListThreads().Count == 0 && reader.ReadComposerQueue().Count == 0,
                "actual existing local project draft Alt+b remains one exact ESC+b frame, no composer/history/queue change");
            Console.WriteLine("Terminal Meta draft vector: actual MainWindow local pre-thread draft Alt+b sends one exact ESC+b frame, no draft or durable change.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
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
