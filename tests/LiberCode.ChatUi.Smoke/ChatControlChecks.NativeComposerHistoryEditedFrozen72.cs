using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen composerPromptHistory.test.ts:72: an edited recall is a new draft,
    // not a cursor into history. Exercise all three vectors on the mounted
    // native editor with the corresponding exact persisted turn identity.
    internal static void NativeComposerHistoryEditedFrozen72()
    {
        const string project = "history-edited-frozen";
        const string edited = "third edited";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-history-edited-frozen-");
        try
        {
            var checkout = fixture.CreateSubdirectory("workspace");
            var db = Path.Combine(fixture.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:" + project, checkout.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(project, "Fixture", "Edited history", Selection);
            var first = store.AppendTurn(thread.ThreadId, "first", "reply", Selection);
            var second = store.AppendTurn(thread.ThreadId, "second", "", Selection);
            var newest = store.AppendTurn(thread.ThreadId, "third", "", Selection);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var workspace = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var historyPosition = typeof(MainWindowViewModel).GetField("_composerHistoryPosition", hidden)!;
            var composer = new Composer { DataContext = workspace };
            var window = new Window { Width = 900, Height = 580, Content = composer, DataContext = workspace };
            window.Show();
            window.Activate();
            try
            {
                var field = composer.FindControl<TextBox>("MessageInput")!;
                WaitFor(() => field.IsEffectivelyVisible && field.IsEffectivelyEnabled && field.Bounds.Width > 0,
                    "the actual native composer mounts beside the three frozen authored prompts");
                var point = Center(field, window);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                WaitFor(() => field.IsFocused && string.IsNullOrEmpty(field.Text), "the editor receives actual focus");
                Require(OwnsDraft("") && AtEnd("") && historyPosition.GetValue(workspace) is null &&
                    observer.ReadComposerDraft(thread.ThreadId) is null && HistoryUnchanged(),
                    "the initial draft and stored source exactly match the frozen history setup");

                KeyTap(Key.Up, PhysicalKey.ArrowUp);
                Require(OwnsDraft("third") && AtEnd("third") && HasNewestPosition() &&
                    observer.ReadComposerDraft(thread.ThreadId) is null && HistoryUnchanged(),
                    "physical Up reaches the exact newest stored identity without adopting a draft");
                Console.WriteLine("Native edited history preflight: three literal authored prompts, exact newest identity and empty durable draft in a mounted editor.");

                window.KeyTextInput(" edited");
                // Headless RunJobs does not drive this DispatcherTimer. The
                // actual editor has already admitted and captured its pending
                // guarded draft; settle it through the production flush used
                // by normal switching/closing and retain the same assertions.
                var pendingField = typeof(MainWindowViewModel).GetField("_pendingComposerTextDraft", hidden)!;
                var guardField = typeof(MainWindowViewModel).GetField("_pendingComposerDraftGuard", hidden)!;
                var timerField = typeof(MainWindowViewModel).GetField("_composerTextDraftTimer", hidden)!;
                Require(OwnsDraft(edited) && AtEnd(edited) && historyPosition.GetValue(workspace) is null &&
                    pendingField.GetValue(workspace) is ValueTuple<string, bool, string, string?, ComposerQueueAttachment[]> pending &&
                    pending.Item1 == thread.ThreadId && !pending.Item2 && pending.Item3 == edited &&
                    pending.Item4 is null && pending.Item5.Length == 0 &&
                    guardField.GetValue(workspace) is ComposerDraftWriteGuard { Body: null, ReplyTurnId: null, AttachmentsJson: null } guard &&
                    observer.ReadComposerDraftWriteGuard(thread.ThreadId) == guard &&
                    timerField.GetValue(workspace) is Avalonia.Threading.DispatcherTimer { IsEnabled: true } &&
                    HistoryUnchanged(), "actual physical edit retires history and captures the exact owning pending draft and old empty guard before flush");
                typeof(MainWindowViewModel).GetMethod("FlushComposerTextDraft", hidden)!.Invoke(workspace, null);
                WaitFor(() => OwnsDraft(edited) && observer.ReadComposerDraft(thread.ThreadId) == edited,
                    "the actual typed edit is durably owned by the same composer");
                Require(pendingField.GetValue(workspace) is null && guardField.GetValue(workspace) is null &&
                    timerField.GetValue(workspace) is Avalonia.Threading.DispatcherTimer { IsEnabled: false } &&
                    observer.ReadComposerDraftWriteGuard(thread.ThreadId) is { Body: edited, ReplyTurnId: null, AttachmentsJson: null },
                    "existing production guarded flush consumes exact pending owner and independently persists only edited text");
                Console.WriteLine("Native edited history durable vector: physical exact pending edit and empty guard consumed by existing production flush, independent SQLite text exact.");
                Require(AtEnd(edited) && historyPosition.GetValue(workspace) is null && HistoryUnchanged(),
                    "typing an edit retires the recalled history position and adopts only this draft");

                // Exactly the frozen backward and forward calls with
                // currentPrompt='third edited': neither may replace it.
                KeyTap(Key.Up, PhysicalKey.ArrowUp);
                Require(OwnsDraft(edited) && historyPosition.GetValue(workspace) is null &&
                    observer.ReadComposerDraft(thread.ThreadId) == edited && HistoryUnchanged(),
                    "the edited recall cannot step backward into an older history entry");
                Console.WriteLine("Native edited history vector: backward leaves the edited durable draft and retired identity.");
                KeyTap(Key.Down, PhysicalKey.ArrowDown);
                Require(OwnsDraft(edited) && historyPosition.GetValue(workspace) is null &&
                    observer.ReadComposerDraft(thread.ThreadId) == edited && HistoryUnchanged(),
                    "the edited recall cannot step forward into empty history");
                Console.WriteLine("Native edited history vector: forward leaves the edited durable draft and retired identity.");

                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                KeyTap(Key.A, PhysicalKey.A, primary, "a");
                Require(field.SelectionStart != field.SelectionEnd && field.SelectedText == edited,
                    "the real native select-all owns precisely the edited draft");
                KeyTap(Key.Back, PhysicalKey.Backspace);
                WaitFor(() => OwnsDraft("") && observer.ReadComposerDraft(thread.ThreadId) is null,
                    "clearing the actual edited draft retires its durable text");
                Require(AtEnd("") && historyPosition.GetValue(workspace) is null && HistoryUnchanged() &&
                    pendingField.GetValue(workspace) is null && guardField.GetValue(workspace) is null &&
                    observer.ReadComposerDraftWriteGuard(thread.ThreadId) is { Body: null, ReplyTurnId: null, AttachmentsJson: null },
                    "a fresh empty draft has no retired history position");
                KeyTap(Key.Up, PhysicalKey.ArrowUp);
                Require(OwnsDraft("third") && AtEnd("third") && HasNewestPosition() &&
                    observer.ReadComposerDraft(thread.ThreadId) is null && HistoryUnchanged(),
                    "backward from the fresh empty draft reselects the same newest identity and recalled literal");
                Console.WriteLine("Native edited history vector: cleared draft recalls the same exact newest identity again.");
                KeyTap(Key.Down, PhysicalKey.ArrowDown);
                Require(OwnsDraft("") && AtEnd("") && historyPosition.GetValue(workspace) is null &&
                    observer.ReadComposerDraft(thread.ThreadId) is null && HistoryUnchanged(),
                    "the last recall can dismiss without adopting or sending a new draft");
                Console.WriteLine("Native edited history accepted: all three frozen edited-recall vectors, exact persisted turn identities, untouched original messages and no new queue, attachment or reply.");

                bool HasNewestPosition() => historyPosition.GetValue(workspace) is
                    ValueTuple<ComposerHistoryEntry, string> position &&
                    position.Item1.TurnId == newest.TurnId && position.Item1.Text == "third" && position.Item2 == "third";
                bool OwnsDraft(string text) => field.IsFocused &&
                    ReferenceEquals(window.FocusManager?.GetFocusedElement(), field) &&
                    string.Equals(field.Text ?? "", text, StringComparison.Ordinal) && workspace.ComposerText == text &&
                    workspace.ActiveThread?.ThreadId == thread.ThreadId && workspace.Attachments.Count == 0 &&
                    workspace.ReplyDraft is null && !workspace.IsActiveThreadRunning;
                bool AtEnd(string text) => field.CaretIndex == text.Length &&
                    field.SelectionStart == text.Length && field.SelectionEnd == text.Length;
                bool HistoryUnchanged() => observer.GetThread(thread.ThreadId)?.Turns is [var a, var b, var c] &&
                    a.TurnId == first.TurnId && a.UserMessage == "first" && a.AssistantMarkdown == "reply" &&
                    b.TurnId == second.TurnId && b.UserMessage == "second" && b.AssistantMarkdown == "" &&
                    c.TurnId == newest.TurnId && c.UserMessage == "third" && c.AssistantMarkdown == "" &&
                    observer.ListThreads().Count == 1 && observer.ReadComposerQueue().Count == 0;

                void KeyTap(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None,
                    string? symbol = null)
                {
                    window.KeyPress(key, modifiers, physical, symbol);
                    window.KeyRelease(key, modifiers, physical, symbol);
                    Pump(70);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
