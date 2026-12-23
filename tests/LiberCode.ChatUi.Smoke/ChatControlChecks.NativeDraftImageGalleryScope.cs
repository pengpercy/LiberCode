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
    internal static void NativeDraftImageGalleryScope()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("libercode-native-draft-gallery-scope-");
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
            var host = new Border { Child = composer };
            var window = new Window { Width = 900, Height = 620, Content = host };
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

            CheckDrafts();
            var staleMenu = OpenMenu(second);
            var staleBrowse = Browse(staleMenu);
            // The menu was physically opened. A same-draft move and inverse
            // move must invalidate that *offer*, even though final refs/order
            // are exactly the same again.
            vm.Attachments.Move(0, 1);
            vm.Attachments.Move(1, 0);
            Pump(150);
            Require(vm.Attachments.SequenceEqual([firstCard, secondCard]) && !staleBrowse.IsEnabled &&
                !window.OwnedWindows.OfType<ImagePreviewWindow>().Any(item => item.IsVisible),
                "a stale gallery menu may not re-arm after inverse same-owner reorder");
            if (staleMenu.IsOpen) staleMenu.Close();
            Pump(100);
            CheckDrafts();

            var hiddenMenu = OpenMenu(Thumbnail("b.png"));
            var hiddenOffer = Browse(hiddenMenu);
            host.IsVisible = false;
            Pump(120);
            Require(!hiddenOffer.IsEnabled && !window.OwnedWindows.OfType<ImagePreviewWindow>().Any(item => item.IsVisible),
                "hiding the exact mounted ancestor retires its pending offer");
            if (hiddenMenu.IsOpen) hiddenMenu.Close();
            host.IsVisible = true;
            Pump(120);

            var gallery = OpenGallery(Thumbnail("b.png"));
            CheckFrame(gallery, Mounted(Thumbnail("b.png")), "b.png", "2/2");
            // Simulate another owned draft update while the modal owner is
            // disabled. The observed collection, not the disabled window,
            // retires exactly this borrowed gallery.
            vm.Attachments.Remove(firstCard);
            WaitFor(() => !gallery.IsVisible, "same-owner removal retires the borrowed native gallery");
            Require(vm.Attachments.SequenceEqual([secondCard]), "only the intentional collection removal occurred");
            var singleMenu = OpenMenu(Thumbnail("b.png"));
            Require(!singleMenu.Items.OfType<MenuItem>().Any(item => item.Name == "BrowseDraftImages" &&
                item.IsEffectivelyVisible && item.IsEffectivelyEnabled), "one remaining image cannot borrow removed frames");
            singleMenu.Close();
            Pump(100);

            vm.Attachments.Insert(0, firstCard);
            var restored = OpenGallery(Thumbnail("a.png"));
            CheckFrame(restored, Mounted(Thumbnail("a.png")), "a.png", "1/2");
            vm.Attachments.Move(0, 1);
            WaitFor(() => !restored.IsVisible, "same-owner reorder retires the previous cached gallery");
            var reversed = OpenGallery(Thumbnail("a.png"));
            CheckFrame(reversed, Mounted(Thumbnail("a.png")), "a.png", "2/2");
            reversed.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            reversed.KeyRelease(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
            CheckFrame(reversed, Mounted(Thumbnail("b.png")), "b.png", "1/2");
            host.IsVisible = false;
            WaitFor(() => !reversed.IsVisible, "hiding the exact mounted ancestor retires its open gallery");
            host.IsVisible = true;
            Pump(120);
            var shownAgain = OpenGallery(Thumbnail("a.png"));
            CheckFrame(shownAgain, Mounted(Thumbnail("a.png")), "a.png", "2/2");
            shownAgain.Close();
            WaitFor(() => !shownAgain.IsVisible, "fresh gallery after ancestor restore closes normally");
            Pump(100);
            vm.Attachments.Move(1, 0);
            CheckDrafts();
            Console.WriteLine("native draft gallery scope accepted: stale inverse-reorder and hidden-ancestor offers refused, same-owner removal/reorder/hide retire gallery, fresh exact cached order and durable draft restored");

            MenuItem Browse(ContextMenu menu)
            {
                var item = menu.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == "BrowseDraftImages");
                Require(item is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds: { Width: > 0, Height: > 0 } },
                    "actual current draft physical menu offers the exact browse command");
                return item!;
            }

            ImagePreviewWindow OpenGallery(Button button)
            {
                var item = Browse(OpenMenu(button));
                var popup = TopLevel.GetTopLevel(item)!;
                var at = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
                popup.MouseMove(at);
                popup.MouseDown(at, MouseButton.Left);
                popup.MouseUp(at, MouseButton.Left);
                WaitFor(() => window.OwnedWindows.OfType<ImagePreviewWindow>().Count(item => item.IsVisible) == 1,
                    "fresh physical gallery menu opens one owned native dialog");
                return window.OwnedWindows.OfType<ImagePreviewWindow>().Single(item => item.IsVisible);
            }

            static void CheckFrame(ImagePreviewWindow gallery, Bitmap image, string title, string position) =>
                WaitFor(() => ReferenceEquals(gallery.FindControl<ZoomImageCanvas>("Viewer")?.Source, image) &&
                    gallery.Title == title && gallery.FindControl<TextBlock>("ViewedGalleryCounter")?.Text == position,
                    "fresh native read-only gallery selects the exact cached bitmap in current order");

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
                WaitFor(() => store.ReadFullComposerDraftState(home.ThreadId)!.Value.Body == "own draft remains" &&
                    store.ReadFullComposerDraftState(peer.ThreadId)!.Value.Body == "peer draft remains" &&
                    store.ReadFullComposerDraftState(home.ThreadId)!.Value.Attachments.SequenceEqual([a, b]) &&
                    store.ReadFullComposerDraftState(peer.ThreadId)!.Value.Attachments.SequenceEqual([c]),
                    "durable exact original draft identities and order return after the intentional fixture moves");
                Require(File.ReadAllBytes(store.QueuedFiles.PathFor(a)).SequenceEqual(aBytes) &&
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

}
