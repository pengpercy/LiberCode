using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static async Task StreamingCopyBoundary()
    {
        const string oldReply = """
            Created :codex-file-citation{path="outputs/report.xlsx" purpose="output"}.

            ::artifact-template{skill_name="artifact-template-fixture" skill_directory="/fixture/templates" display_name="Hello World" artifact_kind="document"}

            - :codex-followup[Review **document**]{prompt="Unshown prompt"}
            """;
        const string copiedOldReply = "Created [report.xlsx](<outputs/report.xlsx>).\n\nHello World (Document template)\n\n- Review **document**";
        const string visibleDraft = "Current **authored** preview.";
        const string settledReply = "Current **final** answer.";
        const string progress = "Earlier commentary stays in its separate work row.";
        const string privateDetail = "Fixture synthetic tool output not part of the answer.";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-project", "Fixture", "Streaming copy", Selection);
        var previous = engine.AppendTurn(thread.ThreadId, "Earlier prompt", oldReply, Selection);
        var adding = engine.AppendTurn(thread.ThreadId, "Current prompt", "", Selection,
            activities: [new TurnActivityItem("fixture-tool", ActivityKind.Command, "Fixture tool", privateDetail, Time,
                CommandOutput: privateDetail, Lifecycle: TurnActivityLifecycle.Completed)],
            execution: new(Selection, null, null, Status: ThreadStatus.Running));
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var live = workspace.ActiveTurns.Single(x => x.Record.TurnId == adding.TurnId);
        live.IsLive = true;
        ApplyKeyed("fixture-comment", progress);
        ApplyKeyed("fixture-answer", visibleDraft);
        Require(live.StreamingText == visibleDraft, "fixture exercises authored streaming projection, not a work row");

        var timeline = new MessagesTimeline { DataContext = workspace };
        var window = new Window { Width = 1100, Height = 760, Content = timeline };
        window.Show();
        try
        {
            Pump(300);
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Headless clipboard unavailable.");
            var active = timeline.GetVisualDescendants().OfType<MarkdownBody>()
                .Single(x => x.Name == "StreamingAssistantMessage" && x.IsEffectivelyVisible);
            Require(active.SourceText == visibleDraft, "native renderer shows the authored text while provider is active");
            window.MouseMove(Center(active, window));
            Pump(290);
            Require(SettledCopyFor(live) is null, "T3 does not offer the row copy action on active authored or work text");

            var historical = workspace.ActiveTurns.Single(x => x.Record.TurnId == previous.TurnId);
            var settledBody = timeline.GetVisualDescendants().OfType<MarkdownBody>()
                .Single(body => ReferenceEquals(body.Turn, historical) && body.SourceText == oldReply && body.IsEffectivelyVisible);
            Require(settledBody.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                    block.Classes.Contains("codexArtifactTemplateLabel") && block.Text == "Hello World (Document template)"),
                "native template is a passive card with the same caption as clipboard");
            Require(settledBody.GetVisualDescendants().OfType<FindTextBlock>().Any(block =>
                    block.Inlines?.OfType<Avalonia.Controls.Documents.Span>().Any(span =>
                        span.Inlines.OfType<Run>().Any(run => run.Text == "document" && run.FontWeight == Avalonia.Media.FontWeight.SemiBold)) == true),
                "native follow-up displays literal label emphasis without exposing the prompt action");
            var previousCopy = SettledCopyFor(historical) ?? throw new InvalidOperationException("Completed reply lost its copy action.");
            Click(window, previousCopy);
            Require(await clipboard.TryGetTextAsync() == copiedOldReply,
                "another run's completed assistant row remains copyable as safe directive presentation during the active response");

            var at = DateTimeOffset.Parse(Time, System.Globalization.CultureInfo.InvariantCulture);
            var settlingExecution = adding.Execution! with { ProviderCompletedAt = at, LocalSettlementStartedAt = at };
            typeof(ChatTurnViewModel).GetMethod("SetExecution", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(live, [settlingExecution]);
            Pump(90);
            Require(live.IsLive && SettledCopyFor(live) is null,
                "provider completion alone does not enable Copy before local reply settlement");
            var settled = adding with
            {
                Execution = settlingExecution with { Status = ThreadStatus.Completed },
                AssistantMarkdown = settledReply,
                WorkLog = new TurnWorkLog(Time, 600, [new(0, progress, Time)], settledReply)
            };
            typeof(ChatTurnViewModel).GetMethod("Complete", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(live, [settled]);
            Pump(270);
            Require(!active.IsEffectivelyVisible, "settlement hides the streaming text");
            var finalCopy = SettledCopyFor(live) ?? throw new InvalidOperationException("Final assistant reply has no copy action.");

            await clipboard.SetTextAsync("stale owner sentinel");
            var expectedOwner = finalCopy.DataContext;
            finalCopy.DataContext = new ChatTurnViewModel(settled);
            finalCopy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(60);
            Require(await clipboard.TryGetTextAsync() == "stale owner sentinel",
                "a detached/recycled assistant row cannot replace the current clipboard");
            finalCopy.DataContext = expectedOwner;

            Click(window, finalCopy);
            Require(await clipboard.TryGetTextAsync() == settledReply && workspace.ActiveTurns.Count == 2,
                "copy includes exactly the settled authored body, not progress, tool or neighboring text");
            Require(finalCopy.Content is SymbolIcon { IconKey: "CheckIcon" },
                "successful native clipboard completion sets this row's feedback");

            await clipboard.SetTextAsync("repeat cooldown sentinel");
            finalCopy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(await clipboard.TryGetTextAsync() == "repeat cooldown sentinel",
                "repeated activation on the same acknowledged row does not write during its cooldown");
            Require(finalCopy.Content is SymbolIcon { IconKey: "CheckIcon" },
                "a suppressed repeat preserves the success mark");

            // The non-running native Headless pump does not establish real
            // DispatcherTimer expiry. The asserted contract here stops at
            // successful feedback and a suppressed repeated clipboard write.
        }
        finally { window.Close(); }
        Console.WriteLine("Assistant copy: no action during streaming; older/finalized replies remain copyable; stale row cannot write.");

        void ApplyKeyed(string id, string text) =>
            typeof(ChatTurnViewModel).GetMethod("ApplyKeyedReply", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(live, [id, text, true]);

        Button? SettledCopyFor(ChatTurnViewModel turn) =>
            timeline.GetVisualDescendants().OfType<StackPanel>()
                .Where(x => x.Classes.Contains("assistantActions") && x.IsEffectivelyVisible && ReferenceEquals(x.DataContext, turn))
                .SelectMany(x => x.GetVisualDescendants().OfType<Button>())
                .SingleOrDefault(x => x.IsEffectivelyVisible && x.Content is SymbolIcon { IconKey: "CopyMessageIcon" });
    }
}
