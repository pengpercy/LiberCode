using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AtomicSettingTransformTests
{
    [Fact]
    public async Task DistinctHostWritesReadLatestAndARepeatedDesiredStateDoesNotInvertIt()
    {
        var folder = Directory.CreateTempSubdirectory("lc-setting-transform-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.db");
            const string key = "composer.executionEnvironmentPins.v1";
            using var first = new SqliteOrchestrationEngine(path);
            using var second = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            using var firstLocked = new ManualResetEventSlim();
            using var releaseFirst = new ManualResetEventSlim();
            first.WriteSetting("unrelated", "keep");
            var write1 = Task.Run(() => first.TryTransformSetting(key, raw =>
            {
                firstLocked.Set();
                if (!releaseFirst.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
                return Add(raw, "ssh:studio");
            }));
            Assert.True(firstLocked.Wait(TimeSpan.FromSeconds(5)));
            using var secondStarted = new ManualResetEventSlim();
            var write2 = Task.Run(() =>
            {
                secondStarted.Set();
                return second.TryTransformSetting(key, raw => Add(raw, "ssh:vps"));
            });
            try { Assert.True(secondStarted.Wait(TimeSpan.FromSeconds(5))); }
            finally { releaseFirst.Set(); }
            Assert.All(await Task.WhenAll(write1, write2).WaitAsync(TimeSpan.FromSeconds(10)), result => Assert.True(result));

            Assert.True(second.TryTransformSetting(key, raw => Add(raw, "ssh:studio")));
            Assert.False(first.TryTransformSetting(key, _ => null));
            Assert.Equal(new[] { "ssh:studio", "ssh:vps" }, ProjectPickerOrder.Read(first.ReadSetting(key)));
            Assert.Equal("keep", second.ReadSetting("unrelated"));
        }
        finally { folder.Delete(recursive: true); }

        static string Add(string? raw, string host) => ProjectPickerOrder.Write(
            ProjectPickerOrder.Complete(ProjectPickerOrder.Read(raw), [host]));
    }

    [Fact]
    public async Task BoundedWriteDoesNotRunTransformOrChangeSettingWhileContended()
    {
        var folder = Directory.CreateTempSubdirectory("lc-setting-busy-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.db");
            const string key = "composer.executionEnvironmentPins.v1";
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting(key, "before");
            using var peer = new SqliteConnection($"Data Source={path};Pooling=False");
            peer.Open();
            using var locked = peer.BeginTransaction(deferred: false);
            var attempt = Task.Run(() => store.TryTransformSetting(key,
                _ => throw new InvalidOperationException("Transform ran without the write lock."), timeoutSeconds: 1));
            var error = await Assert.ThrowsAsync<SqliteException>(async () => { await attempt.WaitAsync(TimeSpan.FromSeconds(5)); });
            Assert.Contains(error.SqliteErrorCode, new[] { 5, 6 });
            locked.Rollback();
            Assert.Equal("before", store.ReadSetting(key));
        }
        finally { folder.Delete(recursive: true); }
    }

}
