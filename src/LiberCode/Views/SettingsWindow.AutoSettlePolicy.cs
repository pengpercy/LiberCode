using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class SettingsWindow
{
    private TextBox? _autoSettleDaysEditor;
    private SettingsViewModel? _autoSettleDaysOwner;
    private KeyEventArgs? _autoSettleCompositionEvent;

    private void BeginAutoSettleDaysEdit(object? sender, RoutedEventArgs args)
    {
        if (sender is not TextBox { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, DataContext: SettingsViewModel settings } input ||
            !ReferenceEquals(_settings, settings) || !IsVisible || !ReferenceEquals(TopLevel.GetTopLevel(input), this))
            return;
        if (!ReferenceEquals(_autoSettleDaysEditor, input))
            CancelAutoSettleDaysEditor();
        _autoSettleDaysEditor = input;
        _autoSettleDaysOwner = settings;
        settings.BeginAutoSettleDaysEdit();
    }

    private void EndAutoSettleDaysEdit(object? sender, RoutedEventArgs args)
    {
        if (sender is not TextBox input || !ReferenceEquals(input, _autoSettleDaysEditor)) return;
        var settings = _autoSettleDaysOwner;
        _autoSettleDaysEditor = null;
        _autoSettleDaysOwner = null;
        if (settings is null) return;
        if (IsVisible && input.IsEffectivelyVisible && input.IsEffectivelyEnabled &&
            ReferenceEquals(_settings, settings) && ReferenceEquals(input.DataContext, settings) &&
            ReferenceEquals(TopLevel.GetTopLevel(input), this) && !AutoSettleDaysHasPreedit(input))
            settings.CommitAutoSettleDaysEdit(input.Text, finishEditing: true);
        else
            settings.CancelAutoSettleDaysEdit();
    }

    private void CancelAutoSettleDaysEditor()
    {
        var owner = _autoSettleDaysOwner;
        _autoSettleDaysEditor = null;
        _autoSettleDaysOwner = null;
        _autoSettleCompositionEvent = null;
        owner?.CancelAutoSettleDaysEdit();
    }

    private static bool AutoSettleDaysHasPreedit(TextBox input) =>
        input.GetVisualDescendants().OfType<TextPresenter>().Any(presenter => presenter.PreeditText is { Length: > 0 });

    private TextBox? FocusedAutoSettleDaysEditor() =>
        FocusManager?.GetFocusedElement() is TextBox { Name: "AutoSettleDaysInput", IsEffectivelyVisible: true,
            DataContext: SettingsViewModel settings } input && ReferenceEquals(_settings, settings) ? input : null;

    private bool AutoSettleDaysOwnsComposition(KeyEventArgs args) =>
        ReferenceEquals(_autoSettleCompositionEvent, args) ||
        FocusedAutoSettleDaysEditor() is { } input &&
        (args.Key is Key.ImeProcessed or Key.DeadCharProcessed || AutoSettleDaysHasPreedit(input));

    private bool HandleAutoSettleDaysKeyboard(KeyEventArgs args)
    {
        _autoSettleCompositionEvent = null;
        if (AutoSettleDaysOwnsComposition(args))
        {
            // Native routing can clear the preedit before this same key
            // bubbles to Window.OnKeyDown. Do not reinterpret that event
            // as a settings close or edit-submit action.
            _autoSettleCompositionEvent = args;
            return true;
        }
        if (FocusedAutoSettleDaysEditor() is not { } input || !ReferenceEquals(input, _autoSettleDaysEditor) ||
            _autoSettleDaysOwner is not { } settings || !ReferenceEquals(settings, _settings) ||
            args.KeyModifiers != KeyModifiers.None || HasSettingsOverlay) return false;

        if (args.Key == Key.Escape)
            settings.CancelAutoSettleDaysEdit(finishEditing: false);
        else if (args.Key == Key.Enter)
            settings.CommitAutoSettleDaysEdit(input.Text, finishEditing: false);
        else
            return false;
        // Escape must not close the settings window or allow the later blur
        // to save the retired dirty value.
        args.Handled = true;
        return true;
    }
}
