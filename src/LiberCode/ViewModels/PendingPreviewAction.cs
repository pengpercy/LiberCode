using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Providers;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class PendingPreviewAction(bool approval) : ViewModelBase
{
    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsApproval { get; } = approval;
    public bool IsQuestion => !IsApproval;
    public bool ShowAction => IsApproval;
    public string Heading => UiText.T(IsApproval ? "需要审批" : "智能体有一个问题");
    internal ProviderApproval? Approval { get; init; }
    public string Prompt => Approval?.Tool ?? UiText.T(IsApproval ? "允许运行示例测试命令？" : "应先验证哪部分交互？");
    public string Action => Approval is { } request
        ? string.IsNullOrWhiteSpace(request.Action) ? UiText.T("提供方未提供动作详情。") : request.Action
        : "dotnet test tests/LiberCode.Tests";

    // Presentation only: retain Action and the original typed provider request
    // unchanged. Whitespace-only control payloads still need to be visible.
    private ApprovalActionPresentation.Projection? _displayProjection;
    private ApprovalActionPresentation.Projection DisplayProjection
    {
        get
        {
            if (_displayProjection is { } cached) return cached;
            var value = ApprovalActionPresentation.Project(
                Approval is { Action.Length: > 0 } request ? request.Action : Action);
            _displayProjection = value;
            return value;
        }
    }

    public bool DisplayActionHasEscapes => DisplayProjection.HasEscapes || DisplayProjection.OmittedCodeUnits > 0;
    public string DisplayAction
    {
        get
        {
            var projection = DisplayProjection;
            if (projection.OmittedCodeUnits > 0)
            {
                var count = projection.OmittedCodeUnits.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
                var notice = UiText.IsEnglish
                    ? $"⟦… {count} original UTF-16 code units omitted. Text ends with:⟧"
                    : $"⟦… 中间省略 {count} 个原始 UTF-16 代码单元。文本结尾为：⟧";
                return $"{projection.Head}\n{notice}\n{projection.Tail}";
            }
            return !projection.HasEscapes && string.IsNullOrWhiteSpace(projection.Head)
                ? Action : projection.Head;
        }
    }
    public string ActionEscapesNotice => UiText.IsEnglish
        ? "Hidden characters are named inside ⟦ ⟧. Literal ⟦ or ⟧ characters are doubled."
        : "不可见字符的名称置于 ⟦ ⟧ 中；原文中的 ⟦ 或 ⟧ 会重复显示。";

    [ObservableProperty]
    private bool _decisionSubmitted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnswer))]
    private string? _answer;

    public bool HasAnswer => Answer is not null;

    public Task<bool> WaitAsync(CancellationToken cancellationToken) => _completion.Task.WaitAsync(cancellationToken);

    [RelayCommand]
    private void Decide(string choice)
    {
        if (IsApproval)
        {
            if (choice is not ("allow" or "deny") || DecisionSubmitted) return;
            DecisionSubmitted = Approval is { } request
                ? request.TryDecide(choice == "allow" ? ProviderApprovalDecision.AllowOnce : ProviderApprovalDecision.Deny)
                : _completion.TrySetResult(choice == "allow");
        }
        else
            Answer = choice;
    }

    [RelayCommand]
    private void SubmitAnswer()
    {
        if (HasAnswer)
            _completion.TrySetResult(true);
    }
}
