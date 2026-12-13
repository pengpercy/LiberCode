using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Controls;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeMarkdownTablePng()
    {
        var markdown = new MarkdownBody { SourceText = "| Name | Value |\n| --- | --- |\n| Alice | |" };
        var backdrop = new SKColor(12, 34, 56);
        var window = new Window
        {
            Width = 640, Height = 380,
            Content = new Border { Background = new SolidColorBrush(Color.FromRgb(12, 34, 56)), Child = markdown }
        };
        window.Show();
        try
        {
            Pump(180);
            var cells = markdown.GetVisualDescendants().OfType<FindTextBlock>().ToArray();
            var name = cells[0];
            var label = (Border)name.GetVisualParent()!;
            var empty = (Border)cells[3].GetVisualParent()!;
            var table = (Grid)label.GetVisualParent()!;
            // Exercise the actual current appearance, not a re-parsed text reconstruction.
            table.UseLayoutRounding = false;
            table.Width = 300;
            table.Height = 100.6;
            name.Foreground = Brushes.White;
            label.BorderBrush = Brushes.Red;
            label.BorderThickness = new Thickness(0, 0, 0, 2);
            Pump(100);

            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
            clipboard.SetTextAsync("untouched").GetAwaiter().GetResult();
            var menu = OpenMenu();
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "untouched" &&
                menu.Items.OfType<MenuItem>().Any(item => item.Name == "MarkdownCopyTableHtml"),
                "opening the rendered table menu retains HTML and does not copy");
            var copy = menu.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == "MarkdownCopyTablePng");
            Require(copy is { IsEnabled: true }, "the native Markdown table menu offers Copy table as PNG");
            copy!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            Pump(120);
            var scale = window.RenderScaling;
            var size = table.Bounds.Size;
            var text = new Rect(name.TranslatePoint(default, table)!.Value, name.Bounds.Size);
            var rule = label.Bounds;
            var blank = empty.Bounds;

            // A later layout must neither mutate a deferred read nor permit an unbounded image allocation.
            table.Width = 12000;
            Pump(120);
            var largeMenu = OpenMenu();
            Require(table.Bounds.Width >= 12000 && largeMenu.Items.OfType<MenuItem>()
                .Single(item => item.Name == "MarkdownCopyTablePng").IsEnabled == false &&
                largeMenu.Items.OfType<MenuItem>().Single(item => item.Name == "MarkdownCopyTableCsv").IsEnabled,
                "oversized tables disable the PNG action on the same cell but preserve text formats");
            largeMenu.Close();
            Pump(80);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var read = clipboard.TryGetBitmapAsync();
                for (var i = 0; i < 80 && !read.IsCompleted; i++) Pump(20);
                Require(read.IsCompleted, "native clipboard resolves its image format");
                using var image = read.GetAwaiter().GetResult();
                Require(image is not null, "the native table action writes a clipboard image");
                using var png = new MemoryStream();
                image!.Save(png, PngBitmapEncoderOptions.Default);
                using var pixels = SKBitmap.Decode(png.ToArray());
                Require(pixels.Width == Math.Floor((size.Width + 32) * scale) &&
                    pixels.Height == Math.Floor((size.Height + 32) * scale) &&
                    pixels.GetPixel(pixels.Width - 1, pixels.Height - 1).Alpha == 255,
                    "the table has 16 DIP margins, flooring fractional scaled size with an opaque last pixel");
                Require(At(-8, 0) == backdrop && At(rule.Center.X, rule.Bottom - 1) == SKColors.Red &&
                    HasInk(text) && !HasInk(blank.Deflate(new Thickness(2))),
                    "the real table image retains its backdrop, customized rule, label ink and empty cell");

                SKColor At(double x, double y) => pixels.GetPixel((int)((x + 16) * scale), (int)((y + 16) * scale));
                bool HasInk(Rect area)
                {
                    for (var y = area.Y; y < area.Bottom; y += 1 / scale)
                    for (var x = area.X; x < area.Right; x += 1 / scale)
                        if (At(x, y) != backdrop) return true;
                    return false;
                }
            }
            Console.WriteLine("Native Markdown table PNG: layout pixels, background, delayed clipboard reads and size cap.");
            ContextMenu OpenMenu()
            {
                var position = Center(name, window);
                window.MouseMove(position);
                window.MouseDown(position, MouseButton.Right);
                window.MouseUp(position, MouseButton.Right);
                Pump(150);
                return window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>().Single(menu => menu.IsOpen);
            }
        }
        finally { window.Close(); }
    }
}
