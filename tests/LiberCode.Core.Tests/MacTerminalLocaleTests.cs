using System.Diagnostics;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

[Collection("Temporary terminal environment")]
public sealed class MacTerminalLocaleTests
{
    [Theory]
    [InlineData(null, null, null, "en_US.UTF-8")]
    [InlineData(null, null, "  ", "en_US.UTF-8")]
    [InlineData("zh_CN.UTF-8", null, null, null)]
    [InlineData(null, "C", null, null)]
    [InlineData(null, null, "zh_TW.UTF-8", "zh_TW.UTF-8")]
    [InlineData("en_GB.UTF-8", "C", "ja_JP.UTF-8", "ja_JP.UTF-8")]
    public void MacLoginPlanOnlySuppliesMissingCharacterEncoding(
        string? lang, string? all, string? ctype, string? expectedCtype)
    {
        var start = Plan(Path.GetTempPath(), "/bin/sh", lang, all, ctype);
        start.Environment.TryGetValue("LANG", out var actualLang);
        start.Environment.TryGetValue("LC_ALL", out var actualAll);
        start.Environment.TryGetValue("LC_CTYPE", out var actualCtype);
        Assert.Equal(lang, actualLang);
        Assert.Equal(all, actualAll);
        Assert.Equal(expectedCtype, actualCtype);
    }

    [NativeUnixPtyBrokerTests.LinuxNativeBrokerFact]
    public async Task MacLoginLocaleReachesTheExactCustomChildThroughTheUnixBroker()
    {
        using var fixture = await NativeUnixPtyBrokerTests.BuildBrokerAsync();
        var path = Path.Combine(fixture.WorkingDirectory, "locale probe");
        await ExecutableFixture.WriteAsync(path, """
            #!/bin/sh
            [ "$#" = 0 ] && [ "$SHELL" = "$0" ] && [ -t 1 ] || exit 41
            printf '%s|%s|%s\n' "${LANG-unset}" "${LC_ALL-unset}" "${LC_CTYPE-unset}"
            """);

        async Task<string?> ReadAsync(string? lang, string? all, string? ctype)
        {
            var start = Plan(fixture.WorkingDirectory, path, lang, all, ctype);
            Assert.Equal(path, start.FileName);
            Assert.Empty(start.ArgumentList);
            // Never start a fallback shell or forward unrelated host configuration to the probe.
            foreach (var key in start.Environment.Keys.ToArray())
                if (key is not ("SHELL" or "LANG" or "LC_ALL" or "LC_CTYPE")) start.Environment.Remove(key);
            start.Environment["HOME"] = fixture.WorkingDirectory;
            start.Environment["PATH"] = "/usr/bin:/bin";

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var pty = MacPtyTransport.StartWithBroker(fixture.Broker, start, 110, 32);
            using var reader = new StreamReader(pty.Output);
            var output = await reader.ReadLineAsync(timeout.Token);
            Assert.Equal(0, await pty.Completion.WaitAsync(timeout.Token));
            return output;
        }

        Assert.Equal("C|unset|unset", await ReadAsync("C", null, null));
        Assert.Equal("unset|C|unset", await ReadAsync(null, "C", null));
        Assert.Equal("unset|unset|C", await ReadAsync(null, null, "C"));
        Assert.Equal("unset|unset|en_US.UTF-8", await ReadAsync(null, null, null));
    }

    private static ProcessStartInfo Plan(string cwd, string shell, string? lang, string? all, string? ctype)
    {
        var values = new Dictionary<string, string?>
        {
            [InteractivePtySession.ConfiguredShellVariable] = shell,
            ["SHELL"] = "/bin/sh",
            ["LANG"] = lang,
            ["LC_ALL"] = all,
            ["LC_CTYPE"] = ctype
        };
        var original = values.Keys.ToDictionary(key => key, key => Environment.GetEnvironmentVariable(key));
        try
        {
            foreach (var (key, value) in values) Environment.SetEnvironmentVariable(key, value);
            var start = MacPtyTransport.CreateLoginStartInfo(cwd);
            foreach (var (key, value) in values) Assert.Equal(value, Environment.GetEnvironmentVariable(key));
            return start;
        }
        finally
        {
            foreach (var (key, value) in original) Environment.SetEnvironmentVariable(key, value);
        }
    }
}
