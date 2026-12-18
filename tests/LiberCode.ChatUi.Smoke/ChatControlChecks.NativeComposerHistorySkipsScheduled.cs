using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerHistorySkipsScheduled()
    {
        // Frozen composerPromptHistory.test.ts:36: inspect the native-owned
        // persisted automation metadata, never the appearance of user text.
        const string typed = "typed";
        const string userHeader = "[Triggered by schedule task: Daily]\n\nlegacy scheduled";
        const string scheduledText = "scheduled";
        const string project = "history-skips-scheduled";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-history-skips-scheduled-");
        try
        {
            var checkout = fixture.CreateSubdirectory("workspace");
            var db = Path.Combine(fixture.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:" + project, checkout.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(project, "Fixture", "Owned scheduled history", Selection);
            var first = store.AppendTurn(thread.ThreadId, typed, "Manual answer", Selection);
            var header = store.AppendTurn(thread.ThreadId, userHeader, "Header was typed", Selection);
            var origin = new ScheduledPromptOrigin("task", "Daily", project);
            ChatTurnRecord scheduled;
            using (var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db))
            {
                scheduled = peer.AppendTurn(thread.ThreadId, scheduledText, "Schedule answer", Selection,
                    execution: new TurnExecutionInfo(Selection, null, null) { ScheduledPrompt = origin });
            }
            var workspace = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var composer = new Composer { DataContext = workspace };
            var window = new Window { Width = 900, Height = 580, Content = composer, DataContext = workspace };
            window.Show();
            window.Activate();
            try
            {
                var field = composer.FindControl<TextBox>("MessageInput")!;
                WaitFor(() => field.IsEffectivelyVisible && field.IsEffectivelyEnabled && field.Bounds.Width > 0,
                    "the actual native composer mounts against the saved local conversation");
                var point = Center(field, window);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                WaitFor(() => field.IsFocused && string.IsNullOrEmpty(field.Text), "the native editor owns an empty draft");
                Require(workspace.ActiveThread?.ThreadId == thread.ThreadId && StoredHistoryUnchanged(store),
                    "a second SQLite connection saved exact modern schedule metadata beside ordinary typed records, including the spoofable header");
                Console.WriteLine("Native scheduled history preflight: the mounted empty composer owns one SQLite thread with typed, typed legacy-header text and a peer-committed modern scheduled turn.");

                KeyTap(Key.Up, PhysicalKey.ArrowUp);
                var recalled = field.Text ?? "";
                Require(recalled is scheduledText or userHeader && workspace.ComposerText == recalled &&
                    field.IsFocused && AtTextEnd(recalled) && StoredHistoryUnchanged(store),
                    "physical Up recalled one exact history row without taking ownership of an unsent draft");
                Require(recalled == userHeader,
                    $"Native scheduled history semantic gap: plain-Up must skip the committed scheduled turn and recall the typed header verbatim; actual text: [{recalled}].");

                // The expected recalled prompt includes blank lines. Position the
                // caret explicitly at its first visual row before another real Up.
                field.CaretIndex = field.SelectionStart = field.SelectionEnd = 0;
                KeyTap(Key.Up, PhysicalKey.ArrowUp);
                Require(field.Text == typed && AtTextEnd(typed), "the next physical Up reaches the older ordinary authored prompt");
                KeyTap(Key.Down, PhysicalKey.ArrowDown);
                Require(field.Text == userHeader && AtTextEnd(userHeader),
                    "physical Down returns to real user text that merely imitates the legacy header");
                KeyTap(Key.Down, PhysicalKey.ArrowDown);
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                Require(string.IsNullOrEmpty(field.Text) && workspace.ComposerText.Length == 0 && AtTextEnd("") &&
                    workspace.Attachments.Count == 0 && workspace.ReplyDraft is null && !workspace.IsActiveThreadRunning &&
                    StoredHistoryUnchanged(reopened),
                    "leaving history restores the empty draft, and a fresh SQLite connection sees no changed or added message, queue or draft");
                Console.WriteLine("Native scheduled history accepted: actual Up/Down skipped the persisted scheduled turn, kept typed legacy-header text and left the draft, queue and history unchanged.");

                bool AtTextEnd(string text) => field.CaretIndex == text.Length &&
                    field.SelectionStart == text.Length && field.SelectionEnd == text.Length;

                void KeyTap(Key key, PhysicalKey physical)
                {
                    window.KeyPress(key, RawInputModifiers.None, physical, null);
                    window.KeyRelease(key, RawInputModifiers.None, physical, null);
                    Pump(70);
                }

                bool StoredHistoryUnchanged(SqliteOrchestrationEngine engine) =>
                    engine.GetThread(thread.ThreadId)?.Turns is [var a, var b, var c] &&
                    a.TurnId == first.TurnId && a.UserMessage == typed && a.AssistantMarkdown == "Manual answer" &&
                    b.TurnId == header.TurnId && b.TurnId.StartsWith("turn:", StringComparison.Ordinal) &&
                    b.UserMessage == userHeader && b.AssistantMarkdown == "Header was typed" && b.Execution?.ScheduledPrompt is null &&
                    c.TurnId == scheduled.TurnId && c.UserMessage == scheduledText && c.AssistantMarkdown == "Schedule answer" &&
                    c.Execution?.ScheduledPrompt == origin && engine.ListThreads().Count == 1 &&
                    engine.ReadComposerDraft(thread.ThreadId) is null && engine.ReadComposerQueue().Count == 0;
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
