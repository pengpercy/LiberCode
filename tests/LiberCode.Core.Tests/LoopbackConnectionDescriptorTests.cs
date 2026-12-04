using LiberCode.Contracts;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LoopbackConnectionDescriptorTests
{
    [Theory]
    [InlineData("127.0.0.1", 1, "127.0.0.1", "127.0.0.1", "127.0.0.1:1")]
    [InlineData("::1", 65_535, "::1", "::1", "[::1]:65535")]
    [InlineData("[::1]", 8080, "::1", "::1", "[::1]:8080")]
    [InlineData("LOCALHOST", 443, "localhost", "127.0.0.1", "127.0.0.1:443")]
    public void OnlyCanonicalLoopbackDestinationsAreProduced(string host, int port, string normalized,
        string numeric, string authority)
    {
        Assert.True(LoopbackConnectionDescriptor.TryCreate(host, port, out var descriptor));
        Assert.NotNull(descriptor);
        Assert.Equal(normalized, descriptor.Host);
        Assert.Equal(port, descriptor.Port);
        Assert.Equal(numeric, descriptor.AddressLiteral);
        Assert.Equal(authority, descriptor.Authority);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("*")]
    [InlineData("127.0.0.2")]
    [InlineData("192.168.0.2")]
    [InlineData("100.64.0.3")]
    [InlineData("8.8.8.8")]
    [InlineData("2001:db8::1")]
    [InlineData("127.1")]
    [InlineData("0177.0.0.1")]
    [InlineData("2130706433")]
    [InlineData("0x7f000001")]
    [InlineData("0:0:0:0:0:0:0:1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::1%1")]
    [InlineData("[::1%25lo]")]
    [InlineData("localhost.")]
    [InlineData("localhost.example.invalid")]
    [InlineData("locAlhoſt")]
    [InlineData(" localhost")]
    [InlineData("localhost\n")]
    [InlineData("local%68ost")]
    [InlineData("localhost:8080")]
    [InlineData("[::1]:8080")]
    [InlineData("http://localhost")]
    [InlineData("localhost/path")]
    [InlineData("localhost@127.0.0.1")]
    public void NonLocalAndAmbiguousHostFormsAreRejected(string? host)
    {
        Assert.False(LoopbackConnectionDescriptor.TryCreate(host, 8080, out var descriptor));
        Assert.Null(descriptor);
    }

    [Theory]
    [InlineData(int.MinValue)]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(65_536)]
    [InlineData(int.MaxValue)]
    public void ExplicitPortMustBeInUsableRange(int port)
    {
        Assert.False(LoopbackConnectionDescriptor.TryCreate("127.0.0.1", port, out var descriptor));
        Assert.Null(descriptor);
    }

    [Theory]
    [InlineData("LOCALHOST", 443, "{\"host\":\"localhost\",\"port\":443}")]
    [InlineData("localhost", 443, "{\"host\":\"localhost\",\"port\":443}")]
    [InlineData("127.0.0.1", 1, "{\"host\":\"127.0.0.1\",\"port\":1}")]
    [InlineData("[::1]", 65535, "{\"host\":\"::1\",\"port\":65535}")]
    [InlineData("::1", 65535, "{\"host\":\"::1\",\"port\":65535}")]
    public void CanonicalJsonContainsOnlyNormalizedHostAndNumericPort(string host, int port, string json)
    {
        Assert.True(LoopbackConnectionDescriptor.TryCreate(host, port, out var descriptor));
        var expected = System.Text.Encoding.UTF8.GetBytes(json);
        Assert.Equal(expected, LoopbackConnectionDescriptor.SerializeUtf8(descriptor));
        Assert.Equal(expected, LoopbackConnectionDescriptor.SerializeUtf8(descriptor));
    }

    [Fact]
    public void MissingDescriptionHasOneRepresentationAndDoesNotInventAListener()
    {
        var first = LoopbackConnectionDescriptor.SerializeUtf8(null);
        Assert.Equal("null"u8.ToArray(), first);
        first[0] = 0;
        Assert.Equal("null"u8.ToArray(), LoopbackConnectionDescriptor.SerializeUtf8(null));
    }
}
