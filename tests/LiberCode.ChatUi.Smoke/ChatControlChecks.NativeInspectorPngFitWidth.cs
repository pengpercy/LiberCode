using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorPngFitWidth()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "png-fit-width", name = "wide.png";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var path = Path.Combine(checkout.FullName, name);
        using (var pixels = new SKBitmap(1600, 900))
        {
            pixels.Erase(SKColors.BlueViolet);
            using var png = pixels.Encode(SKEncodedImageFormat.Png, 100)
                ?? throw new InvalidOperationException("Cannot encode bounded fixture PNG.");
            File.WriteAllBytes(path, png.ToArray());
        }
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "PNG pane fit", Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var panel = new RightPanelTabs { Width = 501.5, UseLayoutRounding = false, DataContext = vm };
        var window = new Window { Width = 700, Height = 700, UseLayoutRounding = false, Content = panel, DataContext = vm };
        window.Show();
        window.Activate();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            Button? Row() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                button.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == name);
            WaitFor(() => Row() is not null, "the real project Files row is mounted");
            Click(window, Row()!);
            var viewport = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
            Image? CurrentImage() => vm.InspectorImage is { } bitmap
                ? viewport.GetVisualDescendants().OfType<Image>().SingleOrDefault(image =>
                    image.IsEffectivelyVisible && ReferenceEquals(image.Source, bitmap)) : null;
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == path && vm.IsFileViewerVisible && vm.InspectorImage is not null,
                "the local source PNG decodes for the Files preview");
            WaitFor(() => CurrentImage() is { Bounds.Width: > 0 } && viewport.Viewport.Width > 0,
                "the native bitmap control is mounted inside the Files viewport");
            var integration = FormattableString.Invariant(
                $"bitmap={vm.InspectorImage?.PixelSize} panel={panel.Bounds} viewportBounds={viewport.Bounds} viewport={viewport.Viewport} extent={viewport.Extent} image={CurrentImage()?.Bounds} scale={window.RenderScaling} rounding={window.UseLayoutRounding}/{viewport.UseLayoutRounding}");
            Require(vm.InspectorImage is { PixelSize: { Width: 1024, Height: 576 } } &&
                viewport.Viewport.Width is > 499.5 and <= 500.5,
                "the exact PNG is laid out in a real fractional-width Files pane. " + integration);
            var saved = vm.InspectorImage;
            Console.WriteLine("W1083 native preflight: actual local 1600x900 PNG mounted in the fractional Files pane.");
            var exactWidth = CurrentImage()!.Bounds.Width + 32;
            Console.WriteLine(FormattableString.Invariant(
                $"W1083 native PNG width including gutters: {exactWidth:F3} DIP in {viewport.Viewport.Width:F3} DIP."));
            Require(exactWidth is > 499.5 and <= 500.5,
                "W1083 red: the wide PNG must fill the Files pane minus the native 32 DIP gutters.");
            Verify("the exact-width PNG preserves aspect and does not overflow horizontally");
            panel.Width = 341;
            WaitFor(() => viewport.Viewport.Width is >= 339 and <= 340.5, "the native pane actually resized");
            Verify("the same image must adapt to the narrower Files viewport");
            Require(ReferenceEquals(vm.InspectorImage, saved) && vm.ActiveInspectorFile?.FullPath == path &&
                vm.OpenFiles.Count == 1 && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "resizing keeps the same image and file, with no new tab or turn");
            Console.WriteLine("W1083 native PNG fits the fractional and resized Files panes without horizontal overflow.");

            void Verify(string diagnostic)
            {
                var bounds = CurrentImage()!.Bounds;
                var width = viewport.Viewport.Width;
                Require(bounds.Width + 32 > width - 0.75 && bounds.Width + 32 <= width + 0.01 &&
                    Math.Abs(bounds.Height - bounds.Width * 900 / 1600) < 1 &&
                    viewport.Extent.Width <= width + 0.01 && Math.Abs(viewport.Offset.X) < 0.01,
                    diagnostic);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
