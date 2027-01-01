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
    // FINAL-only compatibility control for :453's ordinary source editor.
    // Exercise the existing default native Shift+Enter list and plaintext
    // paths with real physical key events; no provider/send/undo engine change.
    internal static void NativeComposerBoldLineSplit453ListGuards()
    {
        var engine = new InMemoryOrchestrationEngine();
        var owner = engine.CreateThread("composer-bold-list-453-guard", "Fixture", "Inert list controls", Selection);
        var other = engine.CreateThread(owner.ProjectId, "Fixture", "Independent inert owner", Selection);
        var ownerEvents = engine.GetEvents(owner.ThreadId).ToArray();
        var otherEvents = engine.GetEvents(other.ThreadId).ToArray();
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = owner };
        vm.Settings.StopProviderBackgroundRefresh();
        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 900, Height = 520, Content = composer };
        try
        {
            window.Show();
            window.Activate();
            Pump(180);
            var input = composer.FindControl<TextBox>("MessageInput")!;
            WaitFor(() => window.IsActive && input.IsEffectivelyVisible && input.IsEffectivelyEnabled &&
                input.Bounds.Width > 0 && ReferenceEquals(TopLevel.GetTopLevel(input), window),
                "actual ordinary native list guard editor is mounted and owns its window");
            var point = input.TranslatePoint(new Point(input.Bounds.Width / 2, 12), window)!.Value;
            Require(window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, input) || input.IsVisualAncestorOf(hit)),
                "actual native input owns initial physical focus pointer");
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump(80);
            Require(input.IsFocused && input.NewLine == "\n" && vm.Settings.ContinueMarkdownLists &&
                vm.IsStaticPreview && !vm.IsImportedPreview && !input.IsReadOnly && Unsent(),
                "existing default-on literal Markdown list preference and ordinary local owner retain native focus");

            // These exact values come from the established native list smoke;
            // no new semantic list behavior is requested by the bold fix.
            EndAndInsert("1. item", "1. item\n2. ");
            EndAndInsert("- foo", "- foo\n- ");
            EndAndInsert("ordinary body", "ordinary body\n");
            // Existing Shift+Enter deliberately excludes task continuation.
            EndAndInsert("- [ ] todo", "- [ ] todo\n");

            // A bold-containing bullet is not this change's ordinary plain
            // source slice. The existing list continuation wins unchanged;
            // no inferred inline bold repair crosses the list boundary.
            const string raw = "- **bold** after";
            Place(raw);
            Press(Key.Home, RawInputModifiers.None, PhysicalKey.Home);
            for (var i = 0; i < 6; i++) Press(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight);
            WaitFor(() => Exact(raw, 6), "physical Home and Right establish exact caret inside original native bullet source");
            Press(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter);
            Pump(100);
            Require(Exact("- **bo\n- ld** after", 9) && Unsent(),
                "existing native bullet continuation keeps its exact original behavior; new plain-bold helper does not intercept it");
            Console.WriteLine("Native composer bold line split 453 list guards accepted: actual default ordered/unordered Shift+Enter, plaintext/task newline and existing bold-containing bullet route retain prior native behavior; no send or owner mutation.");

            void Place(string value)
            {
                vm.ComposerText = value;
                Pump(120);
                Require(input.Focus() && input.Text == value && vm.ComposerText == value && Unsent(),
                    "exact ordinary native draft is current before physical caret motion");
            }
            void EndAndInsert(string rawText, string expected)
            {
                Place(rawText);
                Press(Key.End, RawInputModifiers.None, PhysicalKey.End);
                WaitFor(() => Exact(rawText, rawText.Length), "actual native End puts exact collapsed caret at original source end");
                Press(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter);
                Pump(100);
                Require(Exact(expected, expected.Length) && Unsent(),
                    "existing literal native default Shift+Enter source/caret remains exact for: " + rawText);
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

        bool Unsent() => !vm.IsActiveThreadRunning && !vm.HasQueuedPrompts && vm.Providers.Count == 0 &&
            vm.ActiveThread?.ThreadId == owner.ThreadId && engine.ListThreads().Count == 2 &&
            engine.GetThread(owner.ThreadId) == owner && engine.GetThread(other.ThreadId) == other &&
            engine.GetEvents(owner.ThreadId).SequenceEqual(ownerEvents) && engine.GetEvents(other.ThreadId).SequenceEqual(otherEvents);
    }
}
