using System.Text.Json;
using LiberCode.Core.Automation;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ScheduledWebhookStoreTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("libercode-webhook-ledger-").FullName;
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddHours(4);
    private const string Id = "fixture-endpoint";
    private ScheduledWebhookStore Open() => new(Path.Combine(_folder, "listener-state.sqlite"));
    private static ScheduledWebhookEndpoint Endpoint => new(Id, "scheduler:fixture", "version1");

    [Fact]
    public async Task DurableUniqueReceiptsCannotBeRacedOrReused()
    {
        var left = Open();
        Assert.True(left.Create(Endpoint));
        var right = Open();
        var results = await Task.WhenAll(Task.Run(() => left.TryAccept(Id, "signed-delivery", Now)),
            Task.Run(() => right.TryAccept(Id, "signed-delivery", Now)));
        Assert.Single(results, result => result);
        Assert.False(Open().TryAccept(Id, "signed-delivery", Now.AddMinutes(4)));
        Assert.Equal(new ScheduledWebhookDelivery(Now, "accepted"), Assert.Single(right.ListDeliveries(Id)));
        Assert.False(right.Finish(Id, "signed-delivery", "untrusted raw exception"));
        Assert.True(right.Finish(Id, "signed-delivery", "completed"));
        Assert.False(left.Finish(Id, "signed-delivery", "failed"));
        Assert.Equal(new ScheduledWebhookDelivery(Now, "completed"), Assert.Single(Open().ListDeliveries(Id)));
    }

    [Fact]
    public void RotationIsAtomicScopesActiveTasksAndNeverRecyclesPublicIds()
    {
        var store = Open();
        Assert.False(store.TryAccept(Id, "prior-auth", Now));
        Assert.True(store.Create(Endpoint));
        Assert.False(store.Create(Endpoint with { EndpointId = "duplicate-task" }));
        Assert.True(store.Create(Endpoint with { EndpointId = "another", TaskId = "another" }));
        Assert.False(store.Rotate(Id, Endpoint with { EndpointId = "another" }));
        Assert.Equal(Endpoint, store.Find(Id));
        Assert.False(store.Rotate(Id, Endpoint with { EndpointId = "bad-owner", TaskId = "another" }));
        Assert.True(store.TryAccept(Id, "already-admitted", Now));

        var newEndpoint = Endpoint with { EndpointId = "replacement", DefinitionVersion = "version2", FilterPath = "event.kind", FilterValue = "\"push\"" };
        Assert.True(store.Rotate(Id, newEndpoint));
        Assert.Null(Open().Find(Id));
        Assert.Equal(newEndpoint, Open().Find(newEndpoint.EndpointId));
        Assert.False(store.TryAccept(Id, "prior-auth", Now));
        Assert.True(store.Finish(Id, "already-admitted", "stale"));
        Assert.False(store.Rotate(newEndpoint.EndpointId, Endpoint));
        Assert.True(Open().Disable(newEndpoint.EndpointId));
        Assert.False(store.TryAccept(newEndpoint.EndpointId, "prior-auth", Now));
        Assert.False(Open().Create(Endpoint));
        Assert.DoesNotContain(store.List(), endpoint => endpoint.TaskId == Endpoint.TaskId);
    }

    [Fact]
    public void OldReceiptsArePrunedButClockRollbackCannotReopenExpiredAuthentication()
    {
        var store = Open();
        Assert.True(store.Create(Endpoint));
        Assert.True(store.TryAccept(Id, "day-one", Now));
        Assert.True(store.TryAccept(Id, "day-two", Now.AddHours(25)));
        Assert.Equal(new ScheduledWebhookDelivery(Now.AddHours(25), "accepted"), Assert.Single(Open().ListDeliveries(Id)));
        Assert.False(store.TryAccept(Id, "day-one", Now));
    }

    [Fact]
    public void BoundedHistoryContainsOnlyTimestampAndApprovedStatus()
    {
        var store = Open();
        Assert.True(store.Create(Endpoint));
        for (var n = 0; n < 22; n++)
        {
            Assert.True(store.TryAccept(Id, $"delivery-{n}", Now.AddSeconds(n)));
            Assert.True(store.Finish(Id, $"delivery-{n}", "completed"));
        }
        var history = Open().ListDeliveries(Id);
        Assert.Equal(20, history.Count);
        Assert.Equal(Now.AddSeconds(21), history[0].ReceivedAt);
        Assert.Equal(Now.AddSeconds(2), history[^1].ReceivedAt);
        Assert.All(history, item => Assert.Equal("completed", item.Status));
    }

    [Fact]
    public void SaturationRefusesNewDeliveryRatherThanEvictingUnexpiredReplayReceipts()
    {
        var store = Open();
        Assert.True(store.Create(Endpoint));
        Assert.True(store.TryAccept(Id, "before-saturation", Now));
        var database = Path.Combine(_folder, "listener-state.sqlite");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                WITH RECURSIVE generated(n) AS (
                    SELECT 1 UNION ALL SELECT n + 1 FROM generated WHERE n < 4095
                )
                INSERT INTO scheduled_webhook_deliveries(endpoint_id, receipt_hash, received_at, status)
                SELECT $id, 'fake-' || n, $time, 'completed' FROM generated;
                """;
            command.Parameters.AddWithValue("$id", Id);
            command.Parameters.AddWithValue("$time", Now.ToUnixTimeSeconds());
            command.ExecuteNonQuery();
        }

        Assert.False(Open().TryAccept(Id, "would-overflow", Now.AddMinutes(6)));
        Assert.True(Open().Finish(Id, "before-saturation", "completed"));
        Assert.True(Open().TryAccept(Id, "after-expiry", Now.AddHours(25)));
    }

    [Theory]
    [InlineData(null, null, "{}", true)]
    [InlineData("event.kind", "\"push\"", """{"event":{"kind":"push"}}""", true)]
    [InlineData("event.kind", "\"push\"", """{"event":{"kind":"Push"}}""", false)]
    [InlineData("event.kind", "\"push\"", """{"event":{"kind":"other","kind":"push"}}""", false)]
    [InlineData("event.kind", "\"push\"", """{"event":[{"kind":"push"}]}""", false)]
    [InlineData("event.number", "1.0", """{"event":{"number":1}}""", true)]
    [InlineData("event.number", "1", """{"event":{"number":"1"}}""", false)]
    [InlineData("flag", "false", """{"flag":false}""", true)]
    [InlineData("field", "null", """{"field":null}""", true)]
    [InlineData("field", "null", "{}", false)]
    public void FiltersRequireUnambiguousTypedScalarMatches(string? path, string? value, string content, bool match)
    {
        Assert.True(ScheduledWebhookFilter.IsValid(path, value));
        using var body = JsonDocument.Parse(content);
        Assert.Equal(match, ScheduledWebhookFilter.Matches(Endpoint with { FilterPath = path, FilterValue = value }, body.RootElement));
    }

    [Theory]
    [InlineData("event..kind", "null")]
    [InlineData("event.kind", null)]
    [InlineData(null, "true")]
    [InlineData("event[0]", "true")]
    [InlineData("event", "not-a-json-string")]
    [InlineData("event", "[1]")]
    [InlineData("event", "{}")]
    public void InvalidFilterNeverCreatesAnEndpoint(string? path, string? value)
    {
        Assert.False(ScheduledWebhookFilter.IsValid(path, value));
        Assert.False(Open().Create(Endpoint with { FilterPath = path, FilterValue = value }));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
