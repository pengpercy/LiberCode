using System.Diagnostics;
using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalForkIdentityTests
{
    [Fact]
    public async Task ShowsExactUpstreamAndDistinctForkWithoutChangingCheckoutIdentity()
    {
        var directory = Directory.CreateTempSubdirectory("lc-local-fork-display-");
        try
        {
            Git("init", "-q");
            const string fork = "git@github.com:julius/t3code-fork.git";
            const string upstream = "git@github.com:T3Tools/t3code.git";
            Git("config", "--local", "remote.origin.url", fork);
            Git("config", "--local", "remote.upstream.url", upstream);
            var service = new GitWorkspaceService();
            var routed = Assert.IsType<GitCheckoutIdentity>(await service.ReadCheckoutIdentityAsync(directory.FullName));
            Assert.Equal(GitRepositoryKey.Normalize(fork), routed.Repository);
            var config = Path.Combine(directory.FullName, ".git", "config");
            var before = File.ReadAllBytes(config);

            var identity = Assert.IsType<GitLocalForkIdentity>(await service.ReadLocalForkIdentityAsync(directory.FullName));
            Assert.Equal(new GitDisplayRepositoryIdentity("github.com/t3tools/t3code", "T3Tools/t3code", upstream), identity.Primary);
            Assert.Equal(new GitDisplayRepositoryIdentity("github.com/julius/t3code-fork", "julius/t3code-fork", fork), identity.Origin);
            Assert.Equal(routed, await service.ReadCheckoutIdentityAsync(directory.FullName));
            Assert.Equal(before, File.ReadAllBytes(config));

            Git("config", "--local", "remote.origin.url", "https://github.com/t3tools/t3code.git");
            var same = Assert.IsType<GitLocalForkIdentity>(await service.ReadLocalForkIdentityAsync(directory.FullName));
            Assert.Equal(identity.Primary, same.Primary);
            Assert.Null(same.Origin);

            const string privateSpelling = "https://fixture-user:fake-placeholder@github.com/julius/t3code-fork.git?fixture-query=secret-placeholder#fixture-fragment";
            Git("config", "--local", "remote.origin.url", privateSpelling);
            var sanitized = Assert.IsType<GitLocalForkIdentity>(await service.ReadLocalForkIdentityAsync(directory.FullName));
            Assert.Equal(identity.Primary, sanitized.Primary);
            Assert.Equal(new GitDisplayRepositoryIdentity("github.com/julius/t3code-fork",
                "julius/t3code-fork", "https://github.com/julius/t3code-fork.git"), sanitized.Origin);

            void Git(params string[] arguments)
            {
                using var process = new Process { StartInfo = new ProcessStartInfo("git")
                {
                    WorkingDirectory = directory.FullName, UseShellExecute = false,
                    RedirectStandardError = true, RedirectStandardOutput = true
                } };
                process.StartInfo.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(directory.FullName, "nonexistent-gitconfig");
                process.StartInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                process.StartInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
                foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
                Assert.True(process.Start());
                var error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                Assert.True(process.ExitCode == 0, error);
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
