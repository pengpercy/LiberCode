using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Input.Raw;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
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
    internal static void T3NativeQueuedComposerEdit()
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
            Button Edit() => composer.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Name == "QueueEditButton" && button.Content is SymbolIcon { IconKey: "PenIcon" } && ReferenceEquals(button.DataContext, original));
            var input = composer.FindControl<TextBox>("QueuedEditInput")!;
            Click(window, Edit(), 150);
            Require(input.IsEffectivelyVisible && input.Text == "original" && input.IsFocused,
                "the real queue edit button opens a separate focused text box");
            input.Text = "discard this";
            Pump(50);
            Click(window, Action(vm.CancelQueuedPromptEditCommand), 120);
            Require(!input.IsEffectivelyVisible && vm.QueuedPrompts.Single() == original &&
                vm.ComposerText == "separate native draft", "cancel discards only the separate queue edit");

            Click(window, Edit(), 120);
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

        T3QueuedComposerEditStash();

        Button Action(System.Windows.Input.ICommand command) => composer.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible &&
                    (ReferenceEquals(command, vm.SaveQueuedPromptEditCommand)
                        ? button.Name == "QueuedEditSaveButton" : ReferenceEquals(button.Command, command)));
    }
    // T3 15a3ce8 useComposerStash.browser.test.tsx:77.
    private static void T3QueuedComposerEditStash()
    {
        const string edited = "Queued follow-up, edited";
        var root = Directory.CreateTempSubdirectory("libercode-queued-edit-stash-");
        var path = Path.Combine(root.FullName, "fixture.db");
        try
        {
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("project.location:fixture-stash-queue", root.FullName);
            var thread = store.CreateThread("fixture-stash-queue", "Fixture", "Queued editor stash", Selection);
            var id = Guid.NewGuid();
            var stored = new StoredComposerPrompt(id, thread.ThreadId, "original", Selection, null, null, 1);
            Require(store.TryQueueComposerPrompt(stored, promote: false), "a real unclaimed queued prompt was persisted");
            var vm = new MainWindowViewModel(store, staticPreview: false);
            var original = vm.QueuedPrompts.Single();
            Require(original.Id == id && original.RequiresManualStart, "the real store restored the unsent queue entry");
            vm.IsQueueExpanded = true;
            vm.ComposerText = "separate native draft";
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 900, Height = 620, Content = composer };
            window.Show();
            window.Activate();
            try
            {
                Pump(320);
                var edit = composer.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Name == "QueueEditButton" && button.Content is SymbolIcon { IconKey: "PenIcon" } && ReferenceEquals(button.DataContext, original));
                var input = composer.FindControl<TextBox>("QueuedEditInput")!;
                Click(window, edit, 150);
                Require(input.IsFocused, "the real queue edit button focuses the queued editor");
                input.Text = edited;
                Pump(50);

                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                    { DataSource = path, Pooling = false }.ToString());
                connection.Open();
                using var trap = connection.CreateCommand();
                trap.CommandText = """
                    CREATE TRIGGER keep_fixture_queued BEFORE DELETE ON composer_queue
                    BEGIN SELECT RAISE(ABORT, 'inert fixture rollback'); END;
                    """;
                trap.ExecuteNonQuery();
                PressStash(input);
                Require(input.IsEffectivelyVisible && input.Text == edited && vm.QueuedPrompts.Single() == original &&
                    store.ReadComposerQueue().Single().Text == "original" && store.ListThreadComposerStash(thread.ThreadId).Count == 0,
                    "a failure deleting the queue source must roll back the stash insertion and keep the edit open");
                trap.CommandText = "DROP TRIGGER keep_fixture_queued;";
                trap.ExecuteNonQuery();
                PressStash(input);
                Require(!input.IsEffectivelyVisible && vm.QueuedEditText.Length == 0 &&
                    store.ListThreadComposerStash(thread.ThreadId).SingleOrDefault()?.Preview == edited,
                    "Mod+S puts the edited queued text into stash and clears the queued editor.");
                Require(vm.QueuedPrompts.Count == 0 && store.ReadComposerQueue().Count == 0 &&
                    vm.ComposerText == "separate native draft" && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "queued edit stash moves once, preserving the unrelated input and sending nothing");
                // The successful move returns focus to the ordinary editor, where a new
                // Mod+S is a different, deliberate stash command. Repeat from the
                // mounted toolbar instead: there is no longer a queue editor to own it.
                var toolbar = composer.FindControl<Button>("ModelPickerButton")!;
                Require(toolbar.Focus(), "an existing toolbar button takes focus after the queue editor closes");
                PressStash(toolbar);
                Require(store.ListThreadComposerStash(thread.ThreadId).Count == 1 &&
                    vm.ComposerText == "separate native draft" && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "a duplicate native chord without the queue editor cannot move the same edit twice");

                void PressStash(Control expectedFocus)
                {
                    Require(expectedFocus.IsEffectivelyVisible && expectedFocus.IsFocused &&
                        ReferenceEquals(window.FocusManager?.GetFocusedElement(), expectedFocus),
                        "the physical stash chord starts from the exact mounted focus owner");
                    var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    window.KeyPress(Key.S, modifier, PhysicalKey.S, "s");
                    window.KeyRelease(Key.S, modifier, PhysicalKey.S, "s");
                    Pump(100);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
