using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeQueuedEditReturn()
    {
        const string original = "Original queued body", changed = "changed";
        const string aDraft = "Separate draft A", bDraft = "Separate draft B";
        var dir = Directory.CreateTempSubdirectory("libercode-queued-edit-return-");
        try
        {
            var path = Path.Combine(dir.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            const string project = "queued-edit-return-fixture";
            store.WriteSetting($"project.location:{project}", dir.FullName);
            var a = store.CreateThread(project, "Fixture", "Queue editing owner", Selection);
            var b = store.CreateThread(project, "Fixture", "Next conversation", Selection);
            var id = Guid.NewGuid();
            Require(store.TryQueueComposerPrompt(new(id, a.ThreadId, original, Selection, null, null, 1), false),
                "the exact unclaimed queue receipt is durable before opening the app");
            // Queue admission consumes the then-current ordinary composer draft.
            // These independent drafts are authored after the queue item exists.
            store.WriteComposerDraft(a.ThreadId, aDraft);
            store.WriteComposerDraft(b.ThreadId, bDraft);
            Require(store.ReadComposerDraft(a.ThreadId) == aDraft && store.ReadComposerDraft(b.ThreadId) == bDraft &&
                store.ReadComposerQueue().Single().Id == id, "the fixture seeds independent saved drafts after queue admission");
            var workspace = new MainWindowViewModel(store);
            var window = new MainWindow { Width = 1250, Height = 850, DataContext = workspace };
            try
            {
                window.Show();
                Pump(180);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var editor = composer.FindControl<TextBox>("QueuedEditInput")!;
                var main = composer.FindControl<TextBox>("MessageInput")!;
                Open(b.ThreadId); // Establish the starting visit even if A was the initial active thread.
                Open(a.ThreadId);
                try
                {
                    Await(() => main.Text == aDraft && workspace.QueuedPrompts.Count == 1 &&
                        workspace.QueuedPrompts[0].Id == id,
                        "A loads its own main draft and the exact queue receipt without dispatch");
                }
                catch (InvalidOperationException error)
                {
                    throw new InvalidOperationException($"A main={main.Text}; vm={workspace.ComposerText}; " +
                        $"queue={workspace.QueuedPrompts.Count}; persisted={store.ReadComposerDraft(a.ThreadId)}; " +
                        $"persistedQueue={store.ReadComposerQueue().Count}", error);
                }
                var header = composer.GetVisualDescendants().OfType<ToggleButton>().Single(x => x.IsEffectivelyVisible &&
                    x.Classes.Contains("quietToggle") &&
                    x.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == workspace.QueueHeaderLabel));
                if (header.IsChecked != true)
                {
                    Click(window, header);
                    Pump(230); // Real disclosure clipping must finish before pointer testing the row.
                }
                Await(() => EditButton() is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true }, "queue Edit is available");
                Click(window, EditButton()!);
                Await(() => editor.IsEffectivelyVisible && editor.IsFocused && editor.Text == original,
                    "native row Edit opens the exact queue draft");
                Type(changed);
                Open(b.ThreadId);
                Require(!editor.IsEffectivelyVisible && main.Text == bDraft, "B never displays or receives A's queue edit");
                Open(a.ThreadId);
                Await(() => editor.IsEffectivelyVisible && editor.Text == changed,
                    "returning to the same native conversation must restore its exact pending queue edit");
                Require(workspace.QueuedPrompts.Single().Id == id && main.Text == aDraft,
                    "the queue edit restores its same row without changing the ordinary draft");
                using (var fresh = SqliteOrchestrationEngine.OpenCurrentSchema(path))
                {
                    var untouched = fresh.ReadComposerQueue().Single();
                    Require(untouched.Id == id && !untouched.Claimed && untouched.Text == original &&
                        fresh.ReadComposerDraft(a.ThreadId) == aDraft && fresh.ReadComposerDraft(b.ThreadId) == bDraft &&
                        fresh.GetThread(a.ThreadId)!.Turns.Count == 0 && fresh.GetThread(b.ThreadId)!.Turns.Count == 0,
                        "returning never saves, dispatches or rewrites either ordinary draft");
                }
                var cancel = composer.GetVisualDescendants().OfType<Button>().Single(x =>
                    x.IsEffectivelyVisible && x.Command == workspace.CancelQueuedPromptEditCommand);
                Click(window, cancel);
                Open(b.ThreadId);
                Open(a.ThreadId);
                Require(!editor.IsEffectivelyVisible, "explicit cancellation remains final after another visit");
                Click(window, EditButton()!);
                Await(() => editor.IsEffectivelyVisible && editor.Text == original, "the untouched queue receipt can be edited again");
                Type("Discard if another window claims this receipt");
                Open(b.ThreadId);
                using (var other = SqliteOrchestrationEngine.OpenCurrentSchema(path))
                    Require(other.TryClaimComposerPrompt(a.ThreadId, id), "a second SQLite connection claims the receipt while A is hidden");
                Open(a.ThreadId);
                Require(!editor.IsEffectivelyVisible && main.Text == aDraft,
                    "a newly claimed durable receipt cannot resurrect a suspended edit or overwrite the main draft");

                void Open(string owner)
                {
                    Click(window, sidebar.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible &&
                        x.Classes.Contains("threadRow") && x.DataContext is ThreadRow row && row.Thread.ThreadId == owner));
                    Await(() => workspace.ActiveThread?.ThreadId == owner, "the actual sidebar activates the requested conversation");
                    Pump(80);
                }

                Button? EditButton() => composer.GetVisualDescendants().OfType<Button>().SingleOrDefault(x =>
                    x.IsEffectivelyVisible && x.DataContext is QueuedPrompt p && p.Id == id &&
                    AutomationProperties.GetName(x) == p.QueueEditButtonLabel);

                void Type(string text)
                {
                    editor.Focus();
                    editor.SelectAll();
                    window.KeyTextInput(text);
                    Await(() => editor.Text == text && workspace.QueuedEditText == text, "the native queued TextBox captures authored text");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(workspace, null);
            }
        }
        finally { dir.Delete(recursive: true); }

        static void Await(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 150 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }
}
