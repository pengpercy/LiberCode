using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeAttachmentImagePlaceholder()
    {
        // Empty storage identities guarantee the native snapshot validator
        // exits before inspecting any filesystem location or decoding bytes.
        MessageAttachment[] attachments =
        [
            new("photo.HEIC", "image/heic", ""),
            new("scan.TIFF", "image/tiff", ""),
            new("unknown-mime.HEIC", "", "")
        ];
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("passive-image-card", "Fixture", "Attachment placeholders", Selection);
        engine.AppendTurn(thread.ThreadId, "", "", Selection, attachments: attachments);
        var stored = engine.GetThread(thread.ThreadId)!;
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = stored };
        var timeline = new MessagesTimeline { DataContext = workspace };
        var window = new Window { Width = 1000, Height = 700, Content = timeline };
        window.Show();
        try
        {
            Pump(200);
            var turn = workspace.ActiveTurns.Single();
            Require(turn.HasUserBubble && turn.HasMessageAttachments && !turn.HasUserMessageDisplayText,
                "the real native message can display only unavailable attachment placeholders");
            var cards = timeline.GetVisualDescendants().OfType<Button>().Where(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("sentAttachment") &&
                button.Content is SentAttachmentCard).ToArray();
            Require(cards.Length == attachments.Length, "no native metadata-only card is dropped or duplicated");
            for (var index = 0; index < attachments.Length; index++)
            {
                var expected = attachments[index];
                var button = cards.Single(card => card.DataContext is SentAttachmentViewModel model && model.Name == expected.Name);
                var state = (SentAttachmentViewModel)button.DataContext!;
                var card = (SentAttachmentCard)button.Content!;
                var preview = card.GetVisualDescendants().OfType<Image>().Single();
                var labels = card.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible)
                    .Select(text => text.Text).ToArray();
                Require(state.IsImage == (index < 2) && state.IsFile == (index == 2) &&
                    state.Preview is null && preview.Source is null && !preview.IsEffectivelyVisible &&
                    labels.Contains(expected.Name) && labels.Contains(state.KindLabel) &&
                    state.StatusLabel is { Length: > 0 } && labels.Contains(state.StatusLabel) &&
                    AutomationProperties.GetName(button) == state.AccessibleName &&
                    AutomationProperties.GetHelpText(button) == state.StatusLabel,
                    "unavailable image metadata remains a named and explained placeholder, never fabricated pixels");
                Require(card.GetVisualDescendants().OfType<PathIcon>().Count(icon => icon.IsEffectivelyVisible) == (index < 2 ? 1 : 0),
                    "typed image metadata uses the existing image glyph; an unknown MIME remains an ordinary file card");
            }
            Require(!window.OwnedWindows.Any() &&
                engine.GetThread(thread.ThreadId)!.Turns.Single().Attachments!.SequenceEqual(attachments),
                "rendering placeholders neither opens a viewer nor rewrites the transcript");
        }
        finally { window.Close(); }
    }
}
