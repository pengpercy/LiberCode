using System.Security.Cryptography;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void SentAttachmentCards()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-sent-card-ui-");
        var root = fixture.CreateSubdirectory("attachments").FullName;
        MessageAttachment Local(string name, string mime, byte[] bytes)
        {
            var digest = Convert.ToHexString(SHA256.HashData(bytes));
            var parent = Directory.CreateDirectory(Path.Combine(root, digest));
            var path = Path.Combine(parent.FullName, name);
            File.WriteAllBytes(path, bytes);
            return new(name, mime, path);
        }

        Window? window = null;
        try
        {
            var png = Local("picture.png", "image/png", Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMwCLn2HwAEbAJamnjzzQAAAABJRU5ErkJggg=="));
            var audio = Local("voice.wav", "audio/wav", "RIFF fixture audio"u8.ToArray());
            var missing = Local("missing.ogg", "audio/ogg", "gone"u8.ToArray());
            File.Delete(missing.FilePath);
            var foreign = new MessageAttachment("foreign.pdf", "application/pdf", "https://example.invalid/file.pdf");
            var engine = new InMemoryOrchestrationEngine();
            var conversation = engine.CreateThread("sent-card-fixture", "Fixture", "Attachment cards", Selection);
            var sent = engine.AppendTurn(conversation.ThreadId, "", "", Selection, attachments: [png, audio, missing, foreign]);
            var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(conversation.ThreadId) };
            vm.ActiveTurns[0] = new ChatTurnViewModel(sent, root);
            var timeline = new MessagesTimeline { DataContext = vm };
            window = new Window { Width = 1000, Height = 750, Content = timeline };
            window.Show();
            Pump(320);
            var buttons = timeline.GetVisualDescendants().OfType<Button>().Where(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("sentAttachment") && button.Content is SentAttachmentCard).ToArray();
            Require(buttons.Length == 4, "attachment-only turn materializes typed cards without requiring prose");
            foreach (var button in buttons)
            {
                var state = (SentAttachmentViewModel)button.DataContext!;
                Require(AutomationProperties.GetName(button) == state.AccessibleName &&
                    AutomationProperties.GetHelpText(button) == state.StatusLabel,
                    "each attachment exposes its name, type and status on the focusable button");
                Require(button.Focus(NavigationMethod.Tab) && button.IsFocused, "each attachment remains a single keyboard focus target");
            }
            var states = buttons.Select(button => (SentAttachmentViewModel)button.DataContext!).ToDictionary(state => state.Name);
            Require(states[png.Name] is { IsImage: true, Preview: not null }, "owned raster uses the existing safe thumbnail decoder");
            Require(states[audio.Name] is { IsAudio: true, Preview: null }, "audio card is typed without a fake image or player");
            Require(states[missing.Name] is { IsAudio: true, Preview: null }, "missing audio remains a named audio card");
            Require(states[foreign.Name] is { IsFile: true, Preview: null }, "remote file is listed without retrieval");
        }
        finally
        {
            window?.Close();
            fixture.Delete(recursive: true);
        }
    }
}
