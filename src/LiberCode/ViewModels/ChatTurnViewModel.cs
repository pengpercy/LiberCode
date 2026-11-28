using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class TurnActivityViewModel(TurnActivityItem item, InlineFileReference? file) : ViewModelBase
{
    public TurnActivityItem Item { get; } = item;
    public InlineFileReference? File { get; } = file;
    public bool HasFile => File is not null;
    public bool HasCommandOutput => !string.IsNullOrWhiteSpace(Item.CommandOutput);
    public bool HasDiff => Item.AddedLines is not null || Item.RemovedLines is not null;
    public string Added => $"+{Item.AddedLines ?? 0}";
    public string Removed => $"-{Item.RemovedLines ?? 0}";
    public bool IsRead => Item.Kind == ActivityKind.ReadOrSearch;
    public bool IsCommand => Item.Kind == ActivityKind.Command;
    public bool IsReasoning => Item.Kind == ActivityKind.Reasoning;
    public bool IsEdit => Item.Kind == ActivityKind.FileEdit;
    public string AccessibleTitle => $"{Item.Kind switch
    {
        ActivityKind.ReadOrSearch => "读取与搜索",
        ActivityKind.Command => "命令",
        ActivityKind.Reasoning => "思考摘要",
        _ => "文件编辑"
    }} · {Item.Title}";

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isOutputExpanded = true;

    [RelayCommand]
    private void ToggleExpand() => IsExpanded = !IsExpanded;

    [RelayCommand]
    private void ToggleOutput() => IsOutputExpanded = !IsOutputExpanded;
}

public sealed partial class ChatTurnViewModel : ViewModelBase
{
    public ChatTurnRecord Record { get; }
    public IReadOnlyList<TurnActivityViewModel> Activities { get; }
    public string Summary { get; }
    public string ActivitySummary { get; }
    public bool HasActivities => Activities.Count > 0;
    public bool ShowExampleCards { get; }

    [ObservableProperty]
    private bool _isWorkExpanded;

    [ObservableProperty]
    private bool _isActivitySummaryExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApprovePlan))]
    private string _planStatus = "待确认";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanResolveApproval))]
    private string _approvalStatus = "需要审批";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmitSecret))]
    private string _secretText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmitSecret), nameof(IsSecretPending))]
    private string _secretStatus = "";

    public bool CanApprovePlan => PlanStatus == "待确认";
    public bool CanResolveApproval => ApprovalStatus == "需要审批";
    public bool IsSecretPending => SecretStatus.Length == 0;
    public bool CanSubmitSecret => IsSecretPending && !string.IsNullOrWhiteSpace(SecretText);

    public ChatTurnViewModel(ChatTurnRecord record, bool showExampleCards = false)
    {
        Record = record;
        ShowExampleCards = showExampleCards;
        Activities = record.Activities.Select(item => new TurnActivityViewModel(item,
            record.ReferencedFiles.FirstOrDefault(file => item.Kind == ActivityKind.FileEdit &&
                (file.FileName == item.Title || file.FullPath == item.Title)))).ToArray();

        var groups = new List<string>();
        if (Activities.Any(item => item.IsRead))
            groups.Add("已读取并搜索");
        var commands = Activities.Count(item => item.IsCommand);
        if (commands > 0)
            groups.Add($"已运行 {commands} 条命令");
        var edits = Activities.Where(item => item.IsEdit).Select(item => item.Item.Title).Distinct().Count();
        if (edits > 0)
            groups.Add($"已更改 {edits} 个文件");
        var reasoning = Activities.Count(item => item.IsReasoning);
        if (reasoning > 0)
            groups.Add($"{reasoning} 条思考摘要");
        ActivitySummary = string.Join(" · ", groups);

        var preview = record.AssistantMarkdown.Split("\n\n", 2)[0].Replace('\n', ' ').Trim();
        Summary = preview.Length <= 160 ? preview : preview[..160] + "…";
    }

    [RelayCommand]
    private void ToggleWork() => IsWorkExpanded = !IsWorkExpanded;

    [RelayCommand]
    private void ToggleActivitySummary() => IsActivitySummaryExpanded = !IsActivitySummaryExpanded;

    [RelayCommand]
    private void ApprovePlan() => PlanStatus = "计划已接受";

    [RelayCommand]
    private void ResolveApproval(string status) => ApprovalStatus = status;

    [RelayCommand]
    private void SubmitSecret()
    {
        if (CanSubmitSecret)
        {
            SecretText = "";
            SecretStatus = "已确认密文输入";
        }
    }
}
