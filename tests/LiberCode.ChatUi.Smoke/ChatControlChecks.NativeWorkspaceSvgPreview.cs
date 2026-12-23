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
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorkspaceSvgPreview()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-workspace-svg-preview-fixture";
        var fixture = Directory.CreateTempSubdirectory("libercode-workspace-svg-preview-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            var passive = Path.Combine(root, "diagram.svg");
            var refused = Path.Combine(root, "unsupported.svg");
            var oversized = Path.Combine(root, "oversized.svg");
            var note = Path.Combine(root, "note.txt");
            var passiveBytes = Encoding.UTF8.GetBytes("""
                <svg xmlns="http://www.w3.org/2000/svg" width="12" height="8" viewBox="0 0 12 8">
                  <title>Passive fixture</title>
                  <rect x="0" y="0" width="6" height="8" fill="#ff0000"/>
                  <rect x="6" y="0" width="6" height="8" fill="#0000ff"/>
                </svg>
                """);
            // All refusal data is synthetic and inert; no real URL, host path,
            // command or resource is requested by this fixture.
            var refusedBytes = Encoding.UTF8.GetBytes("""
                <svg xmlns="http://www.w3.org/2000/svg" width="12" height="8">
                  <title>Refusal fixture</title>
                  <rect width="12" height="8" fill="#00ff00"/>
                  <image href="#not-present"/>
                  <script>/* inert refusal marker */</script>
                </svg>
                """);
            var oversizedBytes = Encoding.UTF8.GetBytes("""
                <svg xmlns="http://www.w3.org/2000/svg" width="12" height="8">
                  <title>Oversized fixture</title>
                  <rect width="12" height="8" fill="#00ff00"/>
                """ + new string(' ', 256 * 1024) + "</svg>");
            File.WriteAllBytes(passive, passiveBytes);
            File.WriteAllBytes(refused, refusedBytes);
            File.WriteAllBytes(oversized, oversizedBytes);
            File.WriteAllText(note, "Unrelated ordinary note\n");
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, root);
            var thread = store.CreateThread(project, "Fixture", "Workspace static SVG", Selection);
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "synthetic local SVG fixture disables background updates");
            var workspace = vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var inspector = new RightPanelTabs();
            var passiveChip = Chip(passive);
            var refusedChip = Chip(refused);
            var oversizedChip = Chip(oversized);
            var noteChip = Chip(note);
            var links = new StackPanel { Children = { passiveChip, refusedChip, oversizedChip, noteChip } };
            var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 1120, Height = 740, Content = host, DataContext = workspace };
            window.Show(); window.Activate(); Pump(150);

            var fileLines = inspector.FindControl<ItemsControl>("FileLines")!;
            Bitmap? MountedBitmap() => inspector.GetVisualDescendants().OfType<Image>()
                .Where(image => image.IsEffectivelyVisible && ReferenceEquals(image.Source, workspace.InspectorImage))
                .Select(image => image.Source as Bitmap).FirstOrDefault(bitmap => bitmap is not null);

            OpenRefused(refusedChip, refused, "Refusal fixture");
            OpenRefused(oversizedChip, oversized, "Oversized fixture");
            Press((Button)passiveChip.Content!, "physical ordinary SVG chip");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == passive &&
                (MountedBitmap() is not null ||
                 fileLines.IsEffectivelyVisible &&
                 workspace.InspectorFileText.Contains("Passive fixture", StringComparison.Ordinal) &&
                 workspace.InspectorFileText.Contains("#ff0000", StringComparison.Ordinal) &&
                 workspace.InspectorFileText.Contains("#0000ff", StringComparison.Ordinal)),
                "actual authorized ordinary SVG has either mounted static drawing or existing visible XML");
            Require(Immutable(), "actual source files and conversation stay unchanged");
            Console.WriteLine("native workspace SVG preflight: real local ordinary SVG opened; refusal and oversized files show their own safe text without drawing; source bytes unchanged");
            if (MountedBitmap() is null && fileLines.IsEffectivelyVisible)
                Console.WriteLine("native workspace SVG old outcome: ordinary local SVG is visible XML only, no native bitmap");
            Require(MountedBitmap() is not null,
                "native workspace SVG red: a verified bounded passive local SVG must mount a real static bitmap");

            AssertColors();
            Require(!fileLines.IsEffectivelyVisible && !workspace.IsInspectorTextEditing,
                "the actual drawing appears in the existing passive image surface without editor activation");
            OpenRefused(refusedChip, refused, "Refusal fixture");
            Require(MountedBitmap() is null && workspace.InspectorImage is null,
                "switching to an unsupported SVG retires the earlier bitmap");
            Press((Button)noteChip.Content!, "physical unrelated text chip");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == note && fileLines.IsEffectivelyVisible &&
                workspace.InspectorFileText.Contains("Unrelated ordinary note", StringComparison.Ordinal) &&
                MountedBitmap() is null && workspace.InspectorImage is null,
                "different file owner has no old vector bitmap");
            Press((Button)passiveChip.Content!, "physical reopen ordinary SVG");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == passive && MountedBitmap() is not null,
                "a fresh visit independently mounts its own static drawing");
            AssertColors();
            Require(Immutable(), "all sources and transcript remain unchanged");
            Console.WriteLine("native workspace SVG accepted: exact two-color static raster, bounded refusal fallback and owner retirement, source bytes unchanged");

            void OpenRefused(InlineFileChip chip, string path, string marker)
            {
                Press((Button)chip.Content!, "physical refused local SVG chip");
                WaitFor(() => workspace.ActiveInspectorFile?.FullPath == path && fileLines.IsEffectivelyVisible &&
                    workspace.InspectorFileText.Contains(marker, StringComparison.Ordinal) &&
                    MountedBitmap() is null && workspace.InspectorImage is null,
                    "unsupported or over-budget SVG retains its own inert textual preview");
            }

            bool Immutable() => File.ReadAllBytes(passive).SequenceEqual(passiveBytes) &&
                File.ReadAllBytes(refused).SequenceEqual(refusedBytes) &&
                File.ReadAllBytes(oversized).SequenceEqual(oversizedBytes) &&
                File.ReadAllText(note) == "Unrelated ordinary note\n" && store.GetThread(thread.ThreadId)!.Turns.Count == 0;

            void AssertColors()
            {
                var bitmap = MountedBitmap()!;
                var size = bitmap.PixelSize;
                Require(size.Width > 0 && size.Height > 0 && size.Width <= 1024 && size.Height <= 1024 &&
                    Math.Abs(2L * size.Width - 3L * size.Height) <= 3,
                    "bounded native raster preserves the 12x8 vector aspect ratio");
                using var stream = new MemoryStream();
                bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                using var raster = SKBitmap.Decode(stream.ToArray());
                Require(raster is not null && raster.GetPixel(raster.Width / 4, raster.Height / 2) == SKColors.Red &&
                    raster.GetPixel(3 * raster.Width / 4, raster.Height / 2) == SKColors.Blue,
                    "the two native raster interior samples show exact red and blue, not placeholder or flattened text");
            }

            void Press(Button button, string reason)
            {
                Point? hit = null;
                button.BringIntoView();
                WaitFor(() =>
                {
                    if (button is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
                        Bounds: { Width: > 0, Height: > 0 } }) return false;
                    foreach (var y in new[] { .5, .85, .15 })
                        foreach (var x in new[] { .5, .85, .15 })
                            if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window!) is { } point &&
                                window!.InputHitTest(point) is Visual visual &&
                                (ReferenceEquals(visual, button) || button.IsVisualAncestorOf(visual)))
                            {
                                hit = point;
                                return true;
                            }
                    return false;
                }, reason);
                window!.MouseMove(hit!.Value); window.MouseDown(hit.Value, MouseButton.Left);
                window.MouseUp(hit.Value, MouseButton.Left); Pump(120);
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            fixture.Delete(recursive: true);
        }

        static InlineFileChip Chip(string path) => new() { File = new(Path.GetFileName(path), path, null, "", "DOC") };
    }
}
