using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen wordsHast.test.ts:217. The real owned Markdown attachment
    // window is inert; native literal raw HTML and native code differ from
    // the browser's stripping/HTML language projection.
    internal static void NativeMarkdownAttachmentInertFrozen217()
    {
        const string frozen = "[a](https://x.dev) ![b](https://x.dev/i.png) `c` <img src=y>\n\n```mermaid\nA\n```";
        using var temp = new TempInspectorFindDirectory();
        var database = Path.Combine(temp.Root.FullName, "fixture.sqlite");
        using var db = new SqliteOrchestrationEngine(database);
        var content = Encoding.UTF8.GetBytes(frozen);
        var hash = Convert.ToHexString(SHA256.HashData(content));
        var root = temp.Root.CreateSubdirectory("attachments");
        var directory = root.CreateSubdirectory(hash);
        var path = Path.Combine(directory.FullName, "frozen.md");
        File.WriteAllBytes(path, content);
        var thread = db.CreateThread("inert-markdown-217", "Fixture", "Saved Markdown fixture", Selection);
        var attached = db.AppendTurn(thread.ThreadId, "Saved local Markdown", "Frozen inert fixture.", Selection,
            attachments: [new MessageAttachment("frozen.md", "text/markdown", path)]);
        var peer = db.CreateThread("inert-markdown-217", "Fixture", "Independent peer", Selection);
        db.AppendTurn(peer.ThreadId, "Other prompt", "Other reply.", Selection);
        db.WriteComposerDraft(thread.ThreadId, "Separate unsent draft.");
        db.WriteComposerDraft(peer.ThreadId, "Other unsent draft.");
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var initial = observer.GetThread(thread.ThreadId)!;
        var peerInitial = observer.GetThread(peer.ThreadId)!;
        var vm = new MainWindowViewModel(db, staticPreview: true) { ActiveThread = initial };
        vm.ActiveTurns[0] = new ChatTurnViewModel(initial.Turns.Single(), root.FullName);
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Content = timeline, Width = 1040, Height = 780 };
        Window? preview = null;
        try
        {
            window.Show(); window.Activate();
            Button? card = null;
            Point? cardPoint = null;
            WaitFor(() =>
            {
                card = timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    button.Classes.Contains("sentAttachment") && button.Classes.Contains("markdownAttachmentPreview") &&
                    button.DataContext is SentAttachmentViewModel { Name: "frozen.md" });
                cardPoint = card is null ? null : OwnedCenter(window, card);
                return cardPoint is not null;
            }, "actual saved attachment card owns exact ordinary local preview hit");
            Require(card is not null && cardPoint is { } && Intact(), "owned synthetic snapshot only, no changed durable owner or provider route");
            var hit = cardPoint!.Value;
            // The existing sent-attachment preview opens on a physical
            // double click. Neither the external-looking link nor image
            // in the fixture is clicked or handed to any navigation route.
            window.MouseMove(hit);
            window.MouseDown(hit, MouseButton.Left);
            window.MouseUp(hit, MouseButton.Left);
            window.MouseDown(hit, MouseButton.Left);
            window.MouseUp(hit, MouseButton.Left);
            WaitFor(() => (preview = window.OwnedWindows.SingleOrDefault(child =>
                child.IsVisible && child.Name == "MarkdownAttachmentPreview")) is { IsActive: true },
                "actual owned native Markdown preview opens for selected local snapshot");
            var body = Named<MarkdownBody>("AttachmentMarkdownBody");
            var source = Named<TextBox>("AttachmentMarkdownSource");
            var toggle = Named<Button>("MarkdownSourceToggle");
            WaitFor(() => Rendered(), "literal labels and native fenced text are actually mounted");
            Require(body.SourceText == frozen && body.IsEffectivelyVisible && !source.IsEffectivelyVisible &&
                source.IsReadOnly && source.Text == frozen && InertOnly() && Intact(),
                "saved Markdown link/image labels, inline code and Mermaid code remain inert, exact source and independent durable owner retained");
            Console.WriteLine("Native inert Markdown attachment preflight: real owned local card and mounted exact frozen labels/code, no external action.");
            ClickOwned(toggle);
            WaitFor(() => source.IsEffectivelyVisible && source.IsReadOnly && source.Text == frozen && !body.IsEffectivelyVisible,
                "physical native source toggle shows exact original readonly snapshot");
            Require(Intact(), "source view cannot replace the selected file or change either draft");
            ClickOwned(toggle);
            WaitFor(() => body.IsEffectivelyVisible && !source.IsEffectivelyVisible && Rendered() && InertOnly(),
                "physical return to rendered view keeps exact native inert projection");
            Require(body.SourceText == frozen && Intact() &&
                preview!.OwnedWindows.All(child => !child.IsVisible) && window.OwnedWindows.Count(child => child.IsVisible) == 1,
                "same renderer and exact readonly file, no child navigation or additional preview opened");
            preview!.Close(); preview = null;
            Pump(100);
            Require(window.OwnedWindows.All(child => !child.IsVisible) && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                Intact(), "closing only the selected attached preview preserves both conversations and exact file");
            Console.WriteLine("Native inert Markdown attachment accepted: exact frozen link/image labels and literal native HTML/Mermaid code, read-only source toggle and immutable local snapshot.");
        }
        finally
        {
            if (preview is { IsVisible: true }) preview.Close();
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.Invoke(vm, null);
        }

        bool Intact()
        {
            var current = observer.GetThread(thread.ThreadId)!;
            var other = observer.GetThread(peer.ThreadId)!;
            return File.ReadAllBytes(path).SequenceEqual(content) &&
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) == hash &&
                Directory.EnumerateFiles(root.FullName, "*", SearchOption.AllDirectories).SequenceEqual([path]) &&
                current.Turns.Count == 1 && current.Turns[0].TurnId == attached.TurnId &&
                current.Turns[0].AssistantMarkdown == initial.Turns[0].AssistantMarkdown &&
                current.Turns[0].Attachments is { Count: 1 } saved && saved[0].Name == "frozen.md" &&
                saved[0].MimeType == "text/markdown" && saved[0].FilePath == path &&
                other.Turns.Select(turn => (turn.TurnId, turn.AssistantMarkdown)).SequenceEqual(
                    peerInitial.Turns.Select(turn => (turn.TurnId, turn.AssistantMarkdown))) &&
                observer.ReadComposerDraft(thread.ThreadId) == "Separate unsent draft." &&
                observer.ReadComposerDraft(peer.ThreadId) == "Other unsent draft." && observer.ReadComposerQueue().Count == 0;
        }
        bool Rendered()
        {
            var current = Named<MarkdownBody>("AttachmentMarkdownBody");
            var prose = current.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(block =>
                block.IsEffectivelyVisible && block.IsArrangeValid && block.Bounds.Height > 0 && block.Classes.Contains("markdownProse"));
            if (prose?.Inlines is not { } inlines) return false;
            var words = inlines.OfType<Run>().Select(run => run.Text).ToArray();
            // Raw HTML is intentionally shown as literal native text, not
            // stripped as in T3 HAST and never interpreted as a DOM element.
            return string.Concat(words) == "a b  <img src=y>" && words.Contains("a") && words.Contains("b") &&
                !words.Any(text => text?.Contains("https://", StringComparison.Ordinal) == true) &&
                prose.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible &&
                    block.Classes.Contains("markdownInlineCodeText") && block.Text == "c") &&
                current.GetVisualDescendants().OfType<FindTextBlock>().Any(block => block.IsEffectivelyVisible &&
                    block.IsArrangeValid && block.Bounds.Height > 0 && block.Classes.Contains("markdownCodeText") &&
                    (block.Inlines is { Count: > 0 } runs ? string.Concat(runs.OfType<Run>().Select(run => run.Text)) : block.Text) == "A");
        }
        bool InertOnly()
        {
            var body = Named<MarkdownBody>("AttachmentMarkdownBody");
            return body.GetVisualDescendants().All(child => child is not Image && child is not InlineFileChip &&
                child.GetType().Name is not ("InlineLinkButton" or "ImagePreviewWindow") &&
                !child.GetType().Name.Contains("Mermaid", StringComparison.Ordinal) &&
                (child is not Button button || !button.IsEffectivelyVisible ||
                    button.Classes.Contains("markdownCodeCopy") || button.Classes.Contains("markdownCodeWrap")));
        }
        T Named<T>(string name) where T : Control => preview!.GetVisualDescendants().OfType<T>()
            .Single(control => control.Name == name);
        void ClickOwned(Button button)
        {
            Point? point = null;
            WaitFor(() => (point = OwnedCenter(preview!, button)) is not null,
                "actual native source toggle owns exact pointer hit");
            var modal = preview!;
            modal.MouseMove(point!.Value); modal.MouseDown(point.Value, MouseButton.Left); modal.MouseUp(point.Value, MouseButton.Left);
            Pump(110);
        }
        static Point? OwnedCenter(Window owner, Control control)
        {
            if (!owner.IsActive || !control.IsAttachedToVisualTree() || !control.IsArrangeValid ||
                !control.IsEffectivelyVisible || !control.IsEffectivelyEnabled ||
                control.Bounds.Width <= 0 || control.Bounds.Height <= 0 || !ReferenceEquals(TopLevel.GetTopLevel(control), owner)) return null;
            var center = Center(control, owner);
            return owner.InputHitTest(center) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)) ? center : null;
        }
    }
}
