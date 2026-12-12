using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PaletteThreadPicksTests
{
    [Fact]
    public async Task BoundedLocalPicksSurviveTwoConnectionsWithoutAdmittingAnArchivedOwner()
    {
        var root = Directory.CreateTempSubdirectory("libercode-palette-picks-test-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            var t = DateTimeOffset.Parse("2026-12-01T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
            using var workspace = new SqliteOrchestrationEngine(path);
            using var other = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var selection = new ModelSelection("test", ProviderDriverKind.Codex, "fixture", "");
            var release = workspace.CreateThread("project", "Project", "Release", selection).ThreadId;
            var relay = workspace.CreateThread("project", "Project", "Relay", selection).ThreadId;
            var archived = workspace.CreateThread("project", "Project", "Archived", selection).ThreadId;

            workspace.RecordPaletteThreadPick(release, "OLD", t.AddDays(-22));
            var threads = new[]
            {
                Task.Run(() => workspace.RecordPaletteThreadPick(release, "REL", t)),
                Task.Run(() => other.RecordPaletteThreadPick(relay, "RELAY", t))
            };
            await Task.WhenAll(threads);
            workspace.RecordPaletteThreadPick(release, "OTHER", t.AddSeconds(1));
            workspace.RecordPaletteThreadPick(release, "EXTRA", t.AddSeconds(2));
            workspace.RecordPaletteThreadPick(release, "LATEST", t.AddSeconds(3));
            workspace.RecordPaletteThreadPick(release, "REL", t.AddSeconds(4));
            workspace.WriteThreadUiStates([KeyValuePair.Create(archived,
                new ThreadUiState(false, false, true, null, false, null, null, null))]);
            other.RecordPaletteThreadPick(archived, "ARCH", t.AddSeconds(5));
            other.RecordPaletteThreadPick("missing-thread", "MISSING", t.AddSeconds(5));
            var remote = workspace.CreateThread("remote", "Remote", "Foreign", selection).ThreadId;
            workspace.WriteSetting(ProjectConfiguration.SettingKey("remote"), new ProjectConfiguration { RemoteHost = "bound-alias" }.Serialize());
            other.RecordPaletteThreadPick(remote, "FOREIGN", t.AddSeconds(5));
            var archivedProject = workspace.CreateThread("archive", "Archive", "Old project", selection).ThreadId;
            workspace.WriteSetting(ProjectConfiguration.SettingKey("archive"), new ProjectConfiguration { Archived = true }.Serialize());
            other.RecordPaletteThreadPick(archivedProject, "ARCHIVED_PROJECT", t.AddSeconds(5));
            other.RecordPaletteThreadPick(relay, "x\0y", t.AddSeconds(5));

            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            Assert.Equal(["REL", "LATEST", "EXTRA"], reopened.ReadPaletteThreadPicks(t.AddSeconds(6))
                .Where(pick => pick.ThreadId == release).Select(pick => pick.Query));
            Assert.Equal("RELAY", Assert.Single(reopened.ReadPaletteThreadPicks(t.AddSeconds(6)), pick => pick.ThreadId != release).Query);
            Assert.Empty(reopened.ReadPaletteThreadPicks(t.AddDays(22)));
        }
        finally { root.Delete(recursive: true); }
    }
}
