using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen filePreviewGallery.test.ts:12, local two-image stage only.
    // Real owned SQLite draft, existing cached thumbnails and native menus;
    // never uploads, dispatches, accesses a provider or inspects user files.
    internal static void NativeDraftImageGallery()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("libercode-native-draft-gallery-");
        MainWindowViewModel? workspace = null;
        Window? owner = null;
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "draft.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:gallery", root.CreateSubdirectory("project").FullName);
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
            var home = store.CreateThread("gallery", "Fixture", "Own draft", selection);
            var peer = store.CreateThread(home.ProjectId, "Fixture", "Peer draft", selection);
            var aBytes = NativeDraftGalleryPng(31, 27, SKColors.Navy);
            var bBytes = NativeDraftGalleryPng(47, 29, SKColors.Orange);
            var cBytes = NativeDraftGalleryPng(19, 33, SKColors.Green);
            var a = Save("a.png", aBytes);
            var b = Save("b.png", bBytes);
            var c = Save("peer.png", cBytes);
            store.WriteComposerDraft(home.ThreadId, "own draft remains", attachments: [a, b]);
            store.WriteComposerDraft(peer.ThreadId, "peer draft remains", attachments: [c]);

            var vm = new MainWindowViewModel(store) { ActiveThread = home };
            workspace = vm;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(vm.Providers.Count == 0 && store.ReadSetting("providers.enableUpdateChecks") == "false" &&
                store.ReadSetting("providers.configured") == "[]" &&
                Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
                new[] { "GITHUB_TOKEN", "GH_TOKEN", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" }
                    .All(key => Environment.GetEnvironmentVariable(key) is null),
                "offline fixture preflight excludes configured providers, updates, Git transports and inherited credentials");
            Console.WriteLine("native draft gallery offline fixture preflight: no configured providers, update checks or Git transports");
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 900, Height = 620, Content = composer };
            owner = window;
            window.Show();
            window.Activate();
            Pump(170);

            var first = Thumbnail("a.png");
            var second = Thumbnail("b.png");
            var firstCard = (ComposerAttachment)first.DataContext!;
            var secondCard = (ComposerAttachment)second.DataContext!;
            var firstBitmap = Mounted(first);
            var secondBitmap = Mounted(second);
            Require(vm.Attachments.SequenceEqual([firstCard, secondCard]) &&
                !ReferenceEquals(firstBitmap, secondBitmap) &&
                firstBitmap.PixelSize == new PixelSize(31, 27) && secondBitmap.PixelSize == new PixelSize(47, 29),
                "two distinct owned actual draft cards mount the two exact cached images in draft order");

            Click(window, second);
            WaitFor(() => window.OwnedWindows.OfType<ImagePreviewWindow>().Any(item => item.IsVisible),
                "ordinary physical draft thumbnail click opens its existing single-image editor");
            var editor = window.OwnedWindows.OfType<ImagePreviewWindow>().Single(item => item.IsVisible);
            Require(editor.Title == "b.png" && editor.FindControl<Button>("DrawImageButton") is { IsEffectivelyVisible: true } &&
                editor.FindControl<ZoomImageCanvas>("Viewer")?.Source?.PixelSize == new PixelSize(47, 29),
                "ordinary draft click preserves the actual original full-resolution image and Draw action");
            editor.Close();
            WaitFor(() => !editor.IsVisible, "ordinary editor closes unchanged");
            Pump(100);

            var menu = OpenMenu(second);
            Require(menu.Items.OfType<MenuItem>().Any(item => item.IsEffectivelyVisible && item.IsEffectivelyEnabled &&
                    item.Header is "Copy image" or "复制图片") &&
                !window.OwnedWindows.OfType<ImagePreviewWindow>().Any(item => item.IsVisible),
                "existing actual right-click image menu and Copy image are present before any browse action");
            CheckDrafts();
            Console.WriteLine("native draft gallery preflight: two exact current draft cached thumbnails, ordinary single-image Draw editor and existing physical Copy image menu mounted; source and draft unchanged");

            var browse = menu.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == "BrowseDraftImages");
            if (browse is null || !browse.IsEffectivelyVisible)
                Console.WriteLine("native draft gallery old outcome: actual draft image menu has no current-draft group browse action");
            Require(browse is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds: { Width: > 0, Height: > 0 } },
                "native draft gallery red: right-clicking the second current draft image must offer a read-only group gallery");

            var popup = TopLevel.GetTopLevel(browse!)!;
            var at = browse!.TranslatePoint(new Point(browse.Bounds.Width / 2, browse.Bounds.Height / 2), popup)!.Value;
            popup.MouseMove(at);
            popup.MouseDown(at, MouseButton.Left);
            popup.MouseUp(at, MouseButton.Left);
            WaitFor(() => window.OwnedWindows.OfType<ImagePreviewWindow>().Count(item => item.IsVisible) == 1,
                "physical group browse opens exactly one owned native gallery");
            var gallery = window.OwnedWindows.OfType<ImagePreviewWindow>().Single(item => item.IsVisible);
            var viewer = gallery.FindControl<ZoomImageCanvas>("Viewer")!;
            var counter = gallery.FindControl<TextBlock>("ViewedGalleryCounter")!;
            CheckFrame(secondBitmap, "b.png", "2/2");
            gallery.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            gallery.KeyRelease(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            CheckFrame(firstBitmap, "a.png", "1/2");
            gallery.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            gallery.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            CheckFrame(secondBitmap, "b.png", "2/2");
            Require(!gallery.FindControl<Button>("DrawImageButton")!.IsVisible &&
                !gallery.FindControl<Button>("SaveImageButton")!.IsVisible &&
                !gallery.FindControl<Button>("CopyImageButton")!.IsVisible && viewer.ContextMenu is null,
                "group browse borrows only cached images and adds no edit, save or copy permission");
            CheckDrafts();

            vm.ActiveThread = peer;
            WaitFor(() => !gallery.IsVisible, "switching the exact draft owner retires the borrowed native gallery");
            var peerButton = Thumbnail("peer.png");
            Require(Mounted(peerButton).PixelSize == new PixelSize(19, 33), "peer mounts only its own cached thumbnail");
            var peerMenu = OpenMenu(peerButton);
            Require(!peerMenu.Items.OfType<MenuItem>().Any(item => item.Name == "BrowseDraftImages" && item.IsEffectivelyVisible),
                "single peer image cannot borrow prior draft frames");
            peerMenu.Close();
            CheckDrafts();
            Console.WriteLine("native draft gallery accepted: exact owned two-frame cached browse, original single editor and draft preserved, peer switch retires gallery without exposing old images");

            void CheckFrame(Bitmap image, string title, string position) => WaitFor(() =>
                ReferenceEquals(viewer.Source, image) && gallery.Title == title && counter.Text == position,
                "actual native gallery frame is the original selected cached bitmap in exact draft order");

            Button Thumbnail(string name)
            {
                Button? result = null;
                WaitFor(() => (result = composer.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.DataContext is ComposerAttachment card && card.Name == name &&
                    AutomationProperties.GetName(button) == name)) is { Bounds: { Width: > 0, Height: > 0 } },
                    "the actual owned draft thumbnail mounts: " + name);
                return result!;
            }

            Bitmap Mounted(Button button)
            {
                Bitmap? result = null;
                WaitFor(() => (result = button.GetVisualDescendants().OfType<Image>().Single().Source as Bitmap) is not null,
                    "the mounted thumbnail already holds its cached bitmap");
                Require(ReferenceEquals(result, ((ComposerAttachment)button.DataContext!).Preview),
                    "mounted and attachment-cached bitmap identities agree");
                return result!;
            }

            ContextMenu OpenMenu(Button button)
            {
                button.BringIntoView();
                Pump(100);
                var point = Center(button, window);
                Require(window.InputHitTest(point) is Visual target &&
                    (ReferenceEquals(target, button) || button.IsVisualAncestorOf(target)),
                    "the actual pointer hits the exact current owned draft thumbnail");
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                ContextMenu? result = null;
                WaitFor(() => (result = window.OpenedPopups.Select(p => p.Child).OfType<ContextMenu>()
                    .SingleOrDefault(candidate => candidate.IsOpen)) is not null,
                    "actual native draft image context menu opens");
                return result!;
            }

            void CheckDrafts()
            {
                Require(store.ReadFullComposerDraftState(home.ThreadId)!.Value.Body == "own draft remains" &&
                    store.ReadFullComposerDraftState(peer.ThreadId)!.Value.Body == "peer draft remains" &&
                    store.ReadFullComposerDraftState(home.ThreadId)!.Value.Attachments.SequenceEqual([a, b]) &&
                    store.ReadFullComposerDraftState(peer.ThreadId)!.Value.Attachments.SequenceEqual([c]) &&
                    File.ReadAllBytes(store.QueuedFiles.PathFor(a)).SequenceEqual(aBytes) &&
                    File.ReadAllBytes(store.QueuedFiles.PathFor(b)).SequenceEqual(bBytes) &&
                    File.ReadAllBytes(store.QueuedFiles.PathFor(c)).SequenceEqual(cBytes),
                    "original owned synthetic PNG bytes and durable draft attachment identities/order are untouched");
            }

            ComposerQueueAttachment Save(string name, byte[] bytes)
            {
                var item = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)), name, "image/png", bytes.Length);
                using var stream = new MemoryStream(bytes, writable: false);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                Task.Run(() => store.QueuedFiles.SaveAsync(item, stream, deadline.Token), deadline.Token).GetAwaiter().GetResult();
                return item;
            }
        }
        finally
        {
            if (owner is not null)
            {
                foreach (var child in owner.OwnedWindows.OfType<ImagePreviewWindow>().ToArray())
                    if (child.IsVisible) child.Close();
                owner.Close();
            }
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            root.Delete(recursive: true);
        }
    }

    private static byte[] NativeDraftGalleryPng(int width, int height, SKColor fill)
    {
        using var pixels = new SKBitmap(width, height);
        pixels.Erase(fill);
        using var encoded = pixels.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidOperationException("Fixture encoding failed.");
        return encoded.ToArray();
    }
}
