using System.Diagnostics;
using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3SharedGitTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("libercode-git-parity-").FullName;

    [Theory]
    [InlineData("git@github.com:T3Tools/T3Code.git", "github.com/t3tools/t3code")]
    [InlineData("https://github.com/T3Tools/T3Code.git", "github.com/t3tools/t3code")]
    [InlineData("ssh://git@github.com/T3Tools/T3Code", "github.com/t3tools/t3code")]
    [InlineData("https://github.com/T3Tools/T3Code.git?view=compact", "github.com/t3tools/t3code")]
    [InlineData("https://github.com/T3Tools/T3Code.git#section", "github.com/t3tools/t3code")]
    [InlineData("git@gitlab.com:T3Tools/platform/T3Code.git", "gitlab.com/t3tools/platform/t3code")]
    [InlineData("https://gitlab.com/T3Tools/platform/T3Code.git", "gitlab.com/t3tools/platform/t3code")]
    [InlineData("https://gitlab.company.com:8443/team/project.git", "gitlab.company.com/team/project")]
    [InlineData("ssh://git@gitlab.company.com:2222/team/project.git", "gitlab.company.com/team/project")]
    [InlineData("helper::https://deploy:s3cr3ttok@git.example.com/team/repo.git", "helper::git.example.com/team/repo")]
    [InlineData("Helper::ftp://deploy:s3cr3ttok@git.example.com/repo.git", "helper::ftp://git.example.com/repo")]
    [InlineData("https://deploy:s3cr3ttok@git.example.com/Repo.git", "https://git.example.com/repo")]
    [InlineData("https://alice@corp.com:s3cr3ttok@git.example.com/repo.git", "https://git.example.com/repo")]
    [InlineData("https://0123abcd@git.example.com/repo.git?key=0123abcd#x", "https://git.example.com/repo")]
    [InlineData("ftp://deploy:s3cr3ttok@git.example.com/team/repo.git", "ftp://git.example.com/team/repo")]
    [InlineData("ssh://git:s3cr3ttok@git.example.com:2222/repo.git", "ssh://git@git.example.com:2222/repo")]
    [InlineData("ssh://alice@corp.com:s3cr3ttok@git.example.com/repo.git", "ssh://alice@corp.com@git.example.com/repo")]
    [InlineData("ssh://git@git.example.com/repo.git", "ssh://git@git.example.com/repo")]
    [InlineData("https://git.example.com/repo.git", "https://git.example.com/repo")]
    [InlineData("https://git.example.com/repo@v2.git", "https://git.example.com/repo@v2")]
    [InlineData("/srv/git/Repo.git", "/srv/git/repo")]
    public void ProducesDisplayKeysWithoutUsingTransport(string remote, string key) =>
        Assert.Equal(key, GitRepositoryKey.Normalize(remote));

    [Fact]
    public void CanonicalizesEscapedUnicodeAndOnlyOneSuffixAndRefusesHelperAsRepository()
    {
        Assert.Equal(GitRepositoryKey.Normalize("git@code.example.test:team/Äpp.git"),
            GitRepositoryKey.Normalize("https://code.example.test/team/%C3%84pp.git"));
        Assert.Equal(GitRepositoryKey.Normalize("git@code.example.test:owner/repo.git.git"),
            GitRepositoryKey.Normalize("ssh://git@code.example.test/owner/repo.git.git"));
        Assert.Null(GitRepositoryKey.Parse("helper::https://deploy:s3cr3ttok@git.example.com/team/repo"));
    }

    [Theory]
    [InlineData("helper::opaque-secret")]
    [InlineData("helper::https://person:opaque-secret/path@missing-host/repo")]
    [InlineData("https://person:opaque-secret")]
    [InlineData("bad@opaque-secret")]
    [InlineData("https://person@example.test/repo\u0000suffix")]
    public void RefusesOpaqueHelperBodiesAndMalformedCredentialLookingRemotes(string remote) =>
        Assert.Null(GitRepositoryKey.Normalize(remote));

    [Theory]
    [InlineData(true, "github.com/pingdotgg/t3code")]
    [InlineData(false, "github.com/acme/repo")]
    public async Task RealCheckoutUsesOriginThenFirstOtherRemoteWithoutFetching(bool origin, string expected)
    {
        var init = await Git("init", "--quiet");
        Assert.Equal(0, init.Code);
        Assert.Equal(0, (await Git("config", "--local", "--add", "remote.upstream.url", "https://github.com/acme/repo.git")).Code);
        Assert.Equal(0, (await Git("config", "--local", "--add", "remote.fork.url", "https://github.com/me/repo.git")).Code);
        if (origin)
        {
            Assert.Equal(0, (await Git("config", "--local", "--add", "remote.origin.url", "git@github.com:pingdotgg/t3code.git")).Code);
            Assert.Equal(0, (await Git("config", "--local", "--add", "remote.origin.url", "https://github.com/ignored/duplicate.git")).Code);
        }
        var identity = Assert.IsType<GitCheckoutIdentity>(await new GitWorkspaceService().ReadCheckoutIdentityAsync(_root));
        Assert.Equal(expected, identity.Repository);
    }

    [Fact]
    public async Task UsesNativeGitNumericBareBooleansAndLastValue()
    {
        Assert.Equal(0, (await Git("init", "--bare", "--quiet")).Code);
        foreach (var value in new[] { "true", "yes", "on", "1", "2", "-1", "+1", "01", "0x10", "1k", "1m", "1g", "2147483647", "-2147483648" })
        {
            var result = await Git("--git-dir=.", "-c", "core.bare=" + value, "rev-parse", "--is-bare-repository");
            Assert.True(result.Code == 0 && result.Output.Trim() == "true", value + ": " + result.Output);
        }
        foreach (var value in new[] { "false", "no", "off", "0", "-0", "00", "0x0", "0k", "08", "1.5", "2no", "2g", "2147483648", "-2147483649" })
        {
            var result = await Git("--git-dir=.", "-c", "core.bare=" + value, "rev-parse", "--is-bare-repository");
            Assert.True(result.Code != 0 || result.Output.Trim() == "false", value + ": " + result.Output);
        }
        Assert.Equal("false", (await Git("--git-dir=.", "-c", "core.bare=2", "-c", "core.bare=0", "rev-parse", "--is-bare-repository")).Output.Trim());
        Assert.Equal("true", (await Git("--git-dir=.", "-c", "core.bare=false", "-c", "core.bare=-2", "rev-parse", "--is-bare-repository")).Output.Trim());
    }

    [Theory]
    [InlineData("t3/deadbeef", true)]
    [InlineData(" t3/deadbeef ", true)]
    [InlineData("t3/DEADBEEF", true)]
    [InlineData("t3/feature/demo", false)]
    [InlineData("main", false)]
    [InlineData("t3/deadbeef-extra", false)]
    [InlineData("t3-deadbeef", true)]
    [InlineData("t3code/12345678-1234-4123-a123-123456789abc", true)]
    [InlineData("libercode/session-01234567890123456789012345678901", false)]
    public void DistinguishesT3TemporaryBranchesFromOrdinaryNames(string branch, bool result) =>
        Assert.Equal(result, GitNamingPolicy.IsTemporaryT3WorktreeBranch(branch));

    [Fact]
    public async Task GeneratedNamesPreserveNamespaceAndAreValidOnRealGit()
    {
        var branches = new[]
        {
            GitNamingPolicy.SanitizeFeatureBranchName(" \"FIX//Calendar recruitment filter\" "),
            GitNamingPolicy.SanitizeFeatureBranchName("refine toolbar"),
            GitNamingPolicy.ResolveAutoFeatureBranchName(["FIX/refine-toolbar", "fix/refine-toolbar-2"], "fix/refine-toolbar"),
            GitNamingPolicy.ResolveAutoFeatureBranchName(["fix"], "fix/name"),
            GitNamingPolicy.FormatGeneratedBranchName("Add Search", "static", " Team / Jules.lock/"),
            GitNamingPolicy.FormatGeneratedBranchName("feat/Add Search", "semantic", "t3code"),
        };
        Assert.Equal(new[] { "fix/calendar-recruitment-filter", "feature/refine-toolbar", "fix/refine-toolbar-3",
            "fix-2/name", "Team/Jules-lock/add-search", "feat/add-search" }, branches);
        foreach (var branch in branches) Assert.Equal(branch, (await Git("check-ref-format", "--branch", branch)).Output.Trim());
    }

    private async Task<(int Code, string Output)> Git(params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = _root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        foreach (var argument in args) start.ArgumentList.Add(argument);
        using var child = Process.Start(start)!;
        var stdout = child.StandardOutput.ReadToEndAsync();
        var stderr = child.StandardError.ReadToEndAsync();
        await child.WaitForExitAsync();
        var output = await stdout;
        var error = await stderr;
        return (child.ExitCode, child.ExitCode == 0 ? output : error);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
