using System.Security.Cryptography;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void SentAttachmentCards()
    {
        InspectorRasterDimensions();
        GeneratedImageMarkdownPresentation();
        StaticSvgSentAttachment();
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
                "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAAAAACcgYFdAAAAGmVYSWZJSSoACAAAAAEAEgEDAAEAAAAGAAAAAAAAALdIESkAAAALSURBVHicY2CAAgAACQAB+1K4qQAAAABJRU5ErkJggg=="));
            var crop = Local("preview-annotation-1.png", "image/png", File.ReadAllBytes(png.FilePath));
            var audio = Local("voice.wav", "audio/wav", "RIFF fixture audio"u8.ToArray());
            var missing = Local("missing.ogg", "audio/ogg", "gone"u8.ToArray());
            File.Delete(missing.FilePath);
            var foreign = new MessageAttachment("foreign.pdf", "application/pdf", "https://example.invalid/file.pdf");
            var native = Path.Combine(fixture.FullName, "codex", "generated_images", "native-thread", "output.png");
            Directory.CreateDirectory(Path.GetDirectoryName(native)!);
            File.Copy(png.FilePath, native);
            var generated = Task.Run(() => GeneratedImageStore.SnapshotCodexPngAsync(Path.Combine(fixture.FullName, "codex"),
                "native-thread", native, root, CancellationToken.None)).GetAwaiter().GetResult();
            Require(generated is not null, "a native output is retained in the managed store");
            File.Delete(native);
            var db = Path.Combine(fixture.FullName, "chat.db");
            string threadId;
            using (var store = new SqliteOrchestrationEngine(db))
            {
                threadId = store.CreateThread("sent-card-fixture", "Fixture", "Attachment cards", Selection).ThreadId;
                store.AppendTurn(threadId, "", "", Selection, activities:
                    [new("generated", ActivityKind.Tool, "Generate image", "", Time, GeneratedImage: generated!)],
                    attachments: [png, audio, png with { }, crop, missing, foreign]);
            }
            using var engine = new SqliteOrchestrationEngine(db);
            var reloaded = engine.GetThread(threadId)!;
            var sent = reloaded.Turns.Single();
            var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = reloaded };
            vm.ActiveTurns[0] = new ChatTurnViewModel(sent, root);
            var timeline = new MessagesTimeline { DataContext = vm };
            window = new Window { Width = 1000, Height = 750, Content = timeline };
            window.Show();
            Pump(320);
            var buttons = timeline.GetVisualDescendants().OfType<Button>().Where(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("sentAttachment") && button.Content is SentAttachmentCard).ToArray();
            Require(buttons.Select(button => ((SentAttachmentViewModel)button.DataContext!).Name)
                .SequenceEqual(new[] { png.Name, audio.Name, crop.Name, missing.Name, foreign.Name }),
                "The sent gallery keeps the first exact image only and preserves distinct crop and file cards.");
            Require(sent.Attachments?.Count == 6, "display de-duplication leaves the stored receipt unchanged");
            var turnView = vm.ActiveTurns[0];
            var markFind = typeof(ChatTurnViewModel).GetMethod("MarkAttachmentFindHit",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            markFind.Invoke(turnView, [2]);
            Require(turnView.MessageAttachments[2] is { IsActiveFindMatch: true, Name: "preview-annotation-1.png" },
                "find indices still point to the displayed crop after duplicate images are omitted");
            markFind.Invoke(turnView, [null]);
            foreach (var button in buttons)
            {
                var state = (SentAttachmentViewModel)button.DataContext!;
                Require(AutomationProperties.GetName(button) == state.AccessibleName &&
                    AutomationProperties.GetHelpText(button) == state.StatusLabel,
                    "each attachment exposes its name, type and status on the focusable button");
                Require(button.Focus(NavigationMethod.Tab) && button.IsFocused, "each attachment remains a single keyboard focus target");
            }
            var states = buttons.Select(button => (SentAttachmentViewModel)button.DataContext!).ToDictionary(state => state.Name);
            Require(states[png.Name] is { IsImage: true, Preview.PixelSize.Width: 3, Preview.PixelSize.Height: 2 },
                $"owned rotated PNG thumbnail displays 3 × 2; got {states[png.Name].Preview?.PixelSize}");
            Require(states[audio.Name] is { IsAudio: true, Preview: null }, "audio card is typed without a fake image or player");
            Require(states[missing.Name] is { IsAudio: true, Preview: null }, "missing audio remains a named audio card");
            Require(states[foreign.Name] is { IsFile: true, Preview: null }, "remote file is listed without retrieval");
            var userImage = buttons.Single(button => ((SentAttachmentViewModel)button.DataContext!).Name == png.Name);
            var assistantImage = timeline.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && button.Classes.Contains("assistantImage"));
            Require(vm.ActiveTurns[0].HasFinalReply && vm.ActiveTurns[0].AssistantMessage.Length == 0 &&
                assistantImage.DataContext is SentAttachmentViewModel { IsGenerated: true, Preview: not null },
                "a saved assistant answer containing only an image renders outside the work fold");
            foreach (var imageButton in new[] { userImage, assistantImage })
            {
                Click(window, imageButton, 100);
                var preview = window.OwnedWindows.OfType<ImagePreviewWindow>().SingleOrDefault(item => item.IsVisible);
                var displayed = preview?.GetVisualDescendants().OfType<ZoomImageCanvas>().Single().Source;
                Require(displayed?.PixelSize.Width == 3 && displayed.PixelSize.Height == 2,
                    $"mouse click opens an EXIF-upright 3 × 2 image for both roles; got {displayed?.PixelSize}");
                preview!.Close();
                Pump(100);
            }
        }
        finally
        {
            window?.Close();
            fixture.Delete(recursive: true);
        }
    }
}
