using System.Reflection;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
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
    internal static async Task NativeMarkdownFencePreview()
    {
        const string code = "# Release notes\n\nThis is **ready**.";
        const string passive = "# No activity\n\n![private image](https://example.invalid/asset.png)\n\n[local label](https://example.invalid/)";
        await Exercise("markdown", code, verifyExact: true);
        await Exercise("md", passive, verifyExact: false);

        static async Task Exercise(string language, string code, bool verifyExact)
        {
            var response = "```" + language + "\n" + code + (verifyExact ? "\n```" : "");
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("fence-preview", "Fixture", "Fence preview", Selection);
            var adding = engine.AppendTurn(thread.ThreadId, "Show notes", "", Selection,
                execution: new(Selection, null, null, Status: ThreadStatus.Running));
            var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
            var live = workspace.ActiveTurns.Single(turn => turn.Record.TurnId == adding.TurnId);
            live.IsLive = true;
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(ChatTurnViewModel).GetMethod("ApplyKeyedReply", hidden)!.Invoke(live, ["fixture-fence", response, true]);

            var timeline = new MessagesTimeline { DataContext = workspace };
            var window = new Window { Width = 1100, Height = 760, Content = timeline };
            window.Show();
            try
            {
                Pump(250);
                var running = timeline.GetVisualDescendants().OfType<MarkdownBody>()
                    .Single(body => body.Name == "StreamingAssistantMessage" && body.IsEffectivelyVisible);
                Require(running.SourceText == response &&
                    running.GetVisualDescendants().OfType<Border>().Any(item => item.Classes.Contains("markdownCodeBlock")) &&
                    !running.GetVisualDescendants().OfType<ToggleButton>().Any(IsToggle),
                    "the actual live fence renders source without a Markdown preview toggle");
                var final = adding with
                {
                    Execution = adding.Execution! with { Status = ThreadStatus.Completed },
                    AssistantMarkdown = response,
                    WorkLog = new TurnWorkLog(Time, 600, [], response)
                };
                typeof(ChatTurnViewModel).GetMethod("Complete", hidden)!.Invoke(live, [final]);
                Pump(270);
                var settled = timeline.GetVisualDescendants().OfType<MarkdownBody>().Single(body =>
                    body.Classes.Contains("chatMessageBody") && body.IsEffectivelyVisible && body.Name != "StreamingAssistantMessage" &&
                    body.SourceText == response);
                var card = settled.GetVisualDescendants().OfType<Border>().Single(item => item.Classes.Contains("markdownCodeBlock"));
                var toggle = card.GetVisualDescendants().OfType<ToggleButton>().SingleOrDefault(IsToggle);
                var wrap = card.GetVisualDescendants().OfType<ToggleButton>().Single(item => item.Classes.Contains("markdownCodeWrap"));
                Require(toggle is { IsEffectivelyVisible: true } && SourceVisible() && !RenderedVisible(),
                    "the settled Markdown fence shows native source and an explicit render toggle");
                if (verifyExact)
                {
                    var sourceBlock = card.GetVisualDescendants().OfType<FindTextBlock>().Single(item =>
                        item.Classes.Contains("markdownCodeText") && item.IsEffectivelyVisible);
                    Require(ControlAutomationPeer.CreatePeerForElement(sourceBlock)?.GetHeadingLevel() is not (>= 1 and <= 6),
                        "the actual visible literal Markdown source is not an accessibility heading");
                }
                Click(window, wrap);
                Require(wrap.IsChecked == true, "existing source wrap is independently selected");
                Click(window, toggle!);
                var rendered = card.GetVisualDescendants().OfType<MarkdownBody>().Single(item =>
                    item.Classes.Contains("markdownFenceRendered") && item.IsEffectivelyVisible);
                Require(!SourceVisible() && !wrap.IsEffectivelyVisible, "rendered mode hides the source and its wrap action");
                if (verifyExact)
                {
                    var runs = rendered.GetVisualDescendants().OfType<FindTextBlock>().Where(text => text.IsEffectivelyVisible)
                        .SelectMany(text => text.Inlines?.OfType<Run>() ?? Enumerable.Empty<Run>()).ToArray();
                    Require(runs.Any(run => run.Text == "Release notes") &&
                        runs.Any(run => run.Text == "ready" && run.FontWeight == FontWeight.SemiBold),
                        "the actual native renderer presents the heading and strong emphasis");
                    var heading = rendered.GetVisualDescendants().OfType<FindTextBlock>().Single(text =>
                        text.IsEffectivelyVisible && (text.Text ?? text.Inlines?.Text) == "Release notes");
                    var headingPeer = ControlAutomationPeer.CreatePeerForElement(heading);
                    Require(headingPeer is not null && headingPeer.GetHeadingLevel() == 1 &&
                        headingPeer.GetName() == "Release notes",
                        "native markdown fence heading automation old red: the actual rendered heading needs level one and its visible name");
                    var prose = rendered.GetVisualDescendants().OfType<FindTextBlock>().Single(text =>
                        text.IsEffectivelyVisible && text.Inlines?.OfType<Run>().Any(run => run.Text == "ready") == true);
                    Require(ControlAutomationPeer.CreatePeerForElement(prose)?.GetHeadingLevel() is not (>= 1 and <= 6),
                        "actual rendered prose is not an accessibility heading");
                }
                else
                    Require(!rendered.GetVisualDescendants().Any(item => item is Image || item is Button),
                        "the inert preview does not mount any external image, link action or recursive render control");
                var copy = card.GetVisualDescendants().OfType<Button>()
                    .Single(item => item.Classes.Contains("markdownCodeCopy") && item.IsEffectivelyVisible);
                Click(window, copy);
                Require(await window.Clipboard!.TryGetTextAsync() == code,
                    "copy while rendered uses the exact original code including blank lines");
                Click(window, toggle!);
                Require(!RenderedVisible() && SourceVisible() && wrap.IsEffectivelyVisible && wrap.IsChecked == true,
                    "switching back restores the same source, with its existing wrap state");

                bool SourceVisible() => card.GetVisualDescendants().OfType<FindTextBlock>()
                    .Any(item => item.Classes.Contains("markdownCodeText") && item.IsEffectivelyVisible);
                bool RenderedVisible() => card.GetVisualDescendants().OfType<MarkdownBody>()
                    .Any(item => item.Classes.Contains("markdownFenceRendered") && item.IsEffectivelyVisible);
            }
            finally { window.Close(); }
        }

        static bool IsToggle(ToggleButton item) => item.Classes.Contains("markdownFencePreviewToggle");
    }
}
