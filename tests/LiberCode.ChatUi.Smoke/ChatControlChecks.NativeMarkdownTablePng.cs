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
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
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
        NativeWrappedTablePng();
    }

    private static void NativeWrappedTablePng()
    {
        const string words = "alpha beta gamma delta epsilon zeta eta theta iota kappa";
        var reply = $"| Words | Result |\n| --- | --- |\n| {words} | done |";
        var backdrop = new SKColor(12, 34, 56);
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("wrapped-table-png", "Fixture", "Wrapped table", Selection);
        engine.AppendTurn(thread.ThreadId, "Prompt", reply, Selection);
        var owner = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var markdown = new MarkdownBody
        {
            Width = 232, FontSize = 14, OpenChatLinksExternally = true,
            Turn = owner.ActiveTurns.Single(), SourceText = reply
        };
        var window = new Window
        {
            Width = 640, Height = 420,
            Content = new Border { Background = new SolidColorBrush(Color.FromRgb(12, 34, 56)), Child = markdown }
        };
        window.Show();
        try
        {
            Pump(180);
            var cells = markdown.GetVisualDescendants().OfType<FindTextBlock>().ToArray();
            var wrapped = cells[2];
            var done = cells[3];
            var first = (Border)wrapped.GetVisualParent()!;
            var last = (Border)done.GetVisualParent()!;
            var table = (Grid)first.GetVisualParent()!;
            // Frozen browser fixture has 24 px of leading padding around "done".
            // The wrapping column gets its width only from the real bounded chat lane.
            last.Padding = new Thickness(24, 6, 8, 6);
            wrapped.Foreground = Brushes.White;
            done.Foreground = Brushes.White;
            Pump(120);
            var lineRects = wrapped.TextLayout.HitTestTextRange(0, words.Length).ToArray();
            Require(wrapped.TextLayout.TextLines.Count > 2 && lineRects.Length > 2 && wrapped.Bounds.Width <= 100.5,
                "the laid-out native table wraps every word in the bounded first column");

            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
            const string unchanged = "native wrapped table clipboard sentinel";
            clipboard.SetTextAsync(unchanged).GetAwaiter().GetResult();
            var point = wrapped.TranslatePoint(lineRects[0].Center, window)!.Value;
            Require(window.InputHitTest(point) is Visual cellHit &&
                (ReferenceEquals(cellHit, wrapped) || wrapped.IsVisualAncestorOf(cellHit)),
                "physical wrapped-cell pointer owns the exact rendered first column");
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            Pump(150);
            var menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>().Single(value => value.IsOpen);
            Require(ReferenceEquals(menu, wrapped.ContextMenu) &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == unchanged,
                "real wrapped cell owns the opened menu and opening it leaves the fresh clipboard untouched");
            var pngAction = menu.Items.OfType<MenuItem>().Single(item => item.Name == "MarkdownCopyTablePng");
            Require(pngAction.IsEnabled && pngAction.IsEffectivelyEnabled && pngAction.IsEffectivelyVisible &&
                pngAction.IsAttachedToVisualTree() && pngAction.Bounds.Width > 0 && pngAction.Bounds.Height > 0,
                "wrapped cells still use the production PNG clipboard action");
            var popup = TopLevel.GetTopLevel(pngAction) ?? throw new InvalidOperationException("Missing actual PNG menu host.");
            var menuPoint = pngAction.TranslatePoint(new Point(pngAction.Bounds.Width / 2, pngAction.Bounds.Height / 2), popup)
                ?? throw new InvalidOperationException("PNG menu item has no native hit point.");
            popup.MouseMove(menuPoint);
            Require(menu.IsOpen && pngAction.IsAttachedToVisualTree() &&
                popup.InputHitTest(menuPoint) is Visual menuHit &&
                (ReferenceEquals(menuHit, pngAction) || pngAction.IsVisualAncestorOf(menuHit)),
                "physical PNG menu pointer owns the exact mounted action");
            Console.WriteLine("Native wrapped table PNG preflight: actual wrapped cell and physical PNG menu hit; fresh clipboard unchanged.");
            popup.MouseDown(menuPoint, MouseButton.Left);
            popup.MouseUp(menuPoint, MouseButton.Left);
            WaitFor(() => !menu.IsOpen, "the real PNG menu action dismisses its own popup");
            Pump(120);
            var read = clipboard.TryGetBitmapAsync();
            for (var i = 0; i < 80 && !read.IsCompleted; i++) Pump(20);
            Require(read.IsCompleted, "native clipboard resolves the wrapped table");
            using var image = read.GetAwaiter().GetResult();
            Require(image is not null, "the clipboard holds a rendered table bitmap");
            using var encoded = new MemoryStream();
            image!.Save(encoded, PngBitmapEncoderOptions.Default);
            using var pixels = SKBitmap.Decode(encoded.ToArray());
            var scale = window.RenderScaling;
            Require(pixels.Width == Math.Floor((table.Bounds.Width + 32) * scale)
                && pixels.Height == Math.Floor((table.Bounds.Height + 32) * scale),
                "the copied image matches the laid-out wrapped grid dimensions");
            var origin = wrapped.TranslatePoint(default, table)!.Value;
            Require(lineRects.All(line => HasInk(new Rect(origin + new Vector(line.X, line.Y), line.Size))),
                "the PNG paints ink in every actual wrapped text line");
            Require(!HasInk(new Rect(last.Bounds.X, last.Bounds.Y + 1, 20, last.Bounds.Height - 3)),
                "no PNG ink spills into the neighbor's leading 20 DIP gap");
            var end = done.TranslatePoint(default, table)!.Value;
            Require(HasInk(new Rect(end, done.Bounds.Size)), "the neighboring word isn't clipped or omitted");

            markdown.Width = 560;
            Pump(120);
            Require(wrapped.TextLayout.TextLines.Count < lineRects.Length,
                "resizing the actual chat lane reflows the same table");
            Console.WriteLine("Native wrapped table PNG: actual lines and neighboring blank gap preserved.");

            bool HasInk(Rect rect)
            {
                for (var y = rect.Top; y < rect.Bottom; y += 1 / scale)
                for (var x = rect.Left; x < rect.Right; x += 1 / scale)
                {
                    var color = pixels.GetPixel((int)((x + 16) * scale), (int)((y + 16) * scale));
                    if (Math.Abs(color.Red - backdrop.Red) > 24 || Math.Abs(color.Green - backdrop.Green) > 24
                        || Math.Abs(color.Blue - backdrop.Blue) > 24) return true;
                }
                return false;
            }
        }
        finally { window.Close(); }
    }
}
