using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCitationCommentUnmount(bool keyboardSave = false, bool outsidePress = false)
    {
        // Frozen AssistantCitationChip.browser.test.tsx:169 (3b59df39cc2abe38).
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        const string original = "Unsent draft stays.";
        const string peer = "The other conversation draft.";
        const string reply = "left quote one; other quote two; left quote two";
        const string pending = "if it's a good bug rep";
        const string complete = "if it's a good bug report";
        var expectedComment = keyboardSave ? "draft" : complete;
        using var fixture = new TempInspectorFindDirectory();
        var path = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(path);
        using var fresh = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        using var watch = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        watch.Open();
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        const string project = "citation-comment-fixture";
        store.WriteSetting("project.location:" + project, fixture.Root.FullName);
        var thread = store.CreateThread(project, "Fixture", "Citation comment", Selection);
        var other = store.CreateThread(project, "Fixture", "Other conversation", Selection);
        for (var i = 0; i < 15; i++)
            store.AppendTurn(thread.ThreadId, $"Earlier prompt {i}",
                string.Join("\n\n", Enumerable.Range(0, 10).Select(j => $"Earlier visible paragraph {i}.{j}.")), Selection);
        var source = store.AppendTurn(thread.ThreadId, "Question with selected assistant reply", reply, Selection);
        store.WriteComposerDraft(thread.ThreadId, original);
        store.WriteComposerDraft(other.ThreadId, peer);
        using (var schema = watch.CreateCommand())
        {
            // Count exact durable mutations, not paint/notification duplicates.
            schema.CommandText = """
                CREATE TABLE fixture_citation_draft_writes (thread_id TEXT, body TEXT, reply_turn_id TEXT);
                CREATE TRIGGER fixture_citation_draft_update AFTER UPDATE ON composer_drafts
                WHEN NEW.body IS NOT OLD.body OR NEW.reply_turn_id IS NOT OLD.reply_turn_id
                BEGIN
                  INSERT INTO fixture_citation_draft_writes VALUES (NEW.thread_id, NEW.body, NEW.reply_turn_id);
                END;
                """;
            schema.ExecuteNonQuery();
        }
        var vm = new MainWindowViewModel(store)
        {
            ActiveThread = store.GetThread(thread.ThreadId), IsRightPanelOpen = false, IsTerminalOpen = false
        };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1220, Height = 850, DataContext = vm };
        window.Show();
        window.Activate();
        try
        {
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var field = composer.FindControl<TextBox>("MessageInput")!;
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            MarkdownBody? Source() => timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(body =>
                body.IsEffectivelyVisible && body.SourceText == reply && body.Turn?.Record.TurnId == source.TurnId);
            Pump(180);
            if (Source() is null) scroll.ScrollToEnd();
            WaitFor(() => Source() is not null && field.IsEffectivelyVisible && field.Text == original &&
                scroll.Offset.Y > scroll.Viewport.Height,
                "the real timeline has scrollable committed history and mounts the exact current assistant quote above the known draft");
            var originalBody = Source()!;
            var block = originalBody.GetVisualDescendants().OfType<FindTextBlock>().Single();
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless native clipboard");
            clipboard.SetTextAsync("quote sentinel").GetAwaiter().GetResult();
            var from = At(38);
            var to = At(43);
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            WaitFor(() => block.IsFocused && block.SelectionStart == 38 && block.SelectedText == "quote",
                "actual mouse selection isolates the last exact quoted substring, rather than the whole answer");

            var menu = Open();
            var copy = menu.Items.OfType<MenuItem>().Single(item => item.Name == "CopyAssistantQuote");
            Require(copy.IsEffectivelyEnabled, "the existing application-owned quote route recognizes the selected text");
            ActivateItem(copy);
            var marker = clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            Require(marker is not null &&
                marker.StartsWith($"[Assistant quote](t3-citation://v1/local/{Uri.EscapeDataString(thread.ThreadId)}/{Uri.EscapeDataString(source.TurnId)}?", StringComparison.Ordinal) &&
                marker.Contains("text=quote&start=38&end=43", StringComparison.Ordinal) &&
                fresh.ReadComposerDraftState(thread.ThreadId) is { Body: original, ReplyTurnId: null } && MutationCount(thread.ThreadId) == 0,
                "the genuine old selection serializes the exact quote and leaves the shared composer untouched");
            var expected = original + "\n\n" + marker + "\n" + expectedComment;
            Console.WriteLine("Native citation comment preflight: actual local assistant quote selected and canonical marker copied.");
            menu = Open();
            var start = menu.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == "CommentOnAssistantQuote");
            Require(start is { IsEffectivelyEnabled: true },
                "W1065 red: the existing assistant quote selection must offer an independent citation comment editor.");
            ActivateItem(start!);

            TextBox? Editor() => composer.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(input =>
                input.Name == "CitationCommentInput" && input.IsEffectivelyVisible);
            WaitFor(() => Editor() is { IsFocused: true }, "the separate stable native comment editor receives focus");
            var editor = Editor()!;
            window.KeyTextInput(pending);
            WaitFor(() => editor.Text == pending, "native keyboard enters the exact partial note");
            Require(fresh.ReadComposerDraftState(thread.ThreadId) is { Body: original, ReplyTurnId: null } && field.Text == original &&
                MutationCount(thread.ThreadId) == 0, "typing partial note does not mutate shared or durable composer");

            if (outsidePress)
            {
                const string note = "needs a retry";
                editor.SelectAll();
                window.KeyTextInput(note);
                WaitFor(() => ReferenceEquals(Editor(), editor) && editor.IsFocused && editor.Text == note,
                    "the exact frozen note is pending in the same original editor");

                var card = composer.FindControl<Border>("InputCard")!;
                Point? background = null;
                for (var y = 2.0; y < card.Bounds.Height - 2 && background is null; y += 3)
                {
                    foreach (var x in new[] { 2.0, 4.0, card.Bounds.Width - 4, card.Bounds.Width - 2 })
                    {
                        var p = card.TranslatePoint(new Point(x, y), window);
                        if (p is { } hit && ReferenceEquals(window.InputHitTest(hit), card))
                        {
                            background = hit;
                            break;
                        }
                    }
                }
                Require(background is not null && field.Text == original &&
                    fresh.ReadComposerDraftState(thread.ThreadId) is { Body: original, ReplyTurnId: null } &&
                    MutationCount(thread.ThreadId) == 0 && fresh.ReadComposerDraft(other.ThreadId) == peer,
                    "the mounted inert composer background and owned unsaved citation are both real");
                var at = background!.Value;
                Console.WriteLine("W1089 native preflight: same quote, pending needs a retry, zero mutations.");
                window.MouseMove(at);
                window.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
                var committed = original + "\n\n" + marker + "\n" + note;
                WaitFor(() => Editor() is null && field.Text == committed &&
                    fresh.ReadComposerDraftState(thread.ThreadId) is { ReplyTurnId: null } saved && saved.Body == committed,
                    "W1089 red: outside mouse press commits needs a retry to the owning draft.");
                Pump(220);
                Require(vm.ActiveThread?.ThreadId == thread.ThreadId && MutationCount(thread.ThreadId) == 1 &&
                    MutationCount(other.ThreadId) == 0 && fresh.ReadComposerDraft(other.ThreadId) == peer &&
                    fresh.GetThread(thread.ThreadId)!.Turns.Count == 16 && fresh.ReadComposerQueue().Count == 0,
                    "one durable commit with no peer mutation or dispatch");
                Console.WriteLine("W1089 native outside press: exact note committed once without sending.");
                return;
            }

            var beforeScroll = scroll.Offset.Y;
            var scrollPoint = scroll.TranslatePoint(new Point(scroll.Bounds.Width / 2, scroll.Bounds.Height / 3), window)
                ?? throw new InvalidOperationException("Missing actual timeline viewport.");
            // User wheel input drives the real VirtualizingStackPanel, keeps
            // the current thread and never detaches Composer itself.
            for (var i = 0; i < 28 && originalBody.IsAttachedToVisualTree(); i++)
            {
                window.MouseWheel(scrollPoint, new Vector(0, 8), RawInputModifiers.None);
                Pump(100);
            }
            Require(scroll.Offset.Y < beforeScroll && !originalBody.IsAttachedToVisualTree() && Source() is null &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && fresh.GetThread(thread.ThreadId)!.Turns.Any(turn => turn.TurnId == source.TurnId),
                "real timeline virtualization unmounts the cited assistant visual without removing the durable turn or changing owner");
            Require(ReferenceEquals(Editor(), editor) && editor.IsFocused && editor.Text == pending &&
                field.Text == original && fresh.ReadComposerDraftState(thread.ThreadId) is { Body: original, ReplyTurnId: null } &&
                MutationCount(thread.ThreadId) == 0 && fresh.ReadComposerDraft(other.ThreadId) == peer,
                "exact pending note and its native editor survive source unmount, without autosave or peer-draft changes");

            if (keyboardSave)
            {
                editor.SelectAll();
                window.KeyTextInput(expectedComment);
                WaitFor(() => editor.Text == expectedComment, "actual keyboard input replaces the pending note with the frozen draft");
                foreach (var mods in new[] { RawInputModifiers.Alt, RawInputModifiers.Alt | RawInputModifiers.Control })
                {
                    Enter(mods);
                    Require(ReferenceEquals(Editor(), editor) && editor.IsFocused && editor.Text?.Trim() == expectedComment &&
                        fresh.ReadComposerDraftState(thread.ThreadId) is { Body: original, ReplyTurnId: null } &&
                        MutationCount(thread.ThreadId) == 0, "Alt+Enter and Ctrl+Alt+Enter do not save the citation");
                }
                Console.WriteLine("W1079 native preflight: focused citation editor owns draft after Alt+Enter and Ctrl+Alt+Enter without a write.");
                Enter(RawInputModifiers.None);
            }
            else
            {
                window.KeyTextInput("ort");
                WaitFor(() => editor.Text == complete, "further native keyboard input completes the same pending note");
                var save = composer.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.Name == "SaveCitationCommentButton" && button.IsEffectivelyVisible);
                Click(window, save);
            }
            WaitFor(() => Editor() is null && field.Text == expected &&
                fresh.ReadComposerDraftState(thread.ThreadId) is { ReplyTurnId: null } saved && saved.Body == expected,
                keyboardSave ? "W1079 red: plain Enter saves the citation draft from its focused editor." :
                "explicit native Save writes exactly the complete text and citation source into the real draft");
            Pump(220);
            Require(MutationCount(thread.ThreadId) == 1 && MutationCount(other.ThreadId) == 0 &&
                fresh.ReadComposerDraft(other.ThreadId) == peer && fresh.GetThread(thread.ThreadId)!.Turns.Count == 16 &&
                fresh.ReadComposerQueue().Count == 0, "exactly one durable edit, no other draft, no new message, no queue dispatch");
            Console.WriteLine(keyboardSave ? "W1079 citation keyboard: plain Enter saved draft exactly once without sending." :
                "Native citation comment: same pending editor survives real source unmount and saves once without sending.");

            void Enter(RawInputModifiers mods)
            {
                window.KeyPress(Key.Enter, mods, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, mods, PhysicalKey.Enter, null);
                Pump(110);
            }

            Point At(int index)
            {
                var caret = block.TextLayout.HitTestTextPosition(index);
                return block.TranslatePoint(new Point(block.Padding.Left + caret.Left + .5, block.Padding.Top + caret.Center.Y), window)
                    ?? throw new InvalidOperationException("The native quote has no physical position.");
            }

            ContextMenu Open()
            {
                var point = At(39);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                WaitFor(() => window.OpenedPopups.Any(popup => popup.Child is ContextMenu { IsOpen: true }),
                    "actual right click opens the real quote menu");
                return window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>().Single(candidate => candidate.IsOpen);
            }

            static void ActivateItem(MenuItem item)
            {
                var popup = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("Missing native menu popup.");
                var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)
                    ?? throw new InvalidOperationException("Missing native menu item position.");
                popup.MouseMove(point);
                popup.MouseDown(point, MouseButton.Left);
                popup.MouseUp(point, MouseButton.Left);
                Pump(150);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        long MutationCount(string id)
        {
            using var query = watch.CreateCommand();
            query.CommandText = "SELECT count(*) FROM fixture_citation_draft_writes WHERE thread_id = $id;";
            query.Parameters.AddWithValue("$id", id);
            return (long)query.ExecuteScalar()!;
        }
    }
}
