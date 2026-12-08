using System.Security.Cryptography;
using System.Text;
using LiberCode.Core.Automation;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ScheduledWebhookAuthenticationTests
{
    private const string Key = "fixture-key";
    private const string Timestamp = "1690000000";
    private const string Delivery = "delivery_1";
    private const string Signature = "sha256=24e4c77802c84801b13ad984dbfbe531bc4c5d06b49828ebea17dc3ed8a4ba97";
    private static readonly byte[] Body = [0, 255, 10, 123, 32, 125];
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1690000000);

    [Fact]
    public void KnownIndependentVectorMatchesExactRawBytesAndDelivery()
    {
        Assert.True(Verify());
        Assert.True(Verify(signature: "sha256=" + Signature[7..].ToUpperInvariant()));
        Assert.False(Verify(body: [0, 255, 10, 123, 125]));
        Assert.False(Verify(delivery: "delivery_2"));
        Assert.False(Verify(key: "other-key"));
    }

    [Fact]
    public void EndpointBoundProfileUsesIndependentDomainSeparatedRawByteVector()
    {
        var endpoint = new string('a', 32);
        var other = new string('b', 32);
        const string digest = "ba8da668874f588a9f01d2ce2ba04c4652ad3e5723fd209604f7e3e57874689c";
        var signed = "v2-sha256=" + digest;
        bool Check(string route, string signature, DateTimeOffset now) =>
            ScheduledWebhookAuthentication.VerifyForEndpoint(Key, route, Timestamp, Delivery, signature, Body, now);

        Assert.True(Check(endpoint, signed, Now));
        Assert.False(Check(other, signed, Now));
        Assert.False(Check(endpoint.ToUpperInvariant(), signed, Now));
        Assert.False(Check(endpoint, "sha256=" + digest, Now));
        Assert.False(Check(endpoint, "v2-" + Signature, Now));
        Assert.False(Check(endpoint, "v3-sha256=" + digest, Now));
        Assert.False(Check(endpoint, signed, Now.AddSeconds(301)));
        Assert.True(Check(endpoint, Signature, Now)); // Original local enrollment remains compatible.
    }

    [Theory]
    [InlineData(-301, false)]
    [InlineData(-300, true)]
    [InlineData(300, true)]
    [InlineData(301, false)]
    public void EnforcesBothClockSkewBounds(int clockDifference, bool allowed) =>
        Assert.Equal(allowed, Verify(now: Now.AddSeconds(clockDifference)));

    [Theory]
    [InlineData("1690000000 ", Delivery)]
    [InlineData("+1690000000", Delivery)]
    [InlineData("01690000000", Delivery)]
    [InlineData("99999999999999", Delivery)]
    [InlineData("１６９０００００００", Delivery)]
    [InlineData(Timestamp, "")]
    [InlineData(Timestamp, "two.fields")]
    [InlineData(Timestamp, "delivery🚪")]
    [InlineData(Timestamp, "contains\nnewline")]
    public void RejectsEvenCorrectMacForMalformedFields(string timestamp, string delivery)
    {
        var bytes = Encoding.UTF8.GetBytes(timestamp + "." + delivery + ".").Concat(Body).ToArray();
        var signature = "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.ASCII.GetBytes(Key), bytes));
        Assert.False(Verify(timestamp: timestamp, delivery: delivery, signature: signature));
    }

    [Fact]
    public void RejectsOversizeBodyDeliveryAndMalformedSignatures()
    {
        Assert.False(Verify(delivery: new string('x', ScheduledWebhookAuthentication.MaximumDeliveryIdLength + 1)));
        Assert.False(Verify(body: new byte[ScheduledWebhookAuthentication.MaximumBodyBytes + 1]));
        Assert.False(Verify(signature: Signature[..^1]));
        Assert.False(Verify(signature: Signature[..^1] + "G"));
        Assert.False(Verify(signature: Signature[7..]));
        Assert.False(Verify(signature: Signature + " "));
    }

    private static bool Verify(string key = Key, string timestamp = Timestamp, string delivery = Delivery,
        string signature = Signature, DateTimeOffset? now = null, byte[]? body = null) =>
        ScheduledWebhookAuthentication.Verify(key, timestamp, delivery, signature, body ?? Body, now ?? Now);
}
