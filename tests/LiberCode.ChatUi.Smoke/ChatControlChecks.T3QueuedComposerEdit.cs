using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 15a3ce8 useQueuedRunEdit.browser.test.tsx:318.
    private static void T3NativeQueuedComposerEdit()
    {
        const string fragment = "    if ready:\n        print(\"go\")";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-edit-queue", "Fixture", "Queued editor", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var original = new QueuedPrompt(Guid.NewGuid(), Selection, new ComposerSubmission("original", [], Selection.InstanceId, []));
        var queues = (Dictionary<string, ObservableCollection<QueuedPrompt>>)typeof(MainWindowViewModel)
            .GetField("_queues", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        queues[thread.ThreadId] = new ObservableCollection<QueuedPrompt> { original };
        vm.IsQueueExpanded = true;
        vm.ComposerText = "separate native draft";
        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 900, Height = 620, Content = composer };
        window.Show();
        try
        {
            Pump(320);
            var edit = composer.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Content is SymbolIcon { IconKey: "WorkSquarePenIcon" } && ReferenceEquals(button.DataContext, original));
            var input = composer.FindControl<TextBox>("QueuedEditInput")!;
            Click(window, edit, 150);
            Require(input.IsEffectivelyVisible && input.Text == "original" && input.IsFocused,
                "the real queue edit button opens a separate focused text box");
            input.Text = "discard this";
            Pump(50);
            Click(window, Action(vm.CancelQueuedPromptEditCommand), 120);
            Require(!input.IsEffectivelyVisible && vm.QueuedPrompts.Single() == original &&
                vm.ComposerText == "separate native draft", "cancel discards only the separate queue edit");

            Click(window, edit, 120);
            input.Text = "\n" + fragment + "\n";
            Pump(50);
            Click(window, Action(vm.SaveQueuedPromptEditCommand), 120);
            var changed = vm.QueuedPrompts.Single();
            Require(!input.IsEffectivelyVisible && changed.Id == original.Id && changed.Text == fragment &&
                changed.Selection == original.Selection && vm.ComposerText == "separate native draft" &&
                engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "save keeps first-line indentation and queue identity without touching the main draft or sending");
        }
        finally { window.Close(); }

        Button Action(System.Windows.Input.ICommand command) => composer.GetVisualDescendants().OfType<Button>()
            .Single(button => ReferenceEquals(button.Command, command));
    }
}
