using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeMarkdownSplitDisclosure()
    {
        // apps/mobile/src/lib/markdownDetails.test.ts:7–21, rendered by the native transcript control.
        const string source = "Short answer.\n\n<details>\n<summary>Long details</summary>\n\nA long paragraph.\n\n</details>\n\nAfter.";
        var markdown = new MarkdownBody { SourceText = source, OpenChatLinksExternally = true };
        var window = new Window { Width = 720, Height = 500, Content = markdown };
        window.Show();
        try
        {
            Pump(180);
            var headers = Headers();
            Require(headers.Length == 1, "the two-line details header must produce one native disclosure");
            var header = headers[0];
            Require(AutomationProperties.GetName(header) == "Long details" && header.IsChecked == false &&
                Visible("Short answer.") && Visible("After.") && !Visible("A long paragraph.") && !Bodies().Any(),
                "both surrounding paragraphs remain visible while the exact named body starts collapsed");
            Click(window, header);
            Require(header.IsChecked == true && header.IsFocused && Visible("A long paragraph.") &&
                Bodies().Single().SourceText == "\n\nA long paragraph.\n\n" && markdown.SourceText == source,
                "pointer expansion reveals the untrimmed body without changing the source");
            Enter();
            Require(header.IsChecked == false && header.IsFocused && !Visible("A long paragraph.") &&
                Visible("Short answer.") && Visible("After."), "Enter closes only the focused disclosure");
            Enter();
            Require(header.IsChecked == true && header.IsFocused && Visible("A long paragraph.") && Bodies().Count() == 1,
                "Enter reopens the same body exactly once");

            Show(source[..source.IndexOf("</details>", StringComparison.Ordinal)]);
            Require(Headers().Length == 0 && Visible("A long paragraph."), "an unfinished block is not silently hidden");
            Show(source);
            Require(Headers().Length == 1 && !Visible("A long paragraph.") && Visible("After."),
                "appending the closing tag replaces the literal prefix with a collapsed disclosure");
            foreach (var text in new[]
            {
                "<details open>\n<summary>Raw</summary>\nBody\n</details>",
                "<details>\n<summary class='x'>Raw</summary>\nBody\n</details>",
                "<details>\n\n<summary>Separated</summary>\nBody\n</details>",
                "Text <details>\n<summary>Inline</summary>\nBody\n</details>",
                "<details>\n<summary>Outer</summary>\n" + source + "\n</details>",
                "~~~html\n" + source + "\n~~~"
            })
            {
                Show(text);
                Require(Headers().Length == 0 && markdown.SourceText == text, "unsupported markup never gains a control");
            }
        }
        finally { window.Close(); }
        StreamingMarkdownDisclosure();
        SettledMarkdownDisclosure();

        ToggleButton[] Headers() => markdown.GetVisualDescendants().OfType<ToggleButton>()
            .Where(button => button.Classes.Contains("markdownDisclosureToggle") && button.IsEffectivelyVisible).ToArray();
        IEnumerable<MarkdownBody> Bodies() => markdown.GetVisualDescendants().OfType<MarkdownBody>();
        bool Visible(string value) => markdown.GetVisualDescendants().OfType<FindTextBlock>()
            .Any(text => text.IsEffectivelyVisible && (text.Inlines?.Text ?? text.Text) == value);
        void Enter()
        {
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(100);
        }
        void Show(string text)
        {
            markdown.SourceText = text;
            Pump(110);
        }
    }

    private static void SettledMarkdownDisclosure()
    {
        const string planBody = "Owned Plan body.";
        const string revisedBody = "Revised Plan body.";
        const string after = "Following prose stays outside the fold.";
        const string exact = "<details>\n<summary>Plan</summary>\n\n" + planBody + "\n\n</details>\n\n" + after;
        const string revised = "<details>\n<summary>Plan</summary>\n\n" + revisedBody + "\n\n</details>\n\n" + after;
        Check(changed: false);
        Check(changed: true);

        void Check(bool changed)
        {
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("fold-settle", "Fixture", "Settled streaming details", Selection);
            var adding = engine.AppendTurn(thread.ThreadId, "Show the exact Plan", "", Selection,
                execution: new(Selection, null, null, Status: ThreadStatus.Running));
            var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
            var live = workspace.ActiveTurns.Single(turn => turn.Record.TurnId == adding.TurnId);
            live.IsLive = true;
            live.StreamingText = exact;
            var timeline = new MessagesTimeline { DataContext = workspace };
            var window = new Window { Width = 1100, Height = 810, Content = timeline };
            try
            {
                window.Show(); window.Activate();
                MarkdownBody? streaming = null;
                ToggleButton? opening = null;
                WaitFor(() => (streaming = Rendered(live, true, exact)) is not null &&
                    (opening = Header(streaming)) is { IsChecked: false, Bounds: { Width: > 0, Height: > 0 } } &&
                    window.InputHitTest(Center(opening, window)) is Avalonia.Visual hit &&
                    (ReferenceEquals(opening, hit) || opening.IsVisualAncestorOf(hit)),
                    "the real streaming Plan starts collapsed and has a native pointer hit before settlement");
                Require(Visible(streaming!, after) && !Visible(streaming!, planBody),
                    "following prose is already separate from the streaming Plan body");
                Click(window, opening!);
                WaitFor(() => Header(streaming!) is { IsChecked: true } && Visible(streaming!, planBody) && Visible(streaming!, after),
                    "the user physically opened the exact safe Plan and both parts are shown before settlement");

                var finalSource = changed ? revised : exact;
                var completed = adding with { AssistantMarkdown = finalSource, Execution = adding.Execution! with { Status = ThreadStatus.Completed } };
                typeof(ChatTurnViewModel).GetMethod("Complete", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(live, [completed]);
                MarkdownBody? settled = null;
                WaitFor(() => !live.IsLive && !streaming!.IsEffectivelyVisible &&
                    (settled = Rendered(live, false, finalSource)) is not null && !ReferenceEquals(streaming, settled) &&
                    Header(settled) is not null && Visible(settled, after),
                    "the same exact model now mounts its distinct completed Markdown view and still shows following prose");
                Require(ReferenceEquals(workspace.ActiveTurns.Single(), live) && live.Record.TurnId == adding.TurnId &&
                    live.Record.AssistantMarkdown == finalSource,
                    "normal completion preserved the actual turn model and the original final Markdown bytes");
                if (changed)
                    Require(Header(settled!) is { IsChecked: false } && !Visible(settled!, revisedBody) && !Visible(settled!, planBody),
                        "a revised final body with the same Plan summary does not inherit streaming expansion");
                else
                {
                    WaitFor(() => Rendered(live, false, exact) is { } current && !ReferenceEquals(current, streaming) &&
                        Header(current) is { IsChecked: true } && Visible(current, planBody) && Visible(current, after),
                        "native settled Markdown disclosure red: the identical final Plan stays open in the same turn's distinct completed view");

                    var unrelated = new ChatTurnViewModel(engine.AppendTurn(thread.ThreadId, "Another turn", exact, Selection));
                    workspace.ActiveTurns.Add(unrelated);
                    MarkdownBody? unrelatedBody = null;
                    WaitFor(() => (unrelatedBody = Rendered(unrelated, false, exact)) is not null && Header(unrelatedBody) is not null,
                        "a separate real completed turn mounts the identical Plan in the same timeline");
                    Require(Header(unrelatedBody!) is { IsChecked: false } && !Visible(unrelatedBody!, planBody) && Visible(unrelatedBody!, after),
                        "even identical source and summary do not transfer expansion to a different actual turn");
                }
            }
            finally { window.Close(); }

            MarkdownBody? Rendered(ChatTurnViewModel turn, bool streaming, string source) =>
                timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(body => body.IsEffectivelyVisible &&
                    body.IsStreamingReply == streaming && ReferenceEquals(body.Turn, turn) && body.SourceText == source &&
                    (streaming ? body.Name == "StreamingAssistantMessage" : body.FindAncestorOfType<CitationResponseTarget>() is not null));
        }

        static ToggleButton? Header(MarkdownBody body) => body.GetVisualDescendants().OfType<ToggleButton>()
            .SingleOrDefault(button => button.Classes.Contains("markdownDisclosureToggle") && button.IsEffectivelyVisible &&
                AutomationProperties.GetName(button) == "Plan");
        static bool Visible(MarkdownBody body, string text) => body.GetVisualDescendants().OfType<FindTextBlock>()
            .Any(block => block.IsEffectivelyVisible && (block.Inlines?.Text ?? block.Text) == text);
    }

    private static void StreamingMarkdownDisclosure()
    {
        // apps/mobile/src/lib/markdownDetails.test.ts:36–43. Exercise the actual live timeline binding.
        const string prefix = "<details>\n<summary>Plan</summary>";
        const string first = prefix + "\n\nStep one";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fold", "Fixture", "Streaming details", Selection);
        var adding = engine.AppendTurn(thread.ThreadId, "Show plan", "", Selection,
            execution: new(Selection, null, null, Status: ThreadStatus.Running));
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var live = workspace.ActiveTurns.Single(turn => turn.Record.TurnId == adding.TurnId);
        live.IsLive = true;
        live.StreamingText = first;
        var timeline = new MessagesTimeline { DataContext = workspace };
        var window = new Window { Width = 1100, Height = 760, Content = timeline };
        window.Show();
        try
        {
            Pump(250);
            var markdown = timeline.GetVisualDescendants().OfType<MarkdownBody>()
                .Single(body => body.Name == "StreamingAssistantMessage" && body.IsEffectivelyVisible);
            ToggleButton? Header() => markdown.GetVisualDescendants().OfType<ToggleButton>()
                .SingleOrDefault(button => button.Classes.Contains("markdownDisclosureToggle") && button.IsEffectivelyVisible);
            MarkdownBody? Body() => markdown.GetVisualDescendants().OfType<MarkdownBody>()
                .SingleOrDefault(body => body.IsEffectivelyVisible);
            bool Visible(string value) => markdown.GetVisualDescendants().OfType<FindTextBlock>()
                .Any(text => text.IsEffectivelyVisible && (text.Inlines?.Text ?? text.Text) == value);
            var header = Header();
            Require(markdown.SourceText == first && header is { IsChecked: false } &&
                AutomationProperties.GetName(header) == "Plan" && !Visible("Step one") && Body() is null,
                "live Plan folds before the details closing tag arrives");
            Click(window, header!);
            Require(Body()?.SourceText == "\n\nStep one" && Visible("Step one"), "the unfinished body expands untrimmed");
            live.StreamingText += "\n\nStep two";
            Pump(120);
            Require(ReferenceEquals(Header(), header) && header!.IsFocused && Visible("Step two") &&
                Body()?.SourceText == "\n\nStep one\n\nStep two",
                "more streaming text updates the expanded body without replacing the focused header");
            var expanded = Body();
            live.StreamingText += "\n</details>\n";
            Pump(120);
            Require(ReferenceEquals(Header(), header) && header is { IsChecked: true, IsFocused: true } &&
                ReferenceEquals(Body(), expanded) && expanded?.SourceText == "\n\nStep one\n\nStep two\n",
                "a closing tag and newline keep the exact focused header and expanded body");
            live.StreamingText += "\nAfter.";
            Pump(120);
            Require(ReferenceEquals(Header(), header) && header is { IsChecked: true, IsFocused: true } &&
                ReferenceEquals(Body(), expanded) && expanded?.SourceText == "\n\nStep one\n\nStep two\n" && Visible("After."),
                "a later prose delta stays outside the same expanded fold without stealing focus");
            Click(window, header!);
            Require(!Visible("Step one") && Visible("After."), "collapsing does not hide the following answer");

            live.StreamingText = prefix + "\n\n```html\n</details>";
            Pump(120);
            var fenced = Header();
            Require(fenced is { IsChecked: false } && Body() is null, "a different stream resets expansion");
            Click(window, fenced!);
            Require(Body()?.SourceText == "\n\n```html\n</details>" && Visible("</details>"),
                "an unfinished fenced example keeps the literal closing tag inside the fold");
        }
        finally { window.Close(); }
    }
}
