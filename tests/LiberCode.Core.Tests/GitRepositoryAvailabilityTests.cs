using System.ComponentModel;
using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitRepositoryAvailabilityTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-git-availability-");
    private string Root => _fixture.FullName;
    private string MissingGit => Path.Combine(Root, OperatingSystem.IsWindows() ? "missing-git.exe" : "missing-git");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingGitProcessMeansNoLocalWorkTree(bool readIdentity)
    {
        var service = WithExecutable(MissingGit);
        Assert.True(Directory.Exists(Root));
        Assert.False(File.Exists(MissingGit));

        if (readIdentity)
            Assert.Null(await service.ReadCheckoutIdentityAsync(Root));
        else
        {
            Assert.Null(await service.GetRepositoryRootAsync(Root));
            Assert.False(await service.IsCheckoutRootAsync(Root, Root));
        }
    }

    [Fact]
    public async Task DetectsARealCheckoutButNeitherBareRepositoryNorDeletedDirectory()
    {
        var checkout = _fixture.CreateSubdirectory("checkout").FullName;
        var bare = _fixture.CreateSubdirectory("bare.git").FullName;
        var removed = _fixture.CreateSubdirectory("removed").FullName;
        Directory.Delete(removed);
        Assert.Equal(0, (await Run(checkout, "git", ["init", "-q"], null, null, CancellationToken.None)).ExitCode);
        Assert.Equal(0, (await Run(bare, "git", ["init", "-q", "--bare"], null, null, CancellationToken.None)).ExitCode);
        var service = WithExecutable("git");

        var detected = Assert.IsType<string>(await service.GetRepositoryRootAsync(checkout));
        Assert.True(ProjectMachine.Local.SamePath(checkout, detected));
        var identity = Assert.IsType<GitCheckoutIdentity>(await service.ReadCheckoutIdentityAsync(checkout));
        Assert.Equal(detected, identity.CheckoutRoot);
        Assert.Equal(string.Empty, identity.RelativePath);
        foreach (var path in new[] { bare, removed })
        {
            Assert.Null(await service.GetRepositoryRootAsync(path));
            Assert.Null(await service.ReadCheckoutIdentityAsync(path));
        }
    }

    [Fact]
    public async Task CallerCancellationStillPropagates()
    {
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();
        var service = WithExecutable(MissingGit);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetRepositoryRootAsync(Root, stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ReadCheckoutIdentityAsync(Root, stop.Token));
    }

    [Fact]
    public async Task ARealUnixPermissionFailureIsNotMisreportedAsMissingGit()
    {
        if (OperatingSystem.IsWindows()) return;
        var nonExecutable = Path.Combine(Root, "not-executable");
        await File.WriteAllTextAsync(nonExecutable, "#!/bin/sh\nexit 0\n");
        File.SetUnixFileMode(nonExecutable, UnixFileMode.UserRead);
        var service = WithExecutable(nonExecutable);

        Assert.Equal(13, (await Assert.ThrowsAsync<Win32Exception>(() => service.GetRepositoryRootAsync(Root))).NativeErrorCode);
        Assert.Equal(13, (await Assert.ThrowsAsync<Win32Exception>(() => service.ReadCheckoutIdentityAsync(Root))).NativeErrorCode);
    }

    private static GitWorkspaceService WithExecutable(string configured) => new(new ProjectMachine(
        command: (directory, executable, args, input, environment, token) =>
        {
            Assert.Equal("git", executable);
            return Run(directory, configured, args, input, environment, token);
        }));

    private static async Task<(int ExitCode, string StdOut, string StdErr)> Run(string directory, string command,
        IReadOnlyList<string> args, string? input, IReadOnlyDictionary<string, string>? environment, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var start = new ProcessStartInfo(command) { WorkingDirectory = directory };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        if (environment is not null)
            foreach (var (name, value) in environment)
                start.Environment[name] = value;
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "";
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        return await ProjectMachine.RunProcessAsync(start, input, limit.Token);
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
