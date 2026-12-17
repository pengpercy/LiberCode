using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record WholeReadOnlyMarkdown(FindTextBlock Owner, IReadOnlyList<ReadOnlyMarkdownPreview> Sections,
        Func<bool> OwnsFile, string Source);
    private WholeReadOnlyMarkdown? _wholeReadOnlyMarkdown;

    private void WireReadOnlyMarkdownSelection()
    {
        InspectorReadOnlyMarkdownRows.AddHandler(KeyDownEvent, ReadOnlyMarkdownSelectionKey, RoutingStrategies.Tunnel);
        InspectorReadOnlyMarkdownRows.AddHandler(PointerPressedEvent, (_, _) => ClearWholeMarkdownSelection(),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        InspectorReadOnlyMarkdownRows.AddHandler(LostFocusEvent, (_, _) => ClearWholeMarkdownSelection(),
            RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void ClearWholeMarkdownSelection()
    {
        if (_wholeReadOnlyMarkdown is null) return;
        _wholeReadOnlyMarkdown = null;
        InspectorReadOnlyMarkdownStatus.Text = UiText.IsEnglish ? "Read-only preview" : "只读预览";
    }

    private bool OwnsWholeReadOnlyMarkdown(WholeReadOnlyMarkdown selection) =>
        ReferenceEquals(selection, _wholeReadOnlyMarkdown) && selection.Owner.IsFocused &&
        selection.Owner.SelectionStart == selection.Owner.SelectionEnd &&
        InspectorReadOnlyMarkdown.IsEffectivelyVisible &&
        InspectorReadOnlyMarkdownRows.IsVisualAncestorOf(selection.Owner) &&
        ReferenceEquals(selection.Sections, InspectorReadOnlyMarkdownRows.ItemsSource) &&
        selection.OwnsFile();

    private async void ReadOnlyMarkdownSelectionKey(object? sender, KeyEventArgs args)
    {
        if (args.Handled || args.Source is not FindTextBlock { IsFocused: true } row ||
            !InspectorReadOnlyMarkdownRows.IsVisualAncestorOf(row) ||
            row.GetVisualAncestors().OfType<MarkdownBody>().FirstOrDefault() is not { InertAttachment: true } ||
            InspectorReadOnlyMarkdownRows.ItemsSource is not IReadOnlyList<ReadOnlyMarkdownPreview> sections ||
            !InspectorReadOnlyMarkdown.IsEffectivelyVisible ||
            TopLevel.GetTopLevel(this) is not Window { IsActive: true } ||
            args.Key is Key.ImeProcessed or Key.DeadCharProcessed ||
            row.GetVisualDescendants().OfType<TextPresenter>().Any(presenter => presenter.PreeditText is { Length: > 0 }))
            return;

        var keys = Application.Current?.PlatformSettings?.HotkeyConfiguration;
        if (keys?.SelectAll.Any(key => key.Matches(args)) == true &&
            _workspace?.CaptureReadOnlyMarkdownCopyGuard() is { } guard && guard() &&
            sections.Sum(section => (long)section.Source.Length) <= PreviewTextDecoder.MaximumBytes)
        {
            ClearWholeMarkdownSelection();
            row.ClearSelection();
            _wholeReadOnlyMarkdown = new(row, sections, guard, string.Concat(sections.Select(section => section.Source)));
            InspectorReadOnlyMarkdownStatus.Text = UiText.IsEnglish ? "All source text selected" : "已全选原文";
            args.Handled = true;
        }
        else if (_wholeReadOnlyMarkdown is { } selection && OwnsWholeReadOnlyMarkdown(selection))
        {
            if (keys?.Copy.Any(key => key.Matches(args)) == true)
            {
                args.Handled = true;
                await CopyInspectorFileAsync(null, selection.Source, () => OwnsWholeReadOnlyMarkdown(selection));
            }
            else if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None)
            {
                args.Handled = true;
                ClearWholeMarkdownSelection();
            }
            else if (args.Key is not (Key.LeftCtrl or Key.RightCtrl or Key.LWin or Key.RWin))
                ClearWholeMarkdownSelection();
        }
    }
}
