using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerPreferencesTests
{
    [Theory]
    [InlineData(ComposerSendShortcut.Enter, "line one\nline two", false)]
    [InlineData(ComposerSendShortcut.ModifierForMultiline, null, false)]
    [InlineData(ComposerSendShortcut.ModifierForMultiline, "single line", false)]
    [InlineData(ComposerSendShortcut.ModifierForMultiline, "line one\nline two", true)]
    [InlineData(ComposerSendShortcut.ModifierForMultiline, "line one\r\nline two", true)]
    [InlineData(ComposerSendShortcut.ModifierForMultiline, "line one\rline two", true)]
    [InlineData(ComposerSendShortcut.ModifierAlways, "single line", true)]
    [InlineData(ComposerSendShortcut.ModifierAlways, "", true)]
    public void DetectsWhenEnterRequiresThePlatformModifier(ComposerSendShortcut shortcut, string? prompt, bool expected)
    {
        Assert.Equal(expected, new ComposerPreferences(shortcut).RequiresSendModifier(prompt));
    }

    [Theory]
    [InlineData(ComposerFollowUp.Queue, true, true, ComposerFollowUp.Queue)]
    [InlineData(ComposerFollowUp.Steer, true, true, ComposerFollowUp.Steer)]
    [InlineData(ComposerFollowUp.Steer, true, false, ComposerFollowUp.Queue)]
    [InlineData(ComposerFollowUp.Steer, false, true, ComposerFollowUp.Queue)]
    public void FollowUpOnlySteersWhenTheTargetRunCanReceiveIt(
        ComposerFollowUp configured, bool acceptsSteer, bool hasLiveRun, ComposerFollowUp expected)
    {
        Assert.Equal(expected, new ComposerPreferences(FollowUp: configured).ResolveFollowUp(acceptsSteer, hasLiveRun));
    }

    [Fact]
    public void UnknownStoredValuesKeepTheExistingDefaults()
    {
        Assert.Equal(new ComposerPreferences(), ComposerPreferences.Read(_ => null));
        Assert.Equal(new ComposerPreferences(), ComposerPreferences.Read(_ => "unknown-future-value"));
        Assert.Equal(ComposerFollowUp.Steer, ComposerPreferences.Read(_ => null).FollowUp);
        Assert.Equal(ComposerFollowUp.Queue,
            ComposerPreferences.Read(key => key == "client.composer.followUp" ? "queue" : null).FollowUp);
    }

    [Fact]
    public void RestoringDefaultsOrReopeningDoesNotAffectOtherSettings()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-composer-preferences-");
        try
        {
            var path = Path.Combine(directory.FullName, "workspace.db");
            var prefs = new ComposerPreferences(ComposerSendShortcut.ModifierForMultiline, ComposerFollowUp.Steer,
                ShowEffort: false, ExpandToolDetails: true, ShowSkillsInSlashMenu: false, HideSuccessfulTools: true);
            using (var engine = new SqliteOrchestrationEngine(path))
            {
                engine.WriteSetting("theme", "深色");
                engine.WriteSettings(prefs.StorageEntries());
            }

            using (var reopened = new SqliteOrchestrationEngine(path))
            {
                Assert.Equal("true", reopened.ReadSetting("client.composer.hideSuccessfulTools"));
                Assert.Equal(prefs, ComposerPreferences.Read(reopened.ReadSetting));
                Assert.Equal("深色", reopened.ReadSetting("theme"));
                reopened.WriteSettings(new ComposerPreferences().StorageEntries());
            }

            using var reset = new SqliteOrchestrationEngine(path);
            Assert.Equal(new ComposerPreferences(), ComposerPreferences.Read(reset.ReadSetting));
            Assert.Equal("深色", reset.ReadSetting("theme"));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            directory.Delete(recursive: true);
        }
    }
}
