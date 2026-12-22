using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeMarkdownStreamBlocks()
    {
        // Establish a settled prefix so each prefix also checks the fast path,
        // not just repeatedly making fresh controls for the entire message.
        const string settled = "## Step 1: Install\n\nFirst paragraph.\n\nSecond paragraph.\n\n";
        string[] tails =
        [
            "Next paragraph with `code` and **bold**.\n\nFinal text.",
            "- one\n- two\n\n- loose three\n  continued\n\nAfter the list.",
            "| a | b |\n| - | - |\n| 1 | 2 |\n\nAfter the table.",
            "```text\na\n\nb\n```\n\nTail\n\n~~~\nx\n\n~~~~\n\nend"
        ];
        foreach (var tail in tails)
        {
            var live = new MarkdownBody { SourceText = settled };
            var first = ((StackPanel)live.Content!).Children[0];
            Require(first is FindTextBlock heading && heading.Inlines!.OfType<Run>().Single().Text == "Step 1: Install",
                "punctuated heading is a distinct native block");
            var source = settled + tail;
            for (var end = settled.Length + 1; end <= source.Length; end++)
            {
                var prefix = source[..end];
                live.SourceText = prefix;
                var fresh = new MarkdownBody { SourceText = prefix };
                Require(live.SourceText == prefix &&
                    StreamBlockSnapshot((Control)live.Content!).SequenceEqual(StreamBlockSnapshot((Control)fresh.Content!)),
                    $"native incremental block structure and display must match a fresh render for each prefix ({end})");
                Require(ReferenceEquals(first, ((StackPanel)live.Content!).Children[0]),
                    "a settled heading must remain mounted when following blocks stream");
            }
        }
        NativeCompletedMultilineSetextHeading();
        NativeCompletedPlainDivider();
    }

    private static void NativeCompletedPlainDivider()
    {
        const string markdown = "Before divider line.\n\n---\n\nAfter divider line.\n\n"
            + "```text\n---\n```";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("native-thematic-divider", "Fixture", "Completed divider", Selection);
        var turn = engine.AppendTurn(thread.ThreadId, "Prior local prompt.", markdown, Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = workspace };
        var window = new Window { Width = 1040, Height = 760, DataContext = workspace, Content = timeline };
        window.Show();
        window.Activate();
        try
        {
            MarkdownBody? reply = null;
            WaitFor(() => (reply = timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(body =>
                body.Name == "SettledAssistantMessage" && body.IsEffectivelyVisible && body.SourceText == markdown &&
                body.Turn is { HasFinalReply: true } owner && owner.Record.TurnId == turn.TurnId)) is not null &&
                Rendered(reply!).Any(block => Words(block).Contains("Before divider line.", StringComparison.Ordinal)) &&
                Rendered(reply!).Any(block => Words(block).Contains("After divider line.", StringComparison.Ordinal)) &&
                Rendered(reply!).Any(block => block.Classes.Contains("markdownCodeText") && Words(block).Contains("---", StringComparison.Ordinal)),
                "on the real settled reply, both text neighbors and the independent literal fence are mounted and visible");
            var rule = reply!.GetVisualDescendants().OfType<Border>().SingleOrDefault(border =>
                border.Name == "NativePlainMarkdownDivider" && border.IsEffectivelyVisible && border.Bounds.Height > 0);
            Require(rule is { IsHitTestVisible: false } &&
                !Rendered(reply).Any(block => !block.Classes.Contains("markdownCodeText") && Words(block).Trim() == "---"),
                "native plain Markdown divider old red: a bounded standalone separator renders as an inert divider, not as selectable hyphens");
            Require(reply.SourceText == markdown && engine.GetThread(thread.ThreadId)!.Turns.Single().AssistantMarkdown == markdown,
                "the divider presentation retains exact authored source bytes");

            static IEnumerable<FindTextBlock> Rendered(MarkdownBody body) =>
                body.GetVisualDescendants().OfType<FindTextBlock>().Where(block => block.IsEffectivelyVisible && block.Bounds.Height > 0);
            static string Words(FindTextBlock block) => block.Inlines is { Count: > 0 } inlines
                ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? "";
        }
        finally { window.Close(); }
    }

    private static void NativeCompletedMultilineSetextHeading()
    {
        const string authored = "Before ordinary text.\n\nPlan for today\nthen tomorrow\n===\n\nAfter ordinary text."
            + "\n\n" + "```text\nLiteral fence title\n===\n```";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("native-setext-heading", "Fixture", "Completed multiline heading", Selection);
        var saved = engine.AppendTurn(thread.ThreadId, "Prior local prompt.", authored, Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = workspace };
        var window = new Window { Width = 1060, Height = 830, Content = timeline, DataContext = workspace };
        window.Show();
        window.Activate();
        try
        {
            MarkdownBody? body = null;
            WaitFor(() => (body = timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(candidate =>
                candidate.IsEffectivelyVisible && candidate.Name == "SettledAssistantMessage" && candidate.SourceText == authored &&
                candidate.Turn is { HasFinalReply: true } owner && owner.Record.TurnId == saved.TurnId)) is not null,
                "the actual settled native assistant renderer owns the exact saved original Markdown");
            var blocks = body!.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(block => block.IsEffectivelyVisible && block.Bounds.Height > 0).ToArray();
            var level = typeof(FindTextBlock).GetProperty("SelectionHeadingLevel", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Require(blocks.Any(block => Words(block).Contains("Before ordinary text.", StringComparison.Ordinal)) &&
                blocks.Any(block => Words(block).Contains("After ordinary text.", StringComparison.Ordinal)) &&
                blocks.Any(block => Words(block).Contains("Plan for today", StringComparison.Ordinal)),
                "the before/title/after exact prose is already mounted and selectable in the ordinary rendered reply");
            Require(blocks.Count(block => Equals(level.GetValue(block), 1) &&
                    Words(block) == "Plan for today\nthen tomorrow") == 1 &&
                blocks.Count(block => Words(block).Contains("===", StringComparison.Ordinal)) == 1 &&
                blocks.Any(block => Words(block).Contains("Literal fence title", StringComparison.Ordinal) &&
                    Words(block).Contains("===", StringComparison.Ordinal) && Equals(level.GetValue(block), 0)),
                "native multiline Setext heading old red: both authored title lines form one level-one heading without exposing its underline");
            Require(body.SourceText == authored && engine.GetThread(thread.ThreadId)!.Turns.Single().AssistantMarkdown == authored,
                "semantic heading projection never replaces the original Markdown or the saved turn");

            static string Words(FindTextBlock block)
            {
                if (block.Inlines is not { Count: > 0 } inlines) return block.Text ?? "";
                return string.Concat(inlines.Select(inline => inline switch
                {
                    Run run => run.Text,
                    LineBreak => "\n",
                    _ => ""
                }));
            }
        }
        finally { window.Close(); }
    }

    private static IEnumerable<string?> StreamBlockSnapshot(Control root)
    {
        yield return root.GetType().Name;
        yield return string.Join(" ", root.Classes);
        if (root is TextBlock text)
        {
            yield return text.Text;
            foreach (var run in text.Inlines?.OfType<Run>() ?? Enumerable.Empty<Run>())
            {
                yield return run.Text;
                yield return run.FontWeight.ToString();
            }
        }
        var children = root switch
        {
            Panel panel => panel.Children.OfType<Control>(),
            Border { Child: { } child } => new[] { child }.AsEnumerable(),
            ContentControl { Content: Control child } => new[] { child }.AsEnumerable(),
            _ => Enumerable.Empty<Control>()
        };
        foreach (var child in children)
            foreach (var item in StreamBlockSnapshot(child))
                yield return item;
        yield return null;
    }
}
