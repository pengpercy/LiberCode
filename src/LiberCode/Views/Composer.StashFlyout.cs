using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private sealed class NativeStashPopup(Flyout flyout, StackPanel list, MainWindowViewModel workspace,
        string threadId, long visit)
    {
        internal Flyout Flyout { get; } = flyout;
        internal StackPanel List { get; } = list;
        internal MainWindowViewModel Workspace { get; } = workspace;
        internal string ThreadId { get; } = threadId;
        internal long Visit { get; } = visit;
        internal List<Button> RestoreButtons { get; } = [];
        internal int RenderGeneration { get; set; }
        internal bool ReturnToEditor { get; set; }
    }

    private NativeStashPopup? _nativeStashPopup;

    private void ObserveNativeStashPopup()
    {
        DataContextChanged += (_, _) => _nativeStashPopup?.Flyout.Hide();
        DetachedFromVisualTree += (_, _) => _nativeStashPopup?.Flyout.Hide();
    }

    private void NativeStashOpened(object? sender, EventArgs args)
    {
        if (sender is not Flyout flyout) return;
        if (flyout.Content is not ScrollViewer { Content: StackPanel list } ||
            DataContext is not MainWindowViewModel workspace || workspace.ActiveThread?.ThreadId is not { } thread ||
            !workspace.OwnsNativeStashPopup(thread, workspace.NativeStashVisit))
        {
            flyout.Hide();
            return;
        }
        var state = new NativeStashPopup(flyout, list, workspace, thread, workspace.NativeStashVisit);
        _nativeStashPopup = state;
        list.AddHandler(KeyDownEvent, NativeStashKeyDown, RoutingStrategies.Tunnel);
        workspace.PropertyChanged += NativeStashScopeChanged;
        RefreshNativeStashRows(state, 0);
    }

    private void NativeStashScopeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_nativeStashPopup is { } state && !OwnsNativeStashPopup(state)) state.Flyout.Hide();
    }

    private bool OwnsNativeStashPopup(NativeStashPopup state) => ReferenceEquals(_nativeStashPopup, state) &&
        ReferenceEquals(DataContext, state.Workspace) && state.Workspace.OwnsNativeStashPopup(state.ThreadId, state.Visit);

    private void NativeStashClosed(object? sender, EventArgs args)
    {
        if (_nativeStashPopup is not { } state || !ReferenceEquals(state.Flyout, sender)) return;
        _nativeStashPopup = null;
        state.Workspace.PropertyChanged -= NativeStashScopeChanged;
        state.List.RemoveHandler(KeyDownEvent, NativeStashKeyDown);
        state.List.Children.Clear();
        state.RestoreButtons.Clear();
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(DataContext, state.Workspace) || _nativeStashPopup is not null ||
                state.Workspace.ActiveThread?.ThreadId != state.ThreadId || state.Workspace.NativeStashVisit != state.Visit)
                return;
            if (state.ReturnToEditor) { FocusEditorAtEnd(); return; }
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control
                { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } focused &&
                !ReferenceEquals(focused, ComposerStashBadge)) return;
            if (ComposerStashBadge.IsEffectivelyVisible) ComposerStashBadge.Focus();
            else if (MessageInput.IsEffectivelyVisible) MessageInput.Focus();
        }, DispatcherPriority.Input);
    }

    private void RefreshNativeStashRows(NativeStashPopup state, int focusIndex)
    {
        state.List.Children.Clear();
        state.RestoreButtons.Clear();
        var generation = ++state.RenderGeneration;
        var choices = state.Workspace.ReadNativeStashChoices();
        if (choices.Count == 0)
        {
            state.Flyout.Hide();
            return;
        }
        foreach (var choice in choices)
        {
            var caption = string.IsNullOrWhiteSpace(choice.Entry.Preview)
                ? UiText.T("含附件或回复的提示词") : choice.Entry.Preview;
            var restore = new Button { Content = caption, HorizontalAlignment = HorizontalAlignment.Stretch };
            restore.Classes.Add("soft");
            restore.Classes.Add("stashRestore");
            AutomationProperties.SetName(restore, UiText.T("取回暂存提示词") + " " + caption);
            var delete = new Button { Content = UiText.T("删除"), HorizontalAlignment = HorizontalAlignment.Right };
            delete.Classes.Add("ghost");
            delete.Classes.Add("stashDelete");
            AutomationProperties.SetName(delete, UiText.T("删除暂存提示词"));
            AutomationProperties.SetHelpText(delete, caption);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 5 };
            Grid.SetColumn(delete, 1);
            row.Children.Add(restore);
            row.Children.Add(delete);
            state.List.Children.Add(row);
            state.RestoreButtons.Add(restore);
            var index = state.RestoreButtons.Count - 1;

            restore.Click += (_, _) =>
            {
                if (!OwnsNativeStashPopup(state) || state.RenderGeneration != generation) return;
                if (!state.Workspace.TryRestoreNativeStashChoice(choice, state.Visit)) return;
                state.ReturnToEditor = true;
                state.Flyout.Hide();
            };
            delete.Click += (_, _) =>
            {
                if (!OwnsNativeStashPopup(state) || state.RenderGeneration != generation) return;
                if (state.Workspace.TryDeleteNativeStashChoice(choice, state.Visit) && OwnsNativeStashPopup(state))
                    RefreshNativeStashRows(state, index);
            };
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!OwnsNativeStashPopup(state) || state.RenderGeneration != generation || state.RestoreButtons.Count == 0) return;
            var target = state.RestoreButtons[Math.Clamp(focusIndex, 0, state.RestoreButtons.Count - 1)];
            target.BringIntoView();
            target.Focus();
        }, DispatcherPriority.Input);
    }

    private void NativeStashKeyDown(object? sender, KeyEventArgs args)
    {
        if (_nativeStashPopup is not { } state || !OwnsNativeStashPopup(state) || args.KeyModifiers != KeyModifiers.None ||
            args.Key is not (Key.Down or Key.Up)) return;
        var index = state.RestoreButtons.FindIndex(button => button.IsKeyboardFocusWithin);
        if (index < 0) return;
        var next = Math.Clamp(index + (args.Key == Key.Down ? 1 : -1), 0, state.RestoreButtons.Count - 1);
        state.RestoreButtons[next].BringIntoView();
        state.RestoreButtons[next].Focus();
        args.Handled = true;
    }
}
