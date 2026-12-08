using System.Net;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

/// <summary>
/// T3 classifies hosts for network favicons. LiberCode's local workspace icons
/// involve no host; this fixture tests the distinct native loopback read gate.
/// </summary>
public sealed class T3FaviconHostBoundaryTests
{
    private const int ApprovedPort = 23456;

    [Fact]
    public void PublicFaviconCandidatesAreNotLocallyAuthorized()
    {
        string[] candidates =
        [
            "github.com", "www.google.com", "t3.chat", "sub.domain.example.co.uk",
            "8.8.8.8", "1.1.1.1", "100.200.1.1", "172.32.0.1", "192.167.1.1", "11.0.0.1"
        ];
        Assert.All(candidates, host => Assert.False(Proof().Matches(Address(host))));
    }

    [Fact]
    public void PrivateIpv4DoesNotMatchTheExactLoopbackExceptForItsOwnAddress()
    {
        string[] rejected = ["0.0.0.0", "10.0.0.1", "10.255.255.255", "192.168.1.10",
            "172.16.0.1", "172.31.255.255", "169.254.1.1"];
        Assert.All(rejected, host => Assert.False(Proof().Matches(Address(host))));
        Assert.True(Proof().Matches(Address("127.0.0.1")));
        Assert.False(Proof().Matches(new Uri("http://127.0.0.1:23457/")));
    }

    [Fact]
    public void SharedAddressRangeAndItsAdjacentAddressesHaveNoLocalAuthority()
    {
        string[] candidates = ["100.64.0.1", "100.100.100.100", "100.126.17.15", "100.127.255.255",
            "100.63.255.255", "100.128.0.1"];
        Assert.All(candidates, host => Assert.False(Proof().Matches(Address(host))));
    }

    [Fact]
    public void PrivateNamesAndMagicDnsNeverSubstituteForTheExactLoopbackAlias()
    {
        string[] rejected = ["air", "printer.local", "localhost.localdomain", "api.internal",
            "router.home.arpa", "home.arpa", "box.tailnet.ts.net", "AIR.TAILE8BEA7.TS.NET"];
        Assert.All(rejected, host => Assert.False(Proof().Matches(Address(host))));
        Assert.True(Proof().Matches(Address("localhost")));
        Assert.True(Proof(IPAddress.IPv6Loopback).Matches(Address("[::1]")));
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("10.0.0.1")]
    [InlineData("100.64.0.1")]
    [InlineData("192.0.2.1")]
    [InlineData("::")]
    [InlineData("fd7a:115c:a1e0::1")]
    public void AProofObjectWithANonLoopbackAddressHasNoAuthority(string numericAddress)
    {
        var proof = Proof(IPAddress.Parse(numericAddress));
        Assert.False(proof.Matches(Address("localhost")));
        Assert.False(proof.Matches(new Uri(proof.Url)));
    }

    private static Uri Address(string host) => new($"http://{host}:{ApprovedPort}/");
    private static LocalPreviewPort Proof(IPAddress? address = null) =>
        new(new PreviewTerminalOwner(1, 1), new PreviewTerminalOwner(2, 2), "/fixture",
            address ?? IPAddress.Loopback, ApprovedPort, inode: 1);
}
