using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeModelPickPersistence()
    {
        const string alias = "fixture-legacy";
        const string target = "fixture-next";
        var stored = Selection with { Effort = "high" };
        var aliased = stored with { ModelId = alias };
        var engine = new InMemoryOrchestrationEngine();
        var ordinary = engine.CreateThread("fixture", "Fixture", "Same instance", stored);
        var legacy = engine.CreateThread("fixture", "Fixture", "Saved alias", aliased);
        var historicalAnswer = engine.AppendTurn(ordinary.ThreadId, "Existing prompt", "Existing answer", stored);
        var legacyAnswer = engine.AppendTurn(legacy.ThreadId, "Legacy prompt", "Legacy answer", aliased);
        var workspace = new MainWindowViewModel(engine, staticPreview: true);
        ModelDescriptor[] models =
        [
            new(stored.ModelId, "Original model", stored.Driver, ["default", "high"], "default", Aliases: [alias]),
            new(target, "Next model", stored.Driver, ["default"], "default"),
        ];
        ProviderInstanceInfo[] providers = [new(stored.InstanceId, stored.Driver, "Offline fixture", "", true, true, models)];
        typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace, providers);
        workspace.ActiveThread = null;
        workspace.ActiveThread = engine.GetThread(ordinary.ThreadId);
        Require(workspace.SelectedModel?.Id == stored.ModelId && workspace.SelectedEffort == "high",
            "the existing thread starts on its stored non-default effort");

        Pick(target);
        var updated = engine.GetThread(ordinary.ThreadId)!;
        Require(updated.Selection == (stored with { ModelId = target, Effort = "default" }) &&
            updated.Turns.Single() == historicalAnswer && Switches(ordinary.ThreadId) == 1,
            "different same-instance model writes one model event before sending, without modifying the existing turn");
        Require(engine.GetThread(legacy.ThreadId)?.Selection == aliased && Switches(legacy.ThreadId) == 0,
            "picking on one thread does not modify metadata for the other");

        workspace.ActiveThread = engine.GetThread(legacy.ThreadId);
        Require(workspace.SelectedModel?.Id == stored.ModelId && workspace.SelectedEffort == "high",
            "a configured alias displays the canonical model and the stored effort");
        Pick(stored.ModelId);
        var normalized = engine.GetThread(legacy.ThreadId)!;
        Require(normalized.Selection == stored && normalized.Turns.Single() == legacyAnswer &&
            Switches(legacy.ThreadId) == 1 && Switches(ordinary.ThreadId) == 1,
            "canonical re-pick stores the ID but keeps options, does not resend or rewrite either history");
        Console.WriteLine("T3 model pick: local existing-thread commit without send, isolated thread history and alias effort preserved.");

        void Pick(string modelId)
        {
            workspace.ModelSearch = modelId;
            workspace.SelectModelCommand.Execute(workspace.PickerModels.Single(row => row.Model.Id == modelId && row.IsSelectable));
        }
        int Switches(string threadId) => engine.GetEvents(threadId).Count(item => item.EventType == "thread.model_switched");
    }
}
