using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Second frozen :453 vector: explicit non-send plain Enter inside the
    // literal simple top-level bullet. Native source/caret only.
    internal static void NativeComposerBoldBulletLineSplit453()
    {
        const string authored = "- **bold** after";
        const int rawCaret = 6;
        const string oldNative = "- **bo\n- ld** after";
        const string expected = "- **bo**\n- **ld** after";
        const int expectedCaret = 13;
        var engine = new InMemoryOrchestrationEngine();
        var owner = engine.CreateThread("composer-bold-bullet453", "Fixture", "Inert ordinary draft", Selection);
        var other = engine.CreateThread(owner.ProjectId, "Fixture", "Independent inert draft", Selection);
        var ownerEvents = engine.GetEvents(owner.ThreadId).ToArray();
        var otherEvents = engine.GetEvents(other.ThreadId).ToArray();
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = owner };
        vm.Settings.StopProviderBackgroundRefresh();
        // Existing preference initialization, confined to this synthetic
        // static desktop. No settings are written or changed by the test.
        var preferenceWrites = 0;
        vm.Settings.BindComposerPreferences(
            new ComposerPreferences(SendShortcut: ComposerSendShortcut.ModifierAlways),
            _ => { preferenceWrites++; throw new InvalidOperationException("unexpected synthetic preference write"); });
        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 900, Height = 520, Content = composer };
        try
        {
            window.Show();
            window.Activate();
            Pump(180);
            var input = composer.FindControl<TextBox>("MessageInput")!;
            WaitFor(() => input.IsEffectivelyVisible && input.IsEffectivelyEnabled &&
                input.Bounds.Width > 0 && ReferenceEquals(TopLevel.GetTopLevel(input), window),
                "actual ordinary native bullet editor is mounted");
            var point = input.TranslatePoint(new Point(input.Bounds.Width / 2, 12), window)!.Value;
            Require(window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, input) || input.IsVisualAncestorOf(hit)),
                "actual native input owns its measured physical focus click");
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump(80);
            Require(input.IsFocused && !input.IsReadOnly && input.NewLine == "\n" &&
                vm.IsStaticPreview && !vm.IsImportedPreview && vm.Providers.Count == 0 &&
                NonSendMode() && Unsent(),
                "actual ordinary synthetic local editor has existing modifier-only send and list continuation preferences");

            // Existing writable ordinary list behavior must not change.
            var controls = new (string Name, string Text, int Caret, string Insertion)[]
            {
                ("plain", "ordinary body", 5, "\n"),
                ("ordinary bullet", "- item", 6, "\n- "),
                ("ordered", "1. item", 7, "\n2. "),
                ("task", "- [ ] todo", 10, "\n- [ ] "),
                ("nested", "  - **bold** after", 8, "\n  - "),
                ("escaped", "- \\**bold** after", 7, "\n- "),
                ("triple", "- ***bold*** after", 7, "\n- "),
                ("unbalanced", "- **bold after", 6, "\n- "),
                ("closing edge", authored, 8, "\n- "),
                ("opening edge", authored, 4, "\n- "),
                ("ambiguous second span", "- **bold** then **other**", 6, "\n- "),
                ("reference suffix", "- **bold** [reference]", 6, "\n- ")
            };
            foreach (var control in controls)
            {
                Place(control.Text, control.Caret);
                Enter(shift: false);
                Require(Exact(control.Text.Insert(control.Caret, control.Insertion),
                    control.Caret + control.Insertion.Length) && Unsent(),
                    "real configured ordinary Enter preserves prior fallback for: " + control.Name);
            }

            Place(authored, 4);
            Press(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight);
            Press(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight);
            Require(input.SelectionStart == 4 && input.SelectionEnd == 6 && input.IsFocused,
                "actual physical selection owns original literal bullet text before newline");
            Enter(shift: false);
            Require(Exact("- **\nld** after", 5) && Unsent(),
                "real selected source retains ordinary native newline replacement, no injected markers");
            Place(authored, rawCaret);
            Enter(shift: true);
            Require(Exact(oldNative, 9) && Unsent(),
                "previously validated exact Shift+Enter bold-containing bullet fallback remains unchanged");
            Console.WriteLine("Native composer bold bullet split 453 controls: twelve ordinary and refused source cases, real selection replacement and previous Shift+Enter list behavior retained under actual modifier-only send.");

            Place(authored, rawCaret);
            Require(NonSendMode() && !vm.IsComposerMenuOpen && !vm.HasProviderQuestion && Unsent(),
                "existing router explicitly selects NativeEditor for this non-send plain Enter");
            Console.WriteLine("Native composer bold bullet split 453 preflight: exact frozen top-level bullet source, physical Home/right raw caret after bo, explicit native modifier-only send and list continuation, no provider or send.");
            Enter(shift: false);
            if (Exact(oldNative, 9) && Unsent())
                Console.WriteLine("Native composer bold bullet split 453 old outcome: actual non-send plain Enter continues the bullet but leaves both simple bold spans unmatched.");
            Require(Exact(expected, expectedCaret) && Unsent(),
                "Native composer bold bullet split 453 regression: non-send plain Enter inside a simple bold bullet must continue balanced source and exact caret");
            window.KeyTextInput("z");
            Pump(100);
            Require(Exact("- **bo**\n- **zld** after", expectedCaret + 1) && Unsent(),
                "actual subsequent typed text remains inside second literal bold bullet, other source unchanged");
            Console.WriteLine("Native composer bold bullet split 453 accepted: actual configured non-send plain Enter balances both simple bold bullet halves, exact continuation caret and typing, prior list controls and inert owners unchanged.");

            void Place(string text, int caret)
            {
                vm.ComposerText = text;
                Pump(120);
                Require(input.Focus() && input.Text == text && vm.ComposerText == text &&
                    NonSendMode() && Unsent(), "actual authored source is current before physical caret movement");
                Press(Key.Home, RawInputModifiers.None, PhysicalKey.Home);
                for (var index = 0; index < caret; index++)
                    Press(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight);
                Require(Exact(text, caret) && Unsent(), "physical Home/right yields exact collapsed raw caret");
            }

            void Enter(bool shift)
            {
                // Never send even if a harness preference changes. The
                // real current settings and existing router must agree.
                Require(NonSendMode() && !vm.IsComposerMenuOpen && !vm.HasProviderQuestion && Unsent(),
                    "input preflight: existing configured plain Enter and Shift+Enter are non-send");
                Press(Key.Enter, shift ? RawInputModifiers.Shift : RawInputModifiers.None, PhysicalKey.Enter);
                Pump(100);
            }

            void Press(Key key, RawInputModifiers modifiers, PhysicalKey physical)
            {
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
                Pump(35);
            }

            bool Exact(string text, int caret) => input.IsFocused && input.Text == text && vm.ComposerText == text &&
                input.CaretIndex == caret && input.SelectionStart == caret && input.SelectionEnd == caret;
        }
        finally { window.Close(); vm.CloseOrchestration(); }

        bool NonSendMode() => vm.Settings.ReadComposerPreferences().SendShortcut == ComposerSendShortcut.ModifierAlways &&
            vm.Settings.RequiresComposerSendModifier(vm.ComposerText) && vm.Settings.ContinueMarkdownLists &&
            ComposerEnterPolicy.Decide(imeOwnsKey: false, plainEnter: true, matchesSendShortcut: false,
                completionOpen: false, hasSuggestion: false, hasContent: true) == ComposerEnterAction.NativeEditor;

        bool Unsent() => preferenceWrites == 0 && !vm.IsActiveThreadRunning && !vm.HasQueuedPrompts &&
            vm.Providers.Count == 0 && vm.ActiveThread?.ThreadId == owner.ThreadId && engine.ListThreads().Count == 2 &&
            engine.GetThread(owner.ThreadId) == owner && engine.GetThread(other.ThreadId) == other &&
            engine.GetEvents(owner.ThreadId).SequenceEqual(ownerEvents) &&
            engine.GetEvents(other.ThreadId).SequenceEqual(otherEvents);
    }
}
