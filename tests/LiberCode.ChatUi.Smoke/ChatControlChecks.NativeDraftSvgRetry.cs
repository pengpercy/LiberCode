using System.Reflection;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;
internal static partial class ChatControlChecks
{
    internal static void NativeDraftSvgRetry()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-draft-svg-retry-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        MainWindowViewModel? workspace = null;
        MainWindow? window = null;
        try
        {
            var database = Path.Combine(fixture.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(database);
            var thread = store.CreateThread("draft-svg-fixture", "Fixture", "Unsent graphic", Selection);
            var other = store.CreateThread("draft-svg-fixture", "Fixture", "Other draft", Selection);
            store.WriteComposerDraft(other.ThreadId, "other text stays untouched");
            var bytes = """<svg xmlns="http://www.w3.org/2000/svg" width="6" height="4"><rect width="6" height="4" fill="#00f"/></svg>"""u8.ToArray();
            var descriptor = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)), "logo.svg", "image/svg+xml", bytes.Length);
            Task.Run(async () =>
            {
                using var input = new MemoryStream(bytes, writable: false);
                await store.QueuedFiles.SaveAsync(descriptor, input, CancellationToken.None);
            }).GetAwaiter().GetResult();
            store.WriteComposerDraft(thread.ThreadId, "draft stays unsent", attachments: [descriptor]);
            var saved = store.ReadComposerDraftWriteGuard(thread.ThreadId);
            workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            workspace.ActiveThread = null;
            workspace.ActiveThread = store.GetThread(thread.ThreadId);
            window = new MainWindow { Width = 1110, Height = 780, DataContext = workspace };
            window.Show();
            var composer = window.FindControl<Composer>("ChatComposer")!;
            Pump(150);
            Require(workspace.Attachments.Single() is { Name: "logo.svg", IsImage: false } &&
                composer.GetVisualDescendants().OfType<TextBlock>().Any(item => item.IsEffectivelyVisible && item.Text == "logo.svg"),
                "the native composer renders its exact unsent local SVG as an attachment rather than a provider image");
            var snapshot = store.QueuedFiles.PathFor(descriptor);
            var held = Path.Combine(fixture.FullName, "held-inert-svg");
            File.Move(snapshot, held);
            var opener = composer.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("draft-svg-preview"));
            Require(opener is not null, "the actual draft SVG card offers an owned static preview instead of only an inert file caption");
            Click(window, opener!);
            Window? preview = null;
            Button? retry = null;
            for (var tick = 0; tick < 75 && retry is null; tick++)
            {
                Pump(20);
                preview = window.OwnedWindows.SingleOrDefault(candidate => candidate.IsVisible);
                retry = preview?.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Name == "RetryDraftSvgButton");
            }
            Require(preview is not null && retry is not null && preview.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.IsEffectivelyVisible && text.Text is ("附件不可用" or "Attachment unavailable")),
                "the first truly missing snapshot shows unavailable status and explicit retry in the same native window");
            File.Move(held, snapshot);
            Click(preview!, retry!);
            Image? image = null;
            for (var tick = 0; tick < 75 && image?.Source is null; tick++)
            {
                Pump(20);
                image = preview!.GetVisualDescendants().OfType<Image>().Single(item => item.Name == "DraftSvgRaster");
            }
            Require(image?.Source is Bitmap bmp && bmp.PixelSize.Width > 0 && bmp.PixelSize.Height > 0 &&
                preview!.IsVisible && !retry!.IsEffectivelyVisible,
                "Retry rereads and safely draws the restored bytes in the original preview window");
            workspace.ActiveThread = store.GetThread(other.ThreadId);
            workspace.ActiveThread = store.GetThread(thread.ThreadId);
            Pump(90);
            Require(!preview!.IsVisible && image!.Source is null &&
                window.OwnedWindows.All(candidate => !candidate.IsVisible),
                "leaving and immediately returning to the owner closes the old visit's already displayed preview");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Require(workspace.ComposerText == "draft stays unsent" && workspace.Attachments.Count == 1 &&
                reopened.ReadComposerDraftWriteGuard(thread.ThreadId) == saved && reopened.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                reopened.ReadComposerDraft(other.ThreadId) == "other text stays untouched" &&
                File.ReadAllBytes(snapshot).SequenceEqual(bytes), "preview and retry never send, replace, or mutate either unsent draft");
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            fixture.Delete(recursive: true);
        }
    }
}
