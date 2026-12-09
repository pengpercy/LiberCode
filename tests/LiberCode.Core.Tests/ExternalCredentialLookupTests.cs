using LiberCode.Core.Secrets;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ExternalCredentialLookupTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddHours(1);
    private static readonly ExternalCredentialRequest Valid = new(new(Guid.Parse("ca6ed42d-4f60-4dbb-8b83-c65bd8131df6")),
        new("local", "project", "provider"), "owner", "test-vault", "test-account");

    [Fact]
    public async Task OptInExactOwnerApprovalAndDeliveryAreSingleUse()
    {
        var host = new Owner();
        var vault = new FakeVault();
        var called = 0;
        void Receive(ReadOnlySpan<byte> received)
        {
            Assert.True(received.SequenceEqual("fixture-secret"u8));
            called++;
        }
        Assert.Equal(ExternalCredentialDelivery.Denied, await new ExternalCredentialLookup("local", host).TryDeliverAsync(Valid, Receive));
        var lookup = new ExternalCredentialLookup("local", host, vault, new Clock());
        Assert.Equal(ExternalCredentialDelivery.Denied, await lookup.TryDeliverAsync(Valid, Receive));
        host.Approval = Valid;
        ExternalCredentialRequest[] mismatches = [
            Valid with { AccountId = "test-account-2" }, Valid with { BackendId = "other-vault" },
            Valid with { OwnerId = "other-owner" }, Valid with { ReferenceId = default },
            Valid with { Scope = Valid.Scope with { EnvironmentId = "remote" } },
            Valid with { Scope = Valid.Scope with { ProjectId = "other-project" } },
            Valid with { Scope = Valid.Scope with { ProviderInstanceId = "Provider" } },
        ];
        foreach (var mismatch in mismatches)
            Assert.Equal(ExternalCredentialDelivery.Denied, await lookup.TryDeliverAsync(mismatch, Receive));
        Assert.Equal(0, vault.Reads);
        Assert.Equal(ExternalCredentialDelivery.Delivered, await lookup.TryDeliverAsync(Valid, Receive));
        Assert.Equal(ExternalCredentialDelivery.Denied, await lookup.TryDeliverAsync(Valid, Receive));
        Assert.Equal(1, called);
        Assert.Equal(1, vault.Reads);
        Assert.All(vault.Bytes!, value => Assert.Equal((byte)0, value));
    }

    [Theory]
    [InlineData("different-account")]
    [InlineData("revoked")]
    [InlineData("expired")]
    [InlineData("cancelled")]
    public async Task ResultIsNeverReleasedAcrossCancellationRevocationOrIdentityMismatch(string mode)
    {
        using var cts = new CancellationTokenSource();
        var clock = new Clock();
        var host = new Owner { Approval = Valid };
        var vault = new FakeVault
        {
            OnRead = () =>
            {
                if (mode == "revoked") host.Metadata = host.Metadata with { Revoked = true };
                if (mode == "expired") clock.Time = host.Metadata.ExpiresAt;
                if (mode == "cancelled") cts.Cancel();
                return mode == "different-account" ? Valid with { AccountId = "other-account" } : Valid;
            }
        };
        var lookup = new ExternalCredentialLookup("local", host, vault, clock);
        var released = 0;
        if (mode == "cancelled")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lookup.TryDeliverAsync(Valid, _ => released++, cts.Token).AsTask());
        else
            Assert.Equal(ExternalCredentialDelivery.Denied, await lookup.TryDeliverAsync(Valid, _ => released++));
        Assert.Equal(1, vault.Reads);
        Assert.Equal(0, released);
        Assert.All(vault.Bytes!, value => Assert.Equal((byte)0, value));
    }

    [Fact]
    public async Task AConsumerFailureIsSanitizedAndTheLeaseIsStillCleared()
    {
        var host = new Owner { Approval = Valid };
        var vault = new FakeVault();
        var lookup = new ExternalCredentialLookup("local", host, vault, new Clock());
        Assert.Equal(ExternalCredentialDelivery.Unavailable, await lookup.TryDeliverAsync(Valid,
            _ => throw new InvalidOperationException("fixture-secret")));
        Assert.All(vault.Bytes!, value => Assert.Equal((byte)0, value));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Time { get; set; } = Now;
        public override DateTimeOffset GetUtcNow() => Time;
    }

    private sealed class Owner : IExternalCredentialOwnerAuthority
    {
        private readonly object _sync = new();
        public ExternalCredentialRequest? Approval { get; set; }
        public CredentialReferenceMetadata Metadata { get; set; } = new(Valid.ReferenceId, Valid.Scope, Now, Now.AddSeconds(5));
        public ExternalCredentialBinding? FindCurrent(CredentialReferenceId referenceId) =>
            referenceId == Metadata.Id ? new(Metadata, Valid.OwnerId, Valid.BackendId, Valid.AccountId) : null;
        public bool TryConsumeLocalApproval(ExternalCredentialRequest request, DateTimeOffset now)
        {
            lock (_sync)
            {
                if (now >= Now.AddSeconds(1) || Approval != request) return false;
                Approval = null;
                return true;
            }
        }
    }

    private sealed class FakeVault : IExternalCredentialVault
    {
        public string BackendId => Valid.BackendId;
        public string AccountId => Valid.AccountId;
        public int Reads { get; private set; }
        public byte[]? Bytes { get; private set; }
        public Func<ExternalCredentialRequest>? OnRead { get; init; }
        public ValueTask<ExternalCredentialLookupResult?> LookupAsync(ExternalCredentialRequest request, CancellationToken cancellationToken)
        {
            Reads++;
            Bytes = "fixture-secret"u8.ToArray();
            return ValueTask.FromResult<ExternalCredentialLookupResult?>(new(OnRead?.Invoke() ?? request, EphemeralSecretDelivery.TakeMemory(Bytes)));
        }
    }
}
