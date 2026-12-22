using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class ProviderQuestionChoice(ProviderUserQuestionOption option, bool multiple = false) : ViewModelBase
{
    public string Label => option.Label;
    internal string SelectionKey => option.SelectionId ?? option.Label;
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
    private sealed record SetAsideAnswer(string Text, bool HasFiles);
    private readonly Dictionary<string, SetAsideAnswer> _setAside = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Response> _answers = new(StringComparer.Ordinal);
    private readonly Func<bool> _ownsActiveRequest;
    private int _index;
    private IReadOnlyList<ProviderQuestionChoice> _choices;
    private bool _changing;
    private bool _submitted;
    private bool _isCollapsed;
    private CancellationTokenSource? _attachmentImport;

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
    public bool HasSetAsideAnswer => _setAside.ContainsKey(Current.Id);
    public string? SetAsideQuestionId => HasSetAsideAnswer ? Current.Id : null;
    public bool AllowsOther => Current.AllowsOther && !HasSetAsideAnswer;
    public bool CanGoBack => IsEditable && _index > 0;
    public bool CanGoNext => IsEditable && _index + 1 < Request.Questions.Count && IsAnswered(Current);
    public bool CanSubmit => IsEditable && _index + 1 == Request.Questions.Count && Request.Questions.All(IsAnswered);
    public bool ShowSubmit => _index + 1 == Request.Questions.Count;
    public bool IsCollapsed => _isCollapsed;
    public string DisclosureLabel => UiText.T(IsCollapsed ? "展开问题" : "收起问题");
    public bool CanToggleQuestion => !_submitted && Request.IsPending && _ownsActiveRequest();
    public bool IsEditable => !IsCollapsed && CanToggleQuestion && _attachmentImport is null;
    public bool SupportsAttachments => !HasSetAsideAnswer && Request.CanAttachTo(Current.Id);
    public IReadOnlyList<ProviderQuestionAttachment> Attachments => Request.AttachmentsFor(Current.Id);

    internal sealed record AttachmentPick(string Question, CancellationTokenSource Lifetime)
    {
        public CancellationToken Token { get; } = Lifetime.Token;
    }

    internal AttachmentPick? BeginAttachmentPick()
    {
        if (!IsEditable || !SupportsAttachments) return null;
        var lifetime = new CancellationTokenSource();
        _attachmentImport = lifetime;
        Changed();
        return new(Current.Id, lifetime);
    }

    internal async Task AddPickedAttachmentAsync(AttachmentPick pick, string name, Stream stream)
    {
        if (!OwnsAttachmentPick(pick)) return;
        try
        {
            var imported = await Request.ImportAttachmentAsync(pick.Question, name, stream, pick.Token);
            if (!OwnsAttachmentPick(pick))
            {
                if (imported is not null) Request.RemoveAttachment(pick.Question, imported.Id);
                return;
            }
            Feedback = imported is null ? UiText.T("每次问答最多添加 4 个附件。") : "";
            OnPropertyChanged(nameof(Attachments));
        }
        catch (OperationCanceledException) when (pick.Token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (OwnsAttachmentPick(pick)) ReportAttachmentPickFailure();
        }
    }

    internal void ReportAttachmentPickFailure() => Feedback = UiText.T("无法添加问答附件（每个文件最多 8 MiB）。");

    internal void EndAttachmentPick(AttachmentPick pick)
    {
        var ownsSlot = ReferenceEquals(_attachmentImport, pick.Lifetime);
        if (ownsSlot) _attachmentImport = null;
        pick.Lifetime.Dispose();
        if (ownsSlot) Changed();
    }

    private void CancelAttachmentPick()
    {
        // Retire this picker immediately. A late finally may only dispose its
        // own lifetime, never unlock or replace a subsequently opened picker.
        var previous = _attachmentImport;
        _attachmentImport = null;
        previous?.Cancel();
    }

    private bool OwnsAttachmentPick(AttachmentPick pick) =>
        CanToggleQuestion && !IsCollapsed && Current.Id == pick.Question &&
        ReferenceEquals(_attachmentImport, pick.Lifetime) && !pick.Token.IsCancellationRequested;

    [RelayCommand]
    private void RemoveQuestionAttachment(ProviderQuestionAttachment? attachment)
    {
        if (!IsEditable || attachment is null || !Request.RemoveAttachment(Current.Id, attachment.Id)) return;
        OnPropertyChanged(nameof(Attachments));
        Feedback = "";
        Changed();
    }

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
        if (_isCollapsed) CancelAttachmentPick();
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
        // Never send a displaced custom answer's files with a preset. Keep
        // the answer request-local: it may contain private, unsubmitted text.
        if (AllowsOther && previous.Choices.Count == 0 && (CustomAnswer.Length > 0 || Attachments.Count > 0))
        {
            var hasFiles = Attachments.Count > 0;
            if (hasFiles && !Request.TrySetQuestionAttachmentsAside(Current.Id, aside: true)) return;
            _setAside[Current.Id] = new(CustomAnswer, hasFiles);
        }
        if (Current.Multiple)
        {
            IReadOnlyList<string> choices = previous.Choices.Contains(option.SelectionKey, StringComparer.Ordinal)
                ? previous.Choices.Where(key => key != option.SelectionKey).ToArray()
                : [.. previous.Choices, option.SelectionKey];
            Save(new(choices, ""));
        }
        else Save(new([option.SelectionKey], ""));
        _changing = true;
        CustomAnswer = "";
        _changing = false;
        Feedback = "";
        RefreshCustomAnswerControls();
        Changed();
    }

    private bool CanRestoreCustomAnswer(string? questionId) =>
        IsEditable && questionId == Current.Id && HasSetAsideAnswer;

    [RelayCommand(CanExecute = nameof(CanRestoreCustomAnswer))]
    private void RestoreCustomAnswer(string? questionId)
    {
        if (!CanRestoreCustomAnswer(questionId) || !_setAside.TryGetValue(Current.Id, out var saved)) return;
        if (saved.HasFiles && !Request.TrySetQuestionAttachmentsAside(Current.Id, aside: false)) return;
        _setAside.Remove(Current.Id);
        Save(new([], saved.Text));
        _changing = true;
        CustomAnswer = saved.Text;
        _changing = false;
        Feedback = "";
        RefreshCustomAnswerControls();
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
        foreach (var name in new[] { nameof(Step), nameof(Header), nameof(HasHeader), nameof(Prompt), nameof(Choices), nameof(ShowSubmit) })
            OnPropertyChanged(name);
        RefreshCustomAnswerControls();
        Changed();
    }

    internal string? SnapshotUnsentPlainTextForStop()
    {
        if (_submitted || !Request.IsPending || _attachmentImport is not null || _setAside.Count != 0)
            return null;
        const int maxRecoveryLength = 16_384;
        var fragments = new List<string>();
        var length = 0;
        foreach (var item in Request.Questions)
        {
            // A rich answer cannot be safely represented as ordinary draft text.
            if (Request.AttachmentsFor(item.Id).Count != 0) return null;
            var text = _answers.GetValueOrDefault(item.Id)?.Custom;
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (text.Length > maxRecoveryLength - length - (fragments.Count == 0 ? 0 : 2) ||
                text.Contains("t3-thread://", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("t3-context://", StringComparison.OrdinalIgnoreCase) ||
                text.Contains(NativeThreadLinks.HostedPrefix, StringComparison.OrdinalIgnoreCase) ||
                ComposerInlineTokens.Collect(text + " ").Count != 0) return null;
            length += text.Length + (fragments.Count == 0 ? 0 : 2);
            fragments.Add(text);
        }
        return fragments.Count > 0 ? string.Join("\n\n", fragments) : null;
    }

    internal void ClearAnswers()
    {
        CancelAttachmentPick();
        _answers.Clear();
        _setAside.Clear();
        _changing = true;
        CustomAnswer = "";
        _changing = false;
        RefreshCustomAnswerControls();
        Changed();
    }

    private IReadOnlyList<ProviderQuestionChoice> BuildChoices() =>
        Current.Options.Select(option => new ProviderQuestionChoice(option, Current.Multiple)).ToArray();

    private bool IsAnswered(ProviderUserQuestionItem question) =>
        _answers.TryGetValue(question.Id, out var answer)
            ? Request.IsValidCustomAnswer(question.Id, answer.Custom) &&
                Request.IsValidSelectionCount(question.Id, answer.Choices.Count)
            : Request.AttachmentsFor(question.Id).Count > 0 || Request.MaySkip(question);

    private void Save(Response response)
    {
        if (response.Values.Count == 0) _answers.Remove(Current.Id);
        else _answers[Current.Id] = response;
    }

    internal void RefreshAvailability()
    {
        if (!CanToggleQuestion) CancelAttachmentPick();
        Changed();
    }

    private void RefreshCustomAnswerControls()
    {
        OnPropertyChanged(nameof(SetAsideQuestionId));
        OnPropertyChanged(nameof(HasSetAsideAnswer));
        OnPropertyChanged(nameof(AllowsOther));
        OnPropertyChanged(nameof(SupportsAttachments));
        OnPropertyChanged(nameof(Attachments));
    }

    private void Changed()
    {
        var selected = _answers.GetValueOrDefault(Current.Id, EmptyResponse).Choices;
        foreach (var choice in Choices)
            choice.IsSelected = selected.Contains(choice.SelectionKey, StringComparer.Ordinal);

        ToggleQuestionCommand.NotifyCanExecuteChanged();
        ChooseCommand.NotifyCanExecuteChanged();
        RestoreCustomAnswerCommand.NotifyCanExecuteChanged();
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
    [NotifyPropertyChangedFor(nameof(HasProviderQuestion), nameof(CanSendActiveFollowUp), nameof(CanQueueOrdinarySendWhileStopping),
        nameof(CanSendOrdinaryFollowUp), nameof(CanSteer), nameof(IsQueueOnlyFollowUp), nameof(ShowsOrdinaryFollowUp))]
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
