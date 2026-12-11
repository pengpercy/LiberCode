using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    private bool _checklistReplacedDurably;
    private int _checklistReplacementPreviews;

    public bool IsChecklistSuperseded => _checklistReplacedDurably || _checklistReplacementPreviews > 0;

    internal void SetDurableChecklistReplacement(bool replaced)
    {
        if (_checklistReplacedDurably == replaced) return;
        _checklistReplacedDurably = replaced;
        OnPropertyChanged(nameof(IsChecklistSuperseded));
    }

    internal void BeginChecklistReplacementPreview()
    {
        _checklistReplacementPreviews++;
        OnPropertyChanged(nameof(IsChecklistSuperseded));
    }

    internal void EndChecklistReplacementPreview()
    {
        if (_checklistReplacementPreviews == 0) return;
        _checklistReplacementPreviews--;
        OnPropertyChanged(nameof(IsChecklistSuperseded));
    }
}

public sealed partial class MainWindowViewModel
{
    // An observed new task result can update the running view immediately.
    // An unsuccessful or unowned turn leaves no durable change in history.
    private sealed class ChecklistReplacementPreview(MainWindowViewModel workspace) : IDisposable
    {
        private ChatTurnViewModel? _presented;
        internal ClaudeChecklistReplacement? Candidate { get; private set; }

        internal void Show(ClaudeChecklistReplacement replacement)
        {
            if (Candidate is not null) return;
            Candidate = replacement;
            if (workspace._turnModels.TryGetValue(replacement.ReplacedTurnId, out _presented))
                _presented.BeginChecklistReplacementPreview();
        }

        internal void Accept(ClaudeChecklistReplacement? saved)
        {
            if (saved is { } verified && verified == Candidate &&
                workspace._turnModels.TryGetValue(verified.ReplacedTurnId, out var old))
                old.SetDurableChecklistReplacement(true);
        }

        public void Dispose() => _presented?.EndChecklistReplacementPreview();
    }
}
