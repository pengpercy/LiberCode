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
    // Frozen AttachmentFilePreview.browser.test.tsx:931 direct ipynb image/png
    // variant. The 12000-square declaration is a tiny mutated header, never a
    // giant allocated image. This is viewing saved output, never execution.
    internal static void NativeNotebookPngOutput()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-notebook-png-output-");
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
            var source = JsonSerializer.SerializeToUtf8Bytes(new
            {
                nbformat = 4,
                cells = new[] { Cell("plot()", small, "retained caption small"), Cell("plot_big()", large, "retained caption oversized") }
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
            store.WriteSetting("project.location:notebook-png-fixture", root);
            var thread = store.CreateThread("notebook-png-fixture", "Fixture", "Saved notebook plots", Selection);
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
                vm.InspectorFileText.Contains("retained caption oversized", StringComparison.Ordinal) &&
                lines.GetVisualDescendants().OfType<FindTextBlock>().Any(line => line.IsEffectivelyVisible &&
                    line.Text?.Contains("retained caption oversized", StringComparison.Ordinal) == true),
                "the actual local notebook mounts saved source and oversized fallback caption in read-only Files");
            Require(!vm.CanStartInspectorTextEdit && !vm.IsInspectorTextEditing &&
                File.ReadAllBytes(notebook).SequenceEqual(source) && File.ReadAllBytes(peer).SequenceEqual(peerSource) &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "saved notebook source and peer remain unchanged without executing a cell");
            Console.WriteLine("native notebook PNG output preflight: actual owned local notebook displays both saved sources and oversized fallback caption; source and peer unchanged, no execution");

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
                Console.WriteLine("native notebook PNG output old outcome: both saved captions remain but the valid 2x3 cached PNG has no mounted bitmap");
            Require(plots.Length == 1,
                "native notebook PNG output red: actual Files must display exactly one admitted 2x3 saved notebook plot");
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
                vm.InspectorFileText.Contains("retained caption oversized", StringComparison.Ordinal),
                "the oversized header never mounts a bitmap and retains ordinary text fallback");
            Press((Button)peerChip.Content!, "physical switch to unrelated notebook");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == peer &&
                vm.InspectorFileText.Contains("unrelated notebook peer", StringComparison.Ordinal) &&
                Plots().Length == 0, "file switch releases the previous notebook plot");
            Require(File.ReadAllBytes(notebook).SequenceEqual(source) && File.ReadAllBytes(peer).SequenceEqual(peerSource) &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "viewing and switching saved notebook plots never modifies either source or executes code");
            Console.WriteLine("native notebook PNG output accepted: exact mounted 2x3 saved plot pixels, oversized fallback caption, file-switch release, immutable notebooks and no execution");

            static object Cell(string code, byte[] png, string caption) => new
            {
                cell_type = "code", source = code, outputs = new[]
                {
                    new
                    {
                        output_type = "display_data",
                        data = new Dictionary<string, string>
                        {
                            ["image/png"] = Convert.ToBase64String(png),
                            ["text/plain"] = caption
                        }
                    }
                }
            };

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
