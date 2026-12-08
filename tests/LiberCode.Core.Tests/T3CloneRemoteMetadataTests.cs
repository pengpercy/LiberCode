using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3CloneRemoteMetadataTests
{
    [Theory]
    [InlineData("https://user:pa@ss@git.example.com/repo.git?token=1", "https://git.example.com/repo")]
    [InlineData("ssh://git@git.example.com/repo.git", "ssh://git@git.example.com/repo")]
    [InlineData("ssh://git:pa@ss@git.example.com:2222/repo.git", "ssh://git@git.example.com:2222/repo")]
    [InlineData("git+ssh://git:secret@git.example.com/repo.git", "git+ssh://git@git.example.com/repo")]
    [InlineData("ssh+git://git:secret@git.example.com/repo.git", "ssh+git://git@git.example.com/repo")]
    [InlineData("notssh://token@git.example.com/repo.git", "notssh://git.example.com/repo")]
    [InlineData("sshx://token@git.example.com/repo.git", "sshx://git.example.com/repo")]
    [InlineData("ftp://user:secret@git.example.com/repo.git", "ftp://git.example.com/repo")]
    [InlineData("ftps://user:secret@git.example.com/repo.git", "ftps://git.example.com/repo")]
    [InlineData("git://git.example.com/repo.git", "git://git.example.com/repo")]
    [InlineData("ftp://git.example.com/repo.git?token=1", "ftp://git.example.com/repo")]
    [InlineData("ssh://git:secret@git.example.com/repo.git?token=1", "ssh://git@git.example.com/repo")]
    [InlineData("ftp://user:pa#ss@git.example.com/repo.git", "ftp://git.example.com/repo")]
    [InlineData("ftp://user:pa?ss@git.example.com/repo.git", "ftp://git.example.com/repo")]
    [InlineData("https://user:pa#ss@git.example.com/repo.git", "https://git.example.com/repo")]
    [InlineData("ssh://git:pa#ss@git.example.com/repo.git", "ssh://git@git.example.com/repo")]
    [InlineData("ssh://git:pa?ss@git.example.com/repo.git", "ssh://git@git.example.com/repo")]
    [InlineData("ssh://git@git.example.com/repo.git?x=1", "ssh://git@git.example.com/repo")]
    [InlineData("  https://user:secret@git.example.com/repo.git", "https://git.example.com/repo")]
    [InlineData("git@git.example.com:team/repo.git", "git.example.com/team/repo")]
    [InlineData("helper::https://user:secret@git.example.com/repo.git", "helper::https://git.example.com/repo")]
    [InlineData("helper::ftp://user:secret@git.example.com/repo.git", "helper::ftp://git.example.com/repo")]
    public void RepositoryGroupingNeverKeepsRemotePasswordsOrQueries(string input, string expected) =>
        Assert.Equal(expected, GitRepositoryKey.Normalize(input));

    [Theory]
    [InlineData("https://github.com/acme/repo.git", "github.com/acme/repo")]
    [InlineData("ssh://git@gitlab.com:2222/group/sub/repo.git", "gitlab.com/group/sub/repo")]
    [InlineData("https://host.example/Research%20Tools/r%C3%A9sum%C3%A9.git", "host.example/research%20tools/r%c3%a9sum%c3%a9")]
    [InlineData("ssh://git@host.example/Research%20Tools/r%C3%A9sum%C3%A9.git", "host.example/research%20tools/r%c3%a9sum%c3%a9")]
    [InlineData("https://host.example/team/repo%2520name.git", "host.example/team/repo%2520name")]
    [InlineData("ssh://git@host.example/team/repo%2520name.git", "host.example/team/repo%2520name")]
    [InlineData("git@forge.example:team#1/spec#2026.git", "forge.example/team%231/spec%232026")]
    [InlineData("ssh://git@forge.example/team#1/spec#2026.git", "forge.example/team%231/spec%232026")]
    [InlineData("ssh://git@forge.example:2222/team#1/spec#2026.git?ref=main", "forge.example/team%231/spec%232026")]
    [InlineData("ssh://git@forge.example/team/spec#100%.git", "forge.example/team/spec%23100%25")]
    [InlineData("https://forge.example/team/spec.git#readme", "forge.example/team/spec")]
    [InlineData("git@host.example:team/repo%20name.git", "host.example/team/repo%2520name")]
    [InlineData("git@[2001:db8::1]:org/repo.git", "[2001:db8::1]/org/repo")]
    [InlineData("[2001:db8::1]:org/repo.git", "[2001:db8::1]/org/repo")]
    [InlineData("ssh://git@[2001:db8::1]/org/repo.git", "[2001:db8::1]/org/repo")]
    [InlineData("https://[2001:db8::1]/org/repo.git", "[2001:db8::1]/org/repo")]
    public void RepositoryGroupingInterpretsLiteralScpAndUriEscapeSemantics(string input, string expected) =>
        Assert.Equal(expected, GitRepositoryKey.Normalize(input));

    [Theory]
    [InlineData("https://host.example/team/%2e%2e/repo.git")]
    [InlineData("ssh://git@host.example/team/%2e%2e/repo.git")]
    [InlineData("https://host.example/team/bad%FF.git")]
    [InlineData("ssh://git@host.example/team/bad%FF.git")]
    [InlineData("https://host.example/team/bad%2Fleaf.git")]
    [InlineData("ssh://git@host.example/team/%00")]
    [InlineData("https://user:synthetic-secret/escaped@authority.invalid/path.git")]
    public void DoesNotGroupMalformedPathsOrCredentialsAsAnAuthority(string input)
    {
        Assert.Null(GitRepositoryKey.Parse(input));
        Assert.Null(GitRepositoryKey.Normalize(input));
    }

    [Fact]
    public void WindowsDrivePathIsNotScpRepositoryMetadata()
    {
        Assert.Null(GitRepositoryKey.Parse("C:/repos/project.git"));
        Assert.Equal("c:/repos/project", GitRepositoryKey.Normalize("C:/repos/project.git"));
    }

    [Fact]
    public async Task ExistingCheckoutIdentityReadsTheSanitizedRemoteWithoutExecutingAnyTransport()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-t3-clone-metadata-");
        try
        {
            var root = fixture.FullName;
            await LocalGit("init", "--quiet");
            var audit = new List<string>();
            var command = new ProjectMachine(command: (directory, executable, args, input, variables, token) =>
            {
                Assert.Equal("git", executable);
                Assert.Contains(args[0], new[] { "rev-parse", "config" });
                audit.Add(args[0]);
                return Run(directory, args, token);
            });
            var service = new GitWorkspaceService(command);
            foreach (var (remote, key) in new[]
            {
                ("https://user:pa#ss@git.example.com/team/repo.git?token=1", "git.example.com/team/repo"),
                ("ssh://git:pa?ss@git.example.com/team#1/spec#2026.git?ref=main", "git.example.com/team%231/spec%232026"),
                ("git@git.example.com:team/repo%20name.git", "git.example.com/team/repo%2520name"),
            })
            {
                await LocalGit("config", "--local", "remote.origin.url", remote);
                var identity = Assert.IsType<GitCheckoutIdentity>(await service.ReadCheckoutIdentityAsync(root));
                Assert.Equal(key, identity.Repository);
            }
            Assert.Equal(new[] { "rev-parse", "config", "rev-parse", "config", "rev-parse", "config" }, audit);
            Assert.Equal(".git", Path.GetFileName(Assert.Single(Directory.GetFileSystemEntries(root))));

            async Task LocalGit(params string[] args)
            {
                var result = await Run(root, args, CancellationToken.None);
                Assert.True(result.ExitCode == 0, result.StdErr);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }

    private static Task<(int ExitCode, string StdOut, string StdErr)> Run(string directory,
        IReadOnlyList<string> args, CancellationToken token)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_ALLOW_PROTOCOL"] = "file";
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        foreach (var argument in args) start.ArgumentList.Add(argument);
        return ProjectMachine.RunProcessAsync(start, null, token);
    }
}
