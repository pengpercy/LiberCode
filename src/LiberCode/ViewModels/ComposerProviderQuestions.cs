using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class ComposerProviderQuestion : ViewModelBase
{
    private sealed record Response(string Text, bool Custom);
    private readonly Dictionary<string, Response> _answers = new(StringComparer.Ordinal);
    private readonly Func<bool> _ownsActiveRequest;
    private int _index;
    private bool _changing;
    private bool _submitted;

    internal ComposerProviderQuestion(ProviderUserQuestion request, Func<bool> ownsActiveRequest)
    {
        Request = request;
        _ownsActiveRequest = ownsActiveRequest;
    }

    internal ProviderUserQuestion Request { get; }
    private ProviderUserQuestionItem Current => Request.Questions[_index];
    public string Step => string.Format(CultureInfo.CurrentCulture, "{0} / {1}", _index + 1, Request.Questions.Count);
    public string Header => Current.Header;
    public bool HasHeader => !string.IsNullOrWhiteSpace(Current.Header);
    public string Prompt => Current.Question;
    public IReadOnlyList<ProviderUserQuestionOption> Options => Current.Options;
    public bool AllowsOther => Current.AllowsOther;
    public bool CanGoBack => !_submitted && _index > 0;
    public bool CanGoNext => !_submitted && _index + 1 < Request.Questions.Count && _answers.ContainsKey(Current.Id);
    public bool CanSubmit => !_submitted && _index + 1 == Request.Questions.Count && _answers.Count == Request.Questions.Count;
    public bool ShowSubmit => _index + 1 == Request.Questions.Count;
    public bool IsEditable => !_submitted && Request.IsPending;

    [ObservableProperty]
    private string _customAnswer = "";
    [ObservableProperty]
    private string _selection = "";
    [ObservableProperty]
    private string _feedback = "";

    partial void OnCustomAnswerChanged(string value)
    {
        if (_changing || !CanAct() || !AllowsOther) return;
        if (string.IsNullOrWhiteSpace(value))
        {
            if (_answers.GetValueOrDefault(Current.Id)?.Custom == true) _answers.Remove(Current.Id);
        }
        else _answers[Current.Id] = new(value, true);
        Selection = "";
        Feedback = "";
        Changed();
    }

    private bool CanAct() => IsEditable && _ownsActiveRequest();

    [RelayCommand]
    private void Choose(ProviderUserQuestionOption? option)
    {
        if (!CanAct() || option is null || !Options.Contains(option)) return;
        _answers[Current.Id] = new(option.Label, false);
        _changing = true;
        CustomAnswer = "";
        Selection = option.Label;
        _changing = false;
        Feedback = "";
        Changed();
    }

    [RelayCommand]
    private void Previous()
    {
        if (CanAct() && CanGoBack) Move(-1);
    }

    [RelayCommand]
    private void Next()
    {
        if (CanAct() && CanGoNext) Move(1);
    }

    [RelayCommand]
    private void Submit()
    {
        if (!CanAct() || !CanSubmit) return;
        if (!Request.TryAnswer(_answers.ToDictionary(pair => pair.Key, pair => pair.Value.Text, StringComparer.Ordinal)))
        {
            Feedback = UiText.T("无法提交此回答，问题可能已过期。");
            return;
        }
        _submitted = true;
        ClearAnswers();
        Feedback = UiText.T("已提交回答，等待智能体继续。");
        Changed();
    }

    private void Move(int increment)
    {
        _index += increment;
        var saved = _answers.GetValueOrDefault(Current.Id);
        _changing = true;
        CustomAnswer = saved?.Custom == true ? saved.Text : "";
        Selection = saved?.Custom == false ? saved.Text : "";
        _changing = false;
        Feedback = "";
        foreach (var name in new[] { nameof(Step), nameof(Header), nameof(HasHeader), nameof(Prompt), nameof(Options), nameof(AllowsOther), nameof(ShowSubmit) })
            OnPropertyChanged(name);
        Changed();
    }

    internal void ClearAnswers()
    {
        _answers.Clear();
        _changing = true;
        CustomAnswer = "";
        Selection = "";
        _changing = false;
    }

    private void Changed()
    {
        foreach (var name in new[] { nameof(CanGoBack), nameof(CanGoNext), nameof(CanSubmit), nameof(IsEditable) })
            OnPropertyChanged(name);
    }
}

public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<string, ComposerProviderQuestion> _providerQuestions = new(StringComparer.Ordinal);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProviderQuestion), nameof(CanSendActiveFollowUp))]
    private ComposerProviderQuestion? _providerQuestion;

    public bool HasProviderQuestion => ProviderQuestion is not null;
    public bool CanSendActiveFollowUp => CanRequestActiveRunStop && !HasProviderQuestion;

    private void RefreshProviderQuestion() =>
        ProviderQuestion = ActiveThread is { } thread ? _providerQuestions.GetValueOrDefault(thread.ThreadId) : null;

    private bool ShowProviderQuestion(string threadId, CancellationTokenSource run, ProviderUserQuestion request)
    {
        if (!request.IsPending || request.Questions.Count == 0 || _pendingActions.ContainsKey(threadId) ||
            _providerQuestions.ContainsKey(threadId)) return false;
        var model = new ComposerProviderQuestion(request, () => ActiveThread?.ThreadId == threadId &&
            OwnsProviderRun(threadId, run) && !run.IsCancellationRequested &&
            ReferenceEquals(_providerQuestions.GetValueOrDefault(threadId)?.Request, request));
        _providerQuestions[threadId] = model;
        RefreshProviderQuestion();
        return true;
    }

    private bool ClearProviderQuestion(string threadId, ProviderUserQuestion? expected = null)
    {
        if (!_providerQuestions.TryGetValue(threadId, out var existing) ||
            (expected is not null && !ReferenceEquals(expected, existing.Request))) return false;
        _providerQuestions.Remove(threadId);
        existing.ClearAnswers();
        if (expected is null) existing.Request.TryCancel();
        RefreshProviderQuestion();
        return true;
    }
}
