using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native settings-window model counterpart. No actual window is opened,
    // no Usage reader is bound, and there is no router or remote pairing.
    internal static void T3NativeThreadSettingsContext()
    {
        var engine = new InMemoryOrchestrationEngine();
        var a = engine.CreateThread("fixture", "Fixture", "Thread A", Selection);
        var b = engine.CreateThread("fixture", "Fixture", "Thread B", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = a };

        vm.ToggleSettingsCommand.Execute(null);
        vm.Settings.OpenPage("General");
        Require(vm.IsSettingsOpen && vm.ActiveThread?.ThreadId == a.ThreadId,
            "opening native settings preserves the selected synthetic conversation");
        vm.Settings.OpenPage("Usage");
        Require(vm.Settings.SelectedPage?.Name == "Usage" && vm.ActiveThread?.ThreadId == a.ThreadId,
            "local Usage page selection doesn't change the active conversation");

        vm.ToggleSettingsCommand.Execute(null);
        vm.ActiveThread = b;
        vm.ToggleSettingsCommand.Execute(null);
        vm.Settings.OpenPage("General");
        Require(vm.IsSettingsOpen && vm.ActiveThread?.ThreadId == b.ThreadId,
            "reopening settings after another local selection preserves the new thread");

        vm.ToggleSettingsCommand.Execute(null);
        vm.ActiveThread = null;
        vm.ToggleSettingsCommand.Execute(null);
        Require(vm.IsSettingsOpen && vm.ActiveThread is null,
            "opening settings with no selected conversation does not restore a stale thread");
    }
}
