using System.Text;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed record AgentWorkspaceLine(string Icon, string Text);

public sealed record AgentHoverDetails(string Title, ProviderDriverKind Driver, string Model, string Status,
    string StatusIcon, bool IsCompleted, bool IsFailed, bool IsActive, string Elapsed,
    IReadOnlyList<AgentWorkspaceLine> Workspace, string Preview);

public sealed partial class MainWindowViewModel
{
    internal AgentHoverDetails DescribeAgent(AgentRunRow row)
    {
        var task = row.Task;
        var parent = Threads.FirstOrDefault(thread => thread.ThreadId == task.ParentThreadId);
        var child = task.IsNative ? null : Threads.FirstOrDefault(thread => thread.ThreadId == task.ChildThreadId);
        var selection = string.IsNullOrWhiteSpace(task.Selection.ModelId) && child is not null ? child.Selection : task.Selection;
        var provider = Providers.FirstOrDefault(item => item.InstanceId == selection.InstanceId);
        var model = provider?.Models.FirstOrDefault(item => item.Id == selection.ModelId)?.Label ?? selection.ModelId;
        if (string.IsNullOrWhiteSpace(model)) model = UiText.T("未报告模型");
        if (provider is not null && Providers.Count(item => item.Driver == provider.Driver) > 1)
            model += " · " + provider.DisplayName;
        if (!string.IsNullOrWhiteSpace(selection.Effort)) model += " · " + UiText.T(selection.Effort);

        var childState = child is null ? null : _threadUiStates.GetValueOrDefault(child.ThreadId);
        var parentState = parent is null ? null : _threadUiStates.GetValueOrDefault(parent.ThreadId);
        var parentRoot = parentState?.WorktreePath ?? Projects.FirstOrDefault(project => project.Id == parent?.ProjectId)?.Location;
        var childRoot = childState?.WorktreePath ?? task.WorktreePath ??
            Projects.FirstOrDefault(project => project.Id == child?.ProjectId)?.Location;
        var workspace = new List<AgentWorkspaceLine>();
        // Like T3, show project or checkout metadata only when it differs from the parent.
        if (parent is not null && child is not null && child.ProjectId != parent.ProjectId)
            workspace.Add(new("FolderIcon", child.ProjectName));
        if (parentRoot is { Length: > 0 } && childRoot is { Length: > 0 } && parentRoot != childRoot)
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(childRoot));
            workspace.Add(childState?.Branch is { Length: > 0 } branch
                ? new("BranchIcon", branch) : new("FolderIcon", name.Length == 0 ? childRoot : name));
        }

        var completed = task.State == DelegatedTaskState.Completed;
        var failed = task.State == DelegatedTaskState.Failed;
        var icon = completed ? "CheckIcon" : failed ? "CircleAlertIcon" : "CircleDashedIcon";
        var elapsed = task.StartedAt is { } started && (task.CompletedAt is not null || task.IsActive)
            ? FormatAgentElapsed((task.CompletedAt ?? DateTimeOffset.UtcNow) - started) : "";
        return new(AgentTitle(child?.Title ?? task.Title), selection.Driver, model, row.Status, icon,
            completed, failed, task.IsActive, elapsed, workspace, AgentPreview(task.Summary));
    }

    private static string AgentTitle(string title)
    {
        const string prefix = "Subagent:";
        if (title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) title = title[prefix.Length..].TrimStart();
        if (!title.StartsWith("/root/", StringComparison.Ordinal)) return title;
        var name = title.TrimEnd('/').Split('/')[^1].Replace('_', ' ');
        return name.Length == 0 ? title : System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name);
    }

    private static string FormatAgentElapsed(TimeSpan duration)
    {
        var seconds = (long)Math.Max(0, duration.TotalSeconds);
        return seconds switch
        {
            < 60 => TimelineWorkText.Format("{0} 秒", seconds),
            < 3600 => TimelineWorkText.Format("{0} 分 {1} 秒", seconds / 60, (seconds % 60).ToString("00")),
            _ => TimelineWorkText.Format("{0} 小时 {1} 分", seconds / 3600, (seconds % 3600 / 60).ToString("00"))
        };
    }

    private static string AgentPreview(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        const int limit = 280;
        var preview = new StringBuilder();
        var gap = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
            {
                gap = preview.Length > 0;
                continue;
            }
            if (preview.Length + rune.Utf16SequenceLength + (gap ? 1 : 0) > limit) return preview + "…";
            if (gap) preview.Append(' ');
            preview.Append(rune.ToString());
            gap = false;
        }
        return preview.ToString();
    }
}
