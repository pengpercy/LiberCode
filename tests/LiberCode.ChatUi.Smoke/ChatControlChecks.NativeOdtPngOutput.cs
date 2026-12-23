using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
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
    // Frozen AttachmentFilePreview.browser.test.tsx:931 ODT image subset.
    // Native intentionally requires valid ODF namespaces, an ordinary text
    // document structure and a unique explicit package PNG declaration.
    internal static void NativeOdtPngOutput()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string smallCaption = "retained caption small";
        const string largeCaption = "retained caption oversized";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout");
        var document = Path.Combine(root.FullName, "plots.odt");
        var peer = Path.Combine(root.FullName, "peer.txt");
        File.WriteAllText(peer, "unrelated peer");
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
            "synthetic ODT PNG dimensions are exact; oversized declaration is only a tiny valid-CRC header");
        using (var archive = ZipFile.Open(document, ZipArchiveMode.Create))
        {
            Put("mimetype", "application/vnd.oasis.opendocument.text");
            Put("META-INF/manifest.xml", """
                <manifest:manifest xmlns:manifest="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0" manifest:version="1.2">
                  <manifest:file-entry manifest:full-path="/" manifest:media-type="application/vnd.oasis.opendocument.text"/>
                  <manifest:file-entry manifest:full-path="content.xml" manifest:media-type="text/xml"/>
                  <manifest:file-entry manifest:full-path="Pictures/cover.png" manifest:media-type="image/png"/>
                  <manifest:file-entry manifest:full-path="Pictures/large.png" manifest:media-type="image/png"/>
                </manifest:manifest>
                """);
            Put("content.xml", """
                <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                  xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
                  xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0"
                  xmlns:xlink="http://www.w3.org/1999/xlink"
                  xmlns:svg="urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0"
                  office:version="1.2"><office:body><office:text>
                  <text:p>retained caption small<draw:frame draw:name="SmallPicture" text:anchor-type="as-char" svg:width="1cm" svg:height="1cm"><draw:image xlink:href="Pictures/cover.png" xlink:type="simple" xlink:show="embed" xlink:actuate="onLoad"/></draw:frame></text:p>
                  <text:p>retained caption oversized<draw:frame draw:name="LargePicture" text:anchor-type="as-char" svg:width="1cm" svg:height="1cm"><draw:image xlink:href="Pictures/large.png" xlink:type="simple" xlink:show="embed" xlink:actuate="onLoad"/></draw:frame></text:p>
                  </office:text></office:body></office:document-content>
                """);
            Bytes("Pictures/cover.png", small);
            Bytes("Pictures/large.png", large);
            void Put(string name, string content) => Bytes(name, Encoding.UTF8.GetBytes(content));
            void Bytes(string name, byte[] bytes)
            {
                using var stream = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
                stream.Write(bytes);
            }
        }
        var original = File.ReadAllBytes(document);
        var peerBytes = File.ReadAllBytes(peer);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:odt-png-fixture", root.FullName);
        var thread = store.CreateThread("odt-png-fixture", "Fixture", "ODT embedded PNG", Selection);
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "inert ODT fixture disables background updates before workspace construction");
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var inspector = new RightPanelTabs();
        var chip = new InlineFileChip { File = new("plots.odt", document, null, "", "DOC") };
        var peerChip = new InlineFileChip { File = new("peer.txt", peer, null, "", "TXT") };
        var links = new StackPanel { Children = { chip, peerChip } };
        var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
        Grid.SetColumn(inspector, 1);
        var window = new Window { Width = 1120, Height = 740, Content = host, DataContext = vm };
        window.Show(); window.Activate(); Pump(160);
        try
        {
            Press((Button)chip.Content!, "actual ODT attachment pointer");
            var styled = inspector.FindControl<InspectorStyledTextBlock>("InspectorStyledPreview")!;
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == document && CaptionsMounted(),
                "actual ODT read-only styled document mounts both saved captions");
            Require(!vm.CanStartInspectorTextEdit && !vm.IsInspectorTextEditing && Immutable(),
                "ODT and peer remain unchanged and no conversation turn exists");
            Console.WriteLine("native ODT PNG preflight: actual owned read-only styled preview mounts both captions, original document and peer unchanged");
            for (var i = 0; i < 30 && Plots().Length == 0; i++) Pump(40);
            var plots = Plots();
            if (plots.Length == 0 && CaptionsMounted())
                Console.WriteLine("native ODT PNG old outcome: both styled captions remain but no valid 2x3 embedded bitmap mounts");
            Require(plots.Length == 1 && plots[0].PixelSize == new PixelSize(2, 3),
                "native ODT PNG red: actual Files must mount exactly one declared admitted 2x3 bitmap");
            using (var expected = SKBitmap.Decode(small))
            using (var stream = new MemoryStream())
            {
                plots[0].Save(stream, PngBitmapEncoderOptions.Default);
                using var actual = SKBitmap.Decode(stream.ToArray());
                Require(expected is { Width: 2, Height: 3 } && actual is { Width: 2, Height: 3 } &&
                    Enumerable.Range(0, 6).All(i => expected.GetPixel(i % 2, i / 2) == actual.GetPixel(i % 2, i / 2)),
                    "mounted plot keeps every original 2x3 pixel, not a placeholder");
            }
            Require(CaptionsMounted() && !inspector.GetVisualDescendants().OfType<Image>().Any(image =>
                image.IsEffectivelyVisible && image.Source is Bitmap bitmap &&
                (bitmap.PixelSize.Width >= 12000 || bitmap.PixelSize.Height >= 12000)),
                "oversized header never mounts a bitmap and preserves styled text fallback");
            Press((Button)peerChip.Content!, "physical switch to unrelated peer");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == peer && vm.InspectorFileText.Contains("unrelated peer", StringComparison.Ordinal) &&
                Plots().Length == 0 && !styled.IsEffectivelyVisible, "sibling file retires previous ODT image and rich preview");
            Require(Immutable(), "viewing and switching document never changes the source or peer");
            Console.WriteLine("native ODT PNG accepted: exact declared 2x3 pixels, oversized caption fallback, file retirement, immutable package and peer");

            bool CaptionsMounted() => styled.IsEffectivelyVisible && styled.Document is not null &&
                styled.Inlines!.OfType<Run>().Select(run => run.Text).Where(text => text is smallCaption or largeCaption)
                    .SequenceEqual([smallCaption, largeCaption]);
            Bitmap[] Plots() => inspector.GetVisualDescendants().OfType<Image>()
                .Where(image => image.IsEffectivelyVisible && image.Source is Bitmap)
                .Select(image => (Bitmap)image.Source!).Where(bitmap => bitmap.PixelSize.Width >= 2 && bitmap.PixelSize.Height >= 3).ToArray();
            bool Immutable() => File.ReadAllBytes(document).SequenceEqual(original) && File.ReadAllBytes(peer).SequenceEqual(peerBytes) &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0;
            void Press(Control surface, string reason)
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
                        if (surface.TranslatePoint(new Point(surface.Bounds.Width * x, surface.Bounds.Height * y), window) is not { } point ||
                            window.InputHitTest(point) is not Visual hit ||
                            (!ReferenceEquals(hit, surface) && !surface.IsVisualAncestorOf(hit))) continue;
                        located = point;
                        return true;
                    }
                    return false;
                }, reason);
                var at = located!.Value;
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
