using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Text;
using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitImportOriginTests
{
    private const string Url = "https://example.invalid/team/shared.git";
    private static byte[] Config(string url = Url) => Encoding.ASCII.GetBytes("[core]\n\tbare = false\n[remote \"origin\"]\n\turl = " + url + "\n");

    [Fact]
    public void ExactIdentityDoesNotMergeLossyDisplayLabels()
    {
        var one = Assert.IsType<GitImportOrigin>(GitImportOriginReader.Parse(Config()));
        var same = Assert.IsType<GitImportOrigin>(GitImportOriginReader.Parse(Config()));
        Assert.Equal(one, same);
        Assert.Equal("example.invalid/team/shared", one.Label);
        foreach (var distinct in new[] { "https://example.invalid:443/team/shared.git",
                     "https://example.invalid/Team/shared.git", "https://EXAMPLE.invalid/team/shared.git" })
        {
            var other = Assert.IsType<GitImportOrigin>(GitImportOriginReader.Parse(Config(distinct)));
            Assert.Equal(one.Label, other.Label);
            Assert.NotEqual(one.ExactKey, other.ExactKey);
        }
        Assert.DoesNotContain(Url, one.ExactKey, StringComparison.Ordinal);
    }

    [Fact]
    public void AmbiguousAndNonlocalSyntaxIsNeverAnIdentity()
    {
        foreach (var url in new[] { "https://user@example.invalid/team/shared.git",
                     "https://example.invalid/team/shared.git?x=opaque", "https://example.invalid/team/%73hared.git",
                     "ssh://example.invalid/team/shared.git", "/tmp/local/shared.git", "helper::https://example.invalid/team/shared.git",
                     "https://example.invalid/team/../shared.git", "https://example.invalid/team/shared.git/" })
            Assert.Null(GitImportOriginReader.Parse(Config(url)));
        foreach (var text in new[] { "[remote \"origin\"]\nurl = " + Url + "\nurl = " + Url,
                     "[include]\npath = /not-opened\n[remote \"origin\"]\nurl = " + Url,
                     "[includeIf \"gitdir:/tmp/\"]\npath = /not-opened\n[remote \"origin\"]\nurl = " + Url,
                     "[remote.origin]\nurl = " + Url, "[remote \"Origin\"]\nurl = " + Url,
                     "[remote \"upstream\"]\nurl = " + Url,
                     "[url \"https://other.invalid/\"]\ninsteadOf = https://example.invalid/\n[remote \"origin\"]\nurl = " + Url,
                     "[remote \"origin\"]\nurl = \"" + Url + "\"",
                     "[remote \"origin\"]\nurl = " + Url + "\\",
                     "[remote \"origin\"]\nurl = " + Url + "\n[remote \"origin\"]\nfetch = stuff" })
            Assert.Null(GitImportOriginReader.Parse(Encoding.ASCII.GetBytes(text)));
        Assert.Null(GitImportOriginReader.Parse([0xff, 0x00]));
        Assert.Null(GitImportOriginReader.Parse(new byte[16385]));
    }

    [Fact]
    public async Task FixedReadRejectsLinksSpecialFilesOversizeAndGitfile()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.True(GitImportOriginReader.IsSupported);
        var fixture = Directory.CreateTempSubdirectory("lc-origin-config-");
        try
        {
            var root = fixture.CreateSubdirectory("repo");
            var git = root.CreateSubdirectory(".git");
            git.CreateSubdirectory("objects"); git.CreateSubdirectory("refs");
            File.WriteAllText(Path.Combine(git.FullName, "HEAD"), "ref: refs/heads/main\n");
            var config = Path.Combine(git.FullName, "config");
            File.WriteAllBytes(config, Config());
            Assert.Equal("example.invalid/team/shared", (await GitImportOriginReader.ReadAsync(root.FullName))?.Label);
            Assert.True((await GitImportOriginReader.ObserveAsync(fixture.CreateSubdirectory("notes").FullName))?.IsOtherFolder == true);
            // Only a credentialless accepted origin may cross the private
            // native pipe. Unrelated synthetic metadata is never emitted.
            File.WriteAllText(config, "[custom]\nsecret = SYNTHETIC_UNRELATED_VALUE\n[remote \"origin\"]\nurl = " + Url);
            var projection = await Mode("--read-import-origin-config", root.FullName);
            Assert.Equal(0, projection.Exit);
            Assert.Equal("[remote \"origin\"]\nurl = " + Url + "\n", projection.Output);
            Assert.DoesNotContain("SYNTHETIC_UNRELATED_VALUE", projection.Output, StringComparison.Ordinal);
            var generic = await Mode("--read", root.FullName, ".git/config");
            Assert.NotEqual(0, generic.Exit); Assert.Empty(generic.Output);
            var genericOwned = await Mode("--read-identity", root.FullName, ".git/config", "0:0");
            Assert.NotEqual(0, genericOwned.Exit); Assert.Empty(genericOwned.Output);
            File.WriteAllBytes(config, Config("https://SYNTHETIC_USER@example.invalid/team/shared.git"));
            var credential = await Mode("--read-import-origin-config", root.FullName);
            Assert.NotEqual(0, credential.Exit); Assert.Empty(credential.Output);
            File.WriteAllText(config, "[url \"https://other.invalid/\"]\ninsteadOf = https://example.invalid/\n[remote \"origin\"]\nurl = " + Url);
            var rewrite = await Mode("--read-import-origin-config", root.FullName);
            Assert.NotEqual(0, rewrite.Exit); Assert.Empty(rewrite.Output);
            File.WriteAllBytes(config, Config());
            // Generic reader still refuses .git, but the dedicated read accepts
            // only the fixed owned ordinary regular file.
            var outside = Path.Combine(fixture.FullName, "outside-config");
            File.WriteAllBytes(outside, Config("https://example.invalid/team/foreign.git"));
            File.Delete(config);
            File.CreateSymbolicLink(config, outside);
            Assert.Null(await GitImportOriginReader.ReadAsync(root.FullName));
            File.Delete(config);
            Assert.Equal(0, Link(outside, config));
            Assert.Null(await GitImportOriginReader.ReadAsync(root.FullName));
            File.Delete(config);
            Assert.Equal(0, Mkfifo(config, 384));
            Assert.Null(await GitImportOriginReader.ReadAsync(root.FullName));
            File.Delete(config);
            File.WriteAllBytes(config, new byte[16385]);
            Assert.Null(await GitImportOriginReader.ReadAsync(root.FullName));
            File.Delete(config);
            File.WriteAllBytes(config, Config());
            var alias = Path.Combine(fixture.FullName, "alias");
            Directory.CreateSymbolicLink(alias, root.FullName);
            Assert.Null(await GitImportOriginReader.ObserveAsync(alias));
            var other = fixture.CreateSubdirectory("gitfile");
            File.WriteAllText(Path.Combine(other.FullName, ".git"), "gitdir: " + git.FullName);
            Assert.Null(await GitImportOriginReader.ObserveAsync(other.FullName));
            var redirected = fixture.CreateSubdirectory("redirected");
            Directory.CreateSymbolicLink(Path.Combine(redirected.FullName, ".git"), git.FullName);
            Assert.Null(await GitImportOriginReader.ObserveAsync(redirected.FullName));
            Assert.Equal(Config("https://example.invalid/team/foreign.git"), File.ReadAllBytes(outside));
            Assert.Equal(Config(), File.ReadAllBytes(config));
        }
        finally { fixture.Delete(recursive: true); }
    }

    [Fact]
    public async Task CancelledReadNeverProducesAnIdentity()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GitImportOriginReader.ReadAsync("/tmp", cancel.Token));
    }

    private static async Task<(int Exit, string Output)> Mode(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "libercode-workspace-search"))
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            Assert.Empty(await error);
            return (process.ExitCode, await output);
        }
        finally { if (!process.HasExited) { process.Kill(); await process.WaitForExitAsync(); } }
    }

    [DllImport("libc", EntryPoint = "link")]
    private static extern int Link([MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath, [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath);
    [DllImport("libc", EntryPoint = "mkfifo")]
    private static extern int Mkfifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
}
