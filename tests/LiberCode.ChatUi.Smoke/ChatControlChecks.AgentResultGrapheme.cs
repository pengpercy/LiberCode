using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void NativeAgentResultGraphemeHover()
    {
        var engine = new InMemoryOrchestrationEngine();
        var parent = engine.CreateThread("fixture", "Fixture", "Unicode hover", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = parent };
        var coordinator = (DelegationCoordinator)typeof(MainWindowViewModel)
            .GetField("_delegations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(workspace)!;
        var prefix = new string('a', NativeAgentResultPreview.MaximumDisplayCharacters - 4);
        const string flag = "🇨🇳";
        var original = prefix + flag + "  final source";
        coordinator.ApplyNative(parent.ThreadId, "outer", "fixture", "Unicode fixture task", Selection,
            DelegatedTaskState.Completed, original);
        var sidebar = new ThreadDetails { DataContext = workspace };
        var window = new Window { Width = 600, Height = 740, Content = sidebar };
        window.Show();
        try
        {
            var previous = sidebar.FindControl<ToggleButton>("PreviousAgentsDisclosure")!;
            WaitFor(() => previous.IsEffectivelyVisible, "native previous-agent disclosure appears");
            Click(window, previous);
            Button? row = null;
            WaitFor(() => (row = sidebar.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                    button.IsEffectivelyVisible && button.DataContext is AgentRunRow && ToolTip.GetTip(button) is ToolTip)) is not null,
                "actual native agent row has the application hover tooltip");
            var tip = (ToolTip)ToolTip.GetTip(row!)!;
            ToolTip.SetIsOpen(row!, true);
            WaitFor(() => tip.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == prefix + "…"),
                "the real tooltip displays a whole-grapheme excerpt with one omission marker");
            Require(coordinator.ListByParent(parent.ThreadId).Single().Summary == original,
                "clipping the hover surface changes neither the exact summary nor its association");
            ToolTip.SetIsOpen(row!, false);
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(workspace, null);
        }
        Console.WriteLine("Native agent hover: whole grapheme at truncation, no padding before the ellipsis, source stays exact.");
    }
}
