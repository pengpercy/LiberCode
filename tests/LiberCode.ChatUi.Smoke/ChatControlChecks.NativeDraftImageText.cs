using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ExpandedImageDialog.browser.test.tsx:67–159; native pointer, text input, pixels, and SQLite.
    internal static void NativeDraftImageText(bool? eraseMixed = null)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("libercode-draft-image-text-");
        var root = fixture.FullName;
        MainWindowViewModel? workspace = null;
        Window? owner = null;
        ImagePreviewWindow? preview = null;
        try
        {
            var database = Path.Combine(root, "draft.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
            var first = store.CreateThread("ink-text", "Fixture", "Own draft", selection);
            var other = store.CreateThread(first.ProjectId, "Fixture", "Other draft", selection);
            var sourceFile = Path.Combine(root, "original.png");
            var originalBytes = MakePng(SKColors.White);
            var siblingBytes = MakePng(SKColors.Navy);
            File.WriteAllBytes(sourceFile, originalBytes);
            var original = StorePng("shot.png", originalBytes);
            var sibling = StorePng("sibling.png", siblingBytes);
            store.WriteComposerDraft(first.ThreadId, "Keep the draft", attachments: [original, sibling]);
            store.WriteComposerDraft(other.ThreadId, "Keep the other draft", attachments: [original]);

            using var count = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
            count.Open();
            using (var trigger = count.CreateCommand())
            {
                trigger.CommandText = """
                    CREATE TABLE ink_text_write_count (count INTEGER NOT NULL);
                    INSERT INTO ink_text_write_count VALUES (0);
                    CREATE TRIGGER ink_text_count AFTER UPDATE OF attachments_json ON composer_drafts
                    WHEN OLD.attachments_json IS NOT NEW.attachments_json
                    BEGIN UPDATE ink_text_write_count SET count = count + 1; END;
                    """;
                trigger.ExecuteNonQuery();
            }

            var vm = new MainWindowViewModel(store) { ActiveThread = first };
            workspace = vm;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 900, Height = 620, Content = composer };
            owner = window;
            window.Show();
            window.Activate();
            Pump(170);
            var thumbnail = composer.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.DataContext is ComposerAttachment { Name: "shot.png" } &&
                AutomationProperties.GetName(button) == "shot.png");
            PointerClick(window, thumbnail);
            Await(() => window.OwnedWindows.OfType<ImagePreviewWindow>().Any(item => item.IsVisible),
                "the actual composer thumbnail opens its image preview");
            var dialog = window.OwnedWindows.OfType<ImagePreviewWindow>().Single(item => item.IsVisible);
            preview = dialog;
            var draw = dialog.FindControl<Button>("DrawImageButton")!;
            PointerClick(dialog, draw);

            var textTool = dialog.FindControl<Button>("ImageInkText");
            if (textTool is not { IsEffectivelyVisible: true })
                throw new InvalidOperationException("W1016 red: drawing an owned draft PNG must offer a visible native Text tool.");
            PointerClick(dialog, textTool);
            var viewer = dialog.FindControl<ZoomImageCanvas>("Viewer")!;
            var point = Pixel(80, 80);
            Require(viewer.IsFit && viewer.Zoom == 1 && viewer.Source?.PixelSize == new PixelSize(400, 240) &&
                ReferenceEquals(dialog.InputHitTest(point), viewer), "the native image owns the source-pixel label placement");
            dialog.MouseMove(point);
            dialog.MouseDown(point, MouseButton.Left);
            dialog.MouseUp(point, MouseButton.Left);
            var input = dialog.FindControl<TextBox>("ImageInkTextInput")!;
            Await(() => input is { IsEffectivelyVisible: true, IsFocused: true }, "placing a text label focuses the native editor");
            Type("Bug");
            Require(input.Text == "Bug" && input.CaretIndex == 3, "native input places the initial text and caret");
            var blue = PreviewColors();
            Require(blue.Blue > 0 && blue.Red == 0, "the live prefix starts in the original blue");
            (int Red, int Blue, int RightmostRed) prefix = default;
            (int X, int Y) overlap = default;
            if (eraseMixed is { } erase)
            {
                // Commit the blue label by selecting Pen, then overlap a blue glyph
                // using an actual stroke rather than relying on a fixed host font.
                overlap = ReadFrame((pixels, sample) =>
                {
                    for (var y = 80; y < 112; y++)
                    for (var x = 82; x < 150; x++)
                    {
                        var (px, py) = sample(x, y);
                        if (IsBlue(pixels.GetPixel(px, py))) return (x, y);
                    }
                    throw new InvalidOperationException("No blue sample within the authored label.");
                });
                PointerClick(dialog, dialog.FindControl<Button>("ImageInkPen")!);
                var start = Pixel(overlap.X - 10, overlap.Y);
                var center = Pixel(overlap.X, overlap.Y);
                var end = Pixel(overlap.X + 10, overlap.Y);
                dialog.MouseMove(start);
                dialog.MouseDown(start, MouseButton.Left);
                dialog.MouseMove(center);
                dialog.MouseMove(end);
                dialog.MouseUp(end, MouseButton.Left);
                Pump(65);
                Require(IsRed(PreviewPixel(overlap.X, overlap.Y)),
                    "the newest red stroke covers the earlier blue glyph at the same source pixel");
                if (erase)
                {
                    PointerClick(dialog, dialog.FindControl<Button>("ImageInkErase")!);
                    dialog.MouseMove(center);
                    dialog.MouseDown(center, MouseButton.Left);
                    dialog.MouseUp(center, MouseButton.Left);
                    Pump(65);
                    Require(IsBlue(PreviewPixel(overlap.X, overlap.Y)) && PreviewColors().Red == 0,
                        "one erase reveals the old label without removing it or retaining any red stroke");
                }
            }
            else
            {
                var red = dialog.FindControl<Button>("ImageInkRed")!;
                PointerClick(dialog, red);
                Require(input.IsFocused && input.CaretIndex == 3, "the red swatch preserves the same inline editor and caret");
                prefix = PreviewColors();
                Require(prefix.Red > 0 && prefix.Blue == 0, "the active prefix already renders red with no stale blue label");
                Type(" here");
                Require(input.IsFocused && input.Text == "Bug here" && input.CaretIndex == 8,
                    "native input continues into the same text label after the swatch click");
                var live = PreviewColors();
                Require(live.Red > prefix.Red && live.RightmostRed > prefix.RightmostRed && live.Blue == 0,
                    "the live image shows the extended red label without a blue ghost");
                RequireStampColors(ReadFrame(StampColors), "live label");
            }

            var done = dialog.FindControl<Button>("ImageInkDone")!;
            PointerClick(dialog, done);
            Await(() => !done.IsEffectivelyVisible && draw.IsFocused, "Done flattens the native text annotation");
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var saved = peer.ReadFullComposerDraftState(first.ThreadId)!.Value;
            Require(saved.Body == "Keep the draft" && saved.Attachments.Count == 2 &&
                saved.Attachments[0] != original && saved.Attachments[0].Name == original.Name &&
                saved.Attachments[1] == sibling, "Done replaces only the active draft attachment");
            using (var verify = count.CreateCommand())
            {
                verify.CommandText = "SELECT count FROM ink_text_write_count;";
                Require(Convert.ToInt64(verify.ExecuteScalar()) == 1, "Done publishes exactly one attachment replacement");
            }
            using var result = SKBitmap.Decode(File.ReadAllBytes(store.QueuedFiles.PathFor(saved.Attachments[0])));
            Require(result is { Width: 400, Height: 240 }, "the saved draft replacement decodes to the same PNG dimensions");
            var stored = CountColors(result!, (x, y) => (x, y), 72, 70, 300, 150);
            var entire = CountColors(result!, (x, y) => (x, y), 0, 0, 400, 240);
            if (eraseMixed is { } erased)
            {
                var sampled = result!.GetPixel(overlap.X, overlap.Y);
                Require(stored.Blue > 0 && (erased ? IsBlue(sampled) && entire.Red == 0 : IsRed(sampled) && stored.Red > 0),
                    "the decoded PNG retains chronological stacking or the restored underlying blue label");
            }
            else
            {
                Require(stored.Red > 0 && stored.RightmostRed > prefix.RightmostRed &&
                    entire.Red == stored.Red && entire.Blue == 0 && result!.GetPixel(2, 2) == SKColors.White,
                    "the flattened PNG retains the recolored, extended label in the placement region only");
                RequireStampColors(StampColors(result!, (x, y) => (x, y)), "flattened PNG");
            }
            Require(File.ReadAllBytes(sourceFile).SequenceEqual(originalBytes) &&
                File.ReadAllBytes(store.QueuedFiles.PathFor(original)).SequenceEqual(originalBytes) &&
                File.ReadAllBytes(store.QueuedFiles.PathFor(sibling)).SequenceEqual(siblingBytes) &&
                peer.ReadFullComposerDraftState(other.ThreadId)!.Value.Attachments.SequenceEqual([original]),
                "external source, original immutable data, sibling bytes and the peer draft are unchanged");
            Console.WriteLine(eraseMixed is null
                ? "Native draft PNG text label: live recoloring, caret retained, exactly one red PNG replacement."
                : $"Native draft PNG mixed text and pen: chronological overlap, erased top mark = {eraseMixed}.");

            Point Pixel(double x, double y) =>
                viewer.TranslatePoint(new Point(viewer.Bounds.Width / 2 - 200 + x, viewer.Bounds.Height / 2 - 120 + y), dialog)
                    ?? throw new InvalidOperationException("the draft image has no pointer coordinates");

            void Type(string value)
            {
                foreach (var character in value) dialog.KeyTextInput(character.ToString());
                Pump(65);
            }

            (int Red, int Blue, int RightmostRed) PreviewColors() =>
                ReadFrame((pixels, sample) => CountColors(pixels, sample, 72, 70, 300, 150));

            SKColor PreviewPixel(int x, int y) => ReadFrame((pixels, sample) =>
            {
                var (px, py) = sample(x, y);
                return pixels.GetPixel(px, py);
            });

            T ReadFrame<T>(Func<SKBitmap, Func<int, int, (int X, int Y)>, T> read)
            {
                using var frame = dialog.CaptureRenderedFrame() ?? throw new InvalidOperationException("No rendered text frame.");
                using var png = new MemoryStream();
                frame.Save(png, PngBitmapEncoderOptions.Default);
                using var pixels = SKBitmap.Decode(png.ToArray()) ?? throw new InvalidOperationException("No rendered text pixels.");
                var origin = Pixel(0, 0);
                var scaleX = pixels.Width / dialog.ClientSize.Width;
                var scaleY = pixels.Height / dialog.ClientSize.Height;
                return read(pixels, (x, y) => ((int)Math.Floor((origin.X + x) * scaleX),
                    (int)Math.Floor((origin.Y + y) * scaleY)));
            }

            ComposerQueueAttachment StorePng(string name, byte[] source)
            {
                var item = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(source)), name, "image/png", source.Length);
                using var stream = new MemoryStream(source, writable: false);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                Task.Run(() => store.QueuedFiles.SaveAsync(item, stream, deadline.Token), deadline.Token).GetAwaiter().GetResult();
                return item;
            }
        }
        finally
        {
            if (preview is { IsVisible: true }) preview.Close();
            owner?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }

        static void Await(Func<bool> ready, string message)
        {
            for (var i = 0; i < 125 && !ready(); i++) Pump(28);
            Require(ready(), message);
        }

        static void PointerClick(Window window, Button control)
        {
            var hit = window.InputHitTest(Center(control, window)) as Visual;
            Require(control.IsEffectivelyEnabled && hit is not null &&
                (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)), "the visible button owns the real pointer hit");
            Click(window, control);
        }

        static byte[] MakePng(SKColor fill)
        {
            using var pixels = new SKBitmap(400, 240);
            pixels.Erase(fill);
            using var encoded = pixels.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidOperationException("Fixture PNG encoding failed.");
            return encoded.ToArray();
        }

        static void RequireStampColors((int Fill, int Outline) stamp, string surface) =>
            Require(stamp.Fill > 0 && stamp.Outline > 0,
                $"{surface} has #ef4444 interior fill and a dark neutral outline (fill pixels: {stamp.Fill}; outline pixels: {stamp.Outline})");

        static (int Fill, int Outline) StampColors(SKBitmap image, Func<int, int, (int X, int Y)> sample)
        {
            var fill = 0;
            var outline = 0;
            // The fixture canvas is pure white. Allow minor sampling error at
            // the colored interior; for the outline, check contrast, not exact
            // alpha coverage of a rasterized glyph edge.
            for (var y = 70; y < 150; y++)
            for (var x = 72; x < 300; x++)
            {
                var (px, py) = sample(x, y);
                var color = image.GetPixel(px, py);
                if (Math.Abs(color.Red - 239) <= 4 && Math.Abs(color.Green - 68) <= 4 && Math.Abs(color.Blue - 68) <= 4)
                    fill++;
                if (color.Red is >= 85 and <= 180 && Math.Abs(color.Red - color.Green) <= 4 &&
                    Math.Abs(color.Red - color.Blue) <= 4)
                    outline++;
            }
            return (fill, outline);
        }

        static bool IsRed(SKColor color) => color.Red > 180 && color.Green < 120 && color.Blue < 120;
        static bool IsBlue(SKColor color) => color.Blue > 150 && color.Red < 120;

        static (int Red, int Blue, int RightmostRed) CountColors(SKBitmap image, Func<int, int, (int X, int Y)> sample,
            int left, int top, int right, int bottom)
        {
            var red = 0;
            var blue = 0;
            var rightmostRed = -1;
            for (var y = top; y < bottom; y++)
            for (var x = left; x < right; x++)
            {
                var (sampleX, sampleY) = sample(x, y);
                var color = image.GetPixel(sampleX, sampleY);
                if (IsRed(color))
                {
                    red++;
                    rightmostRed = Math.Max(rightmostRed, x);
                }
                else if (IsBlue(color))
                    blue++;
            }
            return (red, blue, rightmostRed);
        }
    }
}
