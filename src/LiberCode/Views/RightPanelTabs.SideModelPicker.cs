using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private Flyout? _sideModelFlyout;

    private void CloseSideModelFlyout()
    {
        var old = _sideModelFlyout;
        _sideModelFlyout = null;
        old?.Hide();
    }

    internal bool RouteSideModelShortcut(MainWindowViewModel owner, KeyEventArgs args)
    {
        if (!ReferenceEquals(owner, _workspace) || !SideChat.IsEffectivelyVisible || args.Source is not Visual source ||
            source != SideChat && !SideChat.IsVisualAncestorOf(source) ||
            owner.Settings.ResolvePickerShortcut(args, pickerOpen: false) is not
                (ModelPickerShortcuts.Toggle or ModelPickerShortcuts.Effort)) return false;

        // A model chord from this pane must never open the main composer picker.
        // Only the exact side editor owns keyboard opening.
        if (!ReferenceEquals(source, SideReplyInput) || !SideReplyInput.IsFocused ||
            args.Key is Key.ImeProcessed or Key.DeadCharProcessed || WorkspaceShortcutKeys.IsAltGraphText(args) ||
            SideReplyInput.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 }))
            return true;
        if (owner.IsOverlayOpen || owner.IsSettingsOpen || owner.IsModelPickerOpen || owner.IsComposerMenuOpen) return true;
        args.Handled = true;
        ToggleSideModelFlyout(owner);
        return true;
    }

    private void SideModelClick(object? sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(sender, SideModelButton) && _workspace is { } owner)
            ToggleSideModelFlyout(owner);
    }

    private void ToggleSideModelFlyout(MainWindowViewModel owner)
    {
        if (_sideModelFlyout is { IsOpen: true }) { CloseSideModelFlyout(); return; }
        if (!SideModelButton.IsEffectivelyVisible || !SideModelButton.IsEffectivelyEnabled ||
            !ReferenceEquals(_workspace, owner)) return;
        if (owner.OpenSideModelMenu() is not { } menu)
        {
            owner.SideMessageFeedback = UiText.T("暂时无法更改此侧聊的模型。");
            return;
        }

        var choices = new StackPanel { Spacing = 2 };
        var content = new ScrollViewer { Name = "SideModelOptions", Content = choices, MaxHeight = 320 };
        AutomationProperties.SetName(content, UiText.T("侧聊模型和推理强度"));
        var flyout = new Flyout { Content = content, Placement = PlacementMode.TopEdgeAlignedRight };
        _sideModelFlyout = flyout;
        var feedback = new TextBlock { IsVisible = false, Text = UiText.T("侧聊已变更，未保存模型选择。") };
        choices.Children.Add(feedback);
        Button? selected = null;
        foreach (var choice in menu.Choices)
        {
            var button = new Button { Content = choice.Label, Classes = { "ghost", "row" } };
            AutomationProperties.SetName(button, choice.Label);
            choices.Children.Add(button);
            if (choice.Selection == menu.Child.Selection)
            {
                button.Classes.Add("selected");
                selected = button;
            }
            button.Click += (_, _) =>
            {
                if (!flyout.IsOpen || !ReferenceEquals(_sideModelFlyout, flyout) ||
                    !ReferenceEquals(_workspace, owner) || !SideModelButton.IsEffectivelyVisible) return;
                if (!owner.TryPickSideModel(menu, choice))
                {
                    feedback.IsVisible = true;
                    return;
                }
                if (ReferenceEquals(_sideModelFlyout, flyout)) CloseSideModelFlyout();
                if (ReferenceEquals(_workspace, owner) && SideReplyInput.IsEffectivelyVisible) SideReplyInput.Focus();
            };
        }
        content.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (owner.Settings.ResolvePickerShortcut(args, pickerOpen: false) is not ModelPickerShortcuts.Toggle) return;
            args.Handled = true;
            CloseSideModelFlyout();
            if (ReferenceEquals(_workspace, owner) && SideReplyInput.IsEffectivelyVisible) SideReplyInput.Focus();
        }, RoutingStrategies.Tunnel);
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_sideModelFlyout, flyout)) _sideModelFlyout = null;
        };
        flyout.Opened += (_, _) => (selected ?? choices.Children.OfType<Button>().First()).Focus();
        flyout.ShowAt(SideModelButton);
    }
}
