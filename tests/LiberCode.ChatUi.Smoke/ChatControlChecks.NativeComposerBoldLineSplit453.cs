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
    // Frozen ComposerPromptEditorTiptap.input.browser.test.tsx:453,
    // the explicit Shift+Enter inside simple bold source slice only.
    // Native literal editor, no rich DOM/mark-caret or send behavior.
    internal static void NativeComposerBoldLineSplit453()
    {
        const string authored = "**bold** after";
        const int rawCaret = 4; // after 'bo', including the two literal opening stars
        const string originalNative = "**bo\nld** after";
        const string expected = "**bo**\n**ld** after";
        const int expectedCaret = 9;
        var engine = new InMemoryOrchestrationEngine();
        var owner = engine.CreateThread("composer-bold-split453", "Fixture", "Inert ordinary draft", Selection);
        var other = engine.CreateThread("composer-bold-split453", "Fixture", "Independent ordinary draft", Selection);
        var ownerEvents = engine.GetEvents(owner.ThreadId).ToArray();
        var otherEvents = engine.GetEvents(other.ThreadId).ToArray();
        var vm = new MainWindowViewModel(engine, staticPreview: true);
        vm.Settings.StopProviderBackgroundRefresh();
        vm.ActiveThread = owner;
        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 900, Height = 520, Content = composer };
        try
        {
            window.Show();
            window.Activate();
            Pump(180);
            var input = composer.FindControl<TextBox>("MessageInput")!;
            WaitFor(() => input.IsEffectivelyVisible && input.IsEffectivelyEnabled && input.Bounds.Width > 0 &&
                TopLevel.GetTopLevel(input) == window, "actual ordinary synthetic composer is mounted and visible");
            var point = input.TranslatePoint(new Point(input.Bounds.Width / 2, 12), window)!.Value;
            Require(window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, input) || input.IsVisualAncestorOf(hit)),
                "actual native editor owns the initial physical click");
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump(80);
            Require(input.IsFocused && vm.IsStaticPreview && !vm.IsImportedPreview &&
                vm.Providers.Count == 0 && input.NewLine == "\n" && !input.IsReadOnly && Unsent(),
                "actual native focused Linux source editor with ordinary unsent inert owner");

            // These actual refusal/ordinary controls already use normal
            // native replacement, not a formatting engine or a send route.
            var refusals = new (string Name, string Text, int Caret)[]
            {
                ("plain", "ordinary body", 5),
                ("closing edge", authored, 6),
                ("opening edge", authored, 2),
                ("escaped", "\\**bold** after", 5),
                ("three stars", "***bold*** after", 5),
                ("inline code", "`**bold**` after", 5),
                ("fenced code", "~~~md\n**bold** after\n~~~", 10),
                ("quote", "> **bold** after", 6),
                ("nested", "**a *bold* c** d", 7),
                ("unbalanced", "**bold after", 4),
                ("two spans", "**bold** then **other**", 4),
                ("literal reference", "**bold** [reference]", 4)
            };
            foreach (var refusal in refusals)
            {
                Place(refusal.Text, refusal.Caret);
                ShiftEnter();
                var literal = refusal.Text.Insert(refusal.Caret, "\n");
                Require(Exact(literal, refusal.Caret + 1) && Unsent(),
                    "actual normal newline does not repair ambiguous or literal source: " + refusal.Name);
            }
            Place("**bold** after", 4);
            input.CaretIndex = 4;
            input.SelectionStart = 2;
            input.SelectionEnd = 4;
            Pump(80);
            Require(input.SelectionStart == 2 && input.SelectionEnd == 4 && input.IsFocused,
                "actual noncollapsed native selection is owned before replacement");
            ShiftEnter();
            Require(Exact("**\nld** after", 3) && Unsent(),
                "noncollapsed selection retains actual ordinary native newline replacement, no injected markers");
            Console.WriteLine("Native composer bold line split 453 controls: twelve ordinary/ambiguous/literal source cases and real noncollapsed selection retain exact normal newline, caret and unsent history.");

            Place(authored, rawCaret);
            Console.WriteLine("Native composer bold line split 453 preflight: exact frozen authored simple bold source, actual collapsed native raw caret after bo, physical Shift+Enter only, no provider or send.");
            ShiftEnter();
            var observed = input.Text;
            if (Exact(originalNative, rawCaret + 1) && Unsent())
                Console.WriteLine("Native composer bold line split 453 old outcome: native physical Shift+Enter inserts a plain newline inside the exact bold span, leaving both source halves unmatched.");
            Require(Exact(expected, expectedCaret) && Unsent(),
                "Native composer bold line split 453 regression: physical newline inside simple bold source must keep both halves balanced and caret in continuation");
            window.KeyTextInput("z");
            Pump(100);
            Require(Exact("**bo**\n**zld** after", expectedCaret + 1) && Unsent() &&
                vm.ActiveThread?.ThreadId == owner.ThreadId && observed == expected,
                "actual subsequent input is within second literal bold span, no source rewriting elsewhere");
            Console.WriteLine("Native composer bold line split 453 accepted: actual Shift+Enter keeps exact simple bold source balanced on both lines, caret and subsequent typing in continuation, ordinary refusal controls and unsent owners intact.");

            void Place(string text, int caret)
            {
                vm.ComposerText = text;
                Pump(120);
                Require(input.Focus(), "actual source editor regains focus");
                input.CaretIndex = input.SelectionStart = input.SelectionEnd = caret;
                Pump(80);
                Require(Exact(text, caret) && vm.ActiveThread?.ThreadId == owner.ThreadId && Unsent(),
                    "actual authored source and raw caret are current before key");
            }

            void ShiftEnter()
            {
                window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
                Pump(140);
            }

            bool Exact(string text, int caret) => input.IsFocused && input.Text == text && vm.ComposerText == text &&
                input.CaretIndex == caret && input.SelectionStart == caret && input.SelectionEnd == caret;
        }
        finally { window.Close(); vm.CloseOrchestration(); }

        bool Unsent() => !vm.IsActiveThreadRunning && !vm.HasQueuedPrompts && vm.Providers.Count == 0 &&
            vm.ActiveThread?.ThreadId == owner.ThreadId && engine.ListThreads().Count == 2 &&
            engine.GetThread(owner.ThreadId) == owner && engine.GetThread(other.ThreadId) == other &&
            engine.GetEvents(owner.ThreadId).SequenceEqual(ownerEvents) &&
            engine.GetEvents(other.ThreadId).SequenceEqual(otherEvents);
    }
}
