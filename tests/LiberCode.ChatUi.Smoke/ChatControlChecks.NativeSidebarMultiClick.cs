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
            Button? deliverCountTwoTo = null;
            sidebar.AddHandler(InputElement.PointerPressedEvent, (_, press) =>
            {
                if (deliverCountTwoTo is { } expected && press.Source is Avalonia.Visual source &&
                    ReferenceEquals(source.FindAncestorOfType<Button>(includeSelf: true), expected))
                {
                    // Match the upstream synthetic MouseEvent(detail: 2) while
                    // retaining real native hit-testing, Button and release routing.
                    typeof(PointerPressedEventArgs).GetField("<ClickCount>k__BackingField",
                        BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(press, 2);
                    deliverCountTwoTo = null;
                }
                sawCount = press.ClickCount;
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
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
            var otherRow = Row(b.ThreadId);
            var other = Center(otherRow, window);
            window.MouseMove(other);
            deliverCountTwoTo = otherRow;
            window.MouseDown(other, MouseButton.Left);
            window.MouseUp(other, MouseButton.Left);
            Require(deliverCountTwoTo is null && sawCount == 2,
                "the actual pointer route delivered a counted press to the other button");
            WaitFor(() => vm.ActiveThread?.ThreadId == b.ThreadId,
                "a click with count two on a different native row still selects it");
            Pump(100);
            var neighbor = Row(b.ThreadId);
            Require(neighbor.Parent is Grid grid && grid.Children.OfType<TextBox>().Single() is { IsVisible: false },
                "the different row has no same-row first selection receipt and may not enter inline rename");
        }
        finally { window.Close(); }

        Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
            button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
    }
}
