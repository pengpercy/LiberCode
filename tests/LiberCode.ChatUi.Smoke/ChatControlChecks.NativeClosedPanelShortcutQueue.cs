using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeClosedPanelShortcutQueue()
    {
        // Frozen ReopenClosedViewShortcut.browser.test.tsx:201, 7947dbe5756da5ec.
        // Native analog uses a guarded local file flush and an owned local side view, not browser RPC.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string key = "desktop.closed-inspector-tab";
        const string project = "closed-panel-shortcut-queue";
        const string original = "original file bytes";
        const string edited = "unsaved original file bytes";
        const string draft = "Unsent parent draft";
        const string childAnswer = "Only the exact owned side thread has this answer.";
        foreach (var fail in new[] { false, true })
        {
            var fixture = Directory.CreateTempSubdirectory("libercode-closed-shortcut-");
            try
            {
                var db = Path.Combine(fixture.FullName, "fixture.db");
                var checkout = fixture.CreateSubdirectory("checkout").FullName;
                var path = Path.Combine(checkout, "edit.txt");
                File.WriteAllText(path, original);
                using var store = new SqliteOrchestrationEngine(db);
                using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                store.WriteSetting("project.location:" + project, checkout);
                var owner = store.CreateThread(project, "Fixture", "Target parent", Selection);
                var other = store.CreateThread(project, "Fixture", "Peer parent", Selection);
                var child = store.CreateLocalSideChat(owner.ThreadId, owner.ProjectId, "Same title", Selection,
                    owner.RuntimeMode, owner.InteractionMode)!;
                var otherChild = store.CreateLocalSideChat(other.ThreadId, other.ProjectId, child.Title, Selection,
                    other.RuntimeMode, other.InteractionMode)!;
                store.AppendTurn(child.ThreadId, "Synthetic fixture question", childAnswer, Selection);
                store.AppendTurn(otherChild.ThreadId, "Synthetic peer question", "PRIVATE_PEER_ANSWER", Selection);
                store.WriteComposerDraft(owner.ThreadId, draft);
                var peerEntry = $"{other.ThreadId}\t{otherChild.ThreadId}";
                var history = $"{owner.ThreadId}\tDiff\n{owner.ThreadId}\t{child.ThreadId}\n{peerEntry}";
                store.WriteSetting(key, history);
                var beforeTurns = store.ListThreads().Select(thread => (thread.ThreadId, thread.Turns.Count)).ToArray();

                var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(owner.ThreadId), IsRightPanelOpen = true };
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var window = new MainWindow { Width = 1380, Height = 850, DataContext = vm };
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var writes = new List<string>();
                var sequence = new List<string>();
                var receipts = new List<string?>();
                try
                {
                    window.Show();
                    window.Activate();
                    Pump(165);
                    var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                    vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("edit.txt", path, null, "", ""));
                    var edit = inspector.FindControl<Button>("EditInspectorText")!;
                    WaitFor(() => vm.IsFilesTab && vm.CanStartInspectorTextEdit && edit.IsEffectivelyVisible &&
                        edit.Bounds.Width > 0 && vm.CanReopenClosedInspectorTab && vm.SideThread is null,
                        "the owned Files source and durable closed-Changes offer are both mounted");
                    Click(window, edit);
                    var editor = inspector.FindControl<TextBox>("InspectorTextEditor")!;
                    WaitFor(() => editor.IsEffectivelyVisible && editor.Text == original,
                        "the real Files editor loads the controlled source");
                    var editorPoint = Center(editor, window);
                    Require(window.InputHitTest(editorPoint) is Avalonia.Visual editorHit &&
                        (ReferenceEquals(editorHit, editor) || editor.IsVisualAncestorOf(editorHit)),
                        "the real pointer hits the active Files editor");
                    window.MouseMove(editorPoint);
                    window.MouseDown(editorPoint, MouseButton.Left);
                    window.MouseUp(editorPoint, MouseButton.Left);
                    Pump(80);
                    Require(editor.IsFocused, "the actual file editor owns the physical keyboard focus");
                    editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 0;
                    var writer = (WorkspaceTextSnapshot snapshot, string content, CancellationToken token) => Write(snapshot, content, token);
                    typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(vm, writer);
                    vm.PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName == nameof(MainWindowViewModel.ActiveRightPanelTab))
                        {
                            sequence.Add(vm.ActiveRightPanelTab);
                            receipts.Add(vm.SideThread?.ThreadId);
                        }
                    };
                    window.KeyTextInput("unsaved ");
                    Require(editor.Text == edited && vm.InspectorTextDraft == edited &&
                        vm.IsInspectorTextEditing && !vm.IsSavingInspectorText && File.ReadAllText(path) == original &&
                        peer.ReadSetting(key) == history,
                        "the actual focused dirty Files draft has not been autosaved or consumed");
                    if (!fail)
                        Console.WriteLine("W1126 native preflight: dirty Files editor holds two owned closed views and untouched source bytes.");

                    Press();
                    Pump(65); // Below Files' ordinary autosave delay: only the real shortcut can start this flush.
                    if (!fail && !entered.Task.IsCompleted)
                        Console.WriteLine("W1126 native old outcome: real Mod+Shift+T did not start the guarded Files flush.");
                    Require(entered.Task.IsCompleted && vm.IsSavingInspectorText,
                        "W1126 red: physical Mod+Shift+T from a dirty Files editor must start the guarded restore.");
                    Press();
                    Pump(70);
                    Require(writes.SequenceEqual([edited]) && sequence.Count == 0 && vm.IsFilesTab &&
                        vm.SideThread is null && vm.IsInspectorTextEditing && editor.IsFocused &&
                        File.ReadAllText(path) == original && peer.ReadSetting(key) == history,
                        "two deliberate key presses leave one writer and no selection, side view or history consumption while held");

                    release.TrySetResult();
                    if (fail)
                    {
                        WaitFor(() => !vm.IsSavingInspectorText && !vm.HasInspectorTextSaveFailure &&
                            (vm.InspectorTextSaveStatus.Contains("未覆盖", StringComparison.Ordinal) ||
                             vm.InspectorTextSaveStatus.Contains("not overwritten", StringComparison.Ordinal)),
                            "the actual guarded save reports the controlled conflict");
                        Pump(170);
                        Require(sequence.Count == 0 && vm.IsFilesTab && vm.SideThread is null && vm.IsInspectorTextEditing &&
                            vm.InspectorTextDraft == edited && peer.ReadSetting(key) == history &&
                            writes.SequenceEqual([edited]) && File.ReadAllText(path) == original,
                            "a failed flush preserves the draft/history and neither replays nor redirects the queued second gesture");
                    }
                    else
                    {
                        WaitFor(() => vm.IsSideThreadTab && vm.SideThread?.ThreadId == child.ThreadId &&
                            peer.ReadSetting(key) == peerEntry && inspector.GetVisualDescendants().OfType<MarkdownBody>()
                                .Any(body => body.IsEffectivelyVisible && body.SourceText == childAnswer),
                            "the queued restore actually mounts the exact owned local side after Changes");
                        Require(sequence.SequenceEqual(["Diff", "Side Thread"]) &&
                            receipts.SequenceEqual([null, child.ThreadId]) &&
                            vm.InspectorTabs.Select(tab => tab.Id).SequenceEqual(["Files", "Diff", "Side Thread"]) &&
                            File.ReadAllText(path) == edited && !vm.IsInspectorTextEditing && writes.SequenceEqual([edited]) &&
                            !vm.CanReopenClosedInspectorTab,
                            "exactly one save precedes ordered Changes then owned Side restore, consuming only this parent's history");
                    }
                    Require(vm.ActiveThread?.ThreadId == owner.ThreadId && vm.ComposerText == draft &&
                        peer.ReadComposerDraft(owner.ThreadId) == draft && peer.ReadComposerQueue().Count == 0 &&
                        peer.ListThreads().Select(thread => (thread.ThreadId, thread.Turns.Count)).SequenceEqual(beforeTurns),
                        "successful and failed physical native restoration do not navigate conversations, modify drafts, or send a provider turn");

                    void Press()
                    {
                        const RawInputModifiers modifiers = RawInputModifiers.Control | RawInputModifiers.Shift;
                        window.KeyPress(Key.T, modifiers, PhysicalKey.T, "T");
                        window.KeyRelease(Key.T, modifiers, PhysicalKey.T, "T");
                    }

                    async Task<WorkspaceTextSaveOutcome> Write(WorkspaceTextSnapshot snapshot, string content, CancellationToken token)
                    {
                        writes.Add(content);
                        entered.TrySetResult();
                        await release.Task.WaitAsync(token);
                        return fail ? WorkspaceTextSaveOutcome.Changed : await WorkspaceTextEdit.SaveAsync(snapshot, content, token);
                    }
                }
                finally
                {
                    release.TrySetResult();
                    if (vm.IsSavingInspectorText)
                        for (var i = 0; i < 15 && vm.IsSavingInspectorText; i++) Pump(20);
                    if (vm.IsInspectorTextEditing && !vm.IsSavingInspectorText)
                        vm.CancelInspectorTextEditCommand.Execute(null);
                    window.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
                }
            }
            finally { fixture.Delete(recursive: true); }
        }
        Console.WriteLine("W1126 native closed-panel shortcut: held flush, Changes then owned Side, conflict retains history.");
    }
}
