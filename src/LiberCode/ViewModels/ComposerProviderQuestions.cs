using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class ProviderQuestionChoice(ProviderUserQuestionOption option, bool multiple = false) : ViewModelBase
{
    public string Label => option.Label;
    public string Description => option.Description;
    public bool IsMultiple => multiple;
    public string AccessibilityStatus => IsSelected ? UiText.T("已选中") : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibilityStatus))]
    private bool _isSelected;
}

public sealed partial class ComposerProviderQuestion : ViewModelBase
{
    private sealed record Response(IReadOnlyList<string> Choices, string Custom)
    {
        public IReadOnlyList<string> Values => string.IsNullOrWhiteSpace(Custom) ? Choices : [Custom];
    }
    private static readonly Response EmptyResponse = new([], "");
    private readonly Dictionary<string, Response> _answers = new(StringComparer.Ordinal);
    private readonly Func<bool> _ownsActiveRequest;
    private int _index;
    private IReadOnlyList<ProviderQuestionChoice> _choices;
    private bool _changing;
    private bool _submitted;
    private bool _isCollapsed;

    internal ComposerProviderQuestion(ProviderUserQuestion request, Func<bool> ownsActiveRequest)
    {
        Request = request;
        _ownsActiveRequest = ownsActiveRequest;
        _choices = BuildChoices();
    }

    internal ProviderUserQuestion Request { get; }
    private ProviderUserQuestionItem Current => Request.Questions[_index];
    public string Step => string.Format(CultureInfo.CurrentCulture, "{0} / {1}", _index + 1, Request.Questions.Count);
    public string Header => Current.Header;
    public bool HasHeader => !string.IsNullOrWhiteSpace(Current.Header);
    public string Prompt => Current.Question;
    public IReadOnlyList<ProviderQuestionChoice> Choices => _choices;
    public bool AllowsOther => Current.AllowsOther;
    public bool CanGoBack => IsEditable && _index > 0;
    public bool CanGoNext => IsEditable && _index + 1 < Request.Questions.Count && IsAnswered(Current);
    public bool CanSubmit => IsEditable && _index + 1 == Request.Questions.Count && Request.Questions.All(IsAnswered);
    public bool ShowSubmit => _index + 1 == Request.Questions.Count;
    public bool IsCollapsed => _isCollapsed;
    public string DisclosureLabel => UiText.T(IsCollapsed ? "展开问题" : "收起问题");
    public bool CanToggleQuestion => !_submitted && Request.IsPending && _ownsActiveRequest();
    public bool IsEditable => !IsCollapsed && CanToggleQuestion;

    private string _customAnswer = "";
    public string CustomAnswer
    {
        get => _customAnswer;
        set
        {
            // Rendering a hidden/recycled input must not replace the visible
            // response or desynchronise it from the in-memory answer map.
            if (!_changing && (!IsEditable || !AllowsOther)) return;
            if (SetProperty(ref _customAnswer, value) && !_changing) UpdateCustomResponse(value);
        }
    }
    [ObservableProperty]
    private string _feedback = "";

    [RelayCommand(CanExecute = nameof(CanToggleQuestion))]
    private void ToggleQuestion()
    {
        if (!CanToggleQuestion) return;
        // Disclosure belongs to this exact pending card. It never answers,
        // dismisses, or changes the provider request's existing timeout.
        _isCollapsed = !_isCollapsed;
        OnPropertyChanged(nameof(IsCollapsed));
        OnPropertyChanged(nameof(DisclosureLabel));
        Changed();
    }

    private void UpdateCustomResponse(string value)
    {
        var previous = _answers.GetValueOrDefault(Current.Id, EmptyResponse);
        var choices = string.IsNullOrWhiteSpace(value) ? previous.Choices : [];
        Save(new(choices, value));
        Feedback = "";
        Changed();
    }

    private bool CanChoose(ProviderQuestionChoice? choice) =>
        IsEditable && choice is not null && Choices.Any(current => ReferenceEquals(current, choice));

    [RelayCommand(CanExecute = nameof(CanChoose))]
    private void Choose(ProviderQuestionChoice? option)
    {
        if (option is null || !CanChoose(option)) return;
        var previous = _answers.GetValueOrDefault(Current.Id, EmptyResponse);
        if (Current.Multiple)
        {
            IReadOnlyList<string> choices = previous.Choices.Contains(option.Label, StringComparer.Ordinal)
                ? previous.Choices.Where(label => label != option.Label).ToArray()
                : [.. previous.Choices, option.Label];
            Save(new(choices, ""));
            _changing = true;
            CustomAnswer = "";
            _changing = false;
        }
        else
        {
            Save(new([option.Label], ""));
            _changing = true;
            CustomAnswer = "";
            _changing = false;
        }
        Feedback = "";
        Changed();
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Previous()
    {
        if (CanGoBack) Move(-1);
    }

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private void Next()
    {
        if (CanGoNext) Move(1);
    }

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private void Submit()
    {
        if (!CanSubmit) return;
        if (!Request.TryAnswer(Request.Questions.ToDictionary(item => item.Id, item => _answers.GetValueOrDefault(item.Id, EmptyResponse).Values, StringComparer.Ordinal)))
        {
            Feedback = UiText.T("无法提交此回答，问题可能已过期。");
            Changed();
            return;
        }
        _submitted = true;
        ClearAnswers();
        Feedback = UiText.T("已提交回答，等待智能体继续。");
    }

    private void Move(int increment)
    {
        _index += increment;
        _choices = BuildChoices();
        var saved = _answers.GetValueOrDefault(Current.Id);
        _changing = true;
        CustomAnswer = saved?.Custom ?? "";
        _changing = false;
        Feedback = "";
        foreach (var name in new[] { nameof(Step), nameof(Header), nameof(HasHeader), nameof(Prompt), nameof(Choices), nameof(AllowsOther), nameof(ShowSubmit) })
            OnPropertyChanged(name);
        Changed();
    }

    internal void ClearAnswers()
    {
        _answers.Clear();
        _changing = true;
        CustomAnswer = "";
        _changing = false;
        Changed();
    }

    private IReadOnlyList<ProviderQuestionChoice> BuildChoices() =>
        Current.Options.Select(option => new ProviderQuestionChoice(option, Current.Multiple)).ToArray();

    private bool IsAnswered(ProviderUserQuestionItem question) =>
        _answers.ContainsKey(question.Id) || question.Multiple && !question.Required;

    private void Save(Response response)
    {
        if (response.Values.Count == 0) _answers.Remove(Current.Id);
        else _answers[Current.Id] = response;
    }

    internal void RefreshAvailability() => Changed();

    private void Changed()
    {
        var selected = _answers.GetValueOrDefault(Current.Id, EmptyResponse).Choices;
        foreach (var choice in Choices)
            choice.IsSelected = selected.Contains(choice.Label, StringComparer.Ordinal);

        ToggleQuestionCommand.NotifyCanExecuteChanged();
        ChooseCommand.NotifyCanExecuteChanged();
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        SubmitCommand.NotifyCanExecuteChanged();
        foreach (var name in new[] { nameof(CanGoBack), nameof(CanGoNext), nameof(CanSubmit), nameof(IsEditable), nameof(CanToggleQuestion) })
            OnPropertyChanged(name);
    }
}

public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<string, ComposerProviderQuestion> _providerQuestions = new(StringComparer.Ordinal);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProviderQuestion), nameof(CanSendActiveFollowUp), nameof(CanSteer))]
    private ComposerProviderQuestion? _providerQuestion;

    public bool HasProviderQuestion => ProviderQuestion is not null;
    public bool CanSendActiveFollowUp => CanRequestActiveRunStop && !HasProviderQuestion;

    private void RefreshProviderQuestion()
    {
        var prior = ProviderQuestion;
        ProviderQuestion = ActiveThread is { } thread ? _providerQuestions.GetValueOrDefault(thread.ThreadId) : null;
        if (!ReferenceEquals(prior, ProviderQuestion)) prior?.RefreshAvailability();
        ProviderQuestion?.RefreshAvailability();
    }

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
