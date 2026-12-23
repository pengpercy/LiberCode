using System.Buffers.Binary;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen AttachmentFilePreview.browser.test.tsx:931 literal notebook text/html
    // table + quoted embedded PNG variant. The 12000-square declaration is a
    // tiny mutated header with corrected IHDR CRC, never a giant allocation.
    // No HTML DOM, external resources, kernel, or notebook execution.
    internal static void NativeNotebookHtmlPngOutput()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-notebook-html-png-output-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            var notebook = Path.Combine(root, "plots.ipynb");
            var peer = Path.Combine(root, "other.ipynb");
            var color = new SKColor(22, 143, 201);
            byte[] small;
            using (var raster = new SKBitmap(2, 3))
            {
                raster.Erase(color);
                using var png = raster.Encode(SKEncodedImageFormat.Png, 100)
                    ?? throw new InvalidOperationException("Cannot encode synthetic 2×3 notebook output.");
                small = png.ToArray();
            }
            var large = small.ToArray();
            BinaryPrimitives.WriteUInt32BigEndian(large.AsSpan(16, 4), 12000);
            BinaryPrimitives.WriteUInt32BigEndian(large.AsSpan(20, 4), 12000);
            // The giant declaration has a valid IHDR CRC, proving rejection is
            // based on dimensions before native decoding, not just corrupt CRC.
            BinaryPrimitives.WriteUInt32BigEndian(large.AsSpan(29, 4), Crc32(large.AsSpan(12, 17)));
            var htmlSmall = Html(small, "retained caption small");
            var htmlLarge = Html(large, "retained caption oversized");
            var source = JsonSerializer.SerializeToUtf8Bytes(new
            {
                nbformat = 4,
                cells = new[] { Cell("plot()", htmlSmall, "retained caption small"), Cell("plot_big()", htmlLarge, "retained caption oversized") }
            });
            File.WriteAllBytes(notebook, source);
            var peerSource = JsonSerializer.SerializeToUtf8Bytes(new
            {
                nbformat = 4,
                cells = new[] { new { cell_type = "markdown", source = "unrelated notebook peer", outputs = Array.Empty<object>() } }
            });
            File.WriteAllBytes(peer, peerSource);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:notebook-html-png-fixture", root);
            var thread = store.CreateThread("notebook-html-png-fixture", "Fixture", "Saved notebook HTML plots", Selection);
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "inert notebook fixture disables app updates before constructing persistent workspace");
            vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm.Settings, null);
            vm.ActiveThread = thread;
            var inspector = new RightPanelTabs();
            var chip = new InlineFileChip { File = new(Path.GetFileName(notebook), notebook, null, "", "DOC") };
            var peerChip = new InlineFileChip { File = new(Path.GetFileName(peer), peer, null, "", "DOC") };
            var links = new StackPanel { Children = { chip, peerChip } };
            var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 1120, Height = 740, Content = host, DataContext = vm };
            window.Show();
            window.Activate();
            Pump(160);
            Press((Button)chip.Content!, "physical authorized local notebook chip");
            var lines = inspector.FindControl<ItemsControl>("FileLines")!;
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == notebook && lines.IsEffectivelyVisible &&
                vm.InspectorFileText.Contains("plot()", StringComparison.Ordinal) &&
                vm.InspectorFileText.Contains("plot_big()", StringComparison.Ordinal) &&
                vm.InspectorFileText.Contains("Out · HTML source", StringComparison.Ordinal) &&
                vm.InspectorFileText.Contains(htmlSmall, StringComparison.Ordinal) &&
                vm.InspectorFileText.Contains(htmlLarge, StringComparison.Ordinal) &&
                lines.GetVisualDescendants().OfType<FindTextBlock>().Any(line => line.IsEffectivelyVisible &&
                    line.Text?.Contains("<table><tr><td>retained caption small", StringComparison.Ordinal) == true) &&
                lines.GetVisualDescendants().OfType<FindTextBlock>().Any(line => line.IsEffectivelyVisible &&
                    line.Text?.Contains("<table><tr><td>retained caption oversized", StringComparison.Ordinal) == true),
                "the actual local notebook mounts both exact raw HTML sources and both captions as inert read-only text");
            Require(!vm.CanStartInspectorTextEdit && !vm.IsInspectorTextEditing &&
                File.ReadAllBytes(notebook).SequenceEqual(source) && File.ReadAllBytes(peer).SequenceEqual(peerSource) &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "saved notebook source and peer remain unchanged without executing a cell");
            Console.WriteLine("native notebook HTML PNG preflight: actual local notebook displays both exact raw HTML sources and captions, immutable source and peer, no execution");

            // Generic native Source evidence, not the existence of a new class,
            // property, or named placeholder. A genuine displayed 2×3 bitmap
            // with the synthetic pixels must exist in the actual inspector.
            Bitmap[] Plots() => inspector.GetVisualDescendants().OfType<Image>()
                .Where(image => image.IsEffectivelyVisible && image.Source is Bitmap)
                .Select(image => (Bitmap)image.Source!)
                .Where(bitmap => bitmap.PixelSize == new PixelSize(2, 3)).ToArray();
            for (var i = 0; i < 30 && Plots().Length == 0; i++) Pump(40);
            var plots = Plots();
            if (plots.Length == 0 && vm.InspectorFileText.Contains("retained caption small", StringComparison.Ordinal))
                Console.WriteLine("native notebook HTML PNG old outcome: both raw HTML sources and captions remain but valid quoted 2x3 embedded PNG has no mounted bitmap");
            Require(plots.Length == 1,
                "native notebook HTML PNG red: actual Files must display exactly one admitted 2x3 literal HTML-embedded saved notebook plot");
            using (var stream = new MemoryStream())
            {
                plots[0].Save(stream, PngBitmapEncoderOptions.Default);
                using var decoded = SKBitmap.Decode(stream.ToArray());
                Require(decoded is { Width: 2, Height: 3 } && decoded.GetPixel(1, 2) == color,
                    "the mounted bitmap has the original saved plot pixels rather than a placeholder");
            }
            Require(!inspector.GetVisualDescendants().OfType<Image>().Any(image =>
                image.IsEffectivelyVisible && image.Source is Bitmap bmp &&
                (bmp.PixelSize.Width >= 12000 || bmp.PixelSize.Height >= 12000)) &&
                vm.InspectorFileText.Contains(htmlSmall, StringComparison.Ordinal) &&
                vm.InspectorFileText.Contains(htmlLarge, StringComparison.Ordinal) &&
                vm.InspectorFileText.Contains("retained caption oversized", StringComparison.Ordinal),
                "the oversized header never mounts a bitmap, raw HTML and ordinary caption remain intact");
            Press((Button)peerChip.Content!, "physical switch to unrelated notebook");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == peer &&
                vm.InspectorFileText.Contains("unrelated notebook peer", StringComparison.Ordinal) &&
                Plots().Length == 0, "file switch releases the previous notebook plot");
            Require(File.ReadAllBytes(notebook).SequenceEqual(source) && File.ReadAllBytes(peer).SequenceEqual(peerSource) &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "viewing and switching saved notebook plots never modifies either source or executes code");
            Console.WriteLine("native notebook HTML PNG accepted: exact mounted 2x3 literal HTML-embedded plot pixels, oversized caption and raw HTML retained, file-switch release, immutable notebooks and no execution");

            static string Html(byte[] png, string caption) =>
                $"<table><tr><td>{caption}</td></tr></table><img src=\"data:image/png;base64,{Convert.ToBase64String(png)}\">";

            // The frozen literal HTML sample has no output_type field and
            // contains HTML plus plain text in a unique data object, not image/png.
            static object Cell(string code, string html, string caption) => new
            {
                cell_type = "code", source = code, outputs = new[]
                {
                    new
                    {
                        data = new Dictionary<string, string>
                        {
                            ["text/html"] = html,
                            ["text/plain"] = caption
                        }
                    }
                }
            };

            static uint Crc32(ReadOnlySpan<byte> bytes)
            {
                var crc = uint.MaxValue;
                foreach (var value in bytes)
                {
                    crc ^= value;
                    for (var bit = 0; bit < 8; bit++)
                        crc = (crc >> 1) ^ ((crc & 1u) != 0 ? 0xEDB88320u : 0u);
                }
                return ~crc;
            }

            void Press(Button button, string reason)
            {
                Point? located = null;
                button.BringIntoView();
                WaitFor(() =>
                {
                    if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || button.Bounds.Width <= 0 || button.Bounds.Height <= 0)
                        return false;
                    foreach (var y in new[] { .5, .85, .15 })
                    foreach (var x in new[] { .5, .85, .15 })
                    {
                        if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window!) is not { } point)
                            continue;
                        if (window!.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)))
                        {
                            located = point;
                            return true;
                        }
                    }
                    return false;
                }, reason);
                window!.MouseMove(located!.Value);
                window.MouseDown(located.Value, MouseButton.Left);
                window.MouseUp(located.Value, MouseButton.Left);
                Pump(120);
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, []);
            fixture.Delete(recursive: true);
        }
    }
}
