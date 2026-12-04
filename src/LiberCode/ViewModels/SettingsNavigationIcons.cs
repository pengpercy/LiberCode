using Avalonia.Media;

namespace LiberCode.ViewModels;

internal static class SettingsNavigationIcons
{
    internal static readonly IReadOnlyDictionary<string, string> BySection = new Dictionary<string, string>
    {
        ["General"] = "SettingsGeneralIcon",
        ["Appearance"] = "SettingsAppearanceIcon",
        ["Chat"] = "ChatIcon",
        ["Diffs"] = "FileDiffIcon",
        ["Keybindings"] = "SettingsKeyboardIcon",
        ["Voice"] = "MicIcon",
        ["SnapShot"] = "SettingsSnapshotIcon",
        ["Providers"] = "BotIcon",
        ["Threads"] = "SettingsThreadsIcon",
        ["Browser"] = "GlobeIcon",
        ["Devices"] = "SettingsDevicesIcon",
        ["Scheduled Tasks"] = "CalendarClockIcon",
        ["Projects"] = "SettingsProjectsIcon",
        ["Source Control"] = "BranchIcon",
        ["Worktrees"] = "SettingsWorktreesIcon",
        ["Connections"] = "SettingsConnectionsIcon",
        ["Access"] = "ShieldIcon",
        ["Secrets"] = "SettingsSecretsIcon",
        ["Maintenance"] = "SettingsMaintenanceIcon",
        ["Labs"] = "SettingsLabsIcon",
        ["About"] = "SettingsAboutIcon",
        ["Archived"] = "SettingsArchivedIcon",
        ["Diagnostics"] = "SettingsDiagnosticsIcon",
        ["Open source licenses"] = "SettingsLicensesIcon",
        ["Pull requests"] = "GitPullRequestIcon",
        ["Issues"] = "IssueIcon",
        ["Usage"] = "ChartIcon",
    };
    private static readonly IReadOnlyDictionary<string, string[]> AccentGroups = new Dictionary<string, string[]>
    {
        ["#656976"] = ["General", "Keybindings", "Maintenance", "Archived", "Open source licenses"],
        ["#236DBD"] = ["Appearance", "Browser", "Devices", "Connections", "Usage"],
        ["#237C56"] = ["Chat", "Projects", "Worktrees", "Pull requests"],
        ["#7855B0"] = ["Providers", "Threads", "Labs", "Diffs"],
        ["#AB5729"] = ["Voice", "SnapShot", "Scheduled Tasks", "Source Control"],
        ["#AA455D"] = ["Access", "Secrets", "Diagnostics", "Issues"],
        ["#376C91"] = ["About"],
    };

    internal static readonly IReadOnlyDictionary<string, IBrush> Backgrounds = AccentGroups
        .SelectMany(group =>
        {
            IBrush brush = new SolidColorBrush(Color.Parse(group.Key));
            return group.Value.Select(name => new KeyValuePair<string, IBrush>(name, brush));
        })
        .ToDictionary(StringComparer.Ordinal);
}
