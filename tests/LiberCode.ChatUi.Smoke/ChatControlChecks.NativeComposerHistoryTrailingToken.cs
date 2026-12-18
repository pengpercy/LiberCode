using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerHistoryTrailingToken()
    {
        // Frozen composerInlineTokens.test.ts:239, applied through the real
        // plain-Up history route (not an edit, dispatch, paste or provider).
        const string previous = "An older ordinary prompt.";
        const string original = "Check **[a.md](a.md)**";
        const string recalled = original + " ";
        const string project = "history-trailing-token";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-history-trailing-token-");
        try
        {
            var checkout = fixture.CreateSubdirectory("workspace");
            var db = Path.Combine(fixture.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:" + project, checkout.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(project, "Fixture", "Owned Composer history", Selection);
            var older = store.AppendTurn(thread.ThreadId, previous, "Older answer", Selection);
            var latest = store.AppendTurn(thread.ThreadId, original, "Latest answer", Selection);
            var workspace = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var composer = new Composer { DataContext = workspace };
            var window = new Window { Width = 900, Height = 430, Content = composer, DataContext = workspace };
            window.Show();
            window.Activate();
            try
            {
                var field = composer.FindControl<TextBox>("MessageInput")!;
                Pump(100);
                Require(field.IsEffectivelyVisible && field.IsEffectivelyEnabled && field.Focus() && field.IsFocused &&
                    string.IsNullOrEmpty(field.Text) && workspace.ActiveThread?.ThreadId == thread.ThreadId &&
                    OwnedHistoryUnchanged(store),
                    "the mounted composer owns an empty draft beside the exact already-recorded sent prompts");

                KeyTap(Key.Up, PhysicalKey.ArrowUp);
                var seen = field.Text ?? "";
                Require(seen is original or recalled && workspace.ComposerText == seen && field.IsFocused &&
                    AtTextEnd(seen) && OwnedHistoryUnchanged(store),
                    "a real plain-Up recalled this exact stored source and put its collapsed caret at the end without writes");
                Console.WriteLine("Native history trailing token preflight: a real plain-Up recalled the exact wrapped mention in the mounted empty composer and left the stored source unchanged.");
                Require(seen == recalled,
                    $"Native history trailing token semantic gap: plain-Up must restore one final space after the wrapped mention; actual text: [{seen}].");

                KeyTap(Key.Down, PhysicalKey.ArrowDown);
                Require(string.IsNullOrEmpty(field.Text) && workspace.ComposerText == "" &&
                    field.IsFocused && AtTextEnd("") && OwnedHistoryUnchanged(store),
                    "plain-Down past the newest recall restores the empty unsent draft");
                KeyTap(Key.Up, PhysicalKey.ArrowUp);
                Require(field.Text == recalled && AtTextEnd(recalled), "plain-Up restores exactly one spacer again");
                KeyTap(Key.Up, PhysicalKey.ArrowUp);
                Require(field.Text == previous && AtTextEnd(previous), "an ordinary earlier prompt is exact and has no added spacer");
                KeyTap(Key.Down, PhysicalKey.ArrowDown);
                Require(field.Text == recalled && AtTextEnd(recalled), "walking forward to the wrapped mention restores the same exact recall");
                KeyTap(Key.Down, PhysicalKey.ArrowDown);
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                Require(string.IsNullOrEmpty(field.Text) && workspace.ComposerText == "" && AtTextEnd("") &&
                    workspace.Attachments.Count == 0 && workspace.ReplyDraft is null &&
                    OwnedHistoryUnchanged(reopened) && !File.Exists(Path.Combine(checkout.FullName, "a.md")),
                    "the fresh SQLite reader sees both original sent turns, no local draft, queue or file action");
                Console.WriteLine("Native history trailing token accepted: real Up/Down restored one spacer only in the recalled draft, recovered its caret and kept both original turns untouched.");

                bool AtTextEnd(string text) => field.CaretIndex == text.Length &&
                    field.SelectionStart == text.Length && field.SelectionEnd == text.Length;

                void KeyTap(Key key, PhysicalKey physical)
                {
                    window.KeyPress(key, RawInputModifiers.None, physical, null);
                    window.KeyRelease(key, RawInputModifiers.None, physical, null);
                    Pump(65);
                }

                bool OwnedHistoryUnchanged(SqliteOrchestrationEngine engine) =>
                    engine.GetThread(thread.ThreadId)?.Turns is [var first, var second] &&
                    first.TurnId == older.TurnId && first.UserMessage == previous && first.AssistantMarkdown == "Older answer" &&
                    second.TurnId == latest.TurnId && second.UserMessage == original && second.AssistantMarkdown == "Latest answer" &&
                    engine.ListThreads().Count == 1 && engine.ReadComposerDraft(thread.ThreadId) is null &&
                    engine.ReadComposerQueue().Count == 0;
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
