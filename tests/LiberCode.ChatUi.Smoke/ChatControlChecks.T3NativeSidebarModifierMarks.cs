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
        var threads = Enumerable.Range(0, 5)
            .Select(i => store.CreateThread("modifier-fixture", "Fixture", $"Synthetic row {i}", Selection)).ToArray();
        var workspace = new MainWindowViewModel(store, staticPreview: true) { ActiveThread = threads[1] };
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
            Require(hits.IsSupersetOf(new[] { threads[0].ThreadId, threads[2].ThreadId, threads[3].ThreadId }) &&
                    !hits.Contains(threads[4].ThreadId) && workspace.ActiveThread?.ThreadId == threads[1].ThreadId,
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
