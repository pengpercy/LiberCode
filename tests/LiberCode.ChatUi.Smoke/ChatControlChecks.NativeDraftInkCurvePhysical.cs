using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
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
    // Final-only owned-draft physical regression for the native curve slice.
    internal static void NativeDraftInkCurvePhysical()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("libercode-draft-ink-curve-physical-");
        MainWindowViewModel? workspace = null;
        Window? owner = null;
        ImagePreviewWindow? preview = null;
        try
        {
            var database = Path.Combine(root.FullName, "draft.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "", "the isolated fixture cannot update or use Git transport");
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
            var first = store.CreateThread("ink", "Fixture", "Own draft", selection);
            var other = store.CreateThread(first.ProjectId, "Fixture", "Other draft", selection);
            var sourceFile = Path.Combine(root.FullName, "original.png");
            var originalBytes = MakePng(SKColors.White);
            File.WriteAllBytes(sourceFile, originalBytes);
            var original = StorePng("shot.png", originalBytes);
            var unchanged = StorePng("other.png", MakePng(SKColors.Navy));
            store.WriteComposerDraft(first.ThreadId, "Keep the draft", attachments: [original, unchanged]);
            store.WriteComposerDraft(other.ThreadId, "Keep the other draft", attachments: [original]);

            using var count = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
            count.Open();
            using (var create = count.CreateCommand())
            {
                create.CommandText = """
                    CREATE TABLE ink_write_count (count INTEGER NOT NULL);
                    INSERT INTO ink_write_count VALUES (0);
                    CREATE TRIGGER ink_count AFTER UPDATE OF attachments_json ON composer_drafts
                    WHEN OLD.attachments_json IS NOT NEW.attachments_json
                    BEGIN UPDATE ink_write_count SET count = count + 1; END;
                    """;
                create.ExecuteNonQuery();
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
            var inkColor = new SKColor(239, 68, 68);
            var dialog = window.OwnedWindows.OfType<ImagePreviewWindow>().Single(item => item.IsVisible);
            preview = dialog;
            var draw = dialog.FindControl<Button>("DrawImageButton");
            if (draw is not { IsEffectivelyVisible: true })
                throw new InvalidOperationException("the original draft PNG must offer Draw in its real preview");
            PointerClick(dialog, draw);
            var viewer = dialog.FindControl<ZoomImageCanvas>("Viewer")!;
            var erase = dialog.FindControl<Button>("ImageInkErase")!;
            var done = dialog.FindControl<Button>("ImageInkDone")!;
            Require(viewer.IsEffectivelyVisible && viewer.IsFit && viewer.Zoom == 1 &&
                viewer.Source?.PixelSize == new PixelSize(64, 64) && done.IsEffectivelyVisible && !done.IsEnabled,
                "Draw opens the real source-pixel editing surface and disables empty saves");
            var pen = dialog.FindControl<Button>("ImageInkPen")!;
            // Independent straight stroke below the diagnostic bend; neither
            // eraser target can hit it at the existing zoom-1 radius of six.
            Stroke(60);
            Bend();
            Require(done.IsEffectivelyEnabled && Ink(PaintedPixel(25, 60)) &&
                Ink(PaintedPixel(29, 24)) && White(PaintedPixel(32, 8)) &&
                Ink(PaintedPixel(8, 50)) && Ink(PaintedPixel(56, 50)),
                "the real pointer bend follows the midpoint curve rather than the old control vertex");
            Require(store.ReadFullComposerDraftState(first.ThreadId)!.Value.Attachments.SequenceEqual([original, unchanged]),
                "physical curved drawing does not alter the stored draft before Done");
            PointerClick(dialog, erase);
            EraseAt(32, 8);
            Require(Ink(PaintedPixel(29, 24)) && Ink(PaintedPixel(25, 60)) && White(PaintedPixel(32, 8)),
                "the unpainted original control point does not erase the actual curve");
            EraseAt(29, 24);
            Require(White(PaintedPixel(29, 24)) && White(PaintedPixel(8, 50)) &&
                White(PaintedPixel(56, 50)) && Ink(PaintedPixel(25, 60)) && done.IsEffectivelyEnabled,
                "the actual painted curve erases only its complete stroke, preserving the unrelated stroke");

            PointerClick(dialog, pen);
            Bend();
            Require(Ink(PaintedPixel(29, 24)) && White(PaintedPixel(32, 8)) && Ink(PaintedPixel(25, 60)),
                "the same physical bend can be redrawn after its curve-aware erasure");
            // The actual focused Done command retains its prior single-write semantics.
            Enter(hold: true);
            Await(() => !done.IsEffectivelyVisible && draw.IsFocused,
                "native Enter on Done flattens the curved annotation and restores preview focus");
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var saved = peer.ReadFullComposerDraftState(first.ThreadId)!.Value;
            Require(saved.Body == "Keep the draft" && saved.Attachments.Count == 2 &&
                saved.Attachments[0] != original && saved.Attachments[0].Name == original.Name &&
                saved.Attachments[1] == unchanged && vm.Attachments[0].Name == original.Name,
                "only the owned first attachment slot changes when saving the actual curve");
            using (var verifyCount = count.CreateCommand())
            {
                verifyCount.CommandText = "SELECT count FROM ink_write_count;";
                Require(Convert.ToInt64(verifyCount.ExecuteScalar()) == 1, "the owned curve replacement commits exactly once");
            }
            using (var result = SKBitmap.Decode(File.ReadAllBytes(store.QueuedFiles.PathFor(saved.Attachments[0]))))
                Require(result is { Width: 64, Height: 64 } && Ink(result.GetPixel(29, 24)) &&
                    White(result.GetPixel(32, 8)) && Ink(result.GetPixel(8, 50)) && Ink(result.GetPixel(56, 50)) &&
                    Ink(result.GetPixel(25, 60)) && White(result.GetPixel(2, 2)),
                    "the actual saved owned PNG uses the same rounded bend and retains unrelated source pixels");
            Require(File.ReadAllBytes(sourceFile).SequenceEqual(originalBytes) &&
                File.ReadAllBytes(store.QueuedFiles.PathFor(original)).SequenceEqual(originalBytes) &&
                peer.ReadFullComposerDraftState(other.ThreadId)!.Value.Attachments.SequenceEqual([original]) &&
                peer.ListThreads().All(thread => thread.Turns.Count == 0) && peer.ReadComposerQueue().Count == 0,
                "the source and an independent shared draft remain immutable; no prompt or queue was created");
            Console.WriteLine("native draft ink physical curve accepted: pointer bend, unpainted control refusal, actual curve erase, one owned SQLite PNG save and immutable peer/source");

            bool Ink(SKColor pixel) => Math.Abs(pixel.Red - inkColor.Red) < 18 &&
                Math.Abs(pixel.Green - inkColor.Green) < 30 && Math.Abs(pixel.Blue - inkColor.Blue) < 30 && pixel.Alpha > 240;
            static bool White(SKColor pixel) => pixel.Red > 245 && pixel.Green > 245 && pixel.Blue > 245 && pixel.Alpha > 240;

            void Bend()
            {
                var start = Pixel(8, 50);
                var control = Pixel(32, 8);
                var end = Pixel(56, 50);
                Require(ReferenceEquals(dialog.InputHitTest(start), viewer) &&
                    ReferenceEquals(dialog.InputHitTest(control), viewer) && ReferenceEquals(dialog.InputHitTest(end), viewer),
                    "the mounted image canvas owns every physical bend point");
                dialog.MouseMove(start);
                dialog.MouseDown(start, MouseButton.Left);
                dialog.MouseMove(control, RawInputModifiers.LeftMouseButton);
                Pump(40);
                dialog.MouseMove(end, RawInputModifiers.LeftMouseButton);
                dialog.MouseUp(end, MouseButton.Left);
                Pump(65);
            }

            void EraseAt(int x, int y)
            {
                var target = Pixel(x, y);
                Require(ReferenceEquals(dialog.InputHitTest(target), viewer), "the physical eraser tap hits the actual canvas");
                dialog.MouseDown(target, MouseButton.Left);
                dialog.MouseUp(target, MouseButton.Left);
                Pump(65);
            }

            Point Pixel(double x, double y) =>
                viewer.TranslatePoint(new Point(viewer.Bounds.Width / 2 - 32 + x, viewer.Bounds.Height / 2 - 32 + y), dialog)
                    ?? throw new InvalidOperationException("the actual image annotation canvas has no pointer coordinates");
            SKColor PaintedPixel(int x, int y)
            {
                using var frame = dialog.CaptureRenderedFrame() ?? throw new InvalidOperationException("No rendered ink frame.");
                using var png = new MemoryStream();
                frame.Save(png, PngBitmapEncoderOptions.Default);
                using var pixels = SKBitmap.Decode(png.ToArray()) ?? throw new InvalidOperationException("No captured pixels.");
                var sample = Pixel(x, y);
                return pixels.GetPixel((int)Math.Floor(sample.X * pixels.Width / dialog.ClientSize.Width),
                    (int)Math.Floor(sample.Y * pixels.Height / dialog.ClientSize.Height));
            }

            void Stroke(int y)
            {
                var start = Pixel(10, y);
                var middle = Pixel(24, y);
                var end = Pixel(40, y);
                var hit = dialog.InputHitTest(start);
                Require(ReferenceEquals(hit, viewer), "the active image canvas owns real stroke pointer input");
                dialog.MouseMove(start);
                dialog.MouseDown(start, MouseButton.Left);
                dialog.MouseMove(middle);
                dialog.MouseMove(end);
                dialog.MouseUp(end, MouseButton.Left);
                Pump(65);
            }
            void Enter(bool hold = false)
            {
                dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                if (hold) dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                dialog.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            }

            ComposerQueueAttachment StorePng(string name, byte[] source)
            {
                var item = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(source)), name, "image/png", source.Length);
                using var stream = new MemoryStream(source, writable: false);
                // Build each private immutable fixture off the installed native UI dispatcher.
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
            root.Delete(recursive: true);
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
            using var pixels = new SKBitmap(64, 64);
            pixels.Erase(fill);
            using var encoded = pixels.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidOperationException("Fixture PNG encoding failed.");
            return encoded.ToArray();
        }
    }
}
