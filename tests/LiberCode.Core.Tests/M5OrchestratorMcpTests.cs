using System.Diagnostics;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Mcp;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class M5OrchestratorMcpTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"libercode-m5-{Guid.NewGuid():N}");

    public M5OrchestratorMcpTests() => Directory.CreateDirectory(_tempDir);

    [Fact]
    public async Task OrchestratorMcpServer_HandlesInitializeListAndDelegateLifecycle()
    {
        var engine = new InMemoryOrchestrationEngine();
        var coordinator = new DelegationCoordinator(engine);
        DelegatedTaskRecord? settledEvent = null;
        coordinator.TaskSettled += rec => settledEvent = rec;

        var mcp = new OrchestratorMcpServer(engine, coordinator, BuiltInProviderCatalog.GetDefaultInstances);

        var initRes = await mcp.HandleJsonRpcLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
        Assert.NotNull(initRes);
        Assert.Contains("libercode-orchestrator", initRes);

        var listRes = await mcp.HandleJsonRpcLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
        Assert.Contains("delegate_task", listRes);
        Assert.Contains("orchestrator_capabilities", listRes);

        var delegateRes = await mcp.HandleJsonRpcLineAsync(
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"delegate_task","arguments":{"parentThreadId":"parent-1","title":"Child Worker","task":"Implement feature","driver":"Codex","model":"gpt-6.2-sol"}}}""");
        Assert.NotNull(delegateRes);

        using var doc = JsonDocument.Parse(delegateRes!);
        var payloadText = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        using var payload = JsonDocument.Parse(payloadText);
        var taskId = payload.RootElement.GetProperty("taskId").GetString()!;

        var cancelRes = await mcp.HandleJsonRpcLineAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"task_cancel\",\"arguments\":{\"taskId\":\"" + taskId + "\",\"reason\":\"User stopped\"}}}");
        Assert.Contains("Cancelled", cancelRes);
        Assert.NotNull(settledEvent);
        Assert.Equal(DelegatedTaskState.Cancelled, settledEvent!.State);
    }

    [Fact]
    public async Task WorktreeManager_CreatesListsAndRemovesIsolatedWorktree()
    {
        var repoDir = Path.Combine(_tempDir, "repo");
        var wtRoot = Path.Combine(_tempDir, "worktrees");
        Directory.CreateDirectory(repoDir);

        await RunGitAsync(repoDir, "init");
        await RunGitAsync(repoDir, "config user.email test@libercode.dev");
        await RunGitAsync(repoDir, "config user.name LiberCode");
        await File.WriteAllTextAsync(Path.Combine(repoDir, "README.md"), "# Test");
        await RunGitAsync(repoDir, "add .");
        await RunGitAsync(repoDir, "commit -m init");

        var manager = new WorktreeManager();
        var created = await manager.CreateWorktreeAsync(repoDir, "agent-branch", worktreesRoot: wtRoot);
        Assert.True(created.Success, created.ErrorMessage);
        Assert.True(Directory.Exists(created.WorktreePath));

        var list = await manager.ListAsync(repoDir);
        Assert.True(list.Count >= 2);

        var removed = await manager.RemoveWorktreeAsync(repoDir, created.WorktreePath, force: true);
        Assert.True(removed);
    }

    private static async Task RunGitAsync(string cwd, string args)
    {
        var psi = new ProcessStartInfo("git", args)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi)!;
        await p.WaitForExitAsync();
        Assert.Equal(0, p.ExitCode);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
