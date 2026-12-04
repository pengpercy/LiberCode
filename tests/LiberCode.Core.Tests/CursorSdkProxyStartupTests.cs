using System.Net;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CursorSdkProxyStartupTests
{
    [Theory]
    [InlineData("API.CURSOR.COM", true)]
    [InlineData("api.cursor.com:443", true)]
    [InlineData("api.cursor.com:8080", false)]
    [InlineData(".cursor.com", true)]
    [InlineData("*.cursor.com", true)]
    [InlineData("cursor.com", true)]
    [InlineData(".api.cursor.com.", true)]
    [InlineData("*.api.cursor.com", false)]
    [InlineData("localhost cursor.com:443", true)]
    [InlineData(".ursor.com", false)]
    [InlineData("api.cursor.com.evil.test", false)]
    [InlineData("localhost, *", true)]
    [InlineData("10.0.0.0/8, [::1]", false)]
    public void AppliesBypassToFixedApiHost(string noProxy, bool bypass)
    {
        using var handler = ProviderSetup.CreateCursorSdkScopedHttpHandler(
            new(Proxy: new(Https: "http://proxy.test:3128", NoProxy: noProxy)), "unrelated.test");
        Assert.NotNull(handler);
        Assert.False(handler.AllowAutoRedirect);
        Assert.Equal(!bypass, handler.UseProxy);
        if (!bypass) Assert.Equal("proxy.test", Assert.IsType<WebProxy>(handler.Proxy).Address?.Host);
    }

    [Fact]
    public void RespectsExplicitOverridesAndDoesNotChangeAnotherInstance()
    {
        using var https = ProviderSetup.CreateCursorSdkScopedHttpHandler(new(Proxy:
            new(Http: "http://http.test", Https: "http://https.test", All: "http://all.test", NoProxy: "elsewhere.test")), "*");
        using var http = ProviderSetup.CreateCursorSdkScopedHttpHandler(new(Proxy:
            new(Http: "http://http.test", All: "http://all.test")), "");
        using var all = ProviderSetup.CreateCursorSdkScopedHttpHandler(new(Proxy: new(All: "socks5h://all.test")), "");
        using var inherited = ProviderSetup.CreateCursorSdkScopedHttpHandler(new(Proxy: new(All: "http://all.test")), "*");
        Assert.Equal("http://https.test/", Assert.IsType<WebProxy>(https?.Proxy).Address?.AbsoluteUri);
        Assert.Equal("http://http.test/", Assert.IsType<WebProxy>(http?.Proxy).Address?.AbsoluteUri);
        Assert.Equal("socks5://all.test:1080/", Assert.IsType<WebProxy>(all?.Proxy).Address?.AbsoluteUri);
        Assert.NotNull(inherited);
        Assert.False(inherited.UseProxy);
        Assert.Null(ProviderSetup.CreateCursorSdkScopedHttpHandler(new(), "*"));
        Assert.Null(ProviderSetup.CreateCursorSdkScopedHttpHandler(new(RemoteHost: "remote.test", Proxy: new(NoProxy: "*")), ""));
    }

    [Fact]
    public void BypassWithoutExplicitProxyCanOptOutOfDefaultProxy()
    {
        using var handler = ProviderSetup.CreateCursorSdkScopedHttpHandler(new(Proxy: new(NoProxy: "api.cursor.com")), "");
        Assert.NotNull(handler);
        Assert.False(handler.UseProxy);
        Assert.False(handler.AllowAutoRedirect);
    }
}
