using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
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
        T3RenderedMarkdownDestinations();
        LocalPreviewInspector();
        GitLabInspectorReadOnly();
    }
}
