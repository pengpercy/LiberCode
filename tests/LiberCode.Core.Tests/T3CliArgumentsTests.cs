using System.Diagnostics;
using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3CliArgumentsTests
{
    [Fact] // T3 cliArgs.test.ts:6–12.
    public void EscapedOutsideQuotesRemainLiteral()
    {
        Assert.Equal(["--config", "model=\"gpt-6.1-sol\"", "--strict-config"],
            ProviderSetup.ParseArguments("""--config model=\"gpt-6.1-sol\" --strict-config"""));
    }

    [Fact] // T3 cliArgs.test.ts:14–39.
    public void QuotedValuesEscapedSpacesAndNonAsciiPathSeparatorsArePreserved()
    {
        Assert.Equal(["--config", "model=gpt 5", "--enable", "foo bar", "--config=profile=work profile"],
            ProviderSetup.ParseArguments("""--config model="gpt 5" --enable foo\ bar --config=profile='work profile'"""));
        foreach (var whitespace in new[] { ' ', '\t' })
        {
            var source = $"--add-dir /tmp/project\\{whitespace}";
            Assert.Equal(["--add-dir", $"/tmp/project{whitespace}"], ProviderSetup.ParseArguments(source));
            Assert.Equal(["--add-dir", $"/tmp/project{whitespace}", "--verbose"],
                ProviderSetup.ParseArguments(source + " --verbose"));
        }
        foreach (var whitespace in new[] { '\u00a0', '\u2003', '\u2028', '\u2029' })
        {
            var path = $"/tmp/project{whitespace}name";
            Assert.Equal(["--add-dir", path, "--verbose"], ProviderSetup.ParseArguments($"--add-dir {path} --verbose"));
        }
    }

    [Fact] // T3 cliArgs.test.ts:41–50; extra literal network-path prefix is lexical text only.
    public void LiteralWindowsPathBackslashesDoNotDisappear()
    {
        Assert.Equal(["--config", """cacheDir=C:\Users\me""", "--config", """quoted=C:\Users\me"""],
            ProviderSetup.ParseArguments("""--config cacheDir=C:\Users\me --config "quoted=C:\Users\me" """));
        Assert.Equal(["--path", """\\fixture\share\path"""],
            ProviderSetup.ParseArguments("""--path \\fixture\share\path"""));
    }

    [Fact]
    public void ActualLocalProviderStartVectorRemainsLiteralAndIsNeverStarted()
    {
        if (!OperatingSystem.IsLinux()) return;
        var fixture = Directory.CreateTempSubdirectory("libercode-cli-arguments-");
        try
        {
            const string executable = "/bin/true"; // Existing inert executable identity. This test never starts it.
            var setup = new ProviderSetup(fixture.FullName);
            var provider = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == ProviderDriverKind.Codex) with
            {
                Configuration = new(BinaryPath: executable, LaunchArguments:
                    """--config "model=\"offline model\"" --payload '$HOME; & | < >' --empty "" -- --tail""")
            };
            Assert.Null(ProviderSetup.Validate(provider.Driver, provider.Configuration!, ""));
            var launch = Assert.IsType<ProviderLaunch>(setup.CreateLaunch(provider, ""));
            Assert.Equal(executable, launch.Executable);
            Assert.Null(launch.Remote);
            var expected = new[] { "--config", "model=\"offline model\"", "--payload", "$HOME; & | < >", "--empty", "", "--", "--tail" };
            Assert.Equal(expected, launch.Arguments);

            var method = typeof(ProviderSetup).GetMethod("StartInfo", BindingFlags.Static | BindingFlags.NonPublic)!;
            var start = Assert.IsType<ProcessStartInfo>(method.Invoke(null, [launch, new[] { "app-server" }, false, fixture.FullName]));
            Assert.False(start.UseShellExecute);
            Assert.Equal(executable, start.FileName);
            Assert.Equal("", start.Arguments);
            Assert.Equal([.. expected, "app-server"], start.ArgumentList);
            Assert.Throws<FormatException>(() => ProviderSetup.ParseArguments("--broken \"open"));
            Assert.Throws<FormatException>(() => ProviderSetup.ParseArguments("--broken nul\0here"));
            Assert.NotNull(ProviderSetup.Validate(provider.Driver, provider.Configuration! with { LaunchArguments = "--broken \"open" }, ""));
        }
        finally { fixture.Delete(recursive: true); }
    }
}
