using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3FailedTurnNoticeText()
    {
        const string raw = " \n{\"error\":{\"message\":\"  Turn failed.\\nTry a different model.  \"}}\t ";
        const string visible = "  Turn failed.\nTry a different model.  ";
        var seed = new InMemoryOrchestrationEngine();
        var thread = seed.CreateThread("fixture-error", "Fixture", "Notice identity", Selection);
        var first = seed.AppendTurn(thread.ThreadId, "First fixture", "", Selection)
            with { Notices = [new(TurnNoticeKind.Failed, raw)] };
        var second = seed.AppendTurn(thread.ThreadId, "Second fixture", "", Selection)
            with { Notices = [new(TurnNoticeKind.Failed, raw)] };
        var engine = new InMemoryOrchestrationEngine([thread with { Turns = [first, second] }]);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 1040, Height = 900, Content = timeline };
        window.Show();
        try
        {
            Pump(160);
            var details = timeline.GetVisualDescendants().OfType<TextBlock>().Where(item =>
                item.IsEffectivelyVisible && item.DataContext is TimelineNotice && item.Text == visible).ToArray();
            Require(details.Length == 2 && details.All(item => ((TimelineNotice)item.DataContext!).Notice.Detail == raw),
                "the two independent native turns show readable error details with storage unchanged");
            Require(engine.GetThread(thread.ThreadId)!.Turns.Select(turn => turn.TurnId)
                .SequenceEqual([first.TurnId, second.TurnId]),
                "identical text neither collapses the two recorded notice owners nor creates a turn");
            Require(new TimelineNotice(new(TurnNoticeKind.ContextHandoff, raw)).Detail == raw,
                "nonfailure notices are not recategorized or parsed as errors");
        }
        finally { window.Close(); }
    }
}
