using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeQueuedEditSaveFocus()
    {
        Check("", exactFrozen: true);
        Check("Keep this independent main draft.", exactFrozen: false);

        static void Check(string draft, bool exactFrozen)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            const string project = "queued-save-focus";
            const string original = "Original queued body";
            const string changed = "changed";
            var dir = Directory.CreateTempSubdirectory("lc-native-queued-save-focus-");
            try
            {
                var path = Path.Combine(dir.FullName, "fixture.sqlite");
                using var store = new SqliteOrchestrationEngine(path);
                store.WriteSetting("project.location:" + project, dir.FullName);
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                var thread = store.CreateThread(project, "Fixture", "Queued edit owner", Selection);
                var id = Guid.NewGuid();
                Require(store.TryQueueComposerPrompt(new(id, thread.ThreadId, original, Selection, null, null, 1), false),
                    "the fixture seeded a real durable and unclaimed prompt before creating the normal main draft");
                if (!exactFrozen) store.WriteComposerDraft(thread.ThreadId, draft);
                var workspace = new MainWindowViewModel(store) { ActiveThread = thread, IsQueueExpanded = true };
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
                var window = new MainWindow { Width = 1250, Height = 850, DataContext = workspace };
                window.Show();
                window.Activate();
                try
                {
                    var composer = window.FindControl<Composer>("ChatComposer")!;
                    var main = composer.FindControl<TextBox>("MessageInput")!;
                    var edit = composer.FindControl<TextBox>("QueuedEditInput")!;
                    Button? editButton = null;
                    WaitFor(() => workspace.ActiveThread?.ThreadId == thread.ThreadId && (main.Text ?? "") == draft &&
                        (editButton = composer.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                            button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Name == "QueueEditButton" &&
                            button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                            button.DataContext is QueuedPrompt item && item.Id == id)) is not null,
                        "the actual MainWindow mounted the owner composer and the matching unclaimed row");
                    if (!exactFrozen)
                    {
                        main.CaretIndex = 1;
                        main.SelectionStart = 1;
                        main.SelectionEnd = 1;
                    }
                    Click(window, editButton!);
                    WaitFor(() => edit.IsEffectivelyVisible && edit.IsFocused && edit.Text == original,
                        "a real native pointer opens the queued editor for this exact immutable receipt");

                    if (!exactFrozen)
                    {
                        Type(" ");
                        Click(window, SaveButton());
                        Require(workspace.IsEditingQueuedPrompt && edit.IsEffectivelyVisible &&
                            workspace.QueuedEditText == " " && !main.IsFocused,
                            "refused Save neither closes the edit nor moves focus to the main composer");
                        CheckPersisted(original);
                        Require(edit.Focus() || edit.IsFocused, "the queued editor can resume after a refused Save");
                    }

                    Type(changed);
                    if (exactFrozen)
                        Console.WriteLine("W1101 native preflight: the exact durable queued row is editable in the mounted owner, separate from its unchanged main draft.");
                    Click(window, SaveButton());
                    WaitFor(() => !workspace.IsEditingQueuedPrompt && !edit.IsEffectivelyVisible &&
                        workspace.QueuedPrompts is { Count: 1 } && workspace.QueuedPrompts[0].Id == id &&
                        workspace.QueuedPrompts[0].Text == changed,
                        "actual pointer Save closed the edit and updated only the exact queued row");
                    CheckPersisted(changed);
                    Require((main.Text ?? "") == draft && workspace.ComposerText == draft,
                        "the original main composer body is unchanged after real Save");
                    if (exactFrozen)
                        Console.WriteLine("W1101 native persisted: pointer Save updated the exact pending row without launching a turn.");
                    WaitFor(() => main.IsFocused && main.CaretIndex == draft.Length &&
                        main.SelectionStart == draft.Length && main.SelectionEnd == draft.Length,
                        "W1101 red: successful queued Save must restore main composer focus with a collapsed caret at the end.");
                    if (!exactFrozen)
                        Console.WriteLine("W1101 native queued Save: unchanged pre-existing main draft also retains focus at its exact end.");

                    void Type(string value)
                    {
                        Require(edit.IsFocused, "the currently mounted queued editor owns typed input");
                        edit.SelectAll();
                        window.KeyTextInput(value);
                        WaitFor(() => edit.Text == value && workspace.QueuedEditText == value,
                            "authored text is routed through the actual queued TextBox");
                    }

                    Button SaveButton()
                    {
                        Button? save = null;
                        WaitFor(() => (save = composer.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                            button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                            button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                            (button.Name == "QueuedEditSaveButton" || ReferenceEquals(button.Command, workspace.SaveQueuedPromptEditCommand)))) is not null,
                            "the current queue editor has one real visible Save button");
                        return save!;
                    }

                    void CheckPersisted(string body)
                    {
                        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                        var saved = reader.ReadComposerQueue().Single();
                        Require(saved.Id == id && saved.ThreadId == thread.ThreadId && saved.Text == body && !saved.Claimed &&
                            (reader.ReadComposerDraft(thread.ThreadId) ?? "") == draft &&
                            reader.GetThread(thread.ThreadId)!.Turns.Count == 0,
                            "separate SQLite reader sees one exact unsent queue receipt and the unchanged normal draft");
                    }
                }
                finally { window.Close(); }
            }
            finally { dir.Delete(recursive: true); }
        }
    }
}
