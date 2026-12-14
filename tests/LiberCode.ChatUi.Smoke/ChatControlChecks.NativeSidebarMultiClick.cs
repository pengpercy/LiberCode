using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Sidebar.browser.test.tsx:412: a counted repeat on the current
    // row must not create another navigation intent.
    internal static void NativeSidebarMultiClick()
    {
        var seed = new InMemoryOrchestrationEngine();
        var a = seed.CreateThread("multiclick", "Fixture", "First conversation", Selection);
        var b = seed.CreateThread("multiclick", "Fixture", "Other conversation", Selection);
        var vm = new MainWindowViewModel(new InMemoryOrchestrationEngine([a, b]), staticPreview: true);
        vm.ActiveThread = a;
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 440, Height = 740, Content = sidebar };
        window.Show();
        try
        {
            Pump(160);
            var first = Row(a.ThreadId);
            var sawCount = 0;
            sidebar.AddHandler(InputElement.PointerPressedEvent, (_, press) => sawCount = press.ClickCount,
                RoutingStrategies.Tunnel, handledEventsToo: true);
            var request = typeof(MainWindowViewModel).GetField("_threadSelectionRequest",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            var p = Center(first, window);
            window.MouseMove(p);
            window.MouseDown(p, MouseButton.Left);
            window.MouseUp(p, MouseButton.Left);
            var afterFirstClick = (int)request.GetValue(vm)!;
            window.MouseDown(p, MouseButton.Left);
            window.MouseUp(p, MouseButton.Left);
            Require(sawCount == 2, "the second native press carries the platform click count");
            Require((int)request.GetValue(vm)! == afterFirstClick && vm.ActiveThread?.ThreadId == a.ThreadId,
                "counted repeat on the current sidebar row does not navigate again");
            var other = Center(Row(b.ThreadId), window);
            window.MouseMove(other);
            window.MouseDown(other, MouseButton.Left);
            window.MouseUp(other, MouseButton.Left);
            WaitFor(() => vm.ActiveThread?.ThreadId == b.ThreadId, "another sidebar row is still immediately selectable");
        }
        finally { window.Close(); }

        Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
            button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
    }
}
