using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Reflection;
using LiberCode.Core.Projects;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void HostPressureWarning()
    {
        // No view model means no actual device probing. Samples only drive the visual behavior.
        var sidebar = new WorkspaceSidebar();
        var window = new Window { Width = 300, Height = 400, Content = sidebar };
        var button = sidebar.FindControl<Button>("HostPressureButton")!;
        var label = sidebar.FindControl<TextBlock>("HostPressureLabel")!;
        window.Show();
        try
        {
            Require(!button.IsVisible, "no badge without measured pressure");
            Sample(("fixture-host", "station", HostPressureKind.Cpu));
            Pump(50);
            Require(button.IsEffectivelyVisible && label.Text is "station 负载过高" or "station is overloaded",
                "one severe CPU host uses the T3 host-scoped overload label");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(50);
            Sample(("fixture-host", "station", HostPressureKind.None));
            Pump(50);
            Require(!button.IsVisible, "a cleared or disconnected host does not leave a stale badge");
            Sample(("fixture-host", "station", HostPressureKind.Memory),
                ("another-fixture", "worker", HostPressureKind.Disk));
            Pump(50);
            Require(button.IsEffectivelyVisible && label.Text is "2 台设备需要注意" or "2 machines need attention",
                "multiple severe hosts share one footer badge");
        }
        finally { window.Close(); }

        void Sample(params (string Id, string Name, HostPressureKind Kind)[] items)
        {
            var type = typeof(WorkspaceSidebar).GetNestedType("StrainedHost", BindingFlags.NonPublic)!;
            var array = Array.CreateInstance(type, items.Length);
            for (var i = 0; i < items.Length; i++)
                array.SetValue(Activator.CreateInstance(type, items[i].Id, items[i].Name, items[i].Kind), i);
            typeof(WorkspaceSidebar).GetMethod("ShowHostPressure", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(sidebar, [array]);
        }
    }
}
