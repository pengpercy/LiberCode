using System.Reflection;
using Avalonia.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeChatCanvasRepeatedMeasure()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("chat-canvas-measure-fixture", "Fixture", "Measured canvas", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true)
        {
            ActiveThread = thread,
            IsRightPanelOpen = false,
            IsThreadDetailsOpen = true,
            ComposerText = "Unsent measurement fixture"
        };
        var window = new MainWindow { Width = 1600, Height = 760, DataContext = workspace };
        window.Show();
        try
        {
            Pump(240);
            var grid = window.FindControl<Grid>("ConversationPane")!;
            var details = window.FindControl<Border>("DetailsPane")!;
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var track = grid.ColumnDefinitions[1];
            var measure = typeof(MainWindow).GetMethod("UpdatePaneLayout", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var visibilityChanges = 0;
            workspace.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainWindowViewModel.ShowInlineThreadDetails)) visibilityChanges++;
            };

            Require(workspace.ShowInlineThreadDetails && track.Width.Value > 0,
                "wide canvas projects the detail track");
            VerifyRepeatedMeasure();

            window.Width = 1170;
            Pump(250);
            Require(!workspace.ShowInlineThreadDetails && track.Width.Value == 0 && visibilityChanges == 1,
                "a genuinely different available width changes the active details layout once");
            VerifyRepeatedMeasure();
            Require(workspace.ComposerText == "Unsent measurement fixture" &&
                    engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "repeated canvas measurement never alters or submits the passive draft");

            void VerifyRepeatedMeasure()
            {
                var oldWidth = track.Width;
                var oldChanges = visibilityChanges;
                // Native Bounds notifications can already elide an identical
                // value; force the actual computation so its idempotence is tested.
                measure.Invoke(window, [workspace, false]);
                measure.Invoke(window, [workspace, false]);
                Pump(100);
                Require(ReferenceEquals(track, grid.ColumnDefinitions[1]) &&
                        ReferenceEquals(details, window.FindControl<Border>("DetailsPane")) &&
                        ReferenceEquals(composer, window.FindControl<Composer>("ChatComposer")) &&
                        track.Width == oldWidth && visibilityChanges == oldChanges,
                    "identical measurements retain native control identity and produce no visibility change");
            }
        }
        finally { window.Close(); }
    }
}
