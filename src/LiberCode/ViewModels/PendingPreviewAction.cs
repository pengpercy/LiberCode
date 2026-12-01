using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace LiberCode.ViewModels;

public sealed partial class PendingPreviewAction(bool approval) : ViewModelBase
{
    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsApproval { get; } = approval;
    public bool IsQuestion => !IsApproval;
    public bool ShowSampleCommand => IsApproval && LivePrompt is null;
    public string Heading => UiText.T(IsApproval ? "需要审批" : "智能体有一个问题");
    internal string? LivePrompt { get; init; }
    public string Prompt => LivePrompt ?? UiText.T(IsApproval ? "允许运行示例测试命令？" : "应先验证哪部分交互？");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnswer))]
    private string? _answer;

    public bool HasAnswer => Answer is not null;

    public Task<bool> WaitAsync(CancellationToken cancellationToken) => _completion.Task.WaitAsync(cancellationToken);

    [RelayCommand]
    private void Decide(string choice)
    {
        if (IsApproval)
            _completion.TrySetResult(choice == "allow");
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
