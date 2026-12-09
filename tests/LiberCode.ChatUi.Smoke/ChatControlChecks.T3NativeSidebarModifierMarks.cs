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
    internal static void T3NativeSidebarModifierMarks()
    {
        var store = new InMemoryOrchestrationEngine();
        foreach (var index in Enumerable.Range(0, 5))
            store.CreateThread("modifier-fixture", "Fixture", $"Synthetic row {index}", Selection);
        var workspace = new MainWindowViewModel(store, staticPreview: true);
        // Shift is defined over displayed rows, not creation order. Synthetic
        // timestamps may tie; don't depend on their incidental tie-breaker.
        var threads = workspace.RecentThreads.Select(row => row.Thread).ToArray();
        Require(threads.Length == 5, "all five synthetic rows appear");
        workspace.SelectThreadCommand.Execute(threads[1]);
        var sidebar = new WorkspaceSidebar { DataContext = workspace };
        var window = new Window { Width = 460, Height = 800, Content = sidebar };
        window.Show();
        try
        {
            Pump(110);
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Mark(0, mod);
            Mark(2, mod);
            Mark(3, RawInputModifiers.Shift);
            var hits = workspace.SelectedThreads.Select(t => t.ThreadId).ToHashSet();
            Require(hits.SetEquals(threads.Take(4).Select(thread => thread.ThreadId)) &&
                    workspace.ActiveThread?.ThreadId == threads[1].ThreadId,
                "modifier clicks preserve existing marks, mark chosen targets, and never navigate away from the active thread");
            Require(hits.All(id => Row(id).Classes.Contains("batch")) && store.GetThread(threads[1].ThreadId)!.Turns.Count == 0,
                "the actual native row decoration reflects the batch marks without taking an action on them");
        }
        finally { window.Close(); }

        Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
            button.DataContext is ThreadRow row && row.Thread.ThreadId == id);

        void Mark(int index, RawInputModifiers modifiers)
        {
            var point = Center(Row(threads[index].ThreadId), window);
            window.MouseDown(point, MouseButton.Left, modifiers);
            window.MouseUp(point, MouseButton.Left, modifiers);
            Pump(70);
        }
    }
}
