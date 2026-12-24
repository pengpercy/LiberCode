using System.Reflection;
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
    // Product-quality native UI gap: frozen PreviewImageContent.tsx:33-107
    // (fit, zoom plus/minus and actual-size affordance). No frozen ledger gain.
    internal static void NativeInspectorRasterInlineZoom()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "raster-inline-zoom", firstName = "alpha.png", secondName = "beta.png", textName = "notes.txt";
        const string zoomInName = "InspectorRasterZoomIn", zoomOutName = "InspectorRasterZoomOut",
            fitName = "InspectorRasterFit", actualName = "InspectorRasterActualPreview",
            canvasName = "InspectorRasterZoomCanvas";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var firstPath = Path.Combine(checkout.FullName, firstName);
        var secondPath = Path.Combine(checkout.FullName, secondName);
        var textPath = Path.Combine(checkout.FullName, textName);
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
            Console.WriteLine("native inspector raster zoom preflight: exact current local 800x450 decoded PNG mounted at original fractional-width fit with natural dimensions, no writes or turns");
            if (new[] { zoomInName, zoomOutName, fitName, actualName }.All(n => VisibleAction(n) is null))
                throw new InvalidOperationException("native inspector raster zoom red: selected decoded raster preview lacks inline zoom and fit controls");
            Require(VisibleAction(zoomInName) is not null && VisibleAction(zoomOutName) is not null &&
                VisibleAction(fitName) is not null && VisibleAction(actualName) is not null,
                "all four actual native inline raster viewing controls are mounted");
            Require(AutomationProperties.GetName(VisibleAction(actualName)!)?.Contains("decoded preview", StringComparison.OrdinalIgnoreCase) == true,
                "100 percent is labelled decoded preview size, not an unsupported full-resolution promise");

            Press(VisibleAction(zoomInName)!);
            WaitFor(() => Canvas(first) is { Zoom: > 0 } canvas && canvas.Zoom > fitScale + 0.05,
                "actual physical zoom-in increases rendered scale of the same current decoded bitmap");
            var zoomed = Canvas(first)!;
            var increased = zoomed.Zoom;
            Require(Math.Abs(increased / fitScale - 1.25) < 0.08,
                "first zoom-in uses a bounded factor from the actual original fit scale");
            Press(VisibleAction(zoomOutName)!);
            WaitFor(() => Canvas(first) is { } canvas && canvas.Zoom < increased - .05,
                "actual physical zoom-out decreases the same visible bitmap scale");
            Require(Math.Abs(Canvas(first)!.Zoom - fitScale) < 0.05,
                "zoom-out returns to the initial measured pixel scale");
            Press(VisibleAction(actualName)!);
            WaitFor(() => Canvas(first) is { } canvas && Math.Abs(canvas.Zoom - 1) < .001,
                "actual 100 percent shows the exact decoded bitmap pixel scale");
            Press(VisibleAction(fitName)!);
            WaitFor(() => VisibleFit(first) is { Bounds.Width: > 0 } image && Math.Abs(image.Bounds.Width - originalWidth) < 1 &&
                ViewRetired() && zoomed.Source is null, "actual fit restores original measured image layout and releases the zoom source");
            Require(ReferenceEquals(vm.InspectorImage, first), "fit reset never decodes another image");
            Press(VisibleAction(zoomInName)!);
            WaitFor(() => Canvas(first) is not null, "zoom is active before changing the source");
            var retiringFirst = Canvas(first)!;
            Back();
            WaitFor(() => ViewRetired() && retiringFirst.Source is null, "leaving current file clears the zoom canvas bitmap synchronously with retired view");
            var second = OpenRaster(secondName, secondPath, 640, 360);
            Require(!ReferenceEquals(first, second) && ViewRetired(), "fresh peer uses its own initial fit, not the old zoom/source");
            Press(VisibleAction(actualName)!);
            WaitFor(() => Canvas(second) is { } canvas && Math.Abs(canvas.Zoom - 1) < .001,
                "actual peer preview action owns only the new decoded bitmap");
            var retiringSecond = Canvas(second)!;
            Back();
            WaitFor(() => ViewRetired() && retiringSecond.Source is null, "leaving second file again releases the zoom source");
            Open(textName, textPath);
            WaitFor(() => vm.InspectorFileLines.Any(line => line.Text == "ordinary peer text") && vm.InspectorImage is null,
                "actual text peer mounts without old bitmap");
            Require(ViewRetired() && new[] { zoomInName, zoomOutName, fitName, actualName }.All(n => VisibleAction(n) is null),
                "non-raster peer has no visible raster action or retained bitmap");
            AssertUnchanged();
            Console.WriteLine("native inspector raster zoom accepted: exact decoded bitmap physical zoom in/out, 100 percent decoded preview, original fit restored, peer/source retirement and zero writes/turns");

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
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            setLanguage.Invoke(null, [priorLanguage]);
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
