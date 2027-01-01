using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using LiberCode.Controls;
using LiberCode.ViewModels;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // FINAL-only :15 cache witness: verify exact original theme paints,
    // retire only the isolated synthetic source, then prove same owner and
    // same two cached bitmaps repaint with no source left to reopen.
    internal static void NativeProjectFaviconRootColor15Cache()
    {
        const string style = "<style>:root{color:#111827}@media(prefers-color-scheme:dark){:root{color:#F8FAFC}}</style>";
        const string frozen = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 440 440" fill="none" stroke="currentColor" stroke-width="9"><style>:root{color:#111827}@media(prefers-color-scheme:dark){:root{color:#F8FAFC}}</style><path d="M 40 220 L 220 40 L 400 220 L 220 400 Z"/></svg>
            """;
        var light = new SKColor(0x11, 0x18, 0x27, 255);
        var dark = new SKColor(0xF8, 0xFA, 0xFC, 255);
        using var temp = new TempInspectorFindDirectory();
        var badge = new ProjectBadge { Width = 128, Height = 128 };
        using var binding = badge.Bind(ProjectBadge.AppearanceProperty, new Binding(nameof(ProjectOption.Icon)));
        var window = new Window
        {
            Width = 190, Height = 190, Content = badge,
            Background = new SolidColorBrush(Avalonia.Media.Color.FromRgb(128, 128, 128)),
            RequestedThemeVariant = ThemeVariant.Light
        };
        window.Show();
        window.Activate();
        try
        {
            // These literal root-stroke controls differ ONLY by the paint.
            // Their overlapping exact pixel footprint is measured, not
            // guessed from a presumed Skia viewBox or raster transform.
            var lightSource = Literal("#111827");
            var first = Select("literal-light", lightSource);
            SetTheme(ThemeVariant.Light);
            Require(first.Icon is { Kind: ProjectIconKind.File, Value: "favicon.svg", Image: not null } &&
                first.Unchanged(), "real existing local literal light favicon source admitted");
            var lightFrame = Paint();

            var darkSource = Literal("#F8FAFC");
            var second = Select("literal-dark", darkSource);
            SetTheme(ThemeVariant.Dark);
            Require(second.Icon is { Kind: ProjectIconKind.File, Value: "favicon.svg", Image: not null } &&
                second.Unchanged(), "real existing local literal dark favicon source admitted");
            var darkFrame = Paint();
            Require(lightFrame.Width == darkFrame.Width && lightFrame.Height == darkFrame.Height &&
                lightFrame.Width >= 120 && lightFrame.Height >= 120,
                "the two actual mounted literal controls have the same measured badge geometry");
            var footprint = Enumerable.Range(0, lightFrame.Pixels.Length)
                .Where(index => Matches(lightFrame.Pixels[index], light) && Matches(darkFrame.Pixels[index], dark))
                .ToArray();
            Require(footprint.Length >= 20 && first.Unchanged() && second.Unchanged(),
                "both existing literal SVGs paint the exact corresponding real stroke footprint on the same native badge");
            Console.WriteLine($"Native project favicon root color 15 literal controls: actual light/dark stroke pixels overlap={footprint.Length}; badge={lightFrame.Width}x{lightFrame.Height}; source bytes/mtime unchanged.");

            var target = Select("frozen-current-color", frozen);
            SetTheme(ThemeVariant.Light);
            Require(ReferenceEquals(badge.DataContext, target.Project) && ReferenceEquals(badge.Appearance, target.Icon) &&
                target.Unchanged() && first.Unchanged() && second.Unchanged(),
                "exact frozen source belongs to the current mounted synthetic local project");
            var targetLight = Paint();
            SetTheme(ThemeVariant.Dark);
            Require(ReferenceEquals(badge.DataContext, target.Project) && ReferenceEquals(badge.Appearance, target.Icon) &&
                ReferenceEquals(target.Project.Icon, target.Icon) && target.Unchanged(),
                "actual native theme changed on the same frozen project/icon owner without source mutation");
            var targetDark = Paint();
            Require(targetLight.Width == lightFrame.Width && targetLight.Height == lightFrame.Height &&
                targetDark.Width == lightFrame.Width && targetDark.Height == lightFrame.Height,
                "frozen source light/dark frames use the actual measured literal geometry");
            var lightCount = CountMatches(targetLight, light, footprint);
            var darkCount = CountMatches(targetDark, dark, footprint);
            var identical = footprint.Count(index => targetLight.Pixels[index] == targetDark.Pixels[index]);
            Console.WriteLine($"Native project favicon root color 15 preflight: exact frozen SVG, native local owner={target.Icon.Kind}; literal footprint={footprint.Length}; light={lightCount}; dark={darkCount}; unchanged-color={identical}; actual Light to Dark same owner; source bytes/mtime unchanged.");
            var threshold = (int)Math.Ceiling(footprint.Length * 0.9);
            Require(target.Icon is { Kind: ProjectIconKind.File, Value: "favicon.svg", Image: not null, DarkImage: not null } &&
                lightCount >= threshold && darkCount >= threshold && identical < footprint.Length * .1 &&
                target.Unchanged() && first.Unchanged() && second.Unchanged(),
                "actual same mounted frozen SVG has two correctly painted colors before any synthetic source removal");
            var lightBitmap = target.Icon.Image!;
            var darkBitmap = target.Icon.DarkImage!;
            Require(!ReferenceEquals(lightBitmap, darkBitmap) && lightBitmap.PixelSize.Width <= 128 &&
                lightBitmap.PixelSize.Height <= 128 && darkBitmap.PixelSize.Width <= 128 && darkBitmap.PixelSize.Height <= 128,
                "the exact bound appearance owns two distinct bounded theme bitmaps");
            var sourcePath = Path.Combine(target.Project.Location, "favicon.svg");
            Require(File.Exists(sourcePath) && target.Unchanged() &&
                ReferenceEquals(badge.DataContext, target.Project) && ReferenceEquals(badge.Appearance, target.Icon),
                "before removing only this disposable generated synthetic path, exact source bytes/mtime and owner remain unchanged");
            File.Delete(sourcePath);
            Require(!File.Exists(sourcePath) && !Directory.EnumerateFileSystemEntries(target.Project.Location).Any(),
                "only the exact synthetic local source file has been removed; no replacement file exists");

            foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark, ThemeVariant.Light, ThemeVariant.Dark })
            {
                SetTheme(variant);
                var frame = Paint();
                var expected = variant == ThemeVariant.Dark ? dark : light;
                Require(frame.Width == lightFrame.Width && frame.Height == lightFrame.Height &&
                    CountMatches(frame, expected, footprint) >= threshold &&
                    ReferenceEquals(badge.DataContext, target.Project) && ReferenceEquals(badge.Appearance, target.Icon) &&
                    ReferenceEquals(target.Project.Icon, target.Icon) && ReferenceEquals(target.Icon.Image, lightBitmap) &&
                    ReferenceEquals(target.Icon.DarkImage, darkBitmap) && !File.Exists(sourcePath) &&
                    !Directory.EnumerateFileSystemEntries(target.Project.Location).Any() &&
                    first.Unchanged() && second.Unchanged(),
                    "actual theme toggles paint the exact cached color on the same owner after the synthetic file no longer exists");
            }
            Console.WriteLine($"Native project favicon root color 15 cache: source removed, same exact two bitmaps and owner paint four genuine theme toggles; literal footprint={footprint.Length}; both independent control sources retained.");

            // A different synthetic owner using the same conventional basename
            // must never inherit the removed project's dark variant.
            var next = Select("next-ordinary-literal", Literal("#111827"));
            Require(!ReferenceEquals(next.Project, target.Project) && !ReferenceEquals(next.Icon, target.Icon) &&
                next.Icon is { Kind: ProjectIconKind.File, Value: "favicon.svg", Image: not null, DarkImage: null },
                "fresh ordinary literal owner never inherits previous removed owner's second bitmap");
            foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                SetTheme(variant);
                Require(CountMatches(Paint(), light, footprint) >= threshold && next.Unchanged() &&
                    ReferenceEquals(badge.DataContext, next.Project) && ReferenceEquals(badge.Appearance, next.Icon),
                    "new same-basename ordinary owner paints its own literal color in both themes");
            }
        }
        finally
        {
            Retire();
            window.Close();
        }
        Console.WriteLine("Native project favicon root color 15 cache accepted: exact source-free cached theme repaints and isolated fresh literal owner; synthetic bitmap owners detached and released.");

        string Literal(string hex) => frozen.Replace(style, "", StringComparison.Ordinal)
            .Replace("stroke=\"currentColor\"", "stroke=\"" + hex + "\"", StringComparison.Ordinal);

        (ProjectOption Project, ProjectIconAppearance Icon, Func<bool> Unchanged) Select(string id, string text)
        {
            Retire();
            var directory = temp.Root.CreateSubdirectory(id);
            var path = Path.Combine(directory.FullName, "favicon.svg");
            var source = Encoding.UTF8.GetBytes(text);
            File.WriteAllBytes(path, source);
            var mtime = File.GetLastWriteTimeUtc(path);
            var project = new ProjectOption(id, "Fixture " + id, "local", directory.FullName);
            badge.DataContext = project;
            WaitFor(() => ReferenceEquals(badge.DataContext, project) && ReferenceEquals(badge.Appearance, project.Icon) &&
                badge.IsEffectivelyVisible && badge.Bounds.Width == 128 && badge.Bounds.Height == 128,
                "actual native badge owns this exact synthetic local project and measured geometry");
            return (project, project.Icon,
                () => File.ReadAllBytes(path).SequenceEqual(source) && File.GetLastWriteTimeUtc(path) == mtime &&
                    Directory.EnumerateFiles(directory.FullName).SequenceEqual([path]));
        }

        void Retire()
        {
            var previous = badge.Appearance;
            badge.DataContext = null;
            Pump(35);
            Require(badge.Appearance is null, "synthetic fixture detaches exact prior bitmap owner before disposal");
            var firstImage = previous?.Image;
            var secondImage = previous?.DarkImage;
            if (!ReferenceEquals(firstImage, secondImage)) secondImage?.Dispose();
            firstImage?.Dispose();
        }

        void SetTheme(ThemeVariant theme)
        {
            window.RequestedThemeVariant = theme;
            WaitFor(() => badge.ActualThemeVariant == theme && badge.IsEffectivelyVisible,
                "actual mounted native badge acquired requested theme");
            Pump(100);
        }

        (int Width, int Height, SKColor[] Pixels) Paint()
        {
            var origin = badge.TranslatePoint(default, window);
            Require(origin is not null && badge.Bounds.Width == 128 && badge.Bounds.Height == 128,
                "actual badge bounds translate to real rendered window");
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no native badge frame");
            using var data = new MemoryStream();
            frame.Save(data, PngBitmapEncoderOptions.Default);
            using var pixels = SKBitmap.Decode(data.ToArray()) ?? throw new InvalidOperationException("no actual badge pixels");
            var sx = pixels.Width / window.ClientSize.Width;
            var sy = pixels.Height / window.ClientSize.Height;
            var x0 = (int)Math.Round(origin!.Value.X * sx);
            var y0 = (int)Math.Round(origin.Value.Y * sy);
            var width = (int)Math.Round(badge.Bounds.Width * sx);
            var height = (int)Math.Round(badge.Bounds.Height * sy);
            Require(width >= 120 && height >= 120 && width <= 512 && height <= 512 &&
                x0 >= 0 && y0 >= 0 && x0 + width <= pixels.Width && y0 + height <= pixels.Height,
                "real badge pixel rectangle fits native captured frame");
            var colors = new SKColor[width * height];
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                    colors[y * width + x] = pixels.GetPixel(x0 + x, y0 + y);
            return (width, height, colors);
        }

        static int CountMatches((int Width, int Height, SKColor[] Pixels) frame, SKColor expected, IReadOnlyList<int> footprint) =>
            footprint.Count(index => Matches(frame.Pixels[index], expected));

        static bool Matches(SKColor actual, SKColor expected) => actual.Alpha == 255 &&
            Math.Abs((int)actual.Red - expected.Red) <= 2 &&
            Math.Abs((int)actual.Green - expected.Green) <= 2 &&
            Math.Abs((int)actual.Blue - expected.Blue) <= 2;
    }
}
