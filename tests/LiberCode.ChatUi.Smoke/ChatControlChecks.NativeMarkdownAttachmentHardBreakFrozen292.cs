using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen wordsHast.test.ts:292 first vector. The HTML vector remains
    // literal native text; this is not a browser parser or source edit.
    internal static void NativeMarkdownAttachmentHardBreakFrozen292()
    {
        const string frozen = "Hard  \nbreak and a\\\nbackslash";
        const string expected = "Hard\nbreak and a\nbackslash";
        const string oldDisplay = "Hard\nbreak and a\\\nbackslash";
        const string html = "First<br>Second\nThird";
        const string contrast = "Literal mid\\slash\nContinues\n\nDouble\\\\\nFollowing\n\nTriple\\\\\\\nContinues\n\nFinal\\\n\n```text\nFence\\\nContinue\n```";
        var inputs = new[] { (Name: "frozen.md", Text: frozen), (Name: "html.md", Text: html), (Name: "contrast.md", Text: contrast) };
        using var temp = new TempInspectorFindDirectory();
        using var db = new SqliteOrchestrationEngine(Path.Combine(temp.Root.FullName, "fixture.sqlite"));
        var root = temp.Root.CreateSubdirectory("attachments");
        var files = inputs.Select(item =>
        {
            var bytes = Encoding.UTF8.GetBytes(item.Text);
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            var path = Path.Combine(root.CreateSubdirectory(hash).FullName, item.Name);
            File.WriteAllBytes(path, bytes);
            return (item.Name, item.Text, Bytes: bytes, Hash: hash, Path: path);
        }).ToArray();
        var thread = db.CreateThread("attachment-hardbreak-292", "Fixture", "Saved Markdown", Selection);
        var attached = db.AppendTurn(thread.ThreadId, "Saved local fixtures", "Frozen answer.", Selection,
            attachments: files.Select(item => new MessageAttachment(item.Name, "text/markdown", item.Path)).ToArray());
        var peer = db.CreateThread("attachment-hardbreak-292", "Fixture", "Other owner", Selection);
        db.AppendTurn(peer.ThreadId, "Other prompt", "Other reply.", Selection);
        db.WriteComposerDraft(thread.ThreadId, "Independent draft");
        db.WriteComposerDraft(peer.ThreadId, "Other draft");
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(temp.Root.FullName, "fixture.sqlite"));
        var initial = observer.GetThread(thread.ThreadId)!;
        var peerInitial = observer.GetThread(peer.ThreadId)!;
        var vm = new MainWindowViewModel(db, staticPreview: true) { ActiveThread = initial };
        vm.ActiveTurns[0] = new ChatTurnViewModel(initial.Turns.Single(), root.FullName);
        var timeline = new MessagesTimeline { DataContext = vm };
        var owner = new Window { Width = 1120, Height = 835, Content = timeline };
        Window? preview = null;
        try
        {
            owner.Show(); owner.Activate();
            Open("frozen.md", frozen);
            var body = Body();
            var prose = Prose();
            Require(prose.Length == 1 && sourceExact(frozen) && Intact(), "actual one mounted owned ordinary prose block, exact independent source");
            var block = prose.Single();
            var actual = Text(block);
            Console.WriteLine("Native attachment hard-break preflight: actual owned frozen source and single mounted readonly paragraph, independent local file/drafts intact.");
            if (actual == oldDisplay && sourceExact(frozen) && Intact())
                Console.WriteLine("Native attachment hard-break OLD red: actual mounted ordinary paragraph exposes the single trailing backslash.");
            Require(actual == expected, "native attachment hard-break red: remove only the authored trailing marker while keeping both displayed line boundaries");
            var query = Named<TextBox>("MarkdownFileFind");
            var count = Named<TextBlock>("MarkdownFindCount");
            var toggle = Named<Button>("MarkdownSourceToggle");
            // Actual top-level focus is owned by the selected native modal.
            Click(toggle);
            WaitFor(() => Named<TextBox>("AttachmentMarkdownSource").IsEffectivelyVisible && sourceExact(frozen) && !body.IsEffectivelyVisible,
                "actual readonly source shows exact unmodified frozen syntax");
            Click(toggle);
            WaitFor(() => body.IsEffectivelyVisible && !Named<TextBox>("AttachmentMarkdownSource").IsEffectivelyVisible && toggle.IsFocused,
                "actual return to rendered mode restores focus");
            var mod = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(key => key.Key == Key.C)
                .KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Press(Key.F, PhysicalKey.F, mod);
            WaitFor(() => query.IsEffectivelyVisible && query.IsFocused, "actual attachment-local Find field owns focus");
            preview!.KeyTextInput("backslash");
            WaitFor(() => count.Text == "1/1" && body.FindQuery == "backslash" &&
                FindCount(body) == 1 && FindOccurrence(body) is { } match &&
                ReferenceEquals(match.Text, block) && match.Bounds.Height > 0,
                "actual native Find indexes displayed continuation in the same mounted paragraph");
            Require(FindSpans(block).SequenceEqual([(expected.IndexOf("backslash", StringComparison.Ordinal), "backslash".Length)]) &&
                Text(block) == expected && sourceExact(frozen) && Intact(),
                "exact displayed Find offset excludes omitted Markdown hard-break marker and retains raw source separately");
            Press(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None);
            WaitFor(() => !query.IsEffectivelyVisible && string.IsNullOrEmpty(body.FindQuery) && FindSpans(block).Length == 0,
                "physical Escape clears actual scoped highlights");
            ClickText(block);
            Require(block.IsFocused && ReferenceEquals(preview!.FocusManager?.GetFocusedElement(), block),
                "actual mounted plain paragraph owns native selection/copy");
            Press(Key.A, PhysicalKey.A, mod);
            var clipboard = preview!.Clipboard!;
            clipboard.SetTextAsync("before hard-break fixture copy").GetAwaiter().GetResult();
            Press(Key.C, PhysicalKey.C, mod);
            WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == expected,
                "actual native copy selects exact displayed hard-break text with both line boundaries");
            Require(sourceExact(frozen) && Intact(), "rendering, Find and displayed copy cannot edit exact owned snapshot or drafts");
            Console.WriteLine("Native attachment hard-break copy/Find: actual displayed LF text and exact match offset, original source preserved.");
            ClosePreview();

            // T3's second raw HTML input remains literal and inert; never
            // activate a DOM parser or a browser route.
            Open("html.md", html);
            Require(Prose().Select(Text).SequenceEqual([html]) && sourceExact(html) && Intact(),
                "raw HTML break remains literal and existing LF unchanged");
            ClosePreview();
            Open("contrast.md", contrast);
            Require(Prose().Select(Text).SequenceEqual([
                "Literal mid\\slash\nContinues", "Double\\\\\nFollowing",
                "Triple\\\\\nContinues", "Final\\"
            ]) && Body().GetVisualDescendants().OfType<FindTextBlock>().Any(block =>
                block.IsEffectivelyVisible && block.Classes.Contains("markdownCodeText") && Text(block) == "Fence\\\nContinue") &&
                sourceExact(contrast) && Intact(), "mid-line and paired/final slash and code fence stay literal; odd terminal triple loses exactly one marker only");
            ClosePreview();
            Require(vm.ActiveThread?.ThreadId == thread.ThreadId && Intact() && owner.OwnedWindows.All(child => !child.IsVisible),
                "all owned preview visits retire without a persistent write or new window");
            Console.WriteLine("Native attachment hard-break accepted: frozen ordinary LF, exact raw readonly source, literal HTML, paired/mid/final/fenced controls and one odd marker removal.");
        }
        finally
        {
            if (preview is { IsVisible: true }) preview.Close();
            owner.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.Invoke(vm, null);
        }

        bool Intact()
        {
            var actual = observer.GetThread(thread.ThreadId)!;
            var other = observer.GetThread(peer.ThreadId)!;
            return files.All(item => File.ReadAllBytes(item.Path).SequenceEqual(item.Bytes) &&
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(item.Path))) == item.Hash) &&
                Directory.EnumerateFiles(root.FullName, "*", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.Ordinal)
                    .SequenceEqual(files.Select(item => item.Path).OrderBy(path => path, StringComparer.Ordinal)) &&
                actual.Turns.Count == 1 && actual.Turns.Single().TurnId == attached.TurnId &&
                actual.Turns.Single().AssistantMarkdown == initial.Turns.Single().AssistantMarkdown &&
                actual.Turns.Single().Attachments!.SequenceEqual(initial.Turns.Single().Attachments!) &&
                other.Turns.Select(turn => (turn.TurnId, turn.AssistantMarkdown)).SequenceEqual(
                    peerInitial.Turns.Select(turn => (turn.TurnId, turn.AssistantMarkdown))) &&
                observer.ReadComposerDraft(thread.ThreadId) == "Independent draft" &&
                observer.ReadComposerDraft(peer.ThreadId) == "Other draft" && observer.ReadComposerQueue().Count == 0;
        }
        bool sourceExact(string source) => Body().SourceText == source &&
            Named<TextBox>("AttachmentMarkdownSource") is { IsReadOnly: true } raw && raw.Text == source &&
            !Body().GetVisualDescendants().Any(child => child is Image or InlineFileChip || child.GetType().Name == "InlineLinkButton");
        static (int Offset, int Length)[] FindSpans(FindTextBlock block) =>
            ((int Offset, int Length)[])typeof(FindTextBlock).GetMethod("FindSpans",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(block, null)!;
        static int FindCount(MarkdownBody body) =>
            (int)typeof(MarkdownBody).GetMethod("CountFindOccurrences",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(body, null)!;
        static (FindTextBlock Text, Rect Bounds)? FindOccurrence(MarkdownBody body) =>
            ((FindTextBlock Text, Rect Bounds)?)typeof(MarkdownBody).GetMethod("FindOccurrence",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(body, [0]);
        MarkdownBody Body() => Named<MarkdownBody>("AttachmentMarkdownBody");
        FindTextBlock[] Prose() => Body().GetVisualDescendants().OfType<FindTextBlock>().Where(block =>
            block.IsEffectivelyVisible && block.IsArrangeValid && block.Bounds.Height > 0 && block.Classes.Contains("markdownProse")).ToArray();
        static string Text(FindTextBlock block) => block.Inlines is { Count: > 0 } inlines
            ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? "";
        T Named<T>(string name) where T : Control => preview!.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
        void Open(string name, string source)
        {
            owner.Activate();
            Button? card = null; Point? point = null;
            WaitFor(() =>
            {
                card = timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("sentAttachment") && button.Classes.Contains("markdownAttachmentPreview") &&
                    button.DataContext is SentAttachmentViewModel item && item.Name == name);
                point = card is null ? null : OwnedCenter(owner, card);
                return point is not null;
            }, "actual selected owned local Markdown card has exact pointer hit");
            var hit = point!.Value;
            owner.MouseMove(hit); owner.MouseDown(hit, MouseButton.Left); owner.MouseUp(hit, MouseButton.Left);
            owner.MouseDown(hit, MouseButton.Left); owner.MouseUp(hit, MouseButton.Left);
            WaitFor(() => (preview = owner.OwnedWindows.SingleOrDefault(child =>
                child.IsVisible && child.Name == "MarkdownAttachmentPreview" && child.Title == name)) is { IsActive: true } &&
                Body().IsEffectivelyVisible && sourceExact(source) && Prose().Length > 0,
                "actual owned readonly native attachment window and source mounted");
        }
        void ClosePreview()
        {
            preview!.Close(); preview = null; Pump(120);
        }
        void Click(Control control)
        {
            var modal = preview!;
            Point? point = null;
            WaitFor(() => (point = OwnedCenter(modal, control)) is not null,
                "actual control owns exact physical pointer");
            modal.MouseMove(point!.Value); modal.MouseDown(point.Value, MouseButton.Left); modal.MouseUp(point.Value, MouseButton.Left); Pump(110);
        }
        void ClickText(FindTextBlock block)
        {
            var modal = preview!;
            Point? point = null;
            WaitFor(() =>
            {
                if (!modal.IsActive || !block.IsAttachedToVisualTree() || !block.IsArrangeValid || !block.IsEffectivelyVisible)
                    return false;
                var caret = block.TextLayout.HitTestTextPosition(0);
                point = block.TranslatePoint(new Point(block.Padding.Left + caret.Left + 0.5,
                    block.Padding.Top + caret.Center.Y), modal);
                return point is { } at && modal.InputHitTest(at) is Visual hit &&
                    (ReferenceEquals(hit, block) || block.IsVisualAncestorOf(hit));
            }, "actual rendered glyph hit belongs to the exact selected paragraph");
            modal.MouseMove(point!.Value); modal.MouseDown(point.Value, MouseButton.Left); modal.MouseUp(point.Value, MouseButton.Left); Pump(110);
        }
        void Press(Key key, PhysicalKey physical, RawInputModifiers flags)
        {
            var modal = preview!;
            modal.KeyPress(key, flags, physical, null); modal.KeyRelease(key, flags, physical, null); Pump(100);
        }
        static Point? OwnedCenter(Window modal, Control control)
        {
            if (!modal.IsActive || !control.IsAttachedToVisualTree() || !control.IsArrangeValid || !control.IsEffectivelyVisible ||
                !control.IsEffectivelyEnabled || control.Bounds.Width <= 0 || control.Bounds.Height <= 0 ||
                !ReferenceEquals(TopLevel.GetTopLevel(control), modal)) return null;
            var center = Center(control, modal);
            return modal.InputHitTest(center) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)) ? center : null;
        }
    }
}
