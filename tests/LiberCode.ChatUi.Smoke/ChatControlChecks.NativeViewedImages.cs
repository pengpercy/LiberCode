using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // MessagesTimeline.logic.test.ts:1058. Replay local Codex notifications only.
    internal static void NativeViewedImages(bool openGallery = false)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("libercode-viewed-images-");
        Window? window = null;
        try
        {
            var sidebar = Snapshot("sidebar.png", 31);
            var topbar = Snapshot("topbar.png", 85);
            var rejected = Snapshot("rejected.png", 160);
            var other = Snapshot("sidebar.png", 120);
            MessageAttachment[] sent = [topbar, rejected, sidebar];
            var request = new ProviderTurnRequest(root.FullName, "Show me the mockups", Selection, RuntimeMode.Auto,
                InteractionMode.Default, Attachments: sent, ConversationOwnerId: "owner", CodexThreadReuseScope: "scope");
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("fixture", "Fixture", "Viewed attachments", Selection);
            var vm = CreateT3UiWorkspace(engine, thread);
            var turn = new ChatTurnViewModel(new("turn", request.Prompt, "", "Codex", "Fixture", "", Time, [], [], sent,
                Execution: new(Selection, null, null, Status: ThreadStatus.Running)), root.FullName) { IsLive = true };
            vm.ActiveTurns.Add(turn);
            var type = typeof(CodexCliDriver).Assembly.GetType("LiberCode.Providers.CodexViewedImages");
            var tracker = type is null ? null : Activator.CreateInstance(type, nonPublic: true);
            var observed = type?.GetMethod("Observe", hidden);
            var present = typeof(ChatTurnViewModel).GetMethod("ObserveViewedImage", hidden);
            var project = typeof(CodexCliDriver).GetMethod("ProjectNotification", BindingFlags.Static | BindingFlags.NonPublic)!;
            var projection = new ToolActivityProjection();
            var activities = new List<TurnActivityItem>();
            var timeline = new MessagesTimeline { DataContext = vm };
            window = new Window { Width = 1080, Height = 920, Content = timeline };
            window.Show();
            Pump(275);
            var original = timeline.GetVisualDescendants().OfType<SentAttachmentCard>()
                .Where(card => card.IsEffectivelyVisible).Select(card => (SentAttachmentViewModel)card.DataContext!).ToArray();
            Require(original.Length == 3 && original.All(card => card.Preview is not null) &&
                original[0].Name == topbar.Name && original[2].Name == sidebar.Name,
                "three sent snapshots already have ordinary rendered thumbnails in submission order");

            if (openGallery)
            {
                CheckSentGallery();
                Replay("gallery-first", topbar.FilePath);
                Replay("gallery-second", rejected.FilePath);
                Replay("gallery-third", sidebar.FilePath);
                Pump(350);
                var thumbs = Visible();
                Require(thumbs.Length == 3 && turn.ViewedImages.Count == 3 &&
                    thumbs.Select(image => image.Source).SequenceEqual(original.Select(card => card.CachedPreview)),
                    "the actual work log mounts three already viewed owned previews in order");
                Console.WriteLine("W1088 native preflight: all three owned viewed thumbnails are mounted in order.");
                var middle = thumbs[1];
                Require(middle.TranslatePoint(new Point(middle.Bounds.Width / 2, middle.Bounds.Height / 2), window) is not null,
                    "the actual second viewed thumbnail has a pointer location");
                var at = middle.TranslatePoint(new Point(middle.Bounds.Width / 2, middle.Bounds.Height / 2), window)!.Value;
                window.MouseMove(at);
                window.MouseDown(at, MouseButton.Left);
                window.MouseUp(at, MouseButton.Left);
                WaitFor(() => window.OwnedWindows.OfType<ImagePreviewWindow>().Count(item => item.IsVisible) == 1,
                    "W1088 red: clicking the middle viewed image must open its owned ordered gallery.");
                var gallery = window.OwnedWindows.OfType<ImagePreviewWindow>().Single(item => item.IsVisible);
                try
                {
                    var viewer = gallery.FindControl<ZoomImageCanvas>("Viewer")!;
                    var counter = gallery.FindControl<TextBlock>("ViewedGalleryCounter")!;
                    void OnImage(int i)
                    {
                        Require(ReferenceEquals(viewer.Source, original[i].CachedPreview) &&
                            counter.Text == $"{i + 1}/3" && gallery.Title == original[i].Name &&
                            window.OwnedWindows.OfType<ImagePreviewWindow>().Count(item => item.IsVisible) == 1,
                            "one owner-bound gallery displays the exact cached image and gallery index");
                    }
                    OnImage(1);
                    Click(gallery, gallery.FindControl<Button>("PreviousViewedGalleryImage")!);
                    OnImage(0);
                    Click(gallery, gallery.FindControl<Button>("NextViewedGalleryImage")!);
                    OnImage(1);
                    Click(gallery, gallery.FindControl<Button>("NextViewedGalleryImage")!);
                    OnImage(2);
                    Require(!gallery.FindControl<Button>("CopyImageButton")!.IsVisible &&
                        !gallery.FindControl<Button>("SaveImageButton")!.IsVisible && viewer.ContextMenu is null,
                        "viewed gallery stays read-only and does not expose file actions");
                    Console.WriteLine("Native viewed gallery: one owned window, middle index and ordered cached images verified.");
                }
                finally { gallery.Close(); }
                var ownedAgain = OpenSentGallery();
                var otherConversation = engine.CreateThread(thread.ProjectId, thread.ProjectName, "Unaffiliated conversation", Selection);
                var singleRecord = engine.AppendTurn(otherConversation.ThreadId, "One separately sent image", "", Selection,
                    attachments: [other], execution: new(Selection, null, null, Status: ThreadStatus.Completed));
                vm.ActiveThread = engine.GetThread(otherConversation.ThreadId)!;
                WaitFor(() => !ownedAgain.IsVisible && vm.ActiveThread?.ThreadId == otherConversation.ThreadId &&
                    vm.ActiveTurns.Count == 1 && vm.ActiveTurns[0].Record.TurnId == singleRecord.TurnId,
                    "navigating to a different conversation closes the previous sent-message gallery");
                var single = new ChatTurnViewModel(singleRecord, root.FullName);
                vm.ActiveTurns[0] = single;
                CheckSingleSentImage(single);
                return;
            }

            Replay("before", "", "webSearch");
            Replay("read-sidebar", sidebar.FilePath);
            Replay("read-notes", "notes.md", "webSearch");
            Replay("read-failed", rejected.FilePath, status: "failed");
            Replay("read-again", sidebar.FilePath);
            Replay("read-foreign", other.FilePath);
            Replay("read-stale", rejected.FilePath, turnId: "previous");
            Replay("read-unowned", rejected.FilePath, owns: false);
            Replay("read-url", "https://example.invalid/mock.png");
            Replay("generate", rejected.FilePath, "imageGeneration");
            Replay("read-topbar", topbar.FilePath);
            Pump(275);
            var header = GroupHeader();
            Require(header.DataContext is TurnActivityGroupViewModel { IsExpanded: false } && turn.ShowWorkDetails,
                "the live timeline has one actual collapsed group");
            Require(Visible().Length == 2, "the live collapsed group must show exactly two successfully viewed snapshots");
            Check();
            Click(window, header, 330);
            Require(GroupHeader().DataContext is TurnActivityGroupViewModel { IsExpanded: true }, "the tool group opens");
            Check();
            Click(window, GroupHeader(), 330);
            Check();

            const string final = "Here are both layouts";
            var saved = engine.AppendTurn(thread.ThreadId, request.Prompt, final, Selection, activities, attachments: sent,
                execution: new(Selection, null, null), workLog: new(Time, 800, [], final));
            typeof(ChatTurnViewModel).GetMethod("Complete", hidden)!.Invoke(turn, [saved]);
            Pump(370);
            Require(turn.ShowWorkHeader && !turn.ShowWorkDetails && Visible().Length == 0,
                "the settled outer turn fold hides viewed snapshots");
            Click(window, VisibleWorkHeader(timeline), 360);
            Require(turn.ShowWorkDetails && GroupHeader().DataContext is TurnActivityGroupViewModel { IsExpanded: false },
                "opening the turn leaves the inner group folded");
            Check();
            Click(window, VisibleWorkHeader(timeline), 360);
            Require(Visible().Length == 0 && turn.GeneratedImages.Count == 0 && saved.ReferencedFiles.Count == 0 &&
                saved.Attachments!.SequenceEqual(sent) && saved.Activities.Count == 4 &&
                saved.Activities.All(a => a.GeneratedImage is null && a.ChangedFiles is null && a.CommandOutput is null &&
                    !a.Title.Contains(root.FullName, StringComparison.Ordinal) && !a.Detail.Contains(root.FullName, StringComparison.Ordinal)),
                "view receipts neither grant files nor add a path, generated image or copied attachment to history");

            Button GroupHeader() => timeline.GetVisualDescendants().OfType<Button>()
                .Single(x => x.IsEffectivelyVisible && x.Classes.Contains("workGroupHeader"));
            Image[] Visible() => timeline.GetVisualDescendants().OfType<Image>()
                .Where(image => image.Classes.Contains("viewedImage") && image.IsEffectivelyVisible).ToArray();
            void Check()
            {
                var images = Visible();
                Require(images.Length == 2 && ReferenceEquals(images[0].Source, original[2].Preview) &&
                    ReferenceEquals(images[1].Source, original[0].Preview) && images.All(image =>
                        image.Bounds.Height > 0 && !image.IsHitTestVisible &&
                        image.GetVisualAncestors().OfType<Button>().Single().Classes.Contains("viewedImageButton")),
                    "only the two cached user bitmaps appear, once each in view order with only the read-only gallery action");
            }

            void CheckSentGallery()
            {
                var gallery = OpenSentGallery();
                try
                {
                    var viewer = gallery.FindControl<ZoomImageCanvas>("Viewer")!;
                    var counter = gallery.FindControl<TextBlock>("ViewedGalleryCounter")!;
                    CheckFrame(1);
                    KeyStroke(Key.Left, PhysicalKey.ArrowLeft);
                    CheckFrame(0);
                    KeyStroke(Key.Right, PhysicalKey.ArrowRight);
                    CheckFrame(1);
                    KeyStroke(Key.Right, PhysicalKey.ArrowRight);
                    CheckFrame(2);
                    Require(!gallery.FindControl<Button>("SaveImageButton")!.IsVisible &&
                        !gallery.FindControl<Button>("CopyImageButton")!.IsVisible && viewer.ContextMenu is null,
                        "the sent gallery displays only cached images and has no save/copy actions");
                    KeyStroke(Key.Escape, PhysicalKey.Escape);
                    WaitFor(() => !gallery.IsVisible && ReferenceEquals(vm.ActiveTurns.Single(), turn),
                        "Escape closes only the sent-message gallery without altering the active message");

                    void CheckFrame(int index) => WaitFor(() =>
                        ReferenceEquals(viewer.Source, original[index].CachedPreview) &&
                        counter.Text == $"{index + 1}/{original.Length}" && gallery.Title == original[index].Name &&
                        window!.OwnedWindows.OfType<ImagePreviewWindow>().Count(child => child.IsVisible) == 1,
                        "the exact cached sent image, title and index match the physical keyboard step");

                    void KeyStroke(Key key, PhysicalKey physical)
                    {
                        gallery.KeyPress(key, RawInputModifiers.None, physical, null);
                        if (gallery.IsVisible) gallery.KeyRelease(key, RawInputModifiers.None, physical, null);
                    }
                }
                finally { if (gallery.IsVisible) gallery.Close(); }
            }

            ImagePreviewWindow OpenSentGallery()
            {
                var button = timeline.GetVisualDescendants().OfType<Button>().Single(candidate =>
                    candidate.IsEffectivelyVisible && candidate.Classes.Contains("sentAttachment") &&
                    ReferenceEquals(candidate.DataContext, original[1]));
                button.BringIntoView();
                Pump(100);
                var at = Center(button, window!);
                Require(window!.InputHitTest(at) is Visual target &&
                    (ReferenceEquals(target, button) || button.IsVisualAncestorOf(target)),
                    "the real mouse target is the second cached sent attachment");
                window.MouseMove(at);
                window.MouseDown(at, MouseButton.Right);
                window.MouseUp(at, MouseButton.Right);
                MenuItem? action = null;
                WaitFor(() => (action = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .Where(menu => menu.IsOpen).SelectMany(menu => menu.Items.OfType<MenuItem>())
                    .SingleOrDefault(item => item.Name == "BrowseSentMessageImages")) is
                        { IsEffectivelyEnabled: true, IsEffectivelyVisible: true, Bounds: { Width: > 0, Height: > 0 } },
                    "native sent image gallery red: right-clicking the second owned thumbnail offers browse images in this message");
                Require(!window.OwnedWindows.OfType<ImagePreviewWindow>().Any(child => child.IsVisible),
                    "opening the context menu alone does not open any gallery");
                var popup = TopLevel.GetTopLevel(action!)!;
                var hit = action!.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)!.Value;
                popup.MouseMove(hit);
                popup.MouseDown(hit, MouseButton.Left);
                popup.MouseUp(hit, MouseButton.Left);
                WaitFor(() => window.OwnedWindows.OfType<ImagePreviewWindow>().Count(child => child.IsVisible) == 1,
                    "the physical context action opens exactly one owned image preview window");
                return window.OwnedWindows.OfType<ImagePreviewWindow>().Single(child => child.IsVisible);
            }

            void CheckSingleSentImage(ChatTurnViewModel single)
            {
                var card = single.MessageAttachments.Single();
                Button? button = null;
                WaitFor(() => (button = timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(candidate =>
                    candidate.IsEffectivelyVisible && candidate.Classes.Contains("sentAttachment") &&
                    ReferenceEquals(candidate.DataContext, card))) is { Bounds: { Width: > 0, Height: > 0 } } &&
                    card.CachedPreview is not null,
                    "the separate saved message mounts exactly one real cached sent thumbnail");
                var at = Center(button!, window!);
                Require(window!.InputHitTest(at) is Visual hit &&
                    (ReferenceEquals(hit, button) || button!.IsVisualAncestorOf(hit)),
                    "the real mouse target is the single image's sent button");
                window.MouseMove(at);
                window.MouseDown(at, MouseButton.Right);
                window.MouseUp(at, MouseButton.Right);
                ContextMenu? menu = null;
                WaitFor(() => (menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .SingleOrDefault(candidate => candidate.IsOpen))?.Items.OfType<MenuItem>().Any(item =>
                        item.IsEffectivelyVisible && item.IsEffectivelyEnabled && item.Header is "Copy image" or "复制图片") == true,
                    "the original Copy Image action is present in the real one-image context menu");
                Require(!menu!.Items.OfType<MenuItem>().Any(item =>
                        item.Name == "BrowseSentMessageImages" && item.IsEffectivelyVisible) &&
                    !window.OwnedWindows.OfType<ImagePreviewWindow>().Any(child => child.IsVisible),
                    "one cached image does not offer Browse or borrow frames from the former conversation");
                menu!.Close();
            }

            void Replay(string id, string path, string kind = "imageView", string? status = null, string turnId = "one", bool owns = true)
            {
                var state = status is null ? "" : $",\"status\":\"{status}\"";
                using var json = JsonDocument.Parse($$"""
                    {"method":"item/completed","params":{"threadId":"local","turnId":"{{turnId}}",
                      "item":{"id":"{{id}}","type":"{{kind}}","path":"{{JsonEncodedText.Encode(path)}}"{{state}} } } }
                    """);
                var frame = json.RootElement;
                var receipt = observed?.Invoke(tracker, [frame, request, "local", "one", owns]);
                var projected = receipt ?? project.Invoke(null, ["item/completed", frame.GetProperty("params"), new HashSet<string>()]);
                if (projected is not ProviderStreamEvent evt) return;
                var row = new TurnActivityItem("local-" + evt.ActivityId, evt.Activity ?? ToolActivityProjection.Classify(evt.ToolName),
                    evt.ToolDisplayName ?? evt.ToolName ?? evt.Text, evt.Text, Time);
                if (projection.Apply(activities, row, evt.ActivityId, evt.ToolName, completed: true))
                    typeof(ChatTurnViewModel).GetMethod("SetLiveActivities", hidden)!.Invoke(turn, [activities]);
                present?.Invoke(turn, [projection, evt, sent, "one"]);
            }
        }
        finally { window?.Close(); root.Delete(recursive: true); }

        MessageAttachment Snapshot(string name, byte red)
        {
            using var bitmap = new SKBitmap(4, 3);
            bitmap.Erase(new SKColor(red, 75, 130));
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            var bytes = png.ToArray();
            using var input = new MemoryStream(bytes);
            var descriptor = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)), name, "image/png", bytes.Length);
            return Task.Run(() => SentAttachmentStore.PersistAsync(root.FullName, descriptor, input, CancellationToken.None))
                .GetAwaiter().GetResult();
        }
    }
}
