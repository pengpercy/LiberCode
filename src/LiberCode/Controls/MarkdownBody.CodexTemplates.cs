using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    private Control BuildCodexArtifactTemplate(TranscriptMarkdown.CodexArtifactCard template, string source)
    {
        var preview = new FindTextBlock
        {
            Text = template.CopyLabel, SelectionOwner = this, FindQuery = FindQuery,
            FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Classes = { "codexArtifactTemplateLabel" },
        };
        _findBlocks.Add(preview);
        var card = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 5),
            BorderThickness = new Thickness(1) };
        card[!Border.BorderBrushProperty] = new DynamicResourceExtension("DetailsBorderBrush");

        if (!OfferCodexArtifactTemplates || IsStreamingReply || InertAttachment ||
            Turn is not { } turn || !MainWindowViewModel.CanOfferCodexArtifactTemplate(turn))
        {
            card.Child = preview;
            return card;
        }

        if (_firstArtifactActionBlock < 0) _firstArtifactActionBlock = _renderedBlocks.Count;
        var label = UiText.T("在输入框中使用模板");
        var action = new Button { Name = "UseCodexArtifactTemplate", Content = label, IsVisible = false,
            Margin = new Thickness(8, 0, 0, 0), Classes = { "ghost", "compact" } };
        AutomationProperties.SetName(action, label);
        (MessagesTimeline Timeline, MainWindowViewModel Workspace, long Visit)? offer = null;
        action.AttachedToVisualTree += (_, _) =>
        {
            offer = this.FindAncestorOfType<MessagesTimeline>() is { DataContext: MainWindowViewModel workspace } timeline &&
                TopLevel.GetTopLevel(timeline) is MainWindow && workspace.OwnsCodexArtifactTemplate(turn, workspace.ComposerDraftVisit)
                ? (timeline, workspace, workspace.ComposerDraftVisit) : null;
            action.IsVisible = offer.HasValue;
        };
        action.DetachedFromVisualTree += (_, _) => offer = null;
        action.Click += (_, args) =>
        {
            if (offer is not { } offered || !OfferCodexArtifactTemplates || IsStreamingReply ||
                !action.IsEffectivelyVisible || !action.IsEffectivelyEnabled || !ReferenceEquals(action.DataContext, turn) ||
                !ReferenceEquals(Turn, turn) || SourceText != source || turn.AssistantDisplayMarkdown != source) return;
            args.Handled = true;
            offered.Timeline.UseCodexArtifactTemplate(offered.Workspace, offered.Visit, turn, action, template);
        };

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { preview, action } };
        Grid.SetColumn(action, 1);
        card.Child = layout;
        return card;
    }
}
