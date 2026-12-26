using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using LiberCode.Controls;
using LiberCode.ViewModels;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen FaviconCapture.test.ts:180 base64/percent data PNG, local badge
    // subset. The frozen browser's 24-byte mock header is not a real PNG;
    // use the existing complete synthetic project badge PNG for actual paint.
    internal static void NativeProjectInlinePercentPng()
    {
        const string base64Prefix = "data:image/png;base64,";
        const string percentPrefix = "data:image/png,";
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMwCLn2HwAEbAJamnjzzQAAAABJRU5ErkJggg==";
        var bytes = Convert.FromBase64String(png);
        var expected = new SKColor(48, 84, 214, 255);
        var fixture = Directory.CreateTempSubdirectory("lc-percent-project-badge-");
        var root = fixture.CreateSubdirectory("workspace");
        var source = Path.Combine(root.FullName, "index.html");
        var badge = new ProjectBadge { Width = 32, Height = 32 };
        using var binding = badge.Bind(ProjectBadge.AppearanceProperty, new Binding(nameof(ProjectOption.Icon)));
        var window = new Window { Width = 150, Height = 100, Content = badge };
        window.Show(); window.Activate();
        try
        {
            string percent = percentPrefix + Percent(bytes);
            var base64Source = Link(base64Prefix + png);
            SetSource(source, base64Source);
            Require(ExactImage() && PaintedPixel() == expected && UnchangedSource(source, base64Source),
                "existing literal base64 path paints the known actual native project badge pixel");

            var percentSource = Link(percent);
            SetSource(source, percentSource);
            Require(badge.IsEffectivelyVisible && badge.Bounds.Width == 32 && badge.Bounds.Height == 32 &&
                (badge.Appearance is { Kind: ProjectIconKind.Monogram, Image: null } || ExactImage()) &&
                UnchangedSource(source, percentSource), "actual mounted exact percent-only declaration and original fixture file");
            Console.WriteLine("native project percent PNG preflight: actual base64 badge pixel, exact percent declaration and mounted project badge, no saved image or fetch");
            if (badge.Appearance is { Kind: ProjectIconKind.Monogram, Image: null })
                Console.WriteLine("native project percent PNG old outcome: exact percent declaration falls back to monogram");
            Require(ExactImage() && PaintedPixel() == expected,
                "native project percent PNG red: literal complete percent PNG must paint the same actual badge pixel as base64");
            Require(UnchangedSource(source, percentSource), "the exact percent data stays only in the original HTML fixture");

            var uppercase = Link(percent.ToUpperInvariant().Replace("DATA:IMAGE/PNG,", percentPrefix, StringComparison.Ordinal));
            SetSource(source, uppercase);
            Require(ExactImage() && PaintedPixel() == expected && UnchangedSource(source, uppercase),
                "upper and lower hex percent bytes paint exactly the same admitted PNG");

            var corrupt = bytes.ToArray(); corrupt[^1] ^= 1;
            var headerOnly = new byte[24];
            bytes.AsSpan(0, 24).CopyTo(headerOnly);
            using var over = new SKBitmap(513, 1);
            over.Erase(expected);
            using var encoded = over.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidOperationException("missing inert PNG fixture");
            foreach (var bad in new[]
            {
                percentPrefix, percentPrefix + "%", percentPrefix + "%GG",
                percentPrefix + "%89PNG", percentPrefix + "%89+" + Percent(bytes),
                percent + "?query", percent + "#fragment", percent.Insert(percentPrefix.Length + 3, " "),
                " " + percent, percent + " ",
                "data:image/svg+xml," + Percent(bytes), "https://example.invalid/favicon.png",
                percentPrefix + Percent(corrupt), percentPrefix + Percent(headerOnly),
                percentPrefix + Percent(encoded.ToArray()), percentPrefix + string.Concat(Enumerable.Repeat("%00", 2731))
            })
            {
                var text = Link(bad);
                SetSource(source, text);
                Require(badge.Appearance is { Kind: ProjectIconKind.Monogram, Image: null } && UnchangedSource(source, text),
                    "malformed, oversized, non-PNG, remote or mixed percent candidate cannot displace the native monogram");
            }

            foreach (var ambiguous in new[]
            {
                $"<link rel=\"icon\" href=\"{percent}\" href=\"{percent}\">",
                $"<link rel=\"icon\" rel=\"stylesheet\" href=\"{percent}\">"
            })
            {
                SetSource(source, ambiguous);
                Require(badge.Appearance is { Kind: ProjectIconKind.Monogram, Image: null } && UnchangedSource(source, ambiguous),
                    "ambiguous duplicate literal attributes cannot acquire a percent icon");
            }

            var combined = Link("https://example.invalid/favicon.png") + "\n" + percentSource;
            SetSource(source, combined);
            Require(ExactImage() && PaintedPixel() == expected && UnchangedSource(source, combined),
                "rejected remote candidate does not shadow the valid local literal percent icon");

            RetireBadge();
            File.Delete(source);
            var tsx = Path.Combine(root.CreateSubdirectory("app").FullName, "root.tsx");
            SetSource(tsx, percentSource);
            Require(badge.Appearance is { Kind: ProjectIconKind.Monogram, Image: null } &&
                File.ReadAllText(tsx) == percentSource, "non-HTML declaration stays outside literal inline PNG admission");
            RetireBadge();
            File.Delete(tsx);
            File.WriteAllBytes(Path.Combine(root.FullName, "favicon.png"), bytes);
            SetSource(source, percentSource);
            Require(badge.Appearance is { Kind: ProjectIconKind.File, Value: "favicon.png", Image: not null } &&
                PaintedPixel() == expected && File.ReadAllText(source) == percentSource &&
                Directory.EnumerateFiles(root.FullName).OrderBy(path => path, StringComparer.Ordinal)
                    .SequenceEqual(new[] { Path.Combine(root.FullName, "favicon.png"), source }.OrderBy(path => path, StringComparer.Ordinal)),
                "existing conventional local favicon remains preferred and no extra file is written");
            RetireBadge();

            // Existing broad real native base64 discovery/refusal fixture is
            // unchanged, and runs again under this offline process.
            NativeProjectUsesBoundedInlinePngDeclaration();
            Console.WriteLine("native project percent PNG accepted: actual badge pixels match base64, strict percent PNG refusals, local HTML-only and conventional file priority, no fetch or saved image");
        }
        finally
        {
            RetireBadge();
            window.Close();
            fixture.Delete(recursive: true);
        }

        static string Percent(byte[] value) => string.Concat(value.Select(item => "%" + item.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
        static string Link(string href) => $"<link rel=\"icon\" href=\"{href}\">";
        bool ExactImage() => badge.Appearance is { Kind: ProjectIconKind.Image, Value: "inline-png", Image: { } image } &&
            image.PixelSize.Width == 1 && image.PixelSize.Height == 1;
        bool UnchangedSource(string path, string text) => File.ReadAllText(path) == text &&
            Directory.EnumerateFiles(root.FullName).SequenceEqual([path]);
        void SetSource(string path, string text)
        {
            RetireBadge();
            File.WriteAllText(path, text);
            var project = new ProjectOption("percent-badge", "Fixture", "local", root.FullName);
            badge.DataContext = project;
            Pump(100);
            Require(ReferenceEquals(badge.DataContext, project) && ReferenceEquals(badge.Appearance, project.Icon) &&
                badge.IsEffectivelyVisible && badge.Bounds.Width > 0 && badge.Bounds.Height > 0,
                "actual native project badge owns the exact selected fixture project");
        }
        void RetireBadge()
        {
            var previous = badge.Appearance?.Image;
            badge.DataContext = null;
            Pump(20);
            previous?.Dispose();
        }
        SKColor PaintedPixel()
        {
            var center = badge.TranslatePoint(new Point(badge.Bounds.Width / 2, badge.Bounds.Height / 2), window);
            Require(center is { }, "exact mounted badge center translates to real window");
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no actual native badge frame");
            using var data = new MemoryStream();
            frame.Save(data, PngBitmapEncoderOptions.Default);
            using var pixels = SKBitmap.Decode(data.ToArray()) ?? throw new InvalidOperationException("no actual native badge pixels");
            var x = (int)Math.Floor(center!.Value.X * pixels.Width / window.ClientSize.Width);
            var y = (int)Math.Floor(center.Value.Y * pixels.Height / window.ClientSize.Height);
            Require(x >= 0 && y >= 0 && x < pixels.Width && y < pixels.Height, "native badge center has actual frame pixels");
            return pixels.GetPixel(x, y);
        }
    }
}
