using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    private const int TablePngMargin = 16;

    private static bool TablePngSize(Grid table, out PixelSize pixels, out double scale)
    {
        pixels = default;
        scale = TopLevel.GetTopLevel(table)?.RenderScaling ?? 0;
        var size = table.Bounds.Size;
        if (!table.IsEffectivelyVisible || !(size.Width > 0 && size.Height > 0 && scale > 0)) return false;
        // Apply limits to physical pixels before narrowing or allocating either surface.
        var width = Math.Floor((size.Width + 2 * TablePngMargin) * scale);
        var height = Math.Floor((size.Height + 2 * TablePngMargin) * scale);
        if (!(width is >= 1 and <= 8192 && height is >= 1 and <= 8192 && width * height <= 4_194_304))
            return false;
        pixels = new PixelSize((int)width, (int)height);
        return true;
    }

    private static RenderTargetBitmap CaptureTablePng(Grid table, PixelSize pixels, double scale)
    {
        // Render only the laid-out grid, not a viewport screenshot: include scrolled-off
        // columns, never the menu, neighboring messages or any link destination.
        var dpi = new Vector(96 * scale, 96 * scale);
        var size = table.Bounds.Size;
        using var cells = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(size.Width * scale),
            (int)Math.Ceiling(size.Height * scale)), dpi);
        cells.Render(table);
        var image = new RenderTargetBitmap(pixels, dpi);
        try
        {
            using var context = image.CreateDrawingContext();
            var bounds = new Rect(image.Size);
            context.FillRectangle(table.ActualThemeVariant == ThemeVariant.Dark ? Brushes.Black : Brushes.White, bounds);
            foreach (var ancestor in table.GetVisualAncestors().Reverse())
            {
                var background = ancestor switch
                {
                    Border border => border.Background,
                    Panel panel => panel.Background,
                    TemplatedControl control => control.Background,
                    _ => null
                };
                if (background is ISolidColorBrush solid)
                    context.FillRectangle(solid, bounds);
            }
            context.DrawImage(cells, new Rect(new Point(TablePngMargin, TablePngMargin), cells.Size));
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }
}
