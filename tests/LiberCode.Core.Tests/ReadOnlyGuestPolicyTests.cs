using LiberCode.Core.Sync;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ReadOnlyGuestPolicyTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch.AddDays(7);
    private static readonly DateTimeOffset End = Start.AddHours(1);
    private static readonly GuestThreadScope Scope = new("environment:local", "project:one", "thread:shared");
    private static readonly GuestReadRequest Read = new("guest:one", Scope, GuestOperation.ReadSharedThread);
    private static readonly GuestReadGrant Grant = new(Read.GuestId, Scope, Start, End);

    [Fact]
    public void DefaultDisabledEvenWithAValidExactGrantAndNoGrantCannotRead()
    {
        Assert.Equal(GuestReadDecision.Disabled, ReadOnlyGuestPolicy.Evaluate(Read, Grant, Start));
        Assert.Equal(GuestReadDecision.MissingGrant, Evaluate(Read, null, Start));
        Assert.Equal(GuestReadDecision.InvalidRequest, Evaluate(null, Grant, Start));
        Assert.Equal(GuestReadDecision.Allowed, Evaluate(Read, Grant, Start));
    }

    [Theory]
    [InlineData(GuestOperation.Unknown)]
    [InlineData(GuestOperation.ListThreads)]
    [InlineData(GuestOperation.SubmitMessage)]
    [InlineData(GuestOperation.WriteThread)]
    [InlineData(GuestOperation.ManageSharing)]
    [InlineData((GuestOperation)999)]
    public void ExactActiveGrantCannotAuthorizeWritesEnumerationManagementOrUnknownOperations(GuestOperation operation) =>
        Assert.Equal(GuestReadDecision.OperationDenied, Evaluate(Read with { Operation = operation }, Grant, Start));

    [Fact]
    public void GuestEnvironmentProjectAndThreadMustMatchExactly()
    {
        GuestReadRequest[] mismatches =
        [
            Read with { GuestId = "guest:other" },
            Read with { Scope = Scope with { EnvironmentId = "environment:remote" } },
            Read with { Scope = Scope with { ProjectId = "project:other" } },
            Read with { Scope = Scope with { ThreadId = "thread:shared-other" } },
            Read with { Scope = Scope with { ThreadId = "thread:Shared" } },
        ];

        Assert.All(mismatches, request => Assert.Equal(GuestReadDecision.ScopeMismatch, Evaluate(request, Grant, Start)));
        Assert.Equal(GuestReadDecision.Allowed, Evaluate(Read with { Scope = Scope with { } }, Grant, Start));
    }

    [Fact]
    public void TimeUsesAnInclusiveStartAndExclusiveEndAndRevocationOverridesAValidWindow()
    {
        Assert.Equal(GuestReadDecision.NotYetValid, Evaluate(Read, Grant, Start.AddTicks(-1)));
        Assert.Equal(GuestReadDecision.Allowed, Evaluate(Read, Grant, Start.ToOffset(TimeSpan.FromHours(8))));
        Assert.Equal(GuestReadDecision.Allowed, Evaluate(Read, Grant, End.AddTicks(-1)));
        Assert.Equal(GuestReadDecision.Expired, Evaluate(Read, Grant, End.ToOffset(TimeSpan.FromHours(-5))));
        Assert.Equal(GuestReadDecision.Expired, Evaluate(Read, Grant, End.AddTicks(1)));
        Assert.Equal(GuestReadDecision.Revoked, Evaluate(Read, Grant with { Revoked = true }, Start));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("*")]
    [InlineData("thread:*")]
    [InlineData(" thread:shared")]
    [InlineData("thread:shared\n")]
    public void MalformedOrWildcardIdsDoNotMatchEvenWhenBothSidesUseThem(string threadId)
    {
        var malformed = Scope with { ThreadId = threadId };
        Assert.Equal(GuestReadDecision.InvalidRequest,
            Evaluate(Read with { Scope = malformed }, Grant with { Scope = malformed }, Start));
        Assert.Equal(GuestReadDecision.InvalidGrant, Evaluate(Read, Grant with { Scope = malformed }, Start));
    }

    [Fact]
    public void MissingScopeOrMalformedValidityWindowFailsClosed()
    {
        Assert.Equal(GuestReadDecision.InvalidRequest, Evaluate(Read with { Scope = null! }, Grant, Start));
        Assert.Equal(GuestReadDecision.InvalidGrant, Evaluate(Read, Grant with { Scope = null! }, Start));
        Assert.Equal(GuestReadDecision.InvalidGrant, Evaluate(Read, Grant with { ExpiresAt = Start }, Start));
        Assert.Equal(GuestReadDecision.InvalidGrant, Evaluate(Read, Grant with { NotBefore = End.AddTicks(1) }, Start));
    }

    private static GuestReadDecision Evaluate(GuestReadRequest? request, GuestReadGrant? grant, DateTimeOffset now) =>
        ReadOnlyGuestPolicy.Evaluate(request, grant, now, guestReadsEnabled: true);
}
