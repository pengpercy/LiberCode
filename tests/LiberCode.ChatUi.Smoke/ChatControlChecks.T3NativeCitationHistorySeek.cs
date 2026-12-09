using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeCitationHistorySeek()
    {
        const string quote = "First synthetic response";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("citation-history-fixture", "Fixture", "Citation history", Selection);
        var source = engine.AppendTurn(thread.ThreadId, "First synthetic prompt", quote, Selection);
        for (var i = 0; i < 24; i++)
            engine.AppendTurn(thread.ThreadId, $"Synthetic prompt {i}", $"Synthetic reply {i}", Selection);
        var view = CreateT3UiWorkspace(engine, engine.GetThread(thread.ThreadId)!);
        bool SourceProjected() => view.ActiveTurns.Any(turn => turn.Record.TurnId == source.TurnId && turn.HasFinalReply);
        var jumps = new List<(string Id, bool Projected)>();
        var jumpEvent = typeof(MainWindowViewModel).GetEvent("AssistantMessageRequested", BindingFlags.Instance | BindingFlags.NonPublic)!;
        jumpEvent.GetAddMethod(nonPublic: true)!.Invoke(view,
            new object[] { (Action<string>)(id => jumps.Add((id, SourceProjected()))) });

        Require(!SourceProjected() && view.ActiveTurns.FirstOrDefault()?.ShowEarlierHistory == true, "citation starts outside the native loaded window");
        view.OpenReplySourceCommand.Execute(new TurnReplyReference(thread.ThreadId, source.TurnId, quote));
        Require(jumps.SequenceEqual([(source.TurnId, true)]) && view.ActiveThread?.ThreadId == thread.ThreadId,
            "one local citation selection projects its earlier response before publishing the exact jump");

        var projected = view.ActiveTurns.ToArray();
        view.OpenReplySourceCommand.Execute(new TurnReplyReference(thread.ThreadId, "absent-citation", quote));
        Require(jumps.Count == 1 && view.AttachmentFeedback.Length > 0 && view.ActiveTurns.SequenceEqual(projected),
            "missing synthetic source reports unavailability without paging or jumping again");
    }
}
