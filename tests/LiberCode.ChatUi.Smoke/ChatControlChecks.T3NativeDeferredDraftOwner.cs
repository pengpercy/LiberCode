using System.Reflection;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeDeferredDraftOwner()
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var engine = new InMemoryOrchestrationEngine();
        var a = engine.CreateThread("deferred-draft-fixture", "Fixture", "Draft A", Selection);
        var b = engine.CreateThread(a.ProjectId, "Fixture", "Draft B", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = b, ComposerText = "Draft B original" };
        workspace.ActiveThread = a;
        workspace.ComposerText = "Draft A original";
        var begin = typeof(MainWindowViewModel).GetMethod("BeginComposerImport", flags)!;
        var end = typeof(MainWindowViewModel).GetMethod("EndComposerImport", flags)!;

        // Reserve the actual native import owner, but inject no stream or image.
        var waiting = begin.Invoke(workspace, []) ?? throw new InvalidOperationException("No fixture import reservation.");
        var finished = false;
        try
        {
            var owner = waiting.GetType().GetProperty("Context")!;
            Require((string?)owner.GetValue(waiting) == a.ThreadId && workspace.IsAttachmentImporting,
                "the pending reservation captures its exact originating draft");
            workspace.ComposerText = "Draft A original updated";
            workspace.ActiveThread = b;
            Require((string?)owner.GetValue(waiting) == a.ThreadId && workspace.ComposerText == "Draft B original",
                "a thread switch exposes only the separate draft and cannot transfer the pending owner");

            end.Invoke(workspace, [waiting]);
            finished = true;
            Require(!workspace.IsAttachmentImporting && workspace.ComposerText == "Draft B original" &&
                    workspace.Attachments.Count == 0, "finishing a late synthetic operation leaves the visible draft intact");
            workspace.ActiveThread = a;
            Require(workspace.ComposerText == "Draft A original updated" && workspace.Attachments.Count == 0 &&
                    engine.GetThread(a.ThreadId)!.Turns.Count == 0 && engine.GetThread(b.ThreadId)!.Turns.Count == 0,
                "finishing a pending owner does not rewrite either draft or produce any messages");
        }
        finally
        {
            if (!finished) end.Invoke(workspace, [waiting]);
        }
    }
}
