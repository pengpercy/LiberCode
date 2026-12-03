using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class OrchestrationEngineTests
{
    [Fact]
    public void CreateThread_And_AppendTurn_RecordsEventsAndUpdatesProjection()
    {
        var engine = new InMemoryOrchestrationEngine();
        var selection = new ModelSelection("antigravity", ProviderDriverKind.Antigravity, "gemini-4-neon", "Medium");

        var thread = engine.CreateThread("libercode", "LiberCode", "会话记录原子写入", selection);
        var turn = engine.AppendTurn(thread.ThreadId, "验证提交事务", "已完成原子写入并通过回归测试。", selection);

        var loaded = engine.GetThread(thread.ThreadId);
        Assert.NotNull(loaded);
        Assert.Single(loaded!.Turns);
        Assert.Equal(turn.TurnId, loaded.Turns[0].TurnId);
        Assert.Equal(2, engine.GetEvents(thread.ThreadId).Count);
    }

    [Fact]
    public void SwitchModel_And_RuntimeMode_AreAotJsonSerializable()
    {
        var engine = new InMemoryOrchestrationEngine();
        var initial = new ModelSelection("antigravity", ProviderDriverKind.Antigravity, "gemini-4-neon", "Medium");
        var switched = new ModelSelection("codex", ProviderDriverKind.Codex, "gpt-6.2-sol", "High");

        var thread = engine.CreateThread("libercode", "LiberCode", "模型热切换", initial);
        thread = engine.SwitchModel(thread.ThreadId, switched);
        thread = engine.SetRuntimeMode(thread.ThreadId, RuntimeMode.FullAccess);
        thread = engine.SetInteractionMode(thread.ThreadId, InteractionMode.Plan);

        var json = JsonSerializer.Serialize(thread, LiberCodeJsonContext.Default.ThreadRecord);
        var roundTrip = JsonSerializer.Deserialize(json, LiberCodeJsonContext.Default.ThreadRecord);

        Assert.NotNull(roundTrip);
        Assert.Equal(ProviderDriverKind.Codex, roundTrip!.Selection.Driver);
        Assert.Equal(RuntimeMode.FullAccess, roundTrip.RuntimeMode);
        Assert.Equal(InteractionMode.Plan, roundTrip.InteractionMode);
    }

    [Fact]
    public void BuiltInProviderCatalog_ContainsAllElevenT3CodeDrivers()
    {
        var instances = BuiltInProviderCatalog.GetDefaultInstances();
        Assert.Equal(11, instances.Count);
        Assert.Contains(instances, p => p.Driver == ProviderDriverKind.Codex);
        Assert.Contains(instances, p => p.Driver == ProviderDriverKind.Claude);
        Assert.Contains(instances, p => p.Driver == ProviderDriverKind.Antigravity);
        Assert.Contains(instances, p => p.Driver == ProviderDriverKind.AcpRegistry);
    }
}
