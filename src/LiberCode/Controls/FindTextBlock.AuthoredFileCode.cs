using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed partial class FindTextBlock
{
    private const string AuthoredFilePillName = "AuthoredRecordedFileCodePill";

    private Control BuildAuthoredFileCodePill(AuthoredFileCodeProjection projection, string rawSource)
    {
        var label = new TextBlock { Text = projection.Label, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
        label[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("InlineFileLinkBrush");
        var icon = new SymbolIcon { IconKey = InlineFileChip.ResolveFileIconKey(projection.Spelling), Classes = { "icon", "xs" },
            Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center };
        icon[!SymbolIcon.StrokeProperty] = new DynamicResourceExtension("InlineFileLinkBrush");
        var button = new InlineLinkButton(label)
        {
            Name = AuthoredFilePillName, Classes = { "ghost", "inlineFileLink" }, IsEnabled = false,
            Padding = new Thickness(2, 0), Margin = new Thickness(1, 0), MinHeight = 0,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { icon, label } }
        };
        AutomationProperties.SetName(button, projection.Label);
        ToolTip.SetTip(button, projection.Spelling);
        MainWindowViewModel? subscribed = null;
        ChatTurnViewModel? subscribedTurn = null;
        Func<bool>? sameOrdinaryTurn = null;
        MainWindowViewModel.LocalEditorCitationGrant? offer = null;
        Func<bool>? current = null;
        Func<Task>? open = null;
        void Retire()
        {
            if (subscribed is { } vm) vm.PropertyChanged -= OwnerChanged;
            subscribed = null;
            if (subscribedTurn is { } turn) turn.PropertyChanged -= TurnChanged;
            subscribedTurn = null;
            sameOrdinaryTurn = null;
            DataContextChanged -= ContextChanged;
            offer = null; current = null; open = null;
            button.IsEnabled = false;
        }
        void ContextChanged(object? sender, EventArgs args) => Retire();
        void TurnChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (sameOrdinaryTurn?.Invoke() != true) Retire();
        }
        void OwnerChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(MainWindowViewModel.ActiveThread) or "CurrentProject" or
                "InspectorWorkingDirectory" or "InspectorViewportCheckout" or "ComposerDraftVisit" or
                "IsImportedPreview" or "IsOrchestrationClosing")
                if (current?.Invoke() != true) Retire();
        }
        button.AttachedToVisualTree += (_, _) =>
        {
            Retire();
            if (TopLevel.GetTopLevel(button) is not Window { DataContext: MainWindowViewModel workspace } window ||
                DataContext is not ChatTurnViewModel { IsLive: false, HasThreadSender: false, IsAgentWake: false } turn ||
                ChatPlainText != rawSource || turn.UserMessageDisplayText != rawSource ||
                UserMessagePresentation.WithoutTrailingBlankLines(turn.Record.UserMessage) != rawSource ||
                !ReferenceEquals(_authoredFileCode, projection) ||
                workspace.MatchRawEditorCitation(turn, projection.Spelling) is not { LineRange: null, Column: null } file ||
                workspace.BindLocalEditorCitation(turn, projection.Spelling, file, raw: true) is not { } grant) return;
            var record = turn.Record;
            bool Ordinary() => ReferenceEquals(DataContext, turn) && ReferenceEquals(turn.Record, record) &&
                !turn.IsLive && !turn.HasThreadSender && !turn.IsAgentWake;
            bool Mounted() => ReferenceEquals(offer, grant) &&
                ReferenceEquals(window.DataContext, workspace) && Ordinary() && ChatPlainText == rawSource &&
                turn.UserMessageDisplayText == rawSource && ReferenceEquals(_authoredFileCode, projection) &&
                ReferenceEquals(TopLevel.GetTopLevel(button), window) && ReferenceEquals(TopLevel.GetTopLevel(this), window) &&
                button.IsAttachedToVisualTree() && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                this.IsAttachedToVisualTree() && IsEffectivelyVisible && this.IsVisualAncestorOf(button) &&
                Inlines?.Any(inline => inline is InlineUIContainer container && ReferenceEquals(container.Child, button)) == true &&
                grant.Owns();
            offer = grant;
            current = Mounted;
            subscribed = workspace;
            subscribedTurn = turn;
            sameOrdinaryTurn = Ordinary;
            turn.PropertyChanged += TurnChanged;
            workspace.PropertyChanged += OwnerChanged;
            DataContextChanged += ContextChanged;
            // Existing BindLocal is lexical admission only. Do not start its
            // verifier or create an open operation until an explicit click.
            button.IsEnabled = true;
            button.Cursor = new Cursor(StandardCursorType.Hand);
            open = async () =>
            {
                if (!window.IsActive || !window.IsVisible || !Mounted()) return;
                Func<Task>? action = null;
                action = workspace.BindEditorCitation(turn, projection.Spelling, file,
                    () => window.IsActive && window.IsVisible && Mounted(), raw: true);
                if (action is not null) await action();
            };
        };
        button.DetachedFromVisualTree += (_, _) => Retire();
        button.Click += async (_, args) =>
        {
            args.Handled = true;
            if (button.ActivationModifiers == KeyModifiers.None && current?.Invoke() == true && open is { } action)
                await action();
        };
        return button;
    }

    private bool OwnsAuthoredFilePillPointerSource(object? source) =>
        _authoredFileCode is not null && source is Visual visual &&
        (visual as Button ?? visual.FindAncestorOfType<Button>()) is Button
            { Name: AuthoredFilePillName, IsEffectivelyEnabled: true, IsEffectivelyVisible: true } button &&
        this.IsVisualAncestorOf(button) && Inlines?.Any(inline => inline is InlineUIContainer container &&
            ReferenceEquals(container.Child, button)) == true;
}
