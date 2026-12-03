using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TrackBBackendTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"libercode-test-{Guid.NewGuid():N}");

    public TrackBBackendTests() => Directory.CreateDirectory(_tempDir);

    [Fact]
    public void SqliteOrchestrationEngine_PersistsReloadsAndSearchesViaFts5()
    {
        var dbPath = Path.Combine(_tempDir, "libercode.db");
        var selection = new ModelSelection("codex", ProviderDriverKind.Codex, "gpt-6.2-sol", "High");

        string threadId;
        using (var engine = new SqliteOrchestrationEngine(dbPath))
        {
            var t = engine.CreateThread("libercode", "LiberCode", "NativeAOT 持久化验证", selection);
            threadId = t.ThreadId;
            engine.AppendTurn(threadId, "验证 SQLite WAL 和 FTS5 搜索", "已完成 WAL 模式与 FTS5 索引构建。", selection);
            engine.ForkThread(threadId, "分叉实验线程");
        }

        // Reopen from disk to prove full persistence across restarts
        using (var reloaded = new SqliteOrchestrationEngine(dbPath))
        {
            var loaded = reloaded.GetThread(threadId);
            Assert.NotNull(loaded);
            Assert.Single(loaded!.Turns);
            Assert.Equal(2, reloaded.GetEvents(threadId).Count);
            Assert.Equal(2, reloaded.ListThreads().Count);

            var hits = reloaded.SearchThreads("FTS5");
            Assert.NotEmpty(hits);
            Assert.Contains(hits, h => h.ThreadId == threadId);
        }
    }

    [Fact]
    public void ThreadAgeUsesLegacyTimestampAndAdvancesOnlyWithNewActivity()
    {
        var dbPath = Path.Combine(_tempDir, "libercode.db");
        var legacyTime = DateTimeOffset.UtcNow.AddDays(-30);
        var selection = new ModelSelection("codex", ProviderDriverKind.Codex, "gpt-6.2-sol", "High");
        using var engine = new SqliteOrchestrationEngine(dbPath);
        var thread = engine.CreateThread("libercode", "LiberCode", "Legacy conversation", selection);

        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE threads SET updated_at = $time, payload_json = json_remove(payload_json, '$.lastActivityAt');";
            command.Parameters.AddWithValue("$time", legacyTime.ToString("O"));
            command.ExecuteNonQuery();
        }

        Assert.Equal(legacyTime, engine.GetThread(thread.ThreadId)!.LastActivityAt);
        Assert.Equal(legacyTime, Assert.Single(engine.ListThreads()).LastActivityAt);
        Assert.Equal(legacyTime, Assert.Single(engine.SearchThreads("Legacy")).LastActivityAt);
        Assert.Equal(legacyTime, engine.SetRuntimeMode(thread.ThreadId, RuntimeMode.AutoAcceptEdits).LastActivityAt);
        Assert.Equal(legacyTime, engine.GetThread(thread.ThreadId)!.LastActivityAt);

        var beforeTurn = DateTimeOffset.UtcNow;
        engine.AppendTurn(thread.ThreadId, "Update", "Done", selection);
        using var reloaded = new SqliteOrchestrationEngine(dbPath);
        Assert.InRange(reloaded.GetThread(thread.ThreadId)!.LastActivityAt!.Value, beforeTurn, DateTimeOffset.UtcNow);
    }

    [Fact]
    public void StreamingParsers_ParseClaudeNdjsonAndCodexJsonlWithoutReflection()
    {
        var claudeLine = """{"type":"assistant","message":{"content":[{"type":"text","text":"Hello from Claude"}]}}""";
        var claudeEvt = ClaudeCliDriver.ParseClaudeNdjsonLine(claudeLine);
        Assert.NotNull(claudeEvt);
        Assert.Equal(ProviderStreamEventKind.TextDelta, claudeEvt!.Kind);
        Assert.Equal("Hello from Claude", claudeEvt.Text);

        var codexLine = """{"type":"item.completed","item":{"type":"agent_message","text":"Hello from Codex"}}""";
        var codexEvt = CodexCliDriver.ParseCodexJsonlLine(codexLine);
        Assert.NotNull(codexEvt);
        Assert.Equal(ProviderStreamEventKind.TextDelta, codexEvt!.Kind);
        Assert.Equal("Hello from Codex", codexEvt.Text);
    }

    [Fact]
    public async Task GitWorkspaceService_ReadsFileLineRange()
    {
        var file = Path.Combine(_tempDir, "sample.cs");
        await File.WriteAllLinesAsync(file, ["line1", "line2", "line3", "line4"]);

        var git = new GitWorkspaceService();
        var slice = await git.ReadFileContentAsync(file, 2, 3);
        Assert.Equal("line2\nline3", slice);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
