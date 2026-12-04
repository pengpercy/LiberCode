using System.Diagnostics;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexProxyEnvironmentTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-codex-env-");

    [Fact]
    public void ExplicitCodexHomeOverridesOnlyExactProxyKeys()
    {
        var start = CreateStart();
        start.Environment["CODEX_HOME"] = "profile";
        start.Environment["HTTPS_PROXY"] = "http://127.0.0.1:8111";
        start.Environment["OPENAI_API_KEY"] = "test-inherited";
        WriteEnv("profile", """
            # local fixture
            HTTPS_PROXY=http://127.0.0.1:8000
            export HTTPS_PROXY = "http://127.0.0.1:9000" # last assignment wins
            HTTP_PROXY='http://127.0.0.1:8080'
            ALL_PROXY=socks5h://127.0.0.1:1080
            NO_PROXY='localhost,127.0.0.1,::1'
            OPENAI_API_KEY=unrelated
            CODEX_HOME=bogus
            """);

        CodexProxyEnvironment.Apply(start);

        Assert.Equal("http://127.0.0.1:9000", start.Environment["HTTPS_PROXY"]);
        Assert.Equal("http://127.0.0.1:8080", start.Environment["HTTP_PROXY"]);
        Assert.Equal("socks5h://127.0.0.1:1080", start.Environment["ALL_PROXY"]);
        Assert.Equal("localhost,127.0.0.1,::1", start.Environment["NO_PROXY"]);
        Assert.Equal("test-inherited", start.Environment["OPENAI_API_KEY"]);
        Assert.Equal("profile", start.Environment["CODEX_HOME"]);
    }

    [Fact]
    public void DefaultHomeIgnoresProjectDotEnvAndDoesNotLeakIntoAnotherCodexHome()
    {
        var start = CreateStart();
        WriteEnv("", "HTTP_PROXY=http://127.0.0.1:1111");
        WriteEnv(".codex", "http_proxy=http://127.0.0.1:2222\nNO_PROXY=");
        CodexProxyEnvironment.Apply(start);
        Assert.Equal("http://127.0.0.1:2222", start.Environment["http_proxy"]);
        Assert.Equal("", start.Environment["NO_PROXY"]);
        if (!OperatingSystem.IsWindows()) Assert.DoesNotContain("HTTP_PROXY", start.Environment.Keys);

        var isolated = CreateStart();
        isolated.Environment["CODEX_HOME"] = Path.Combine(_root.FullName, "unconfigured");
        CodexProxyEnvironment.Apply(isolated);
        Assert.DoesNotContain("http_proxy", isolated.Environment.Keys);
    }

    [Fact]
    public void ExpansionStaysWithCodexAndMultilineValuesCannotInjectProxyAssignments()
    {
        var start = CreateStart();
        start.Environment["HTTPS_PROXY"] = "http://127.0.0.1:8123";
        start.Environment["NO_PROXY"] = "inherited.example";
        WriteEnv(".codex", "HTTPS_PROXY=http://127.0.0.1:8124\nHTTPS_PROXY=$MY_PROXY\nNO_PROXY=localhost");
        CodexProxyEnvironment.Apply(start);
        Assert.Equal("http://127.0.0.1:8123", start.Environment["HTTPS_PROXY"]);
        Assert.Equal("inherited.example", start.Environment["NO_PROXY"]);

        WriteEnv(".codex", "OTHER='multi\nHTTPS_PROXY=http://127.0.0.1:9999\nline'\nNO_PROXY=never-early");
        CodexProxyEnvironment.Apply(start);
        Assert.Equal("http://127.0.0.1:8123", start.Environment["HTTPS_PROXY"]);
        Assert.Equal("inherited.example", start.Environment["NO_PROXY"]);
    }

    [Fact]
    public async Task LocalAppServerReceivesProxyInChildEnvironmentButRemoteTransportDoesNot()
    {
        if (OperatingSystem.IsWindows()) return;
        WriteEnv(".codex", "HTTPS_PROXY=http://127.0.0.1:8901\nNO_PROXY=localhost,127.0.0.1");
        var original = Environment.GetEnvironmentVariable("HTTPS_PROXY");

        Assert.Equal("http://127.0.0.1:8901|localhost,127.0.0.1", await ReadChildAsync(local: true));
        Assert.Equal("inherited|", await ReadChildAsync(local: false));
        Assert.Equal(original, Environment.GetEnvironmentVariable("HTTPS_PROXY"));

        async Task<string> ReadChildAsync(bool local)
        {
            var start = CreateStart();
            start.Environment["HTTPS_PROXY"] = "inherited";
            start.FileName = "/bin/sh";
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("printf '%s|%s' \"$HTTPS_PROXY\" \"$NO_PROXY\"");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var (child, stderr) = CodexProcessSession.Start(start, local, deadline.Token);
            using (child)
            {
                var text = await child.StandardOutput.ReadToEndAsync(deadline.Token);
                await child.WaitForExitAsync(deadline.Token);
                Assert.Equal("", await stderr);
                Assert.Equal(0, child.ExitCode);
                return text;
            }
        }
    }

    [Fact]
    public void AddsLoopbackNoProxyWhenDotEnvConfiguresProxyWithoutNoProxy()
    {
        var start = CreateStart();
        WriteEnv(".codex", """
            HTTP_PROXY=http://127.0.0.1:6152
            HTTPS_PROXY=http://127.0.0.1:6152
            """);

        CodexProxyEnvironment.Apply(start);

        Assert.Equal("http://127.0.0.1:6152", start.Environment["HTTP_PROXY"]);
        Assert.Equal("http://127.0.0.1:6152", start.Environment["HTTPS_PROXY"]);
        Assert.Equal(CodexProxyEnvironment.DefaultLoopbackNoProxy, start.Environment["NO_PROXY"]);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(CodexProxyEnvironment.DefaultLoopbackNoProxy, start.Environment["no_proxy"]);
    }

    [Fact]
    public void AddsLoopbackNoProxyForInheritedProxyWhenDotEnvIsAbsent()
    {
        var start = CreateStart();
        start.Environment["HTTPS_PROXY"] = "http://127.0.0.1:6152";

        CodexProxyEnvironment.Apply(start);

        Assert.Equal(CodexProxyEnvironment.DefaultLoopbackNoProxy, start.Environment["NO_PROXY"]);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(CodexProxyEnvironment.DefaultLoopbackNoProxy, start.Environment["no_proxy"]);
    }

    private ProcessStartInfo CreateStart()
    {
        var start = new ProcessStartInfo { WorkingDirectory = _root.FullName, UseShellExecute = false };
        start.Environment.Clear();
        start.Environment[OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME"] = _root.FullName;
        return start;
    }

    private void WriteEnv(string folder, string text)
    {
        var path = Directory.CreateDirectory(Path.Combine(_root.FullName, folder));
        File.WriteAllText(Path.Combine(path.FullName, ".env"), text);
    }

    public void Dispose() => _root.Delete(recursive: true);
}
