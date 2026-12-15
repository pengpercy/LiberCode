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
    // Frozen ExpandedImageDialog.browser.test.tsx:9–65, rooted in a real draft.
    internal static void NativeDraftImageInk() => RunNativeDraftImageInk(undo: false);

    internal static void NativeDraftImageUndo() => RunNativeDraftImageInk(undo: true);

    private static void RunNativeDraftImageInk(bool undo)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("libercode-draft-image-ink-");
        MainWindowViewModel? workspace = null;
        Window? owner = null;
        ImagePreviewWindow? preview = null;
        try
        {
            var database = Path.Combine(root.FullName, "draft.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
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
            Stroke(12);
            Stroke(36);
            Require(done.IsEffectivelyEnabled, "actual pointer drawing enables Done");
            Require(PaintedPixel(25, 12) == inkColor && PaintedPixel(25, 36) == inkColor,
                "both pointer strokes actually appear in the rendered image before erasing");
            if (undo)
            {
                Undo(RawInputModifiers.Shift);
                Require(PaintedPixel(25, 12) == inkColor && PaintedPixel(25, 36) == inkColor,
                    "primary+Shift+Z does not remove either current stroke");
                Undo();
                Require(done.IsEffectivelyEnabled && PaintedPixel(25, 12) == inkColor &&
                    PaintedPixel(25, 36) == SKColors.White,
                    "native primary+Z removes only the most recent current stroke from the visible draft PNG");
                Require(store.ReadFullComposerDraftState(first.ThreadId)!.Value.Attachments.SequenceEqual([original, unchanged]),
                    "undo changes only the temporary image, not the owned draft before Done");
            }
            else
            {
                PointerClick(dialog, erase);
                Require(erase.IsFocused, "activating the eraser by its visible toolbar button owns focus");
                var target = Pixel(25, 36);
                dialog.MouseDown(target, MouseButton.Left);
                dialog.MouseUp(target, MouseButton.Left);
                Pump(60);
                Require(done.IsFocused, "after hit testing the second stroke, focus is on Done");
                Require(PaintedPixel(25, 12) == inkColor && PaintedPixel(25, 36) == SKColors.White,
                    "erasing the second stroke removes only its visible pixels before saving");
            }
            Enter(hold: true);
            Await(() => !done.IsEffectivelyVisible && draw.IsFocused,
                "native Enter flattens the annotation and returns focus to Draw without closing the preview");

            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var saved = peer.ReadFullComposerDraftState(first.ThreadId)!.Value;
            Require(saved.Body == "Keep the draft" && saved.Attachments.Count == 2 &&
                saved.Attachments[0] != original && saved.Attachments[0].Name == original.Name &&
                saved.Attachments[1] == unchanged && vm.Attachments[0].Name == original.Name,
                "only the owned first attachment slot changes in the UI and SQLite");
            using (var verifyCount = count.CreateCommand())
            {
                verifyCount.CommandText = "SELECT count FROM ink_write_count;";
                Require(Convert.ToInt64(verifyCount.ExecuteScalar()) == 1, "the owned draft replacement commits exactly once");
            }
            using (var result = SKBitmap.Decode(File.ReadAllBytes(store.QueuedFiles.PathFor(saved.Attachments[0]))))
                Require(result is { Width: 64, Height: 64 } && result.GetPixel(25, 12) == inkColor &&
                    result.GetPixel(25, 36) == SKColors.White && result.GetPixel(2, 2) == SKColors.White,
                    "the stored PNG keeps the first stroke, erases the second, and preserves neighboring original pixels");
            Require(File.ReadAllBytes(sourceFile).SequenceEqual(originalBytes) &&
                File.ReadAllBytes(store.QueuedFiles.PathFor(original)).SequenceEqual(originalBytes) &&
                peer.ReadFullComposerDraftState(other.ThreadId)!.Value.Attachments.SequenceEqual([original]),
                "the authored source and an independent draft's shared immutable object are not rewritten");

            if (undo)
            {
                Undo();
                Require(dialog.IsVisible && draw.IsFocused && !done.IsEffectivelyVisible &&
                        peer.ReadFullComposerDraftState(first.ThreadId)!.Value.Attachments.SequenceEqual(saved.Attachments),
                    "primary+Z outside Draw cannot edit or close a normal saved image preview");
                PointerClick(dialog, draw);
                Undo();
                Require(dialog.IsVisible && done.IsEffectivelyVisible && !done.IsEffectivelyEnabled &&
                        PaintedPixel(25, 12) == inkColor,
                    "empty current ink history leaves the existing baked annotation intact and Done disabled");
                Stroke(20);
                Require(done.IsEffectivelyEnabled && PaintedPixel(25, 20) == inkColor,
                    "a new transient stroke appears on the already-saved annotation");
                Undo();
                Require(!done.IsEffectivelyEnabled && PaintedPixel(25, 20) == SKColors.White &&
                        PaintedPixel(25, 12) == inkColor,
                    "undoing the only current stroke disables Done without erasing baked pixels");
                var pressedStart = Pixel(10, 48);
                var pressedMiddle = Pixel(34, 48);
                var releasedEnd = Pixel(44, 48);
                Require(ReferenceEquals(dialog.InputHitTest(pressedStart), viewer),
                    "the real drawing canvas owns the active gesture pointer hit");
                dialog.MouseMove(pressedStart);
                dialog.MouseDown(pressedStart, MouseButton.Left);
                dialog.MouseMove(pressedMiddle, RawInputModifiers.LeftMouseButton);
                Pump(65);
                Require(PaintedPixel(25, 48) == inkColor,
                    "the actively pressed gesture has already painted the provisional stroke");
                Undo();
                Require(PaintedPixel(25, 48) == SKColors.White && !done.IsEffectivelyEnabled,
                    "native undo removes the provisional stroke before its original button release");
                dialog.MouseMove(releasedEnd, RawInputModifiers.LeftMouseButton);
                dialog.MouseUp(releasedEnd, MouseButton.Left);
                Pump(65);
                Require(!done.IsEffectivelyEnabled && PaintedPixel(25, 48) == SKColors.White &&
                        PaintedPixel(40, 48) == SKColors.White && PaintedPixel(25, 12) == inkColor,
                    "continuing and releasing the canceled pointer gesture never resurrects the undone stroke");
                dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                dialog.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Pump(60);
                Require(dialog.IsVisible && draw.IsFocused && !done.IsEffectivelyVisible &&
                        peer.ReadFullComposerDraftState(first.ThreadId)!.Value.Attachments.SequenceEqual(saved.Attachments) &&
                        peer.ReadFullComposerDraftState(other.ThreadId)!.Value.Attachments.SequenceEqual([original]) &&
                        peer.ListThreads().All(thread => thread.Turns.Count == 0) && peer.ReadComposerQueue().Count == 0,
                    "Escape exits empty drawing without changing the saved image, another draft, or any conversation");
                using var finalWrites = count.CreateCommand();
                finalWrites.CommandText = "SELECT count FROM ink_write_count;";
                Require(Convert.ToInt64(finalWrites.ExecuteScalar()) == 1, "undo/empty history/ordinary preview do not write a second replacement");
                Console.WriteLine("Native draft PNG undo: exact visible and saved pixels, empty history, and unrelated attachment isolation.");
                return;
            }

            PointerClick(dialog, draw);
            Stroke(20);
            var directory = Path.GetDirectoryName(store.QueuedFiles.PathFor(original))!;
            var snapshots = Directory.GetFiles(directory).Order(StringComparer.Ordinal).ToArray();
            peer.WriteComposerDraft(first.ThreadId, "Peer changed the draft during annotation", attachments: saved.Attachments);
            Enter();
            var status = dialog.FindControl<TextBlock>("DraftInkError")!;
            Await(() => status.IsEffectivelyVisible, "a newer peer draft rejects saving visibly while retaining the drawn edit");
            Require(done.IsEffectivelyVisible && peer.ReadFullComposerDraftState(first.ThreadId)!.Value.Attachments.SequenceEqual(saved.Attachments) &&
                peer.ReadComposerDraft(first.ThreadId) == "Peer changed the draft during annotation" &&
                peer.ListThreads().All(thread => thread.Turns.Count == 0) && peer.ReadComposerQueue().Count == 0,
                "a stale annotation cannot zero out a peer's draft or send anything");
            Require(Directory.GetFiles(directory).Order(StringComparer.Ordinal).SequenceEqual(snapshots),
                "a known stale draft leaves neither a new unreferenced hash nor a temporary staging file");
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            dialog.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(60);
            Require(dialog.IsVisible && draw.IsFocused && !done.IsEffectivelyVisible,
                "Escape leaves drawing, not the surrounding preview or the saved PNG");
            Console.WriteLine("Native draft image ink: draw, erase, Enter once, original bytes preserved, stale editor refused.");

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
            void Undo(RawInputModifiers extra = RawInputModifiers.None)
            {
                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                dialog.KeyPress(Key.Z, primary | extra, PhysicalKey.Z, "Z");
                dialog.KeyRelease(Key.Z, primary | extra, PhysicalKey.Z, "Z");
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
