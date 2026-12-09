using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void UserMessagePresentationBoundary()
    {
        // Metadata-only attachment: this fixture never opens a card, checks
        // its status, decodes a preview, or calls a provider/draft operation.
        var report = new MessageAttachment("Report 📝.pdf", "application/pdf", "");
        const string logicalReference = "[report.pdf](t3-context://v1/file/report)";

        foreach (var blank in new[] { "", " \r\n\t " })
        {
            var bare = Turn(blank, report);
            Require(bare.HasUserBubble && bare.HasMessageAttachments && !bare.HasUserMessageDisplayText,
                "bare attachments remain visible independently of an empty user-message body");
            Require(bare.MessageAttachments is [{ IsFile: true, IsGenerated: false, Name: "Report 📝.pdf" }],
                "the display model creates one native file card for the actual attachment record");
            Require(bare.Record.UserMessage == blank, "display-only blank-line handling does not change authored text");
        }

        foreach (var literal in new[]
        {
            "Read this: " + logicalReference,
            logicalReference,
            "[unknown.pdf](t3-context://v1/file/unknown)",
            "[report.pdf](t3-context://v1/mention/report)",
            logicalReference + "\r\n" + logicalReference,
        })
        {
            var turn = Turn(literal + "\r\n\t ", report);
            var textBlock = new FindTextBlock { ChatPlainText = turn.UserMessageDisplayText };
            Require(turn.HasUserMessageDisplayText && turn.HasMessageAttachments &&
                textBlock.Text == literal && (textBlock.Inlines?.Count ?? 0) == 0,
                "literal context markup stays selectable text and cannot create another card or a clickable route");
            Require(turn.MessageAttachments.Count == 1 && turn.Record.UserMessage == literal + "\r\n\t ",
                "display keeps exactly the original attachment and leaves the transcript string intact");
        }

        var unbound = Turn(logicalReference);
        Require(unbound.HasUserMessageDisplayText && !unbound.HasMessageAttachments,
            "context-looking text alone never supplies a file attachment");

        static ChatTurnViewModel Turn(string text, params MessageAttachment[] attachments) =>
            new(new ChatTurnRecord("fixture-turn", text, "", "Fixture", "Fixture", "", "", [], [], attachments));
    }
}
