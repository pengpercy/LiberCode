using System.Security.Cryptography;
using System.Text;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ObservedWorkspaceTextTests
{
    [Fact]
    public async Task ReadsNewBytesFromExactIdentityAndRefusesReplacementAndLink()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.False(ProjectContentSearch.IsSupported);
            return;
        }
        Assert.True(ProjectContentSearch.IsSupported, "the Linux identity-aware helper must be built with the tests");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        var fixture = Directory.CreateTempSubdirectory("lc-observed-workspace-text-");
        try
        {
            var selected = Path.Combine(fixture.FullName, "source.txt");
            var original = Path.Combine(fixture.FullName, "retained.txt");
            await File.WriteAllTextAsync(selected, "prior baseline\n", token);
            var saved = Assert.IsType<WorkspaceTextSnapshot>(
                await WorkspaceTextEdit.ReadAsync(selected, fixture.FullName, token));

            const string content = "Latest café\r\nsecond row\n";
            byte[] latest = [.. Encoding.UTF8.Preamble.ToArray(), .. Encoding.UTF8.GetBytes(content)];
            await File.WriteAllBytesAsync(selected, latest, token);
            var observed = Assert.IsType<WorkspaceTextSnapshot>(await WorkspaceTextEdit.ReadObservedAsync(saved, token));
            Assert.Equal(saved.Identity, observed.Identity);
            Assert.Equal(saved.Root, observed.Root);
            Assert.Equal(saved.FilePath, observed.FilePath);
            Assert.Equal(content, observed.Text);
            Assert.True(observed.Utf8Bom);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(latest)), observed.Digest);
            Assert.Equal(latest, await File.ReadAllBytesAsync(selected, token));

            // Keep the former inode alive, rather than rely on allocator behavior.
            File.Move(selected, original);
            const string replacement = "Ordinary replacement file\n";
            await File.WriteAllTextAsync(selected, replacement, token);
            var changed = Assert.IsType<WorkspaceTextSnapshot>(
                await WorkspaceTextEdit.ReadAsync(selected, fixture.FullName, token));
            Assert.NotEqual(observed.Identity, changed.Identity);
            Assert.Null(await WorkspaceTextEdit.ReadObservedAsync(observed, token));
            Assert.Equal(replacement, await File.ReadAllTextAsync(selected, token));

            File.Delete(selected);
            File.CreateSymbolicLink(selected, original);
            // Even a link to the previously approved inode is not the held path.
            Assert.Null(await WorkspaceTextEdit.ReadObservedAsync(observed, token));
            Assert.Equal(latest, await File.ReadAllBytesAsync(original, token));
        }
        finally { fixture.Delete(recursive: true); }
    }
}
