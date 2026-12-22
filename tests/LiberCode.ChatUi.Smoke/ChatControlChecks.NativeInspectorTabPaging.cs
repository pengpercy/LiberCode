using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorTabPaging()
    {
        // Frozen RightPanelTabs.tsx:1278–1305,1826–1866: explicit visible
        // overflow paging controls, without changing the selected or open tabs.
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        foreach (var surface in MainWindowViewModel.Surfaces)
            workspace.ActiveRightPanelTab = surface.Id;
        workspace.ActiveRightPanelTab = "Files";
        workspace.IsRightPanelOpen = true;
        workspace.ComposerText = "untouched local draft";
        var window = new MainWindow { Width = 1150, Height = 760, DataContext = workspace };
        // MainWindow owns the real titlebar and inspector added by its constructor.
        window.Show();
        try
        {
            window.Activate();
            var add = window.FindControl<Button>("AddPanelButton")!;
            var flyout = (Flyout)add.Flyout!;
            var viewer = add.GetVisualParent()!.GetVisualDescendants().OfType<ScrollViewer>().Single();
            Border[] Chips() => viewer.GetVisualDescendants().OfType<Border>()
                .Where(chip => chip.Classes.Contains("inspectorTabChip")).ToArray();
            bool RealHit(Control c) => c.Bounds.Width > 0 && c.Bounds.Height > 0 &&
                window.InputHitTest(Center(c, window)) is Visual hit &&
                (ReferenceEquals(hit, c) || c.IsVisualAncestorOf(hit));
            var order = workspace.InspectorTabs.Select(tab => tab.Id).ToArray();
            bool TabsUnchanged() => workspace.IsFilesTab && workspace.ComposerText == "untouched local draft" &&
                workspace.InspectorTabs.Select(tab => tab.Id).SequenceEqual(order);

            WaitFor(() => window.IsActive && RealHit(add) && viewer.Viewport.Width > 0 &&
                viewer.Extent.Width > viewer.Viewport.Width + 0.5 && Chips().Length == order.Length &&
                Chips().Length >= 2 && RealHit(Chips()[0]) && !RealHit(Chips()[^1]),
                "a real populated native inspector strip clips trailing tabs without sacrificing the Add hit");
            var left = window.FindControl<Button>("InspectorTabPageLeft");
            var right = window.FindControl<Button>("InspectorTabPageRight");
            Require(left is { IsEffectivelyVisible: true, IsEnabled: false } &&
                right is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && RealHit(right),
                "native inspector overflow arrows red: the real clipped tab strip offers physical forward paging");
            var previous = left!;
            var next = right!;
            HitAdd();

            var pages = 0;
            while (next.IsEffectivelyEnabled && pages++ < 12)
            {
                Require(RealHit(next), "the next-page action owns its actual visible pointer hit");
                var before = viewer.Offset.X;
                Click(window, next, 100);
                Require(viewer.Offset.X > before && TabsUnchanged(),
                    "physical next-page click scrolls only the real strip, preserving selection/order/draft");
            }
            Require(viewer.Offset.X > 0 && !next.IsEffectivelyEnabled && previous.IsEffectivelyEnabled &&
                RealHit(Chips()[^1]) && TabsUnchanged(),
                "the final actual tab becomes reachable and right paging stops at the measured end");
            HitAdd();
            pages = 0;
            while (previous.IsEffectivelyEnabled && pages++ < 12)
            {
                Require(RealHit(previous), "the previous-page action owns its actual visible pointer hit");
                var before = viewer.Offset.X;
                Click(window, previous, 100);
                Require(viewer.Offset.X < before && TabsUnchanged(), "physical previous-page click keeps native tab identity stable");
            }
            Require(viewer.Offset.X < 0.5 && !previous.IsEffectivelyEnabled && RealHit(Chips()[0]),
                "paging back exposes the first actual tab without overscrolling");

            for (var i = 0; i < 12 && next.IsEffectivelyEnabled; i++) Click(window, next, 100);
            Require(!next.IsEffectivelyEnabled && viewer.Offset.X > 0 &&
                Math.Abs(viewer.Offset.X - Math.Max(0, viewer.Extent.Width - viewer.Viewport.Width)) < 0.5,
                "the measured right endpoint is reached before removing the passive tabs");
            foreach (var id in order.Where(id => id != "Files"))
            {
                var tab = workspace.InspectorTabs.Single(item => item.Id == id);
                workspace.CloseInspectorTabCommand.Execute(tab);
                Pump(40);
            }
            WaitFor(() => Chips().Length == 1 && viewer.Extent.Width <= viewer.Viewport.Width + 0.5 &&
                viewer.Offset.X < 0.5 && !previous.IsEffectivelyVisible && !next.IsEffectivelyVisible &&
                workspace.IsFilesTab && workspace.ComposerText == "untouched local draft" && RealHit(add),
                "when real inactive tabs close from the right endpoint, fit hides paging and restores a valid offset");
            HitAdd();
            var priorWidth = window.Bounds.Width;
            window.Width = 1320;
            WaitFor(() => window.Bounds.Width > priorWidth + 100 && viewer.Extent.Width <= viewer.Viewport.Width + 0.5 &&
                viewer.Offset.X < 0.5 && !previous.IsEffectivelyVisible && !next.IsEffectivelyVisible && RealHit(add),
                "resizing the real fitted window leaves paging hidden and preserves Add hit ownership");
            HitAdd();

            void HitAdd()
            {
                Require(RealHit(add), "Add remains outside paging and retains the actual input hit");
                Click(window, add, 120);
                WaitFor(() => flyout.IsOpen, "physical Add still opens its original native popup once");
                flyout.Hide();
                Pump(80);
            }
        }
        finally { window.Close(); }
    }
}
