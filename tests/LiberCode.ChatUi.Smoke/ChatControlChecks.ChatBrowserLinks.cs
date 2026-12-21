using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void WorkspaceRouteDoesNotLaunchApplicationCandidates()
    {
        const string markdown = "[ob](obsidian://open?vault=vault&file=Note) [thread](t3-thread://v2/env/thread) " +
            "[mail](mailto:a@example.invalid) [script](JaVaScRiPt:alert) [blob](blob:https://example.invalid/id) " +
            "[file](file:///example/blocked) [browser](https://example.invalid/approved)";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("app-links", "Offline", "Link classification", Selection);
        engine.AppendTurn(thread.ThreadId, "Read the fixture", markdown, Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = workspace };
        var window = new Window { Width = 900, Height = 560, Content = timeline };
        var launched = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launched.Add);
        window.Show();
        try
        {
            Pump(220);
            var buttons = timeline.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("chatWebLink")).ToArray();
            Require(buttons.Length == 1 && AutomationProperties.GetName(buttons[0]) == "browser" && launched.Count == 0,
                "custom and browser-internal Markdown schemes remain inert without automatic handoff");
            Click(window, buttons[0]);
            Require(launched.Select(uri => uri.AbsoluteUri).SequenceEqual(["https://example.invalid/approved"]),
                "only the existing explicit HTTPS click reaches the capture-only browser launcher");
        }
        finally { window.Close(); }
    }

    internal static void ChatBrowserLinks()
    {
        WorkspaceFilePreviewRoute();
        SharedNativeFileLinks();
        InspectorFileClipboard();
        WorkspaceExtendedInspectorPreviews();
        DesktopWebLinkActivation();
        T3NativeProviderReturnBoundary();
        TerminalUiPublication();
        WorkspaceRouteDoesNotLaunchApplicationCandidates();
        NativeConversationIssueLink();
        NativeThreadLinksInTranscript();
        const string user = "User https://example.invalid/user?q=1. Inline `https://example.invalid/inert-user`.\n\n~~~\nhttps://example.invalid/user-fence\n~~~";
        const string assistant = "[Documentation](https://example.invalid/docs) and http://localhost:8080/health.\n\n" +
            "`https://example.invalid/inert`\n\n~~~\nhttps://example.invalid/also-inert\n~~~\n\n" +
            "<a href=\"https://example.invalid/tag\">raw</a> [unsafe](javascript:alert) [open fixture](fixture.md)";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-project", "Fixture", "Browser URLs", Selection);
        engine.AppendTurn(thread.ThreadId, user, assistant, Selection, files:
            [new InlineFileReference("fixture.md", "/fixture/fixture.md", null, "", "")]);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = workspace };
        var window = new Window { Width = 1000, Height = 780, Content = timeline, DataContext = workspace };
        var launched = new List<Uri>();
        var originalAddress = workspace.PreviewAddress;
        ChatBrowserLink.SetLauncher(window, launched.Add);
        window.Show();
        try
        {
            Pump(310);
            var links = timeline.GetVisualDescendants().OfType<Button>().Where(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("chatWebLink")).ToArray();
            Require(links.Length == 3 && launched.Count == 0, "only authored web URL links are realized; rendering launches nothing");
            Require(timeline.GetVisualDescendants().OfType<InlineFileChip>().Any(x => x.IsEffectivelyVisible),
                "recognized workspace paths keep the local-file chip and never use browser route");
            var userLink = Link("https://example.invalid/user?q=1");
            var markdownLink = Link("Documentation");
            var assistantBare = Link("http://localhost:8080/health");
            var localLink = timeline.GetVisualDescendants().OfType<Button>()
                .Single(x => x.IsEffectivelyVisible && x.Classes.Contains("inlineFileLink"));
            foreach (var link in new[] { userLink, markdownLink, assistantBare, localLink })
            {
                var label = link.GetVisualDescendants().OfType<TextBlock>().Single();
                window.MouseMove(Center(link, window));
                Pump(50);
                Require(label.TextDecorations?.SingleOrDefault() is { Location: TextDecorationLocation.Underline } decoration &&
                    decoration.StrokeDashArray?.SequenceEqual([3.0, 2.0]) == true,
                    $"Hover paints a dashed underline on {label.Text}");
                window.MouseMove(new Point(2, 2));
                Pump(50);
                Require(label.TextDecorations is null || label.TextDecorations.Count == 0,
                    "Hover underline clears on exit without changing ordinary text");
            }

            Click(window, userLink);
            Click(window, markdownLink);
            Require(assistantBare.Focus(NavigationMethod.Tab), "chat links accept keyboard focus");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(130);
            Require(launched.Select(x => x.AbsoluteUri).SequenceEqual(
                ["https://example.invalid/user?q=1", "https://example.invalid/docs", "http://localhost:8080/health"]),
                "mouse and keyboard hand off exact HTTP(S) targets and exclude surrounding punctuation");
            Require(workspace.PreviewAddress == originalAddress, "chat links do not navigate sidebar Preview");
            var promptText = timeline.GetVisualDescendants().OfType<FindTextBlock>().Single(x => x.ChatPlainText == user);
            promptText.SelectAll();
            var copiedSelection = typeof(FindTextBlock).GetMethod("CopyText", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(promptText, []);
            Require(Equals(copiedSelection, user), "select-all retains exact authored user text across the link");
            Button Link(string name) => links.Single(x => AutomationProperties.GetName(x) == name);
        }
        finally { window.Close(); }
        Console.WriteLine("Chat web links: user, assistant Markdown and bare URLs use explicit system handoff; inert code and local file selection preserved.");
        NativeCopyChatLinkAsMarkdown();
        T3RenderedMarkdownDestinations();
        LocalPreviewInspector();
        GitLabInspectorReadOnly();
    }

    private static void NativeCopyChatLinkAsMarkdown()
    {
        // Frozen 5f7891a69f269e37 starts with rendered anchors, not Markdown source.
        string[] labels = ["array[index]", @"C:\work\[id]\page.tsx", "C:/work/a]b", "C:]"];
        var destination = new Uri("https://example.com");
        var build = typeof(ChatBrowserLink).GetMethod("Build", BindingFlags.Static | BindingFlags.NonPublic)!;
        string[] tokens = ["Link one", "Link two", "Link three", "Link four"];
        var source = string.Join("\n\n", tokens.Select(token => $"Open [{token}](https://example.com) for details."));
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-project", "Fixture", "Copy browser URLs", Selection);
        engine.AppendTurn(thread.ThreadId, "Read the fixture", source, Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = workspace };
        var window = new Window { Width = 1000, Height = 780, Content = timeline, DataContext = workspace };
        var launched = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launched.Add);
        window.Show();
        window.Activate();
        try
        {
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
            for (var i = 0; i < labels.Length; i++)
            {
                var label = labels[i];
                Button? authored = null;
                WaitFor(() => (authored = timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("chatWebLink") &&
                    AutomationProperties.GetName(button) == tokens[i])) is not null,
                    "a real assistant Markdown anchor mounts before testing its rendered label");
                var paragraph = authored!.GetVisualAncestors().OfType<FindTextBlock>().First();
                var inlines = paragraph.Inlines!;
                var anchor = inlines.OfType<InlineUIContainer>().Single(x => ReferenceEquals(x.Child, authored));
                // The desktop source parser retains escape tokens in some authored labels. Use the real
                // rendered paragraph and substitute the exact rendered A label, as the frozen case does.
                var link = (Button)build.Invoke(null, [paragraph, label, destination, null, null])!;
                inlines[inlines.IndexOf(anchor)] = new InlineUIContainer(link);
                Point? hitPoint = null;
                WaitFor(() => link.IsEffectivelyVisible && link.Bounds is { Width: > 0, Height: > 0 } &&
                    (hitPoint = FindHit(link)) is not null,
                    "the right click hits the actual mounted inline web link in its rendered Markdown paragraph");
                Require(link.GetVisualDescendants().OfType<TextBlock>().Single().Text == label,
                    "the visible anchor has the exact frozen punctuation and backslashes");
                const string sentinel = "untouched link clipboard";
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                var point = hitPoint!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                MenuItem? copy = null;
                WaitFor(() => (copy = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .Where(menu => menu.IsOpen).SelectMany(menu => menu.Items.OfType<MenuItem>())
                    .SingleOrDefault(item => item.Name == "CopyChatLinkAsMarkdown")) is
                        { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds: { Width: > 0, Height: > 0 } },
                    "native copy link as Markdown red: a rendered HTTPS link must have its own explicit clipboard action");
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel && launched.Count == 0,
                    "opening the context menu does not copy or launch the link");
                var action = copy ?? throw new InvalidOperationException("Missing mounted link copy action.");
                var popup = TopLevel.GetTopLevel(action) ?? throw new InvalidOperationException("Missing real link menu popup.");
                var click = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)
                    ?? throw new InvalidOperationException("Link menu action has no native hit point.");
                popup.MouseMove(click);
                popup.MouseDown(click, MouseButton.Left);
                popup.MouseUp(click, MouseButton.Left);
                Pump(140);
                var copied = clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                Require(MatchesCopiedLink(copied, label, destination) && launched.Count == 0,
                    "the physical copy action round-trips the exact visible label and original destination without launching");
            }

            Point? FindHit(Button link)
            {
                double[] fractions = [.5, .25, .75];
                foreach (var y in fractions)
                    foreach (var x in fractions)
                        if (link.TranslatePoint(new Point(link.Bounds.Width * x, link.Bounds.Height * y), window) is { } point &&
                            window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, link) || link.IsVisualAncestorOf(hit)))
                            return point;
                return null;
            }
        }
        finally { window.Close(); }

        static bool MatchesCopiedLink(string? text, string label, Uri destination)
        {
            if (text is null || !text.StartsWith('[') || !text.EndsWith(')')) return false;
            var decoded = new System.Text.StringBuilder();
            for (var i = 1; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 1 < text.Length &&
                    text[i + 1] is >= '!' and <= '/' or >= ':' and <= '@' or >= '[' and <= '`' or >= '{' and <= '~')
                    decoded.Append(text[++i]);
                else if (text[i] is ']')
                {
                    if (i + 2 >= text.Length || text[i + 1] != '(') return false;
                    var href = text[(i + 2)..^1];
                    if (href.StartsWith('<') && href.EndsWith('>')) href = href[1..^1];
                    return decoded.ToString() == label && Uri.TryCreate(href, UriKind.Absolute, out var actual) && actual == destination;
                }
                else if (text[i] == '[') return false;
                else decoded.Append(text[i]);
            }
            return false;
        }
    }
}
