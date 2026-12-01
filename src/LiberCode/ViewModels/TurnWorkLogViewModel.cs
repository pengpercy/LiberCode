using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed record TurnProgressViewModel(ChatTurnViewModel Turn, TurnProgressMessage Message, int Index)
{
    public string Markdown => DemoConversation.TranslateMarkdown(Message.Markdown);
    public string Timestamp => TimelineWorkText.Timestamp(Message.Timestamp);
}

public sealed partial class TurnActivityGroupViewModel : ViewModelBase
{
    public IReadOnlyList<TurnActivityViewModel> Entries { get; private set; } = [];
    public string Timestamp => Entries.Count > 0 ? Entries[0].Timestamp : "";
    public string Label => TimelineWorkText.Summary(Entries);
    public string Icon => Entries.Where(entry => !entry.IsReasoning).Select(entry => entry.Item.Kind)
        .Distinct().Take(2).ToArray() switch
        {
            [] => "ChatIcon",
            [ActivityKind.Command] => "TerminalIcon",
            [ActivityKind.FileEdit] => "PenIcon",
            [ActivityKind.ReadOrSearch or ActivityKind.Search] => "SearchIcon",
            _ => "ListIcon"
        };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PresentedEntries))]
    private bool _isExpanded;

    private bool _hasExpanded;
    partial void OnIsExpandedChanged(bool value) => _hasExpanded |= value;
    public IReadOnlyList<TurnActivityViewModel> PresentedEntries => _hasExpanded ? Entries : [];

    internal void Update(IReadOnlyList<TurnActivityViewModel> entries)
    {
        if (Entries.SequenceEqual(entries)) return;
        Entries = entries;
        RefreshLanguage();
        OnPropertyChanged(nameof(Icon));
        OnPropertyChanged(nameof(PresentedEntries));
    }

    internal void RefreshLanguage()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(Timestamp));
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
        if (milliseconds < 1000) return Format("{0} 毫秒", Math.Max(1, milliseconds));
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
            ActivityKind.ReadOrSearch => Count(group.Count(), "已读取 {0} 个文件", "Read {0} file"),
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

    private static string Count(int count, string key, string singular) =>
        UiText.IsEnglish && count == 1 ? string.Format(singular, count) : Format(key, count);

    internal static string Format(string key, params object[] args) => string.Format(UiText.T(key), args);
}
