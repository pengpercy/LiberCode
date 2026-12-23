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
    internal static void NativeWorkspaceSvgSentRegression() => StaticSvgSentAttachment();

    internal static void NativeWorkspaceSvgSourceMode()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-workspace-svg-source-mode-fixture";
        var fixture = Directory.CreateTempSubdirectory("libercode-workspace-svg-preview-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            var passive = Path.Combine(root, "diagram.svg");
            var malformed = Path.Combine(root, "malformed.svg");
            var refused = Path.Combine(root, "refused.svg");
            var rasterPath = Path.Combine(root, "ordinary.png");
            var passiveBytes = Encoding.UTF8.GetBytes("""
                <svg xmlns="http://www.w3.org/2000/svg" width="12" height="8" viewBox="0 0 12 8">
                  <title>Passive fixture</title><rect width="12" height="8" fill="#ff0000"/>
                </svg>
                """);
            var malformedBytes = Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><title>Malformed fixture</title>");
            File.WriteAllBytes(passive, passiveBytes);
            File.WriteAllBytes(malformed, malformedBytes);
            var refusedBytes = Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><title>Refused fixture</title><image href='#inert'/></svg>");
            File.WriteAllBytes(refused, refusedBytes);
            using (var raster = new SKBitmap(2, 3))
            {
                raster.Erase(SKColors.Green);
                using var png = raster.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(rasterPath, png.ToArray());
            }
            var rasterBytes = File.ReadAllBytes(rasterPath);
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
            var malformedChip = Chip(malformed);
            var rasterChip = Chip(rasterPath);
            var refusedChip = Chip(refused);
            var links = new StackPanel { Children = { passiveChip, malformedChip, refusedChip, rasterChip } };
            var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 1120, Height = 740, Content = host, DataContext = workspace };
            window.Show(); window.Activate(); Pump(150);

            var fileLines = inspector.FindControl<ItemsControl>("FileLines")!;
            Bitmap? MountedBitmap() => inspector.GetVisualDescendants().OfType<Image>()
                .Where(image => image.IsEffectivelyVisible && ReferenceEquals(image.Source, workspace.InspectorImage))
                .Select(image => image.Source as Bitmap).FirstOrDefault(bitmap => bitmap is not null);

            var toggle = inspector.FindControl<Button>("InspectorSvgPreviewToggle")!;
            var edit = inspector.FindControl<Button>("EditInspectorText")!;
            var cancel = inspector.FindControl<Button>("CancelInspectorTextEdit")!;
            Press((Button)passiveChip.Content!, "physical ordinary SVG");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == passive && MountedBitmap() is not null &&
                toggle.IsEffectivelyVisible && toggle.IsEffectivelyEnabled && !edit.IsEffectivelyVisible,
                "owned SVG image and text toggle mount without source editor");
            var first = MountedBitmap()!;
            workspace.BeginInspectorTextEditCommand.Execute(null);
            Pump(100);
            Require(!workspace.IsInspectorTextEditing && ReferenceEquals(MountedBitmap(), first),
                "image-mode command itself refuses starting source editor");
            Press(toggle, "physical switch to SVG source");
            WaitFor(() => fileLines.IsEffectivelyVisible && MountedBitmap() is null &&
                ReferenceEquals(workspace.InspectorImage, first) && edit.IsEffectivelyVisible &&
                workspace.InspectorFileText.Contains("Passive fixture", StringComparison.Ordinal) &&
                workspace.InspectorFileText.Contains("#ff0000", StringComparison.Ordinal), "exact cached source and existing editor are visible");
            Press(toggle, "physical switch back to cached SVG image");
            WaitFor(() => ReferenceEquals(MountedBitmap(), first) && !fileLines.IsEffectivelyVisible,
                "same bitmap is reused without re-reading the source");
            Press(toggle, "physical switch to source for editing");
            Press(edit, "physical existing source editor entry");
            WaitFor(() => workspace.IsInspectorTextEditing && workspace.InspectorTextDraft == Encoding.UTF8.GetString(passiveBytes) &&
                !toggle.IsEffectivelyVisible && MountedBitmap() is null,
                "existing authorized UTF-8 editor owns exact text and refuses image mode");
            Press(cancel, "physical cancel unchanged source editor");
            WaitFor(() => !workspace.IsInspectorTextEditing && MountedBitmap() is not null &&
                !ReferenceEquals(MountedBitmap(), first) && toggle.IsEffectivelyVisible,
                "cancel finishes original editor reload and installs a fresh image");
            Press((Button)malformedChip.Content!, "physical malformed SVG");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == malformed && fileLines.IsEffectivelyVisible &&
                workspace.InspectorFileText.Contains("Malformed fixture", StringComparison.Ordinal) &&
                workspace.InspectorImage is null && !toggle.IsEffectivelyVisible && edit.IsEffectivelyVisible,
                "invalid XML falls back to original editable source without stale bitmap or mode");
            Press((Button)refusedChip.Content!, "physical unsupported SVG");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == refused && fileLines.IsEffectivelyVisible &&
                workspace.InspectorFileText.Contains("Refused fixture", StringComparison.Ordinal) &&
                workspace.InspectorImage is null && !toggle.IsEffectivelyVisible && edit.IsEffectivelyVisible,
                "unsupported but complete ordinary source remains editable with no bitmap");
            Press((Button)rasterChip.Content!, "physical ordinary PNG");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == rasterPath && MountedBitmap() is not null &&
                !toggle.IsEffectivelyVisible && !fileLines.IsEffectivelyVisible,
                "ordinary PNG retains existing native raster surface without vector mode toggle");
            Require(File.ReadAllBytes(passive).SequenceEqual(passiveBytes) &&
                File.ReadAllBytes(malformed).SequenceEqual(malformedBytes) &&
                File.ReadAllBytes(refused).SequenceEqual(refusedBytes) &&
                File.ReadAllBytes(rasterPath).SequenceEqual(rasterBytes) && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "all source bytes and conversation remain unchanged");
            Console.WriteLine("native workspace SVG source mode accepted: actual mode toggle reuses bitmap, original editor opens and cancels, malformed XML fallback and ordinary raster unchanged");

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
