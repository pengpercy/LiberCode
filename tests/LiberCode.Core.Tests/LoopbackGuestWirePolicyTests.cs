using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using LiberCode.Core.Sync;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LoopbackGuestWirePolicyTests
{
    [Theory]
    [InlineData("""{"GuestId":"test","UnrecognizedField":"tag"}""")]
    [InlineData("""{"GuestId":"test","Purpose":"read","Purpose":"pair"}""")]
    [InlineData("""{"Scope":{"EnvironmentId":"environment:local","ProjectId":"project","ThreadId":"thread","OrganizationId":"example"}}""")]
    public async Task WireNeverSilentlyAcceptsOtherOperationOrScopeFields(string payload)
    {
        using var stream = new MemoryStream();
        var bytes = Encoding.UTF8.GetBytes(payload);
        var prefix = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(prefix, bytes.Length);
        stream.Write(prefix);
        stream.Write(bytes);
        stream.Position = 0;
        await Assert.ThrowsAsync<JsonException>(() =>
            LoopbackSyncWire.ReadAsync(stream, LoopbackSyncJson.Default.LoopbackSyncRequest,
                LoopbackSyncWire.MaxRequestBytes, CancellationToken.None));
    }

    [Fact]
    public async Task DeclaredReadOnlyShapeStillRoundTrips()
    {
        using var stream = new MemoryStream();
        var scope = new GuestThreadScope(ReadOnlyDevicePairing.LocalEnvironmentId, "project", "thread");
        var sent = new LoopbackSyncRequest("guest", scope, new string('A', 64), [1], null, null);
        await LoopbackSyncWire.WriteAsync(stream, sent, LoopbackSyncJson.Default.LoopbackSyncRequest,
            LoopbackSyncWire.MaxRequestBytes, CancellationToken.None);
        stream.Position = 0;
        var received = await LoopbackSyncWire.ReadAsync(stream, LoopbackSyncJson.Default.LoopbackSyncRequest,
            LoopbackSyncWire.MaxRequestBytes, CancellationToken.None);
        Assert.Equal("read", received.Purpose);
        Assert.Equal(scope, received.Scope);
    }
}
