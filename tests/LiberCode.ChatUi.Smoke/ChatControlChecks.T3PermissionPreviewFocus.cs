using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3PermissionPreviewFocus()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true)
        {
            IsModelPickerOpen = true
        };
        var initialMode = workspace.ActiveRuntimeMode;
        var initialLabel = workspace.ActiveRuntimeModeLabel;
        var picker = new ProviderModelPicker { DataContext = workspace };
        var window = new Window { Width = 780, Height = 600, Content = picker };
        window.Show();
        try
        {
            Pump(170);
            var trigger = picker.FindControl<Button>("PermissionsTrigger")!;
            var panel = picker.FindControl<Border>("PermissionsPanel")!;
            Require(trigger.IsEffectivelyVisible && !panel.IsEffectivelyVisible,
                "the native picker keeps the permissions preview closed until requested");
            trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(130);
            var rows = panel.GetVisualDescendants().OfType<RadioButton>().ToArray();
            var active = rows.Single(row => row.IsChecked == true);
            Require(panel.IsEffectivelyVisible && active.IsFocused &&
                !string.IsNullOrWhiteSpace(AutomationProperties.GetName(active)),
                "opening the permission preview focuses the checked and named option");
            var supervised = rows.Single(row => Equals(row.Tag, "ApprovalRequired"));
            var autoAccept = rows.Single(row => Equals(row.Tag, "AutoAcceptEdits"));
            Require(supervised.Focus(), "the passive supervised preview option can receive focus");
            Pump(45);
            var supervisedDescription = workspace.PermissionDescription;

            Press(Key.Right, PhysicalKey.ArrowRight);
            Require(autoAccept.IsFocused && workspace.PermissionDescription != supervisedDescription &&
                workspace.PermissionDescription.Length > 0 && workspace.ActiveRuntimeMode == initialMode &&
                workspace.ActiveRuntimeModeLabel == initialLabel && active.IsChecked == true,
                "arrow traversal updates the description without changing the active mode or checked option");

            Press(Key.Escape, PhysicalKey.Escape);
            Require(!panel.IsEffectivelyVisible && trigger.IsFocused && workspace.ActiveRuntimeMode == initialMode,
                "Cancel closes only the preview and restores focus without applying a permission");
        }
        finally { window.Close(); }

        void Press(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.None, physical, null);
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
            Pump(75);
        }
    }
}
