using System.Reflection;
using Avalonia.Controls;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void T3NativeComposerContextLegacy()
    {
        const string literal = """
        See ￼ and ￼; retain this literal.
        <review_comment sectionId="s" filePath="f.ts" startIndex="1" endIndex="1">
        Why? &lt;/review_comment&gt; still text
        ```diff
        +x
        ```
        </review_comment>

        <terminal_context>
        - T line 1:
          1 | trace
        </terminal_context>

        <element_context>
        - <div>:
          url: http://example.invalid/
        </element_context>

        <preview_annotation>
        Preview annotation:
        Id: p1
        Page: First
        </preview_annotation>
        <preview_annotation>
        Preview annotation:
        Id: p2
        Page: Second
        </preview_annotation>
        ![not an attachment](t3-context://v1/image/legacy_fake)
        """;
        var fixture = Directory.CreateTempSubdirectory("libercode-native-legacy-context-");
        try
        {
            var path = Path.Combine(fixture.FullName, "workspace.db");
            string localId, toolId, wrongId;
            TurnReplyReference toolReply;
            using (var writer = new SqliteOrchestrationEngine(path))
            {
                writer.WriteSetting("project.location:legacy", fixture.FullName);
                localId = writer.CreateThread("legacy", "Fixture", "Legacy native source", Selection).ThreadId;
                toolId = writer.CreateThread("legacy", "Fixture", "Tool-only source", Selection).ThreadId;
                wrongId = writer.CreateThread("legacy", "Fixture", "Foreign metadata", Selection).ThreadId;
                var earlier = writer.AppendTurn(localId, "question", "The earlier native response", Selection);
                var tool = writer.AppendTurn(toolId, "Inspect", "", Selection,
                    [new("step-1", ActivityKind.Command, "Raw command not for quote", "Raw details", "")]);
                toolReply = ToolStepCitation.Create(toolId, tool, "step-1")!;
                writer.WriteComposerDraft(localId, literal, earlier.TurnId);
                writer.WriteComposerDraft(toolId, literal, ToolStepCitation.StorageKey(toolReply));
                writer.WriteComposerDraft(wrongId, literal, earlier.TurnId);
            }

            using var store = new SqliteOrchestrationEngine(path);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(localId) };
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 940, Height = 680, Content = composer };
            window.Show();
            try
            {
                Pump(160);
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                Require(editor.Text == literal && vm.ReplyDraft?.Excerpt == "The earlier native response" &&
                    vm.ReplyDraft?.ThreadId == localId && vm.Attachments.Count == 0,
                    "real composer restores the old native reply column but leaves imported envelope and placeholders literal");
                vm.ActiveThread = store.GetThread(toolId);
                Pump(100);
                Require(editor.Text == literal && vm.ReplyDraft == toolReply && vm.Attachments.Count == 0,
                    "persisted real tool-only source restores on first visit without converting terminal envelope");
                vm.ActiveThread = store.GetThread(wrongId);
                Pump(100);
                Require(editor.Text == literal && vm.ReplyDraft is null && vm.AttachmentFeedback.Length > 0 && vm.Attachments.Count == 0,
                    "foreign legacy identifier is explicitly unavailable; literal draft remains intact");
                vm.ActiveThread = store.GetThread(toolId);
                Pump(120);
                Require(editor.Text == literal && vm.ReplyDraft == toolReply && vm.Attachments.Count == 0,
                    "cached return to tool-only draft retains its genuine native source");
                foreach (var thread in new[] { localId, toolId, wrongId })
                    Require(store.ReadFullComposerDraftState(thread) is { } saved &&
                        saved.Body == literal && saved.Attachments.Count == 0,
                        "opening, switching and repainting drafts do not rewrite SQLite or add attachments");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm, []);
            }
        }
        finally { fixture.Delete(recursive: true); }
        Console.WriteLine("Legacy composer context: preserved literal old text, exact local sidecars, cached tool source, foreign ref rejected.");
    }
}
