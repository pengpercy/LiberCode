using LiberCode.Core.Secrets;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CredentialReferencePolicyTests
{
    private static readonly CredentialReferenceId Handle = new(Guid.Parse("10000000-0000-0000-0000-000000000001"));
    private static readonly CredentialReferenceScope Scope = new("environment:local", "project:fixture", "provider:work");
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch.AddDays(7);
    private static readonly DateTimeOffset End = Start.AddMinutes(5);
    private static readonly CredentialReferenceMetadata Metadata = new(Handle, Scope, Start, End);

    [Fact]
    public void AKnownHandleRequiresTheExactEnvironmentProjectAndProviderInstance()
    {
        Assert.Equal(CredentialReferenceDecision.Eligible,
            CredentialReferencePolicy.Evaluate(Handle, Scope with { }, Metadata, Start));
        CredentialReferenceScope[] mismatches =
        [
            Scope with { EnvironmentId = "environment:remote" },
            Scope with { ProjectId = "project:other" },
            Scope with { ProviderInstanceId = "provider:personal" },
            Scope with { ProviderInstanceId = "provider:work-other" },
            Scope with { ProviderInstanceId = "provider:Work" },
        ];
        Assert.All(mismatches, scope => Assert.Equal(CredentialReferenceDecision.ScopeMismatch,
            CredentialReferencePolicy.Evaluate(Handle, scope, Metadata, Start)));
    }

    [Fact]
    public void MissingDifferentAndInvalidHandlesAreNotEligible()
    {
        var different = new CredentialReferenceId(Guid.Parse("10000000-0000-0000-0000-000000000002"));
        Assert.Equal(CredentialReferenceDecision.UnknownReference,
            CredentialReferencePolicy.Evaluate(Handle, Scope, null, Start));
        Assert.Equal(CredentialReferenceDecision.UnknownReference,
            CredentialReferencePolicy.Evaluate(different, Scope, Metadata, Start));
        Assert.Equal(CredentialReferenceDecision.InvalidRequest,
            CredentialReferencePolicy.Evaluate(default, Scope, Metadata, Start));
        Assert.Equal(CredentialReferenceDecision.InvalidMetadata,
            CredentialReferencePolicy.Evaluate(Handle, Scope, Metadata with { Id = default }, Start));
    }

    [Fact]
    public void ReferenceStartsInclusivelyExpiresExclusivelyAndCanBeRevoked()
    {
        Assert.Equal(CredentialReferenceDecision.NotYetValid, Evaluate(Metadata, Start.AddTicks(-1)));
        Assert.Equal(CredentialReferenceDecision.Eligible, Evaluate(Metadata, Start.ToOffset(TimeSpan.FromHours(8))));
        Assert.Equal(CredentialReferenceDecision.Eligible, Evaluate(Metadata, End.AddTicks(-1)));
        Assert.Equal(CredentialReferenceDecision.Expired, Evaluate(Metadata, End.ToOffset(TimeSpan.FromHours(-5))));
        Assert.Equal(CredentialReferenceDecision.Expired, Evaluate(Metadata, End.AddTicks(1)));
        Assert.Equal(CredentialReferenceDecision.Revoked, Evaluate(Metadata with { Revoked = true }, Start));
    }

    [Theory]
    [InlineData("")]
    [InlineData("*")]
    [InlineData("provider:*")]
    [InlineData(" provider:work")]
    [InlineData("provider:work\n")]
    public void MalformedScopesNeverMatchEvenIfBothSidesUseTheSameValue(string provider)
    {
        var malformed = Scope with { ProviderInstanceId = provider };
        Assert.Equal(CredentialReferenceDecision.InvalidRequest,
            CredentialReferencePolicy.Evaluate(Handle, malformed, Metadata with { Scope = malformed }, Start));
        Assert.Equal(CredentialReferenceDecision.InvalidMetadata, Evaluate(Metadata with { Scope = malformed }, Start));
    }

    [Fact]
    public void MissingScopeAndEmptyOrReversedWindowFailClosed()
    {
        Assert.Equal(CredentialReferenceDecision.InvalidRequest,
            CredentialReferencePolicy.Evaluate(Handle, null, Metadata, Start));
        Assert.Equal(CredentialReferenceDecision.InvalidMetadata, Evaluate(Metadata with { Scope = null! }, Start));
        Assert.Equal(CredentialReferenceDecision.InvalidMetadata, Evaluate(Metadata with { ExpiresAt = Start }, Start));
        Assert.Equal(CredentialReferenceDecision.InvalidMetadata, Evaluate(Metadata with { ExpiresAt = Start.AddTicks(-1) }, Start));
    }

    [Fact]
    public void ReferenceFormattingDoesNotRevealItsOpaqueIdOrScope()
    {
        var rendered = $"{Handle} {Metadata}";
        Assert.Equal("[opaque credential reference] [credential reference metadata]", rendered);
        Assert.DoesNotContain(Handle.Value.ToString(), rendered);
        Assert.DoesNotContain(Scope.ProviderInstanceId, rendered);
    }

    private static CredentialReferenceDecision Evaluate(CredentialReferenceMetadata metadata, DateTimeOffset now) =>
        CredentialReferencePolicy.Evaluate(Handle, Scope, metadata, now);
}
