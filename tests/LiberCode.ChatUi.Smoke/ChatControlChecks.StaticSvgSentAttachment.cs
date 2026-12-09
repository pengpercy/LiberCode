using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void StaticSvgSentAttachment()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-static-svg-card-");
        var root = fixture.CreateSubdirectory("attachments");
        const string passive = """
            <svg xmlns="http://www.w3.org/2000/svg" width="6" height="4" viewBox="0 0 6 4">
              <rect width="6" height="4" fill="#00f"/>
            </svg>
            """;
        const string active = """
            <svg xmlns="http://www.w3.org/2000/svg" width="6" height="4">
              <image href="https://example.invalid/blocked"/>
            </svg>
            """;
        MessageAttachment Save(string name, string mime, string svg)
        {
            var bytes = Encoding.UTF8.GetBytes(svg);
            var folder = root.CreateSubdirectory(Convert.ToHexString(SHA256.HashData(bytes)));
            var file = Path.Combine(folder.FullName, name);
            File.WriteAllBytes(file, bytes);
            return new(name, mime, file);
        }

        using var db = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
        Window? window = null;
        try
        {
            var svg = Save("diagram.SVG", "IMAGE/SVG+XML; charset=utf-8", passive);
            var generic = Save("generic.svg", "application/octet-stream", passive);
            var unsafeSvg = Save("unsafe.svg", "image/svg+xml", active);
            var mismatch = Save("mismatch.svg", "application/pdf", passive);
            var thread = db.CreateThread("svg-fixture", "Fixture", "Owned SVG attachments", Selection);
            db.AppendTurn(thread.ThreadId, "", "", Selection, attachments: [svg, generic, unsafeSvg, mismatch]);
            var restored = db.GetThread(thread.ThreadId)!;
            var workspace = new MainWindowViewModel(db, staticPreview: true) { ActiveThread = restored };
            workspace.ActiveTurns[0] = new ChatTurnViewModel(restored.Turns.Single(), root.FullName);
            var timeline = new MessagesTimeline { DataContext = workspace };
            window = new Window { Width = 950, Height = 760, Content = timeline };
            window.Show();
            Pump(320);
            var buttons = timeline.GetVisualDescendants().OfType<Button>().Where(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("sentAttachment") && button.Content is SentAttachmentCard)
                .ToDictionary(button => ((SentAttachmentViewModel)button.DataContext!).Name);

            var known = (SentAttachmentViewModel)buttons[svg.Name].DataContext!;
            var inferred = (SentAttachmentViewModel)buttons[generic.Name].DataContext!;
            Require(known.Preview?.PixelSize is { Width: 140, Height: >= 93 and <= 94 } &&
                inferred.Preview is not null && !svg.IsImage && !generic.IsImage,
                $"canonical and generic SVG attachments have safe static native thumbnails, not provider images; got {known.Preview?.PixelSize}");
            Require(((SentAttachmentViewModel)buttons[unsafeSvg.Name].DataContext!).Preview is null &&
                ((SentAttachmentViewModel)buttons[mismatch.Name].DataContext!).Preview is null,
                "active SVG and definite non-SVG MIME have no drawable native snapshot");

            Click(window, buttons[svg.Name], 100);
            var preview = window.OwnedWindows.OfType<ImagePreviewWindow>().Single(item => item.IsVisible);
            var canvas = preview.GetVisualDescendants().OfType<ZoomImageCanvas>().Single();
            Require(canvas.Source?.PixelSize is { Width: 960, Height: 640 } && canvas.ContextMenu is null &&
                preview.FindControl<Button>("CopyImageButton")?.IsVisible == false &&
                preview.FindControl<Button>("SaveImageButton")?.IsVisible == false,
                "click opens only a rasterized read-only zoom window, without access to the original SVG");
            preview.Close();
            Pump(120);
            Click(window, buttons[unsafeSvg.Name], 100);
            Click(window, buttons[mismatch.Name], 100);
            Require(window.OwnedWindows.OfType<ImagePreviewWindow>().All(item => !item.IsVisible),
                "active or mismatched vectors cannot open a preview pane");
        }
        finally
        {
            window?.Close();
            db.Dispose();
            fixture.Delete(recursive: true);
        }
        Console.WriteLine("SVG attachments: owned static drawing, read-only raster zoom, active content inert, no provider image.");
    }
}
