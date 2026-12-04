using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarProjectScopeTests
{
    [Fact]
    public void ScopePersistsByIdNotDisplayNameAndArchiveOnlyChangesEffectiveScope()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-sidebar-scope-");
        try
        {
            var path = Path.Combine(directory.FullName, "workspace.db");
            const string chosen = "local:alpha";
            const string sameName = "other-machine:alpha";
            using (var store = new SqliteOrchestrationEngine(path))
            {
                Assert.Null(SidebarProjectScope.Read(store.ReadSetting(SidebarProjectScope.SettingKey)));
                store.WriteSetting(SidebarProjectScope.SettingKey, chosen);
            }

            using var reopened = new SqliteOrchestrationEngine(path);
            var preferred = SidebarProjectScope.Read(reopened.ReadSetting(SidebarProjectScope.SettingKey));
            var available = new HashSet<string>(StringComparer.Ordinal) { chosen, sameName };
            Assert.Equal(chosen, SidebarProjectScope.Resolve(preferred, available.Contains));
            available.Remove(chosen);
            Assert.Null(SidebarProjectScope.Resolve(preferred, available.Contains));
            Assert.Equal(chosen, reopened.ReadSetting(SidebarProjectScope.SettingKey));
            available.Add(chosen);
            Assert.Equal(chosen, SidebarProjectScope.Resolve(preferred, available.Contains));

            reopened.WriteSetting(SidebarProjectScope.SettingKey, "");
            Assert.Null(SidebarProjectScope.Resolve(SidebarProjectScope.Read(reopened.ReadSetting(SidebarProjectScope.SettingKey)), available.Contains));
        }
        finally { directory.Delete(recursive: true); }
    }
}
