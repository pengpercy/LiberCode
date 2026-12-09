using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeComposerActionVisibility()
    {
        var engine = new InMemoryOrchestrationEngine();
        var original = engine.CreateThread("passive-actions", "Fixture", "Composer action states", Selection);
        var vm = CreateT3UiWorkspace(engine, original);
        const string draft = "Inert in-memory draft";
        vm.ComposerText = draft;
        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 940, Height = 620, Content = composer };
        using var ownershipMarker = new CancellationTokenSource();
        var owners = (Dictionary<string, CancellationTokenSource>)typeof(MainWindowViewModel)
            .GetField("_liveRuns", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        window.Show();
        try
        {
            var send = composer.FindControl<Button>("PrimarySendButton")!;
            var followUp = composer.FindControl<Button>("FollowUpSendButton")!;
            var stop = composer.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("stop"));
            Pump(180);
            Require(send.IsEffectivelyVisible && send.IsEffectivelyEnabled &&
                !stop.IsEffectivelyVisible && !followUp.IsEffectivelyVisible,
                "the idle desktop composer presents ordinary Send");

            vm.ActiveThread = original with { Status = ThreadStatus.Starting };
            vm.ComposerText = draft;
            Pump(120);
            Require(stop.IsEffectivelyVisible && !stop.IsEffectivelyEnabled &&
                followUp.IsEffectivelyVisible && !followUp.IsEffectivelyEnabled && !send.IsEffectivelyVisible,
                "a reported run without an owned stop target cannot activate Stop or follow-up");

            owners[original.ThreadId] = ownershipMarker;
            vm.ActiveThread = original with { Status = ThreadStatus.Running };
            vm.ComposerText = draft;
            Pump(120);
            Require(stop.IsEffectivelyVisible && stop.IsEffectivelyEnabled &&
                followUp.IsEffectivelyVisible && followUp.IsEffectivelyEnabled && !send.IsEffectivelyVisible,
                "the owned snapshot exposes enabled Stop and a separate draft follow-up, not the idle Send button");
            Require(ReferenceEquals(stop.Parent, send.Parent), "Stop and ordinary Send share the desktop primary seat");

            owners.Remove(original.ThreadId);
            vm.ActiveThread = original;
            vm.ComposerText = draft;
            Pump(120);
            Require(send.IsEffectivelyVisible && send.IsEffectivelyEnabled && !stop.IsEffectivelyVisible &&
                !followUp.IsEffectivelyVisible && !ownershipMarker.IsCancellationRequested &&
                vm.ComposerText == draft && engine.GetThread(original.ThreadId)!.Turns.Count == 0,
                "model snapshots can restore Send without invoking an action, losing the draft, or cancelling work");
        }
        finally
        {
            owners.Remove(original.ThreadId);
            window.Close();
        }
    }
}
