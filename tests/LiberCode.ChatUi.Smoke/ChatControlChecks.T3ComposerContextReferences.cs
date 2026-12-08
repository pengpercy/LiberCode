using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void T3NativeComposerContextReferences()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture", "Fixture", "Native context", Selection);
        var previous = engine.AppendTurn(thread.ThreadId, "First", "A trusted local reply", Selection);
        var foreign = engine.CreateThread("fixture", "Fixture", "Different thread", Selection);
        var other = engine.AppendTurn(foreign.ThreadId, "First", "Foreign reply", Selection);
        var vm = CreateT3UiWorkspace(engine, engine.GetThread(thread.ThreadId)!);
        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 900, Height = 680, Content = composer };
        window.Show();
        try
        {
            Pump(150);
            var prefix = new string('a', 198);
            var originalName = prefix + "👩‍💻sample.txt";
            var attachment = Task.Run(async () =>
            {
                using var selectedBytes = new MemoryStream("Explicit offline attachment contents"u8.ToArray());
                return await ComposerAttachment.ReadAsync(originalName, selectedBytes);
            }).GetAwaiter().GetResult();
            vm.Attachments.Add(attachment);
            Pump(130);
            Require(attachment.Name == originalName && composer.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.IsEffectivelyVisible && text.Text == prefix),
                "native attachment card never splits a long display grapheme and retains the original name");

            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var button = composer.FindControl<Button>("PrimarySendButton")!;
            const string authored = "Literal ![a.png](t3-context://v1/image/untrusted_marker)";
            editor.Text = authored;
            var invalid = new TurnReplyReference(foreign.ThreadId, other.TurnId, "Foreign reply");
            vm.ReplyDraft = invalid;
            Pump(110);
            Click(window, button);
            Require(vm.ComposerText == authored && vm.ReplyDraft == invalid && vm.Attachments.Single() == attachment &&
                vm.AttachmentFeedback.Length > 0 && vm.ActiveTurns.Count == 1 &&
                engine.GetThread(foreign.ThreadId)!.Turns.Count == 1,
                "foreign reply keeps the actual draft and selected attachment, with no dispatch");
            vm.ReplyDraft = new(thread.ThreadId, previous.TurnId, "Forged body for an existing id");
            Pump(90);
            Click(window, button);
            Require(vm.ComposerText == authored && vm.ActiveTurns.Count == 1 && !vm.IsActiveThreadRunning,
                "same id with changed content cannot pass as a local reply source");

            vm.ReplyDraft = null;
            editor.Text = "";
            Pump(120);
            Click(window, button);
            WaitFor(() => vm.ActiveTurns.Count == 2, "selected attachment-only draft reaches the compiled native send");
            var sent = vm.ActiveTurns[^1].Record;
            var selected = sent.Attachments?.SingleOrDefault();
            Require(sent.UserMessage == "" && selected is not null && selected.Name == originalName &&
                File.ReadAllText(selected.FilePath) == "Explicit offline attachment contents",
                "attachment-only route persisted selected bytes without showing app-generated provider text");
            Require(ComposerContextPresentation.RestoreAttachmentOnlyBootstrap(sent.UserMessage, sent.Attachments!) ==
                ComposerContextPresentation.AttachmentOnlyBootstrapPrompt,
                "the same provider projection recognizes just the persisted selected attachment");
            vm.StopPreviewTurnCommand.Execute(vm.ActiveComposerStopTarget);
            Pump(170);
            if (selected is not null) File.Delete(selected.FilePath);
        }
        finally { window.Close(); }
        Console.WriteLine("Composer context: grapheme-safe native attachment labels, unchanged originals, exact local reply ownership.");
    }
}
