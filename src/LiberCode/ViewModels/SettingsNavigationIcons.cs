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
}
