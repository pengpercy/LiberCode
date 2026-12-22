using System.Reflection;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen apps/mobile/src/state/queued-run-edit.test.ts:107, local snapshot
    // removal only; no uploaded attachment-to-context rebinding is exercised.
    internal static void NativeQueuedAttachmentRemoval(bool stashEdited = false)
    {
        var root = Directory.CreateTempSubdirectory("libercode-queued-attachment-removal-");
        try
        {
            var path = Path.Combine(root.FullName, "tests.db");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("project.location:fixture-queued-attachment", root.FullName);
            var thread = store.CreateThread("fixture-queued-attachment", "Fixture", "Owned attachments", Selection);
            ComposerQueueAttachment File(string name, byte[] bytes)
            {
                var file = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)),
                    name, "text/plain", bytes.Length);
                using var source = new MemoryStream(bytes);
                Task.Run(() => store.QueuedFiles.SaveAsync(file, source, CancellationToken.None)).GetAwaiter().GetResult();
                return file;
            }
            byte[] keptBytes = [0x61, 0x62];
            byte[] removedBytes = [0x63, 0x64];
            var kept = File("kept.txt", keptBytes);
            var removed = File("removed.txt", removedBytes);
            var original = new StoredComposerPrompt(Guid.NewGuid(), thread.ThreadId, "queued text", Selection,
                null, null, 1, Attachments: [kept, removed]);
            Require(store.TryQueueComposerPrompt(original, promote: false), "persist two real immutable queue snapshots");
            if (stashEdited) store.WriteComposerDraft(thread.ThreadId, "Unrelated main draft");
            var vm = new MainWindowViewModel(store, staticPreview: false)
            {
                IsQueueExpanded = true,
                ComposerText = "Unrelated main draft"
            };
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 950, Height = 725, Content = composer };
            window.Show();
            try
            {
                var input = composer.FindControl<TextBox>("QueuedEditInput")!;
                using var peer = new SqliteOrchestrationEngine(path);

                OpenEditor();
                Require(input.IsEffectivelyVisible && input.IsFocused && input.Text == original.Text &&
                        peer.ReadComposerQueue().Single().Attachments!.SequenceEqual([kept, removed]) &&
                        vm.ComposerText == "Unrelated main draft",
                    "queued attachment preflight mounts the real editor and observes two persisted snapshots");
                Console.WriteLine("Queued attachment removal preflight: mounted editor and two immutable snapshots.");

                var remove = RemoveButton("removed.txt");
                Require(remove is not null,
                    "W1071 red: the mounted queued editor must offer removal of an existing owned attachment.");
                Click(window, remove!, 100);
                Require(RemoveButton("removed.txt") is null && RemoveButton("kept.txt") is not null &&
                        peer.ReadComposerQueue().Single().Attachments!.SequenceEqual([kept, removed]),
                    "staging one removal changes only the edit, not the durable queue");
                if (stashEdited)
                {
                    const string editedBody = "edited queued draft with one remaining attachment";
                    window.Activate();
                    input.Text = editedBody;
                    WaitFor(() => input.Focus() && input.IsFocused && vm.QueuedEditText == editedBody,
                        "the owned queue edit has exact current text and still excludes the removed attachment");
                    var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    window.KeyPress(Key.S, mod, PhysicalKey.S, "s");
                    window.KeyRelease(Key.S, mod, PhysicalKey.S, "s");
                    Pump(160);
                    Require(!input.IsEffectivelyVisible && peer.ReadComposerQueue().Count == 0 &&
                        peer.ListThreadComposerStash(thread.ThreadId) is [{ Preview: editedBody, HasAttachments: true }],
                        "native queued edit attachment stash red: Mod+S moves the edited row directly to the stash");
                    Require(vm.ComposerText == "Unrelated main draft" && peer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                        FileBytes(peer, kept).SequenceEqual(keptBytes) && FileBytes(peer, removed).SequenceEqual(removedBytes),
                        "the atomic queued stash neither sends nor rewrites draft or immutable bytes");
                    Require(peer.ReadComposerDraft(thread.ThreadId) == "Unrelated main draft" &&
                        peer.TryRestoreFullStashedComposerDraft(thread.ThreadId) is null,
                        "a persisted main draft survives and still prevents stash restore");
                    peer.WriteComposerDraft(thread.ThreadId, "");
                    var restored = peer.TryRestoreFullStashedComposerDraft(thread.ThreadId);
                    Require(restored is not null && restored.Body == editedBody && restored.Attachments.SequenceEqual([kept]),
                        "reading back the stored stash includes only the retained exact attachment");
                    return;
                }
                Click(window, Action(vm.CancelQueuedPromptEditCommand), 100);
                OpenEditor();
                Require(RemoveButton("kept.txt") is not null && RemoveButton("removed.txt") is not null,
                    "canceling the attachment edit restores both original choices");

                Click(window, RemoveButton("removed.txt")!, 100);
                Click(window, RemoveButton("kept.txt")!, 100);
                input.Text = "";
                Pump(100);
                Click(window, Action(vm.SaveQueuedPromptEditCommand), 100);
                Require(input.IsEffectivelyVisible && peer.ReadComposerQueue().Single().Attachments!.Length == 2,
                    "saving a row stripped of its last attachment and text fails without persistence");
                Click(window, Action(vm.CancelQueuedPromptEditCommand), 100);

                OpenEditor();
                Click(window, RemoveButton("removed.txt")!, 100);
                Click(window, Action(vm.SaveQueuedPromptEditCommand), 100);
                using var reopened = new SqliteOrchestrationEngine(path);
                var saved = reopened.ReadComposerQueue().Single();
                Require(!input.IsEffectivelyVisible && saved.Id == original.Id && saved.Text == original.Text &&
                        saved.Selection == original.Selection && saved.Attachments!.SequenceEqual([kept]) &&
                        vm.QueuedPrompts.Single().Submission.Attachments.Single().DisplayName == kept.Name &&
                        FileBytes(reopened, kept).SequenceEqual(keptBytes) &&
                        FileBytes(reopened, removed).SequenceEqual(removedBytes) &&
                        vm.ComposerText == "Unrelated main draft" && reopened.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "explicit Save removes only the selected snapshot reference and never modifies either byte copy or submits");
                OpenEditor();
                Click(window, RemoveButton("kept.txt")!, 100);
                Require(peer.TryEditComposerPrompt(saved, "newer peer text", null),
                    "another editor changes the exact saved row");
                Click(window, Action(vm.SaveQueuedPromptEditCommand), 100);
                var newer = reopened.ReadComposerQueue().Single();
                Require(input.IsEffectivelyVisible && newer.Text == "newer peer text" &&
                        newer.Attachments!.SequenceEqual([kept]) && reopened.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "an older mounted editor cannot remove from a concurrently changed row");
                Console.WriteLine("Queued attachment removal: cancel, guarded stash/save, retained snapshot after SQLite reopen, and stale save refusal.");

                void OpenEditor()
                {
                    Pump(200);
                    var edit = composer.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && button.Name == "QueueEditButton" &&
                        button.Content is SymbolIcon { IconKey: "PenIcon" } && ReferenceEquals(button.DataContext, vm.QueuedPrompts.Single()));
                    Click(window, edit, 120);
                }
                Button? RemoveButton(string name) => composer.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Name == "QueuedEditRemoveAttachment" &&
                    button.Parent is Grid row && row.Children.OfType<TextBlock>().Any(label => label.Text == name));
                Button Action(System.Windows.Input.ICommand command) => composer.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.IsEffectivelyVisible &&
                                (ReferenceEquals(command, vm.SaveQueuedPromptEditCommand)
                                    ? button.Name == "QueuedEditSaveButton" : ReferenceEquals(button.Command, command)));
                static byte[] FileBytes(SqliteOrchestrationEngine owner, ComposerQueueAttachment file) =>
                    System.IO.File.ReadAllBytes(owner.QueuedFiles.PathFor(file));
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
