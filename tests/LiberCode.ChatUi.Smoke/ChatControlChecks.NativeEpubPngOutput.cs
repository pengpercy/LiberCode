using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen AttachmentFilePreview.browser.test.tsx:931 EPUB variant.
    // Native scope deliberately requires ordinary declared package PNG assets;
    // the upstream sample does not declare cover.png in its manifest.
    internal static void NativeEpubPngOutput()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string smallCaption = "retained caption small";
        const string largeCaption = "retained caption oversized";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout");
        var book = Path.Combine(root.FullName, "plots.epub");
        var peer = Path.Combine(root.FullName, "peer.txt");
        File.WriteAllText(peer, "unrelated peer");
        // Known 2x3 RGBA PNG from the existing native DOCX fixture, no encoder
        // metadata and no new raster allocation for the rejected header.
        var small = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAAEUlEQVR4nGP4Lyn5HwQZMBgArpkNIQ0cE0AAAAAASUVORK5CYII=");
        var large = small.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(large.AsSpan(16), 12000);
        BinaryPrimitives.WriteUInt32BigEndian(large.AsSpan(20), 12000);
        uint crc = uint.MaxValue;
        foreach (var value in large.AsSpan(12, 17))
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
        }
        BinaryPrimitives.WriteUInt32BigEndian(large.AsSpan(29), ~crc);
        Require(RasterHeaderDimensions.Read(small) == new RasterDimensions(2, 3) &&
            RasterHeaderDimensions.Read(large) == new RasterDimensions(12000, 12000) &&
            !RasterHeaderDimensions.FitsPixelBudget(RasterHeaderDimensions.Read(large), 4 * 1024 * 1024),
            "synthetic PNG dimensions are exact; oversize is only a tiny header mutation");
        using (var archive = ZipFile.Open(book, ZipArchiveMode.Create))
        {
            Put("META-INF/container.xml", """
                <container xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="book.opf"/></rootfiles></container>
                """);
            Put("book.opf", """
                <package xmlns="http://www.idpf.org/2007/opf"><manifest>
                  <item id="large-chapter" href="large.xhtml" media-type="application/xhtml+xml"/>
                  <item id="large-image" href="large.png" media-type="image/png"/>
                  <item id="small-chapter" href="small.xhtml" media-type="application/xhtml+xml"/>
                  <item id="small-image" href="cover.png" media-type="image/png"/>
                </manifest><spine><itemref idref="small-chapter"/><itemref idref="large-chapter"/></spine></package>
                """);
            Put("small.xhtml", "<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>Small</title></head><body><p>" + smallCaption + "</p><img src=\"cover.png\"/></body></html>");
            Put("large.xhtml", "<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>Large</title></head><body><p>" + largeCaption + "</p><img src=\"large.png\"/></body></html>");
            Bytes("cover.png", small);
            Bytes("large.png", large);
            void Put(string name, string content) => Bytes(name, Encoding.UTF8.GetBytes(content));
            void Bytes(string name, byte[] bytes)
            {
                using var stream = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
                stream.Write(bytes);
            }
        }
        var original = File.ReadAllBytes(book);
        var peerBytes = File.ReadAllBytes(peer);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:epub-png-fixture", root.FullName);
        var thread = store.CreateThread("epub-png-fixture", "Fixture", "EPUB embedded PNG", Selection);
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "inert EPUB fixture disables background updates before workspace construction");
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var inspector = new RightPanelTabs();
        var chip = new InlineFileChip { File = new("plots.epub", book, null, "", "DOC") };
        var peerChip = new InlineFileChip { File = new("peer.txt", peer, null, "", "TXT") };
        var links = new StackPanel { Children = { chip, peerChip } };
        var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
        Grid.SetColumn(inspector, 1);
        var window = new Window { Width = 1120, Height = 740, Content = host, DataContext = vm };
        window.Show(); window.Activate(); Pump(160);
        try
        {
            Press((Button)chip.Content!, window, "actual EPUB attachment pointer");
            var lines = inspector.FindControl<ItemsControl>("FileLines")!;
            bool Shows(string caption) => vm.InspectorFileText.Contains(caption, StringComparison.Ordinal) &&
                lines.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                    line.IsEffectivelyVisible && line.Text?.Contains(caption, StringComparison.Ordinal) == true);
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == book && lines.IsEffectivelyVisible && Shows(smallCaption) && Shows(largeCaption),
                "actual EPUB all-chapters mounts both saved captions");
            var chooser = inspector.FindControl<ComboBox>("InspectorEpubChapterChoice")!;
            Require(chooser.IsEffectivelyVisible && chooser.IsEffectivelyEnabled &&
                chooser.Items.Cast<object>().Select(Label).Skip(1).SequenceEqual(["1. Small", "2. Large"]),
                "native chapter selector already recognizes spine order independently of manifest order");
            Pick("2. Large");
            WaitFor(() => Label(chooser.SelectedItem) == "2. Large" && Shows(largeCaption) &&
                !vm.InspectorFileText.Contains(smallCaption, StringComparison.Ordinal), "physical selection isolates oversized chapter");
            Require(Plots().Length == 0, "oversized metadata never mounts any large bitmap");
            Pick("1. Small");
            WaitFor(() => Label(chooser.SelectedItem) == "1. Small" && Shows(smallCaption) &&
                !vm.InspectorFileText.Contains(largeCaption, StringComparison.Ordinal), "physical selection isolates valid small chapter");
            Require(!vm.CanStartInspectorTextEdit && Immutable(), "both original EPUB and peer are unchanged without any turn");
            Console.WriteLine("native EPUB PNG preflight: both captions mounted, physical spine choices isolate small and oversized chapters, sources unchanged");
            for (var i = 0; i < 30 && Plots().Length == 0; i++) Pump(40);
            var plots = Plots();
            if (plots.Length == 0 && Shows(smallCaption))
                Console.WriteLine("native EPUB PNG old outcome: selected chapter retains its caption but no admitted tiny PNG bitmap mounts");
            Require(plots.Length == 1 && plots[0].PixelSize == new PixelSize(2, 3),
                "native EPUB PNG red: selected valid chapter must mount exactly one admitted 2x3 bitmap");
            using (var expected = SKBitmap.Decode(small))
            using (var stream = new MemoryStream())
            {
                plots[0].Save(stream, PngBitmapEncoderOptions.Default);
                using var actual = SKBitmap.Decode(stream.ToArray());
                Require(expected is { Width: 2, Height: 3 } && actual is { Width: 2, Height: 3 } &&
                    Enumerable.Range(0, 6).All(i => expected.GetPixel(i % 2, i / 2) == actual.GetPixel(i % 2, i / 2)),
                    "mounted plot keeps every original 2x3 pixel; no placeholder");
            }
            Pick("2. Large");
            WaitFor(() => Shows(largeCaption) && Plots().Length == 0, "switching to oversized chapter retires previous plot and keeps caption");
            Press((Button)peerChip.Content!, window, "physical sibling preview");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == peer && vm.InspectorFileText.Contains("unrelated peer", StringComparison.Ordinal) &&
                Plots().Length == 0 && !chooser.IsEffectivelyVisible, "sibling file clears chapter imagery and selector");
            Require(Immutable(), "viewing/chapter switch never alters saved package or peer");
            Console.WriteLine("native EPUB PNG accepted: exact selected 2x3 pixels, oversized caption fallback, chapter and file retirement, original package untouched");

            Bitmap[] Plots() => inspector.GetVisualDescendants().OfType<Image>()
                .Where(image => image.IsEffectivelyVisible && image.Source is Bitmap)
                .Select(image => (Bitmap)image.Source!).Where(bitmap => bitmap.PixelSize.Width >= 2 && bitmap.PixelSize.Height >= 3).ToArray();
            bool Immutable() => File.ReadAllBytes(book).SequenceEqual(original) && File.ReadAllBytes(peer).SequenceEqual(peerBytes) &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0;
            static string? Label(object? item) => item as string ?? item?.GetType().GetProperty("Name")?.GetValue(item) as string;
            void Pick(string name)
            {
                Press(chooser, window, "physical EPUB chapter chooser");
                ComboBoxItem? choice = null;
                WaitFor(() => chooser.IsDropDownOpen && (choice = window.OpenedPopups.Select(popup => popup.Child).OfType<Visual>()
                    .SelectMany(popupRoot => popupRoot.GetVisualDescendants()).Concat(chooser.GetVisualDescendants()).OfType<ComboBoxItem>()
                    .Distinct().SingleOrDefault(row => row.IsEffectivelyVisible && Label(row.Content) == name)) is
                        { Bounds: { Width: > 0, Height: > 0 } }, "exact native popup row mounts");
                Press(choice!, TopLevel.GetTopLevel(choice!)!, "physical requested chapter row");
            }
            static void Press(Control surface, TopLevel top, string reason)
            {
                surface.BringIntoView();
                Point? located = null;
                WaitFor(() =>
                {
                    if (!surface.IsEffectivelyVisible || !surface.IsEffectivelyEnabled || surface.Bounds.Width <= 0 || surface.Bounds.Height <= 0)
                        return false;
                    foreach (var y in new[] { .5, .85, .15 })
                    foreach (var x in new[] { .5, .85, .15 })
                    {
                        if (surface.TranslatePoint(new Point(surface.Bounds.Width * x, surface.Bounds.Height * y), top) is not { } point ||
                            top.InputHitTest(point) is not Visual hit ||
                            (!ReferenceEquals(hit, surface) && !surface.IsVisualAncestorOf(hit))) continue;
                        located = point;
                        return true;
                    }
                    return false;
                }, reason);
                var at = located!.Value;
                top.MouseMove(at); top.MouseDown(at, MouseButton.Left); top.MouseUp(at, MouseButton.Left);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
