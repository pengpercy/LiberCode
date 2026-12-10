using Avalonia.Media;
using Avalonia.Styling;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3BuiltInPaletteContrast()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var window = new MainWindow { DataContext = workspace, Width = 980, Height = 650 };
        window.Show();
        try
        {
            foreach (var dark in new[] { false, true })
            {
                var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                window.RequestedThemeVariant = variant;
                Pump(110);
                Require(BrushColor("CanvasBackgroundBrush", variant) == Color.Parse(dark ? "#1D1D20" : "#FDFDFE") &&
                    BrushColor("ChatProseBrush", variant) == Color.Parse(dark ? "#E0E0E5" : "#3F3F46"),
                    "the same scoped built-in palette exposes the distinct dark and light resource variants");

                Check("PrimaryTextBrush", "CanvasBackgroundBrush", 7);
                Check("SecondaryTextBrush", "CanvasBackgroundBrush", 4.5);
                Check("ChatProseBrush", "SubtleSurfaceBrush", 4.5);
                Check("ComposerTextBrush", "SurfaceCardBrush", 4.5);
                Require(Contrast(BrushColor("SecondaryTextBrush", variant), BrushColor("CanvasBackgroundBrush", variant)) <
                    Contrast(BrushColor("PrimaryTextBrush", variant), BrushColor("CanvasBackgroundBrush", variant)),
                    "built-in secondary text remains muted relative to primary text");

                void Check(string foreground, string background, double minimum) =>
                    Require(Contrast(BrushColor(foreground, variant), BrushColor(background, variant)) >= minimum,
                        $"the built-in {variant} pair {foreground}/{background} meets {minimum}:1 contrast");
            }
        }
        finally { window.Close(); }

        Color BrushColor(string name, ThemeVariant variant)
        {
            if (!window.TryGetResource(name, variant, out var value) || value is not ISolidColorBrush solid || solid.Color.A != 255)
                throw new InvalidOperationException($"Missing opaque themed brush: {name}");
            return solid.Color;
        }

        static double Contrast(Color first, Color second)
        {
            var a = Luminance(first);
            var b = Luminance(second);
            return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
        }

        static double Luminance(Color color) =>
            .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);

        static double Linear(byte value)
        {
            var channel = value / 255.0;
            return channel <= .04045 ? channel / 12.92 : Math.Pow((channel + .055) / 1.055, 2.4);
        }
    }
}
