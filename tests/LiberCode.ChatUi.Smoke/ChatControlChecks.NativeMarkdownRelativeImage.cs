using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeMarkdownRelativeImage()
    {
        // FilePreviewPanel.browser.test.tsx:827. A real sibling competes with a same-name checkout image.
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var folder = checkout.CreateSubdirectory(OperatingSystem.IsWindows() ? "2026-11-23T14-05" : "2026-11-23T14:05");
        var path = Path.Combine(folder.FullName, "README.md");
        var other = Path.Combine(checkout.FullName, "diagram.png");
        WritePng(other, SKColors.Red);
        WritePng(Path.Combine(folder.FullName, "diagram.png"), SKColors.Blue);
        WritePng(Path.Combine(folder.FullName, "end.png"), SKColors.Green);
        var outside = Path.Combine(fixture.Root.FullName, "external.png");
        WritePng(outside, SKColors.Orange);
        if (!OperatingSystem.IsWindows()) File.CreateSymbolicLink(Path.Combine(folder.FullName, "alias.png"), outside);
        var original = "![diagram](diagram.png)\n![remote](https://example.invalid/image.png)\n" +
            $"![absolute]({other})\n![outside](../../external.png)\n![linked](alias.png)\n![end](./end.png)\n";
        File.WriteAllText(path, original);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("project.location:diagrams", checkout.FullName);
        var thread = store.CreateThread("diagrams", "Fixture", "Local Markdown", Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 810, Height = 585, DataContext = vm, Content = panel };
        window.Show();
        try
        {
            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("README.md", path, null, "", ""));
            WaitFor(() => vm.CanStartInspectorTextEdit && vm.InspectorFileText.Contains("![diagram](diagram.png)", StringComparison.Ordinal),
                "Files opens the nested complete Markdown source");
            Click(window, panel.FindControl<Button>("EditInspectorText")!);
            var editor = panel.FindControl<TextBox>("InspectorTextEditor")!;
            var toggle = panel.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
            var host = panel.FindControl<Border>("InspectorMarkdownHost")!;
            WaitFor(() => toggle.IsEffectivelyVisible && editor.IsEffectivelyVisible && editor.Text == original,
                "the mounted local editor shows the exact image references");
            Click(window, toggle);
            WaitFor(() => !editor.IsEffectivelyVisible && host.IsEffectivelyVisible &&
                host.GetVisualDescendants().OfType<FindTextBlock>().Count() == 6,
                "all six image captions reach the actual rendered Markdown view");
            Image[] Images() => host.GetVisualDescendants().OfType<Image>()
                .Where(image => image.IsEffectivelyVisible && image.Source is Bitmap).ToArray();
            for (var i = 0; i < 250 && Images().Length < 2; i++) Pump(20);
            var images = Images();
            Console.WriteLine($"Files Markdown: captions=6 local rasters={images.Length}, folder={folder.Name}.");
            Require(images.Length == 2 && Pixel(images[0]) == SKColors.Blue && Pixel(images[1]) == SKColors.Green,
                "the actual rendered Markdown loads its sibling diagram rather than the checkout image or unsafe references");
            Require(images.All(image => !image.IsHitTestVisible) && !host.GetVisualDescendants().OfType<Button>().Any(),
                "previewing a sibling does not expose a chat action, link or external viewer");
            Click(window, toggle);
            Require(editor.IsEffectivelyVisible && editor.Text == original && images.All(image => image.Source is null) &&
                File.ReadAllText(path) == original && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "returning to source releases displayed thumbnails without editing or sending");
            Console.WriteLine("Nested Files Markdown: blue sibling, green tail, no remote, absolute, escape or symlink image.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static void WritePng(string destination, SKColor color)
        {
            using var original = new SKBitmap(24, 16);
            original.Erase(color);
            using var png = original.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(destination, png.ToArray());
        }

        static SKColor Pixel(Image image)
        {
            using var bytes = new MemoryStream();
            ((Bitmap)image.Source!).Save(bytes, PngBitmapEncoderOptions.Default);
            using var pixels = SKBitmap.Decode(bytes.ToArray());
            return pixels.GetPixel(0, 0);
        }
    }
}
