using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen messageImageSource.test.ts:109 passive literal PNG subset. The
    // actual upstream signature-only mock is intentionally not a valid image.
    internal static async Task NativeChatLiteralDataPng()
    {
        const string prefix = "data:image/png;base64,";
        const string pngA = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAAEUlEQVR4nGP4L6fxH4QZMBgAt4ENmaLin9cAAAAASUVORK5CYII=";
        const string pngB = "iVBORw0KGgoAAAANSUhEUgAAAAMAAAACCAYAAACddGYaAAAAEUlEQVR4nGOQ0/j/H4YZkDkApmQNmWP6DxEAAAAASUVORK5CYII=";
        const string oversized = "iVBORw0KGgoAAAANSUhEUgAAIAAAACAACAYAAAByqspZAAAAEUlEQVR4nGP4L6fxH4QZMBgAt4ENmaLin9cAAAAASUVORK5CYII=";
        const string draft = "Independent unsent draft";
        static string Line(string alt, string target) => $"![{alt}]({target})";
        var source = "Before literal images.\n\n" + Line("Inline PNG A", prefix + pngA) + "\n" +
            Line("Inline PNG B", prefix + pngB) + "\n" + Line("Over attempt", prefix + pngA) +
            "\n\nAfter literal images.";
        var badBytes = Convert.FromBase64String(pngA);
        badBytes[^1] ^= 1;
        var invalid = string.Join('\n', new[] { Line("Header only", prefix + "iVBORw0KGgo="),
            Line("Bad CRC", prefix + Convert.ToBase64String(badBytes)), Line("Over pixels", prefix + oversized),
            Line("SVG", "data:image/svg+xml,%3Csvg%2F%3E"), Line("HTML", "data:text/html,%3Ch1%3E"),
            Line("Fragment", prefix + pngA + "#icon"), Line("Remote", "https://example.invalid/noimage.png") });
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("native-chat-literal-png", "Fixture", "Inert images", Selection);
        var peer = engine.CreateThread("native-chat-literal-png", "Fixture", "Peer", Selection);
        var badThread = engine.CreateThread("native-chat-literal-png", "Fixture", "Refused images", Selection);
        var execution = new TurnExecutionInfo(Selection, null, null);
        var turn = engine.AppendTurn(thread.ThreadId, "Inert prompt", source, Selection, execution: execution);
        var badTurn = engine.AppendTurn(badThread.ThreadId, "Inert prompt", invalid, Selection, execution: execution);
        engine.AppendTurn(peer.ThreadId, "Peer prompt", "Independent text", Selection, execution: execution);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId), ComposerText = draft };
        var timeline = new MessagesTimeline { DataContext = vm };
        var host = new Window { Width = 1050, Height = 850, Content = timeline, DataContext = vm };
        var launched = new List<Uri>();
        ChatBrowserLink.SetLauncher(host, launched.Add);
        host.Show(); host.Activate();
        try
        {
            MarkdownBody? body = null;
            WaitFor(() => (body = Body(turn.TurnId)) is { IsEffectivelyVisible: true } && body.SourceText == source &&
                body.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text?.Contains("Inline PNG A", StringComparison.Ordinal) == true),
                "actual settled image Markdown and literal caption mount");
            var original = body!;
            var clipboard = host.Clipboard!;
            await clipboard.SetTextAsync("sentinel");
            Require(engine.GetThread(thread.ThreadId)?.Turns.Single().AssistantMarkdown == source &&
                vm.ComposerText == draft && launched.Count == 0 && await clipboard.TryGetTextAsync() == "sentinel",
                "raw received body, independent draft and clipboard remain exact");
            Console.WriteLine("native chat literal PNG preflight: exact settled assistant body and mounted literal captions, original raw source and draft untouched");
            Require(Images(original).Length == 2,
                "native chat literal PNG red: two admitted standalone literal PNGs must mount actual passive image controls");
            WaitFor(() => Images(original) is [{ Source: Bitmap }, { Source: Bitmap }] && Images(original).All(i =>
                i.IsEffectivelyVisible && i.Bounds.Width > 0 && i.Bounds.Height > 0),
                "both admitted literal images finish actual native decode and layout");
            var images = Images(original);
            Require(images.All(i => !i.IsHitTestVisible && !i.Focusable) &&
                !original.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible && button.Classes.Contains("assistantImage")) &&
                !original.GetVisualDescendants().OfType<InlineFileChip>().Any(chip => chip.IsEffectivelyVisible) &&
                original.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                    text.Text?.Contains("Over attempt", StringComparison.Ordinal) == true),
                "literal image slots have no action or local file route and excess candidate stays caption only");
            ExactPixels((Bitmap)images[0].Source!, pngA, 2, 3);
            ExactPixels((Bitmap)images[1].Source!, pngB, 3, 2);
            var copy = timeline.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.DataContext is ChatTurnViewModel row && row.Record.TurnId == turn.TurnId &&
                button.Content is SymbolIcon { IconKey: "CopyMessageIcon" } &&
                button.FindAncestorOfType<StackPanel>() is { } actions && actions.Classes.Contains("assistantActions"));
            copy.BringIntoView(); Pump(150);
            var point = Center(copy, host);
            host.MouseMove(point); Pump(80);
            Require(Center(copy, host) == point && host.InputHitTest(point) is Visual hit &&
                (ReferenceEquals(hit, copy) || copy.IsVisualAncestorOf(hit)), "actual exact completed reply copy button owns physical hit");
            host.MouseDown(point, MouseButton.Left); host.MouseUp(point, MouseButton.Left); Pump(160);
            Require(await clipboard.TryGetTextAsync() == source && launched.Count == 0 &&
                engine.GetThread(thread.ThreadId)?.Turns.Single().AssistantMarkdown == source && vm.ComposerText == draft,
                "actual copy retains exact original authored Base64 Markdown and does not change source/draft");

            var owner = original.Turn!;
            var oldRecord = owner.Record;
            var replacement = oldRecord with { WorkedDurationLabel = "Refreshed metadata" };
            Require(!ReferenceEquals(replacement, oldRecord) && replacement != oldRecord &&
                replacement.AssistantMarkdown == source && oldRecord.AssistantMarkdown == source,
                "same Markdown history metadata refresh has a distinct changed generation");
            // Actual same-thread history revision uses GetTurnModel to reuse
            // the mounted model and Complete the newly revised record.
            vm.ActiveThread = vm.ActiveThread! with { Turns = [replacement] };
            Require(ReferenceEquals(vm.ActiveTurns.Single(), owner) && ReferenceEquals(owner.Record, replacement),
                "actual history revision reused the existing mounted turn model");
            Require(images.All(image => image.Source is null), "record replacement immediately retires stale pixel owners");
            WaitFor(() => Body(turn.TurnId) is { } refreshed && ReferenceEquals(refreshed.Turn, owner) &&
                ReferenceEquals(owner.Record, replacement) && refreshed.SourceText == source &&
                Images(refreshed) is [{ Source: Bitmap }, { Source: Bitmap }] &&
                Images(refreshed).All(image => !images.Contains(image)),
                "existing mounted same-source owner refreshes new record generation without stale publication");
            var replacedImages = Images(Body(turn.TurnId)!);
            ExactPixels((Bitmap)replacedImages[0].Source!, pngA, 2, 3);
            ExactPixels((Bitmap)replacedImages[1].Source!, pngB, 3, 2);

            vm.ActiveThread = engine.GetThread(peer.ThreadId);
            WaitFor(() => vm.ActiveThread?.ThreadId == peer.ThreadId && Body(turn.TurnId) is null &&
                images.Concat(replacedImages).All(image => image.Source is null), "switching exact peer retires both old bitmap owners");
            vm.ActiveThread = engine.GetThread(badThread.ThreadId);
            WaitFor(() => Body(badTurn.TurnId) is { IsEffectivelyVisible: true } bad && bad.SourceText == invalid &&
                bad.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text?.Contains("Bad CRC", StringComparison.Ordinal) == true),
                "actual refused media body mounts its existing captions");
            Pump(450);
            Require(Images(Body(badTurn.TurnId)!).All(image => image.Source is null) && launched.Count == 0 &&
                engine.GetThread(badThread.ThreadId)?.Turns.Single().AssistantMarkdown == invalid,
                "actual malformed/nonmedia body creates no native admitted slot or source mutation");
            vm.ActiveThread = engine.GetThread(thread.ThreadId);
            WaitFor(() => Body(turn.TurnId) is { } restored && Images(restored) is [{ Source: Bitmap }, { Source: Bitmap }],
                "reopen exact settled reply creates new owned native images, never publishes the retired source");
            var reopened = Images(Body(turn.TurnId)!);
            Require(reopened.All(image => !images.Concat(replacedImages).Contains(image)) && images.Concat(replacedImages).All(image => image.Source is null) &&
                engine.GetThread(thread.ThreadId)?.Turns.Single().AssistantMarkdown == source && launched.Count == 0,
                "reopen from exact source is passive; retired bitmap references remain retired");

            // Verify the actual production parser independently of presentation.
            var parser = typeof(StaticHtmlDocument).Assembly.GetType("LiberCode.Core.Preview.ChatLiteralDataPng", true)!
                .GetMethod("Prepare", BindingFlags.Static | BindingFlags.Public)!;
            foreach (var candidate in new[] { prefix + "iVBORw0KGgo=", prefix + Convert.ToBase64String(badBytes),
                prefix + oversized, prefix + pngA + "#icon", prefix + pngA.Insert(8, " "),
                prefix + pngA.Insert(8, "%"), prefix + new string('A', 16388),
                "data:image/svg+xml,%3Csvg%2F%3E", "data:text/html,%3Ch1%3E" })
                Require(parser.Invoke(null, [candidate, CancellationToken.None]) is null, "production literal admission refuses malformed and unsupported data URI");
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm, null);
            Require(reopened.All(image => image.Source is null),
                "closing orchestration immediately retires current passive bitmap owners");
            Console.WriteLine("native chat literal PNG accepted: exact passive standalone pixels, body attempt bound, malformed media refusal, physical raw copy, exact record refresh and retired peer/closing owners");
        }
        finally { host.Close(); }

        MarkdownBody? Body(string id) => timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(control =>
            control.Name == "SettledAssistantMessage" && control.IsEffectivelyVisible &&
            control.Turn?.Record.TurnId == id);
        static Image[] Images(MarkdownBody body) => body.GetVisualDescendants().OfType<Image>()
            .Where(image => image.Classes.Contains("chatLiteralDataPng")).ToArray();
        static void ExactPixels(Bitmap actual, string expectedBase64, int width, int height)
        {
            using var expected = SKBitmap.Decode(Convert.FromBase64String(expectedBase64));
            using var stream = new MemoryStream();
            actual.Save(stream, PngBitmapEncoderOptions.Default);
            using var observed = SKBitmap.Decode(stream.ToArray());
            Require(actual.PixelSize.Width == width && actual.PixelSize.Height == height &&
                expected is not null && observed is not null && Enumerable.Range(0, width * height)
                    .All(i => expected.GetPixel(i % width, i / width) == observed.GetPixel(i % width, i / width)),
                "actual canonical native bitmap keeps every admitted original color pixel");
        }
    }
}
