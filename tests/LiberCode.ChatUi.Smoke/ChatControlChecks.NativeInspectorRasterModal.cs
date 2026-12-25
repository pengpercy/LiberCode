using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Headless;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Platform;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen PreviewImageContent.tsx fit-image click expands in a modal.
    // Native presentation of independently cloned decoded pixels only.
    internal static void NativeInspectorRasterModal()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "raster-modal", firstName = "alpha.png", secondName = "beta.png", textName = "notes.txt";
        const string snapshotName = "InspectorRasterOpenSnapshot";
        const string zoomInName = "InspectorRasterZoomIn", zoomOutName = "InspectorRasterZoomOut",
            fitName = "InspectorRasterFit", actualName = "InspectorRasterActualPreview",
            canvasName = "InspectorRasterZoomCanvas";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var firstPath = Path.Combine(checkout.FullName, firstName);
        var secondPath = Path.Combine(checkout.FullName, secondName);
        var textPath = Path.Combine(checkout.FullName, textName);
        var heldPath = Path.Combine(fixture.Root.FullName, "held-alpha.png");
        WritePng(firstPath, 800, 450, SKColors.BlueViolet);
        WritePng(secondPath, 640, 360, SKColors.DarkOrange);
        File.WriteAllText(textPath, "ordinary peer text\n");
        var before = new[] { firstPath, secondPath, textPath }.ToDictionary(p => p, File.ReadAllBytes);
        var ui = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var language = ui.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var setLanguage = ui.GetMethod("SetLanguage")!;
        var priorLanguage = (string)language.GetValue(null)!;
        Window? window = null;
        MainWindowViewModel? vm = null;
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        try
        {
            setLanguage.Invoke(null, ["English"]);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, checkout.FullName);
            var thread = store.CreateThread(project, "Fixture", "Local raster inspection", Selection);
            store.WriteComposerDraft(thread.ThreadId, "Keep original unsent text.");
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(fixture.Root.FullName, "fixture.db"));
            vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(vm.Providers.Count == 0, "no configured provider to execute");
            setLanguage.Invoke(null, ["English"]);
            var panel = new RightPanelTabs { Width = 501.5, UseLayoutRounding = false, DataContext = vm };
            window = new Window { Width = 700, Height = 700, UseLayoutRounding = false, Content = panel, DataContext = vm };
            window.Show(); window.Activate();
            vm.SelectInspectorTabCommand.Execute("Files");
            var viewport = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
            var first = OpenRaster(firstName, firstPath, 800, 450);
            var originalWidth = FitImage(first).Bounds.Width;
            var fitScale = originalWidth / first.PixelSize.Width;
            Require(fitScale is > 0.4 and < 0.8 && viewport.Viewport.Width is > 499.5 and <= 500.5,
                "exact initial decoded image really fits fractional pane width before zoom");
            AssertUnchanged();
            var originalBounds = FitImage(first).Bounds;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated clipboard.");
            const string sentinel = "Only fixture owns clipboard.";
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            var originalPixel = Pixel(first);
            Require(originalPixel.SequenceEqual(new byte[] { SKColors.BlueViolet.Blue, SKColors.BlueViolet.Green, SKColors.BlueViolet.Red, 255 }),
                "current decoded bitmap sample is exact fixture blue-violet");
            File.Move(firstPath, heldPath);
            try
            {
                Require(!File.Exists(firstPath) && ReferenceEquals(vm.InspectorImage, first) &&
                    VisibleFit(first) is { } stillFit && stillFit.Bounds == originalBounds &&
                    File.ReadAllBytes(heldPath).SequenceEqual(before[firstPath]),
                    "actual cached raster is still mounted while its original file path is unavailable");
                Console.WriteLine("native inspector raster modal preflight: real cached 800x450 fit and exact pixel, source pathname unavailable, current mounted owner and sentinel");
                PressFit(first);
                Pump(180);
                if (VisibleAction(snapshotName) is null && !window.OwnedWindows.OfType<ImagePreviewWindow>().Any(item => item.IsVisible) &&
                    ReferenceEquals(vm.InspectorImage, first) && VisibleFit(first) is not null &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel)
                    Console.WriteLine("native inspector raster modal old outcome: physical fitted image click leaves current cached source but opens no owned viewer");
                Require(window.OwnedWindows.OfType<ImagePreviewWindow>().Any(item => item.IsVisible) ||
                    VisibleAction(snapshotName) is not null,
                    "native inspector raster modal red: physical click on current cached fitted image must open read-only modal without reread");
                var modal = CurrentModal();
                var canvas = CheckModal(modal, first, firstName, originalPixel);
                modal.KeyPress(Key.C, RawInputModifiers.Control, default, null);
                modal.KeyRelease(Key.C, RawInputModifiers.Control, default, null);
                modal.KeyPress(Key.S, RawInputModifiers.Control, default, null);
                modal.KeyRelease(Key.S, RawInputModifiers.Control, default, null);
                Pump(100);
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel &&
                    !modal.OwnedWindows.Any() && !File.Exists(firstPath) &&
                    File.ReadAllBytes(heldPath).SequenceEqual(before[firstPath]),
                    "read-only modal keys cannot copy/save, reopen source path, or alter cached fixture");
                CloseModal(modal, canvas);
                Require(ReferenceEquals(vm.InspectorImage, first) && Pixel(first).SequenceEqual(originalPixel) &&
                    VisibleFit(first)!.Bounds == originalBounds,
                    "closing clone leaves original VM cached pixels and exact fit geometry intact");
            }
            finally
            {
                if (File.Exists(heldPath)) File.Move(heldPath, firstPath);
            }
            AssertUnchanged();
            PressFit(first);
            var hiddenModal = CurrentModal();
            var hiddenCanvas = CheckModal(hiddenModal, first, firstName, originalPixel);
            var retiredAction = VisibleAction(snapshotName)!;
            panel.IsVisible = false;
            WaitFor(() => !hiddenModal.IsVisible && hiddenCanvas.Source is null &&
                !retiredAction.IsAttachedToVisualTree(),
                "real hidden ancestor retires owning dialog, clears cloned source and old image action");
            panel.IsVisible = true;
            WaitFor(() => VisibleFit(first) is not null && VisibleAction(snapshotName) is not null,
                "fresh current fit owner restores visible action after ancestor returns");
            Require(!ReferenceEquals(retiredAction, VisibleAction(snapshotName)), "fresh action per mounted fit owner");
            retiredAction.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(100);
            Require(!window.OwnedWindows.OfType<ImagePreviewWindow>().Any(item => item.IsVisible),
                "retired image action cannot open a modal for restored owner");
            PressFit(first);
            var switchedModal = CurrentModal();
            var switchedCanvas = CheckModal(switchedModal, first, firstName, originalPixel);
            // The real owner route can retire independently of the modal
            // (e.g. a workspace visit). Do not invoke any modal-private close.
            vm.BackToInspectorFileTreeCommand.Execute(null);
            WaitFor(() => !vm.IsFileViewerVisible && !switchedModal.IsVisible && switchedCanvas.Source is null,
                "actual Files Back route retires exact open modal and clone");
            var second = OpenRaster(secondName, secondPath, 640, 360);
            Require(!ReferenceEquals(first, second), "peer has fresh current cached bitmap");
            PressFit(second);
            var secondModal = CurrentModal();
            var secondCanvas = CheckModal(secondModal, second, secondName, Pixel(second));
            CloseModal(secondModal, secondCanvas);
            Require(ReferenceEquals(vm.InspectorImage, second), "ordinary closure preserves peer VM image");
            Back(); Open(textName, textPath);
            WaitFor(() => vm.InspectorImage is null && vm.InspectorFileLines.Any(line => line.Text == "ordinary peer text") &&
                VisibleAction(snapshotName) is null && !window.OwnedWindows.OfType<ImagePreviewWindow>().Any(item => item.IsVisible),
                "text peer exposes no old raster modal action");
            AssertUnchanged();
            Console.WriteLine("native inspector raster modal accepted: physical cached fit click with unavailable filepath, independent bounded exact pixels, read-only keys, Esc and owner/hide retirement, fresh peer and unchanged source/drafts");

            void PressFit(Bitmap bitmap)
            {
                var image = FitImage(bitmap);
                var point = Center(image, window);
                Require(window.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(hit, image) || image.IsVisualAncestorOf(hit) ||
                        VisibleAction(snapshotName) is { } action &&
                        (ReferenceEquals(hit, action) || action.IsVisualAncestorOf(hit))),
                    "actual fitted image center is owned by its mounted image or exact current raster action");
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            ImagePreviewWindow CurrentModal()
            {
                WaitFor(() => window.OwnedWindows.OfType<ImagePreviewWindow>().Count(item => item.IsVisible) == 1,
                    "actual fitted image opens exactly one native owned modal");
                return window.OwnedWindows.OfType<ImagePreviewWindow>().Single(item => item.IsVisible);
            }
            ZoomImageCanvas CheckModal(ImagePreviewWindow modal, Bitmap original, string title, byte[] expected)
            {
                var canvas = modal.FindControl<ZoomImageCanvas>("Viewer")!;
                WaitFor(() => canvas.Source is { } snapshot && !ReferenceEquals(snapshot, original) &&
                    snapshot.PixelSize == original.PixelSize && canvas.IsFit && canvas.Bounds.Width > 0 &&
                    modal.Title == title, "actual modal displays independently owned same-size cached decoded snapshot");
                Require(canvas.Source is { } copy && Pixel(copy).SequenceEqual(expected) &&
                    !modal.FindControl<Button>("CopyImageButton")!.IsEffectivelyVisible &&
                    !modal.FindControl<Button>("SaveImageButton")!.IsEffectivelyVisible && canvas.ContextMenu is null,
                    "modal pixel sample exact, no source callbacks or save/copy controls");
                return canvas;
            }
            void CloseModal(ImagePreviewWindow modal, ZoomImageCanvas canvas)
            {
                modal.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Pump(100);
                WaitFor(() => !modal.IsVisible && canvas.Source is null,
                    "physical Escape closes modal and clears its independently owned source");
            }

            Button? VisibleAction(string name) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                b.Name == name && b.IsAttachedToVisualTree() && b.IsEffectivelyVisible &&
                b.Bounds.Width > 0 && b.Bounds.Height > 0);
            IEnumerable<ZoomImageCanvas> Canvases() => panel.GetVisualDescendants().OfType<ZoomImageCanvas>()
                .Where(c => c.Name == canvasName);
            ZoomImageCanvas? Canvas(Bitmap bitmap) => Canvases().SingleOrDefault(c =>
                c.IsEffectivelyVisible && c.IsAttachedToVisualTree() && ReferenceEquals(c.Source, bitmap) &&
                c.Bounds.Width > 0 && c.Bounds.Height > 0);
            bool ViewRetired() => Canvases().All(c => (!c.IsEffectivelyVisible || !c.IsAttachedToVisualTree()) && c.Source is null);
            Image? VisibleFit(Bitmap bitmap) => viewport.GetVisualDescendants().OfType<Image>().SingleOrDefault(i =>
                i.IsEffectivelyVisible && i.IsAttachedToVisualTree() && ReferenceEquals(i.Source, bitmap));
            Image FitImage(Bitmap bitmap) => VisibleFit(bitmap) ?? throw new InvalidOperationException("Missing original mounted raster fit");
            Bitmap OpenRaster(string name, string path, int width, int height)
            {
                Open(name, path);
                WaitFor(() => vm.InspectorImage is { } bitmap && bitmap.PixelSize.Width == width &&
                    bitmap.PixelSize.Height == height && VisibleFit(bitmap) is { Bounds: { Width: > 0, Height: > 0 } } &&
                    panel.FindControl<TextBlock>("InspectorImageNaturalDimensions") is { IsEffectivelyVisible: true } size &&
                    size.Text == $"{width:N0} × {height:N0}", "exact small raster decoded dimensions equal original, real mounted fit");
                var result = vm.InspectorImage!;
                var bounds = FitImage(result).Bounds;
                Require(bounds.Width + 32 > viewport.Viewport.Width - .75 &&
                    bounds.Width + 32 <= viewport.Viewport.Width + .01 &&
                    Math.Abs(bounds.Height - bounds.Width * height / width) < 1 &&
                    viewport.Extent.Width <= viewport.Viewport.Width + .01 && Math.Abs(viewport.Offset.X) < .01,
                    "default fit layout remains the existing fractional-width geometry");
                return result;
            }
            void Open(string name, string path)
            {
                Button? item = null;
                WaitFor(() => (item = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                    b.IsEffectivelyVisible && b.Classes.Contains("file-tree-row") &&
                    b.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == name)) is not null,
                    "actual local file tree mounts exact named peer");
                Press(item!);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == path && vm.IsFileViewerVisible,
                    "physical file-row selection owns exact local current file");
            }
            void Back()
            {
                Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, vm.BackToInspectorFileTreeCommand)));
                WaitFor(() => !vm.IsFileViewerVisible, "actual back returns to Files list");
            }
            void Press(Button button)
            {
                Require(button.IsEffectivelyEnabled && button.IsEffectivelyVisible &&
                    window.InputHitTest(Center(button, window)) is Visual hit &&
                    (button == hit || button.IsVisualAncestorOf(hit)),
                    "the intended mounted native control owns the actual pointer target");
                Click(window, button);
            }
            void AssertUnchanged()
            {
                Require(before.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                    observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                    observer.ReadComposerDraft(thread.ThreadId) == "Keep original unsent text." &&
                    observer.ReadComposerQueue().Count == 0 && vm.ActiveThread?.ThreadId == thread.ThreadId,
                    "actual preview interaction leaves every source byte, current conversation and original draft unchanged");
            }
        }
        finally
        {
            if (window is not null)
            {
                foreach (var modal in window.OwnedWindows.OfType<ImagePreviewWindow>().ToArray())
                    if (modal.IsVisible) modal.Close();
                Pump(100);
                window.Close();
            }
            if (File.Exists(heldPath) && !File.Exists(firstPath)) File.Move(heldPath, firstPath);
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            setLanguage.Invoke(null, [priorLanguage]);
        }

        static byte[] Pixel(Bitmap source)
        {
            // Public pixel copy into bounded target; prove actual decoded
            // color without reading or encoding the original image file.
            using var target = new WriteableBitmap(source.PixelSize, new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Premul);
            using var locked = target.Lock();
            source.CopyPixels(locked);
            var result = new byte[4];
            Marshal.Copy(IntPtr.Add(locked.Address, locked.RowBytes * (source.PixelSize.Height / 2) +
                4 * (source.PixelSize.Width / 2)), result, 0, 4);
            return result;
        }

        static void WritePng(string path, int width, int height, SKColor color)
        {
            using var pixels = new SKBitmap(width, height);
            pixels.Erase(color);
            using var png = pixels.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidOperationException("Cannot encode bounded fixture PNG.");
            File.WriteAllBytes(path, png.ToArray());
        }
    }
}
