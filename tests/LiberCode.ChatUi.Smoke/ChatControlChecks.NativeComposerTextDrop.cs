using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerTextDrop()
    {
        // Frozen ComposerPromptEditorTiptap.input.browser.test.tsx:389, native Markdown source.
        const string literal = "a **bold** and *soft* word";
        var engine = new InMemoryOrchestrationEngine();
        var first = engine.CreateThread("drop", "Fixture", "First", Selection);
        var other = engine.CreateThread("drop", "Fixture", "Other", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = first };
        var composer = new Composer { DataContext = vm };
        var button = new Button { Content = "Outside the editor" };
        var window = new Window { Width = 900, Height = 500, Content = new StackPanel { Children = { button, composer } } };
        window.Show();
        try
        {
            Pump(150);
            var input = composer.FindControl<TextBox>("MessageInput")!;
            var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
            Require(input.IsEffectivelyVisible && input.IsUndoEnabled && button.Focus() && !input.IsFocused &&
                string.IsNullOrEmpty(input.Text) && vm.ComposerText.Length == 0, "start outside the empty editor without invoking a command");
            var start = new Point(input.Padding.Left + 1, input.Padding.Top + 2);
            var plain = Text(literal);
            var over = Dispatch(DragDrop.DragOverEvent, plain, start);
            var drop = Dispatch(DragDrop.DropEvent, plain, start);
            Pump(100);
            var empty = string.IsNullOrEmpty(input.Text) && vm.ComposerText.Length == 0;
            Require(input.Text == literal && vm.ComposerText == literal,
                $"Composer text drop: empty={empty}, handled={drop.Handled}.");
            Require(over.Handled && drop.Handled && over.DragEffects == DragDropEffects.Copy &&
                drop.DragEffects == DragDropEffects.Copy && input.IsFocused && input.CaretIndex == literal.Length,
                "the editor accepts a copy exactly once and retains the caret");
            Undo();
            Require(string.IsNullOrEmpty(input.Text) && vm.ComposerText.Length == 0, "one Undo removes just the dropped source");

            vm.ComposerText = "before after";
            Pump(100);
            input.CaretIndex = 0;
            var caret = presenter.TextLayout.HitTestTextPosition(7);
            var middle = presenter.TranslatePoint(new Point(caret.Left + 0.5, caret.Center.Y), input)!.Value;
            var lines = Text("foo\r\nbar");
            Dispatch(DragDrop.DragOverEvent, lines, middle);
            Dispatch(DragDrop.DropEvent, lines, middle);
            Pump(90);
            Require(vm.ComposerText == "before foo\nbarafter" && input.CaretIndex == 14, "use the pointer, not the prior caret");
            window.KeyTextInput("!");
            Pump(80);
            Require(vm.ComposerText == "before foo\nbar!after", "typing continues at the end of the drop, before following prose");

            var untouched = vm.ComposerText;
            var mixed = Text("not a private mention");
            mixed.Add(DataTransferItem.Create(DataFormat.CreateStringApplicationFormat("libercode-composer-file-mention"), "inert"));
            Dispatch(DragDrop.DropEvent, mixed, start);
            Dispatch(DragDrop.DropEvent, plain, start, DragDropEffects.Move);
            Dispatch(DragDrop.DropEvent, plain, new Point(-3, -3));
            presenter.PreeditText = "未确定";
            Dispatch(DragDrop.DropEvent, plain, start);
            presenter.PreeditText = "";
            var longText = Text(new string('q', ComposerSubmissionValidator.ProviderTurnLimit));
            Dispatch(DragDrop.DropEvent, longText, start);
            var unreadable = new DataTransfer();
            unreadable.Add(DataTransferItem.Create(DataFormat.Text, () => throw new IOException("synthetic unavailable text")));
            Dispatch(DragDrop.DropEvent, unreadable, start);
            Pump(80);
            Require(vm.ComposerText == untouched && input.Text == untouched && vm.Attachments.Count == 0,
                "mixed types, moves, outside points, composition, over-limit and unreadable data do not edit");

            var onlyText = Text("not a private payload");
            onlyText.Add(DataTransferItem.Create(DataFormat.CreateStringApplicationFormat("another-format"), "inert"));
            Dispatch(DragDrop.DropEvent, onlyText, start);
            Require(input.Text == untouched, "unrecognized extra formats do not fall back to text");

            var canceled = new DataTransfer();
            var reads = 0;
            canceled.Add(DataTransferItem.Create(DataFormat.Text, () =>
            {
                reads++;
                throw new OperationCanceledException("synthetic source canceled text transfer");
            }));
            var hover = Dispatch(DragDrop.DragOverEvent, canceled, start);
            Require(hover.Handled && hover.DragEffects == DragDropEffects.Copy && reads == 0, "hover does not read deferred text");
            var rejected = Dispatch(DragDrop.DropEvent, canceled, start);
            Pump(80);
            Require(reads == 1 && rejected.Handled && rejected.DragEffects == DragDropEffects.None &&
                input.Text == untouched && vm.ComposerText == untouched && vm.Attachments.Count == 0,
                "a canceled read rejects the copy without changing the draft or importing anything");

            var active = Dispatch(DragDrop.DragOverEvent, plain, start);
            Require(active.DragEffects == DragDropEffects.Copy && active.Handled, "a fresh drag is accepted over the first draft");
            vm.ActiveThread = other;
            Pump(110);
            Dispatch(DragDrop.DropEvent, plain, start);
            Pump(80);
            Require(vm.ComposerText.Length == 0 && string.IsNullOrEmpty(input.Text) && vm.Attachments.Count == 0 &&
                engine.GetThread(first.ThreadId)!.Turns.Count == 0 && engine.GetThread(other.ThreadId)!.Turns.Count == 0,
                "switching owner between drag and drop does not type into the other draft or send");

            void Undo()
            {
                var modifier = ClipboardModifier(Key.C);
                window.KeyPress(Key.Z, modifier, PhysicalKey.Z, null);
                window.KeyRelease(Key.Z, modifier, PhysicalKey.Z, null);
                Pump(90);
            }

            static DataTransfer Text(string content)
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.Create(DataFormat.Text, content));
                return transfer;
            }

            DragEventArgs Dispatch(RoutedEvent<DragEventArgs> routed, IDataTransfer transfer, Point point,
                DragDropEffects effects = DragDropEffects.Copy)
            {
                var factory = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Single(item => item.GetParameters().Any(parameter => parameter.ParameterType == typeof(IDataTransfer)));
                var parameters = factory.GetParameters().Select<ParameterInfo, object>(parameter => parameter.ParameterType switch
                {
                    var type when type.IsInstanceOfType(routed) => routed,
                    var type when type.IsInstanceOfType(transfer) => transfer,
                    var type when type == typeof(Point) => point,
                    var type when type == typeof(KeyModifiers) => KeyModifiers.None,
                    var type when type == typeof(DragDropEffects) => effects,
                    var type when type.IsInstanceOfType(input) => input,
                    _ => throw new InvalidOperationException("Unexpected installed Avalonia drag event signature.")
                }).ToArray();
                var delivery = (DragEventArgs)factory.Invoke(parameters);
                delivery.DragEffects = effects;
                input.RaiseEvent(delivery);
                return delivery;
            }
        }
        finally { window.Close(); }
    }
}
