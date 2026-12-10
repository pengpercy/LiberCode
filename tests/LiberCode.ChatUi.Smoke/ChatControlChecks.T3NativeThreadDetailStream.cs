using System.Collections.Specialized;
using System.Reflection;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeThreadDetailStream()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture", "Fixture", "Inert stream projection", Selection);
        var workspace = CreateT3UiWorkspace(engine, thread);
        var model = new ChatTurnViewModel(new("fixture-turn", "Fixture", "", "Fixture", "Offline",
            "", Time, [], [], Execution: new(Selection, null, null))) { IsLive = true };
        workspace.ActiveTurns.Add(model);
        var rows = workspace.ActiveTurns;
        var context = workspace.ActiveThread;
        var notifications = 0;
        var textEvents = new List<string>();
        ((INotifyCollectionChanged)rows).CollectionChanged += (_, _) => notifications++;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ChatTurnViewModel.StreamingText))
                textEvents.Add(model.StreamingText);
        };
        var append = typeof(ChatTurnViewModel).GetMethod("AppendReply", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var complete = typeof(ChatTurnViewModel).GetMethod("Complete", BindingFlags.Instance | BindingFlags.NonPublic)!;

        append.Invoke(model, ["\n", false]);
        Require(textEvents.Count == 0, "a whitespace-only prefix does not emit a visible reply");
        append.Invoke(model, ["Hel", false]);
        append.Invoke(model, ["lo", false]);
        Require(textEvents.SequenceEqual(new[] { "\nHel", "\nHello" }),
            "the real native stream projection delivers each text delta to the stable row");
        Require(!model.HasFinalReply && notifications == 0 && ReferenceEquals(context, workspace.ActiveThread) &&
            ReferenceEquals(rows, workspace.ActiveTurns) && ReferenceEquals(rows.Single(), model),
            "streamed text does not replace the thread, row collection or row");

        complete.Invoke(model, [model.Record with { AssistantMarkdown = "Hello!" }]);
        Require(!model.IsLive && model.HasFinalReply && model.AssistantMessage == "Hello!" &&
            notifications == 0 && ReferenceEquals(rows.Single(), model),
            "settlement changes the row's structural presentation without replacing its identity");
    }
}
