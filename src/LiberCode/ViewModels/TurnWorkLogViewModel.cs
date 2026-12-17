using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed class TurnProgressViewModel(ChatTurnViewModel turn, TurnProgressMessage message, int index) : ViewModelBase
{
    public ChatTurnViewModel Turn { get; } = turn;
    public TurnProgressMessage Message { get; private set; } = message;
    public int Index { get; private set; } = index;
    public string Markdown => DemoConversation.TranslateMarkdown(Message.Markdown);
    public string Timestamp => TimelineWorkText.Timestamp(Message.Timestamp);

    internal void Update(TurnProgressMessage next, int index)
    {
        Index = index;
        if (Message == next) return;
        Message = next;
        OnPropertyChanged(nameof(Markdown));
        OnPropertyChanged(nameof(Timestamp));
    }
}

internal static class TimelineWorkCollections
{
    internal static void Reconcile<T>(ObservableCollection<T> current, IReadOnlyList<T> desired) where T : class
    {
        // For the usual append/update path, no retained row is replaced, so
        // Avalonia keeps its container, keyboard focus, and scroll position.
        var matching = 0;
        while (matching < current.Count && matching < desired.Count &&
               ReferenceEquals(current[matching], desired[matching])) matching++;
        if (matching < current.Count)
        {
            var remaining = new HashSet<T>(desired.Skip(matching), ReferenceEqualityComparer.Instance);
            for (var index = current.Count - 1; index >= matching; index--)
                if (!remaining.Contains(current[index])) current.RemoveAt(index);
        }
        for (var index = matching; index < desired.Count; index++)
        {
            var item = desired[index];
            if (index < current.Count && ReferenceEquals(current[index], item)) continue;
            var old = index < current.Count ? current.IndexOf(item) : -1;
            if (old >= index) current.Move(old, index);
            else current.Insert(index, item);
        }
        while (current.Count > desired.Count) current.RemoveAt(current.Count - 1);
    }
}

public sealed partial class TurnActivityGroupViewModel : ViewModelBase
{
    private readonly ObservableCollection<TurnActivityViewModel> _entries = [];
    private int[] _entryRevisions = [];
    public IReadOnlyList<TurnActivityViewModel> Entries => _entries;
    private bool _isLiveTail;
    public bool IsLiveTail => _isLiveTail;
    internal void SetLiveTail(bool value)
    {
        if (_isLiveTail == value) return;
        _isLiveTail = value;
        OnPropertyChanged(nameof(IsLiveTail));
    }
    private TurnActivityViewModel? _liveHeader;
    public bool HasLiveHeader => _liveHeader is not null;
    public bool HeaderFailed => _liveHeader?.IsToolFailed == true;
    // The live header is a status and a program name, rather than shell arguments.
    public string HeaderLabel => HeaderCaption.Text;
    public ReasoningActivityProjection.Caption HeaderCaption => _liveHeader switch
    {
        { IsCommand: true } command => command.RowCaption,
        { IsReasoning: true, IsExpanded: false } thought =>
            ReasoningActivityProjection.Decorate(thought.Item.Detail, BoundLiveThought(thought.Title)),
        { IsPreviewBrowserClickCaption: true } preview => preview.RowCaption,
        { } entry => new(entry.Title),
        _ => new(Label),
    };

    private static string BoundLiveThought(string preview)
    {
        const int maxPreview = 200;
        if (preview.Length <= maxPreview) return preview;
        // Trim only the live stand-in, without cutting a grapheme or touching the stored detail.
        var end = 0;
        while (end < maxPreview)
        {
            var next = end + StringInfo.GetNextTextElementLength(preview.AsSpan(end));
            if (next > maxPreview) break;
            end = next;
        }
        return preview[..end].TrimEnd() + "...";
    }
    public string? RunningProgram => _liveHeader?.RunningProgram;
    public bool HasRunningProgram => RunningProgram is not null;
    public string HeaderTimestamp => _liveHeader?.Timestamp ?? Timestamp;
    public string HeaderIcon => _liveHeader?.Icon ?? Icon;

    internal void SetLiveHeader(TurnActivityViewModel? entry)
    {
        if (entry is null && _liveHeader is null) return;
        _liveHeader = entry;
        NotifyHeader();
    }

    private void NotifyHeader()
    {
        OnPropertyChanged(nameof(HasLiveHeader));
        OnPropertyChanged(nameof(HeaderFailed));
        OnPropertyChanged(nameof(HeaderLabel));
        OnPropertyChanged(nameof(HeaderCaption));
        OnPropertyChanged(nameof(RunningProgram));
        OnPropertyChanged(nameof(HasRunningProgram));
        OnPropertyChanged(nameof(HeaderTimestamp));
        OnPropertyChanged(nameof(HeaderIcon));
    }

    public string Timestamp => Entries.Count > 0 ? Entries[0].Timestamp : "";
    public string Label => TimelineWorkText.Summary(Entries);
    public string Icon => Entries.Where(entry => !entry.IsReasoning).Select(entry => entry.Item.Kind)
        .Distinct().Take(2).ToArray() switch
        {
            [] => TurnActivityViewModel.IconFor(ActivityKind.Reasoning),
            [var kind] when kind != ActivityKind.Tool => TurnActivityViewModel.IconFor(kind),
            _ => "WorkHammerIcon"
        };

    private const int DeferredEntryThreshold = 10;

    [ObservableProperty]
    private bool _isExpanded;

    private int _presentationRevision;
    private bool _hasPresentedEntries;
    private bool _isPreparingEntries;

    public bool IsPreparingEntries => _isPreparingEntries;
    public IReadOnlyList<TurnActivityViewModel> PresentedEntries => _hasPresentedEntries ? Entries : [];

    // A user's first large expansion must paint its response before the virtual
    // list binds and measures. Programmatic navigation still reveals immediately.
    internal int? BeginInteractiveToggle(bool canDefer)
    {
        int? revision = null;
        if (!IsExpanded && !_hasPresentedEntries && canDefer && Entries.Count >= DeferredEntryThreshold)
        {
            revision = ++_presentationRevision;
            SetPreparing(true);
        }
        IsExpanded = !IsExpanded;
        return revision;
    }

    internal void FinishInteractiveExpansion(int revision)
    {
        if (revision == _presentationRevision && IsExpanded && _isPreparingEntries)
            RevealEntries();
    }

    internal void EnsureExpandedForNavigation()
    {
        IsExpanded = true;
        if (_isPreparingEntries) RevealEntries();
    }

    partial void OnIsExpandedChanged(bool value)
    {
        if (value)
        {
            if (!_isPreparingEntries) RevealEntries();
        }
        else if (_isPreparingEntries)
        {
            _presentationRevision++;
            SetPreparing(false);
        }
    }

    private void RevealEntries()
    {
        if (!_hasPresentedEntries)
        {
            _hasPresentedEntries = true;
            OnPropertyChanged(nameof(PresentedEntries));
        }
        SetPreparing(false);
    }

    private void SetPreparing(bool value)
    {
        if (_isPreparingEntries == value) return;
        _isPreparingEntries = value;
        OnPropertyChanged(nameof(IsPreparingEntries));
    }

    internal void Update(IReadOnlyList<TurnActivityViewModel> entries)
    {
        if (_entries.Count == entries.Count &&
            !entries.Where((entry, index) => !ReferenceEquals(entry, _entries[index]) ||
                entry.Revision != _entryRevisions[index]).Any()) return;
        TimelineWorkCollections.Reconcile(_entries, entries);
        _entryRevisions = entries.Select(entry => entry.Revision).ToArray();
        RefreshLanguage();
        OnPropertyChanged(nameof(Icon));
    }

    internal void RefreshLanguage()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(Timestamp));
        NotifyHeader();
    }

    [RelayCommand]
    private void Toggle() => IsExpanded = !IsExpanded;
}

internal static class TimelineWorkText
{
    internal static string Timestamp(string value)
    {
        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ||
            DateTimeOffset.TryParseExact(value, "MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out time))
            return time.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture);
        return value;
    }

    internal static string TimestampTooltip(string value) =>
        value.Contains('T') && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time.ToLocalTime().ToString("f", CultureInfo.CurrentCulture) : Timestamp(value);

    internal static string Duration(long milliseconds)
    {
        if (milliseconds < 1000) return Format("{0} 毫秒", milliseconds);
        if (milliseconds < 10000) return Format("{0} 秒", Math.Round(milliseconds / 1000d, 1, MidpointRounding.AwayFromZero));
        var seconds = (long)Math.Round(milliseconds / 1000d, MidpointRounding.AwayFromZero);
        return seconds switch
        {
            < 60 => Format("{0} 秒", seconds),
            < 3600 => Format("{0} 分 {1} 秒", seconds / 60, seconds % 60),
            _ => Format("{0} 小时 {1} 分 {2} 秒", seconds / 3600, seconds % 3600 / 60, seconds % 60)
        };
    }

    internal static string Summary(IReadOnlyList<TurnActivityViewModel> entries)
    {
        // Reasoning is visible in the group, but does not count as a tool action.
        var actions = entries.Where(entry => !entry.IsReasoning).GroupBy(entry => entry.Item.Kind).ToArray();
        if (actions.Length == 0) return entries.Count == 1 ? UiText.T("思考") : Format("思考（×{0}）", entries.Count);
        var selected = actions.OrderBy(group => group.Key switch
        {
            ActivityKind.Command or ActivityKind.FileEdit => 0,
            ActivityKind.Tool => 2,
            _ => 1
        }).Take(2).ToHashSet();
        var labels = actions.Where(selected.Contains).Select(group => group.Key switch
        {
            ActivityKind.Command => Count(group.Count(), "已运行 {0} 条命令", "Ran {0} command"),
            ActivityKind.FileEdit => Count(group.SelectMany(entry => entry.Item.ChangedFiles ?? [entry.Item.Title])
                .Distinct(StringComparer.Ordinal).Count(), "已更改 {0} 个文件", "Changed {0} file"),
            ActivityKind.ReadOrSearch => Count(CountReadFiles(group), "已读取 {0} 个文件", "Read {0} file"),
            ActivityKind.Search => Count(group.Count(), "已搜索 {0} 次", "Searched {0} time"),
            _ => Count(group.Count(), "已使用 {0} 个工具", "Used {0} tool")
        }).ToList();
        var remaining = actions.Where(group => !selected.Contains(group)).Sum(group => group.Count());
        if (remaining > 0) labels.Add(Count(remaining, "执行了 {0} 项其他操作", "Performed {0} other action"));
        if (labels.Count < 2) return labels.FirstOrDefault() ?? "";
        if (!UiText.IsEnglish) return string.Join(" 和 ", labels);
        for (var index = 1; index < labels.Count; index++) labels[index] = char.ToLowerInvariant(labels[index][0]) + labels[index][1..];
        return labels.Count == 2 ? string.Join(" and ", labels) : $"{string.Join(", ", labels.Take(labels.Count - 1))}, and {labels[^1]}";
    }

    private static int CountReadFiles(IEnumerable<TurnActivityViewModel> entries)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var unidentifiable = 0;
        foreach (var entry in entries)
        {
            // Use only the exact file identities already owned by the row.
            // A title such as "Read" is not evidence that two reads share a file.
            if (entry.DisplayChangedFiles is { Count: > 0 } identified)
                paths.UnionWith(identified);
            else if (entry.File?.FullPath is { Length: > 0 } path)
                paths.Add(path);
            else
                unidentifiable++;
        }
        return paths.Count + unidentifiable;
    }

    private static string Count(int count, string key, string singular) =>
        UiText.IsEnglish && count == 1 ? string.Format(singular, count) : Format(key, count);

    internal static string Format(string key, params object[] args) => string.Format(UiText.T(key), args);
}
