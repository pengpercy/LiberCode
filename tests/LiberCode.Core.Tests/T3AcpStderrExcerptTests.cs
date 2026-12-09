using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AcpStderrExcerptTests
{
    [Fact]
    public void RedactsSyntheticPathsBearerAndSigninLinks()
    {
        var raw = "Invalid config at /synthetic/ada/config\nAuthorization: Bearer fixture-token\n" +
            "Sign in: https://accounts.google.com/o/oauth?state=inert-marker\n" +
            "Visit http://fixture.invalid/pair#token=inert-marker for pairing\nkey=sk-fixture12345";
        Assert.Equal("Invalid config at ~/config\nAuthorization: Bearer [redacted]\nSign in: [sign-in-url]\n" +
            "Visit [pairing-url] for pairing\nkey=[redacted]", AcpStderrExcerpt.Sanitize(raw, "/synthetic/server", "/synthetic/ada"));
    }

    [Fact]
    public void RedactsSyntheticBasicApiKeyAndHyphenatedServiceKeyValues()
    {
        var raw = "openai=sk-proj-fixture-123456\nsvc=sk-svcacct-fixture-123456\nanthropic=sk-ant-api03-fixture-123456\n" +
            "Authorization: Basic inertValue\nx-api-key: inertFixture";
        Assert.Equal("openai=[redacted]\nsvc=[redacted]\nanthropic=[redacted]\nAuthorization: Basic [redacted]\nx-api-key: [redacted]",
            AcpStderrExcerpt.Sanitize(raw));
    }

    [Fact]
    public void RedactsWholeSyntheticUnderscoredKeysBeforeTailTruncation()
    {
        Assert.Equal("anthropic=[redacted]\nopenai=[redacted]",
            AcpStderrExcerpt.Sanitize("anthropic=sk-ant-api03-fixture_12345678-\nopenai=sk-proj-fixture_0123456789"));
        Assert.Equal("[redacted]", AcpStderrExcerpt.Sanitize("Bearer " + new string('X', 5000)).Split(' ')[1]);
    }
}
