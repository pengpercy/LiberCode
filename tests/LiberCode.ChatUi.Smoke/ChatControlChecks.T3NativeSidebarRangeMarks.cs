using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeSidebarRangeMarks()
    {
        var store = new InMemoryOrchestrationEngine();
        var threads = Enumerable.Range(0, 5)
            .Select(i => store.CreateThread("modifier-fixture", "Fixture", $"Synthetic row {i}", Selection)).ToArray();
        var workspace = new MainWindowViewModel(store, staticPreview: true);
        var order = workspace.RecentThreads.Select(row => row.Thread).ToArray();
        Require(order.Length == 5, "all five synthetic native rows are shown");
        workspace.SelectThreadCommand.Execute(order[1]);
        var sidebar = new WorkspaceSidebar { DataContext = workspace };
        var window = new Window { Width = 460, Height = 800, Content = sidebar };
        window.Show();
        try
        {
            Pump(110);
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Mark(2, mod);
            Mark(3, mod);
            Check(1, 2, 3);
            workspace.SelectThreadCommand.Execute(order[1]);
            Pump(70);
            Mark(3, RawInputModifiers.Shift);
            Check(1, 2, 3);
            Require(workspace.ActiveThread?.ThreadId == order[1].ThreadId,
                "range and toggle leave the current thread active");
            workspace.SelectThreadCommand.Execute(order[1]);
            workspace.ActiveThread = null;
            Pump(70);
            Mark(0, mod);
            Mark(1, mod);
            Mark(3, RawInputModifiers.Shift);
            Check(0, 1, 2, 3);
            Require(workspace.ActiveThread is null && order.All(thread => store.GetThread(thread.ThreadId)!.Turns.Count == 0),
                "range preserves out-of-range marks without activating or acting on a thread");
        }
        finally { window.Close(); }

        Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
            button.DataContext is ThreadRow row && row.Thread.ThreadId == id);

        void Check(params int[] indexes)
        {
            var expected = indexes.Select(index => order[index].ThreadId).ToHashSet();
            Require(workspace.SelectedThreads.Select(thread => thread.ThreadId).ToHashSet().SetEquals(expected) &&
                order.All(thread => Row(thread.ThreadId).Classes.Contains("batch") == expected.Contains(thread.ThreadId)),
                "exact ordered visible range is marked and reflected by native row classes");
        }

        void Mark(int index, RawInputModifiers modifiers)
        {
            var point = Center(Row(order[index].ThreadId), window);
            window.MouseDown(point, MouseButton.Left, modifiers);
            window.MouseUp(point, MouseButton.Left, modifiers);
            Pump(70);
        }
    }
}
