using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native subset of frozen T3 scopedSettings.test.ts:105, :111, :424, :450.
    // Writes only app-local workspace preferences into a synthetic store.
    private static void T3NativeWorkspaceScopeRouting()
    {
        const string deviceOption = "Device";
        const string remoteOption = "SshEnvironment:";
        const string hostA = "fixture-a.invalid";
        const string hostB = "fixture-b.invalid";
        var deviceKey = ProjectConfiguration.DeviceThreadWorkspaceKey;
        var firstKey = ProjectConfiguration.SshThreadWorkspaceKey(hostA);
        var secondKey = ProjectConfiguration.SshThreadWorkspaceKey(hostB);
        var settings = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true).Settings;
        var stored = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [deviceKey] = "local",
            [firstKey] = "worktree",
            [secondKey] = "local"
        };
        var writes = new List<(string Key, string? Mode)>();
        Func<string, string?> read = key => stored.GetValueOrDefault(key);
        Action<string, string?> write = (key, mode) =>
        {
            writes.Add((key, mode));
            if (mode is null) stored.Remove(key);
            else stored[key] = mode;
        };
        var bind = typeof(SettingsViewModel).GetMethod("BindThreadWorkspaceDefaults", BindingFlags.Instance | BindingFlags.NonPublic)!;
        bind.Invoke(settings, [read, write]);
        settings.InitializeProviderDevices([new ProviderDevice(hostA, "A"), new ProviderDevice(hostB, "B")]);
        settings.SelectPage(settings.VisibleGroups.SelectMany(group => group.Pages).Single(page => page.Name == "Threads"));
        var device = Row();
        device.Value = "invalid-synthetic-value";
        Require(writes.Count == 0 && device.Value == "当前检出" && stored[deviceKey] == "local",
            "invalid device option restores display without clearing its saved preference");
        settings.SelectScopeCommand.Execute(remoteOption + hostA);
        var first = Row();
        Require(settings.ScopeMenuItems.Single(item => item.IsSelected).Value == remoteOption + hostA &&
            first.Value == "独立工作树", "named environment reads its own app-local preference");
        first.Value = "invalid-synthetic-value";
        Require(writes.Count == 0 && first.Value == "独立工作树" && stored[firstKey] == "worktree",
            "invalid named-scope option does not turn into an explicit reset");
        first.Value = "使用默认设置";
        Require(writes.SequenceEqual([(firstKey, null)]) && !stored.ContainsKey(firstKey) &&
            stored[deviceKey] == "local" && stored[secondKey] == "local",
            "explicit reset removes only the named workspace override");
        settings.InitializeProviderDevices([new ProviderDevice(hostB, "B")]);
        first.Value = "当前检出"; // late change to the retired control after removing host A
        settings.SelectScopeCommand.Execute(remoteOption + hostA);
        Require(writes.Count == 1 && settings.ScopeMenuItems.Single(item => item.IsSelected).Value == deviceOption &&
            Row().Value == "当前检出", "detached environment edit and stale selection perform no fallback write");

        SettingRowViewModel Row() => settings.SelectedPage!.Cards.SelectMany(card => card.Rows)
            .Single(row => row.Name == "新会话默认工作区");
    }
}
