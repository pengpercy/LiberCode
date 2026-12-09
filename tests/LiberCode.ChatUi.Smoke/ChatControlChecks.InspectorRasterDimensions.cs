using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void InspectorRasterDimensions()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-raster-dimensions-");
        var root = fixture.CreateSubdirectory("checkout").FullName;
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            const string project = "raster-fixture";
            store.WriteSetting($"project.location:{project}", root);
            var thread = store.CreateThread(project, "Fixture", "Local raster files", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            workspace = vm;
            window = new Window { Width = 740, Height = 550, Content = new RightPanelTabs { DataContext = vm } };
            window.Show();

            // Complete, synthetic 2 × 3 six-color images. JPEG and PNG use
            // EXIF 6 (clockwise rotation). WebP variants: VP8, VP8L, and VP8X.
            (string Name, string Bytes, int Width, int Height)[] examples =
            [
                ("corner.png", "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAIAAAA2iEnWAAAAGmVYSWZNTQAqAAAACAABARIAAwAAAAEABgAAAAAAANZnS2kAAAAZSURBVHicY/jPwMDA8J+R4T/DfwYI+z8DAEXdBvvmGEWVAAAAAElFTkSuQmCC", 3, 2),
                ("rotation.jpg", "/9j/4AAQSkZJRgABAQAAAQABAAD/4QAiRXhpZgAATU0AKgAAAAgAAQESAAMAAAABAAYAAAAAAAD/2wBDAAYEBQYFBAYGBQYHBwYIChAKCgkJChQODwwQFxQYGBcUFhYaHSUfGhsjHBYWICwgIyYnKSopGR8tMC0oMCUoKSj/2wBDAQcHBwoIChMKChMoGhYaKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCj/wAARCAADAAIDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAf/xAAcEAABBQEBAQAAAAAAAAAAAAABAgMEBQYAIjH/xAAVAQEBAAAAAAAAAAAAAAAAAAAFB//EAB4RAQACAgEFAAAAAAAAAAAAAAECAwAEEQUGEnGR/9oADAMBAAIRAxEAPwCk4LOUFlhc5On52hfmSq2M+86usYKnFqaSVKPj6SSec50P2u4+r13ThDbsAUAnLgOfeJRprQfE+Z//2Q==", 3, 2),
                ("logical.gif", "R0lGODdhAgADAIIAAP//////AAD/AP8AAAAA/wAAAAAAAAAAACwAAAAAAgADAAAICQAHEBAAoECAgAA7", 2, 3),
                ("lossy.webp", "UklGRlgAAABXRUJQVlA4IEwAAADQAQCdASoCAAMAAUAmJagCdAEO9sW/AAD+uF532//Vf2/yf5zg7n+EzujK5ECr/8wtcZ/g5MVH/sc8L/g5MVH//GkfSZfyarzF7AAA", 2, 3),
                ("lossless.webp", "UklGRjIAAABXRUJQVlA4TCUAAAAvAYAAAC8gEEjaH3qN+RcQFPk/2vwHskXCBoFAGpIIZJYj+h8OAA==", 2, 3),
                ("extended.webp", "UklGRngAAABXRUJQVlA4WAoAAAAEAAAAAQAAAgAAVlA4IEwAAADQAQCdASoCAAMAAUAmJagCdAEO9sW/AAD+uF532//Vf2/yf5zg7n+EzujK5ECr/8wtcZ/g5MVH/sc8L/g5MVH//GkfSZfyarzF7AAAWE1QIAYAAAA8eG1wLz4=", 2, 3),
            ];
            foreach (var (name, bytes, width, height) in examples)
            {
                var path = Path.Combine(root, name);
                File.WriteAllBytes(path, Convert.FromBase64String(bytes));
                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference(name, path, null, "", ""));
                for (var step = 0; step < 100 && vm.InspectorImage is null; step++) Pump(25);
                var preview = vm.InspectorImage;
                Require(preview?.PixelSize.Width == width && preview.PixelSize.Height == height,
                    $"{name}: native Files inspector should display {width} × {height}; got {preview?.PixelSize} ({vm.InspectorFileText})");
                if (name == "corner.png")
                {
                    // The source top-left red pixel must land top-right, not
                    // merely be rescaled to swapped axes.
                    using var pixels = ((WriteableBitmap)preview!).Lock();
                    Require(unchecked((uint)Marshal.ReadInt32(pixels.Address, 8)) == 0xffff0000,
                        "real PNG pixels rotate clockwise into the addressed native surface");
                }
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, []);
            fixture.Delete(recursive: true);
        }
        Console.WriteLine("Native Files inspector: synthetic PNG/JPEG EXIF pixels, GIF and all three WebP layouts.");
    }
}
