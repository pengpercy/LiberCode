using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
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
            Sample(("fixture-host", "station", HostPressureKind.Memory),
                ("another-fixture", "worker", HostPressureKind.None));
            Pump(50);
            Require(button.IsEffectivelyVisible && label.Text is "station 内存不足" or "station is low on memory" &&
                    AutomationProperties.GetName(button) == label.Text,
                "a single strained machine among two supplies the visible and accessible memory warning");
            Sample(("fixture-host", "station", HostPressureKind.Cpu));
            Pump(50);
            Require(button.IsEffectivelyVisible && label.Text is "station 负载过高" or "station is overloaded",
                "one severe CPU host uses the T3 host-scoped overload label");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(50);
            var flyout = (Flyout)typeof(WorkspaceSidebar)
                .GetField("_hostPressureFlyout", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sidebar)!;
            var dismiss = ((StackPanel)flyout.Content!).Children.OfType<StackPanel>().Single().Children.OfType<Button>()
                .Single(choice => choice.Content is "Until it clears" or "直到恢复");
            dismiss.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!button.IsVisible, "Until it clears dismisses the actual native warning");
            Sample(("fixture-host", "station", HostPressureKind.Cpu));
            Require(!button.IsVisible, "the same unresolved warning remains dismissed on another passive sample");
            Sample(("fixture-host", "station", HostPressureKind.None));
            Pump(50);
            Require(!button.IsVisible, "a cleared or disconnected host does not leave a stale badge");
            Sample(("fixture-host", "station", HostPressureKind.Cpu));
            Require(button.IsVisible && label.Text is "station 负载过高" or "station is overloaded",
                "a new episode after a clear can surface the same host and pressure again");
            Sample(("fixture-host", "station", HostPressureKind.Memory),
                ("another-fixture", "worker", HostPressureKind.Disk));
            Pump(50);
            Require(button.IsEffectivelyVisible && label.Text is "2 台设备需要注意" or "2 machines need attention",
                "multiple severe hosts share one footer badge");

            var monitor = new HostPressureMonitor();
            var sampleAt = new DateTimeOffset(2026, 12, 10, 14, 0, 0, TimeSpan.Zero);
            const string urgent = "libercode-pressure-v1\nmemory-pressure 11\n";
            const string recovering = "libercode-pressure-v1\nmemory-pressure 6\n";
            Sample(("fixture-host", "station", monitor.ApplySample(urgent, sampleAt.AddSeconds(1))));
            Pump(50);
            Require(button.IsEffectivelyVisible && label.Text is "station 内存不足" or "station is low on memory",
                "the native footer marks the severe sample before the clock correction");
            Sample(("fixture-host", "station", monitor.ApplySample(recovering, sampleAt)));
            Pump(50);
            Require(!button.IsVisible, "the native footer discards pressure retained from a now-future sample");
            Sample(("fixture-host", "station", monitor.ApplySample(urgent, sampleAt.AddSeconds(2))));
            Pump(50);
            Require(button.IsEffectivelyVisible, "a new severe sample still appears after the clock correction");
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
