using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed record ToolSearchPreviewGroup(string Label, IReadOnlyList<ToolSearchDisplayLine> Lines)
{
    public bool HasCountLabel => Lines.Count > 1;
    public string CountLabel => HasCountLabel ? TimelineWorkText.Format("{0} 处文件搜索匹配", Lines.Count) : "";
}

public sealed partial class TurnActivityViewModel
{
    private TurnActivityItem? _searchPreviewItem;
    private IReadOnlyList<ToolSearchPreviewGroup> _searchPreview = [];

    public IReadOnlyList<ToolSearchPreviewGroup> SearchPreviewGroups
    {
        get
        {
            if (!ReferenceEquals(_searchPreviewItem, Item))
            {
                _searchPreviewItem = Item;
                _searchPreview = HasValidGrepDisplay(Item)
                    ? Item.SearchDisplay!.Groups.Select(group => new ToolSearchPreviewGroup(group.Label, group.Lines)).ToArray()
                    : [];
            }
            return _searchPreview;
        }
    }

    public bool HasSearchPreview => SearchPreviewGroups.Count != 0;
    public string OutputDisclosureTitle => UiText.T(HasSearchPreview ? "原始搜索输出" : "终端输出");

    private static bool HasValidGrepDisplay(TurnActivityItem value) =>
        value is { Kind: ActivityKind.Search, Lifecycle: TurnActivityLifecycle.Completed } &&
        GrepOutput.ValidateDisplay(value.SearchDisplay, value.CommandOutput);
}
