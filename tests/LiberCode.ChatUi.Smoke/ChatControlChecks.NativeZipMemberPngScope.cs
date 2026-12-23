using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Automation;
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
    internal static void NativeZipMemberPngScope()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-zip-member-png-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            var archive = Path.Combine(root, "selected.zip");
            var peer = Path.Combine(root, "peer.zip");
            var color = new SKColor(22, 143, 201);
            byte[] small;
            using (var raster = new SKBitmap(2, 3))
            {
                raster.Erase(color);
                using var png = raster.Encode(SKEncodedImageFormat.Png, 100)
                    ?? throw new InvalidOperationException("cannot encode synthetic PNG");
                small = png.ToArray();
            }
            // A tiny immutable header with huge dimensions. No oversized bitmap
            // is created by the fixture. Outer ZIP CRCs are real and valid.
            var large = small.ToArray();
            BinaryPrimitives.WriteUInt32BigEndian(large.AsSpan(16, 4), 12000);
            BinaryPrimitives.WriteUInt32BigEndian(large.AsSpan(20, 4), 12000);
            byte[] tall;
            using (var raster = new SKBitmap(1, 2048))
            {
                raster.Erase(color);
                using var png = raster.Encode(SKEncodedImageFormat.Png, 100)
                    ?? throw new InvalidOperationException("cannot encode real 1×2048 PNG fixture");
                tall = png.ToArray();
            }
            var bytes = MakeZip(("folder/tall.png", tall), ("folder/plot.png", small), ("folder/wrong.txt", small),
                ("folder/oversized.png", large), ("folder/readme.txt", Encoding.UTF8.GetBytes("ordinary archived note")));
            var peerBytes = MakeZip(("peer.txt", Encoding.UTF8.GetBytes("peer archive note")));
            File.WriteAllBytes(archive, bytes);
            File.WriteAllBytes(peer, peerBytes);
            const string project = "native-zip-member-png";
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, root);
            var owner = store.CreateThread(project, "Fixture", "ZIP member PNG", Selection);
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "synthetic local archive fixture disables background updates");
            var workspace = vm = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var inspector = new RightPanelTabs();
            var first = new InlineFileChip { File = new("selected.zip", archive, null, "", "DOC") };
            var second = new InlineFileChip { File = new("peer.zip", peer, null, "", "DOC") };
            var links = new StackPanel { Children = { first, second } };
            var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 1120, Height = 840, Content = host, DataContext = workspace };
            window.Show(); window.Activate(); Pump(150);

            var members = inspector.FindControl<ListBox>("InspectorArchiveMembers")!;
            var entryText = inspector.FindControl<SelectableTextBlock>("InspectorArchiveEntryText")!;
            var status = inspector.FindControl<TextBlock>("InspectorArchiveEntryStatus")!;
            Bitmap? MountedBitmap() => inspector.FindControl<Image>("InspectorArchiveEntryImage") is
                { IsEffectivelyVisible: true, Source: Bitmap image } ? image : null;

            Press((Button)first.Content!, "physical local ZIP chip");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == archive && workspace.HasInspectorArchive &&
                members.IsEffectivelyVisible && members.ItemCount == 6, "actual nested ZIP with five ordinary members");
            Select("folder/tall.png");
            WaitFor(() => workspace.SelectedInspectorArchiveEntry?.Path == "folder/tall.png" &&
                status.IsEffectivelyVisible && status.Text?.Contains("UTF-8", StringComparison.Ordinal) == true &&
                MountedBitmap() is null && workspace.InspectorArchiveEntryImage is null,
                "complete valid 1×2048 member falls back without an over-height native bitmap");
            Select("folder/plot.png");
            WaitFor(() => MountedBitmap() is not null, "actual selected PNG mounts");
            AssertPixel();
            var filter = inspector.FindControl<TextBox>("InspectorArchiveFilter")!;
            Require(filter.IsFocused || filter.Focus(), "the actual archive filter accepts keyboard text");
            WaitFor(() => filter.IsFocused, "the physical filter owns keyboard focus");
            window.KeyTextInput("readme");
            WaitFor(() => workspace.SelectedInspectorArchiveEntry is null && MountedBitmap() is null &&
                filter.Text == "readme", "typing into actual filter retires the exact selected bitmap");
            Select("folder/readme.txt");
            WaitFor(() => entryText.Text == "ordinary archived note" && MountedBitmap() is null,
                "filtered text entry still has its ordinary preview");
            Require(filter.IsFocused || filter.Focus(), "the mounted filter can clear its query");
            WaitFor(() => filter.IsFocused, "the physical filter owns keyboard focus");
            filter.SelectAll(); window.KeyTextInput(" ");
            WaitFor(() => filter.Text == " " && members.ItemCount == 6, "clearing filter restores all actual rows");
            Select("folder/plot.png");
            WaitFor(() => MountedBitmap() is not null, "reselect actual PNG after filter");
            workspace.ToggleRightPanelCommand.Execute(null);
            WaitFor(() => !workspace.IsRightPanelOpen && workspace.SelectedInspectorArchiveEntry is null &&
                MountedBitmap() is null, "hidden right panel retires the actual image and its selection");
            workspace.ToggleRightPanelCommand.Execute(null);
            WaitFor(() => workspace.IsRightPanelOpen && MountedBitmap() is null, "return does not revive retired image");
            // Synchronous property reentry retires a newly installed bitmap
            // before the original async selection method has returned.
            System.ComponentModel.PropertyChangedEventHandler? handler = null;
            handler = (_, args) =>
            {
                if (args.PropertyName != nameof(MainWindowViewModel.InspectorArchiveEntryImage) ||
                    workspace.InspectorArchiveEntryImage is null) return;
                workspace.PropertyChanged -= handler;
                workspace.SelectedInspectorArchiveRow = workspace.InspectorArchiveRows.Single(row => row.Path == "folder/readme.txt");
            };
            workspace.PropertyChanged += handler;
            Select("folder/plot.png");
            WaitFor(() => workspace.SelectedInspectorArchiveEntry?.Path == "folder/readme.txt" &&
                entryText.Text == "ordinary archived note" && MountedBitmap() is null &&
                workspace.InspectorArchiveEntryImage is null, "notification reentry preserves only the new exact text owner");
            workspace.PropertyChanged -= handler;
            Require(Immutable(), "actual filter, visibility and reentry do not mutate or extract sources");
            Console.WriteLine("native ZIP member PNG scope accepted: genuine tall PNG bounded fallback, physical filter, hidden/reopened panel, synchronous owner reentry and exact text sibling, archive bytes unchanged");

            bool Immutable() => File.ReadAllBytes(archive).SequenceEqual(bytes) &&
                File.ReadAllBytes(peer).SequenceEqual(peerBytes) &&
                Directory.EnumerateFileSystemEntries(root).ToHashSet().SetEquals([archive, peer]) &&
                store.GetThread(owner.ThreadId)!.Turns.Count == 0;

            void AssertPixel()
            {
                var bitmap = MountedBitmap()!;
                Require(bitmap.PixelSize is { Width: 2, Height: 3 }, "actual ordinary member retains 2x3 dimensions");
                using var encoded = new MemoryStream();
                bitmap.Save(encoded, PngBitmapEncoderOptions.Default);
                using var decoded = SKBitmap.Decode(encoded.ToArray());
                Require(decoded is not null && decoded.GetPixel(1, 1) == color, "actual ordinary member retains its exact native pixel");
            }

            void Select(string path)
            {
                Button? row = null;
                WaitFor(() => (row = members.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("archive-member-open") &&
                    AutomationProperties.GetAutomationId(button) == $"InspectorArchiveRow:{path}")) is not null,
                    "mounted exact archive member " + path);
                Press(row!, "physical selected member " + path);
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
                            { hit = point; return true; }
                    return false;
                }, reason);
                window!.MouseMove(hit!.Value); window.MouseDown(hit.Value, MouseButton.Left);
                window.MouseUp(hit.Value, MouseButton.Left); Pump(120);
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            fixture.Delete(recursive: true);
        }

        static byte[] MakeZip(params (string Name, byte[] Data)[] files)
        {
            using var memory = new MemoryStream();
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var (name, data) in files)
                {
                    using var member = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                    member.Write(data);
                }
            return memory.ToArray();
        }
    }
}
