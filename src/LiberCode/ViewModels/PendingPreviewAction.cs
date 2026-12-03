using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Providers;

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
