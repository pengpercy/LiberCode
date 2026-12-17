using System.Text;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProjectLifecycleOutputLimitTests
{
    [Fact]
    public async Task TruncatedAsciiStdoutPreservesExitAndLeavesStderrFlagClear()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.True(ProjectLifecycleProcess.IsSupported);
        var root = Directory.CreateTempSubdirectory("libercode-project-output-limit-");
        try
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var result = await ProjectLifecycleProcess.RunAsync(root.FullName,
                $"printf '%s' '{new string('x', 2048)}'", budget.Token, 128);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(new string('x', 128), result.Output);
            Assert.True(result.StdoutTruncated);
            Assert.False(result.StderrTruncated);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task ExactStdoutLimitDoesNotCountPrivateMarkerAndStderrStillDrains()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.True(ProjectLifecycleProcess.IsSupported);
        var root = Directory.CreateTempSubdirectory("libercode-project-stderr-limit-");
        try
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var result = await ProjectLifecycleProcess.RunAsync(root.FullName,
                $"printf '%s' '{new string('y', 128)}'; i=0; while [ \"$i\" -lt 1024 ]; do printf '%s' 'ssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssssss' >&2; i=$((i+1)); done; exit 17",
                budget.Token, 128);
            Assert.Equal(17, result.ExitCode);
            Assert.Equal(new string('y', 128) + "\n" + new string('s', 128), result.Output);
            Assert.False(result.StdoutTruncated);
            Assert.True(result.StderrTruncated);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void HostStatusRemainsVisibleAfterDiscardingAnIncompleteTerminalControl()
    {
        foreach (var suffix in new[] { "\u001b]2;untrusted-title", "\u001bPignored", "\u001b[31", "\u001b" })
        {
            var screen = new LiberCode.Core.Terminal.VtScreenBuffer(cols: 80, rows: 6);
            var titleChanges = 0;
            var responses = 0;
            screen.TitleChanged += _ => titleChanges++;
            screen.ResponseRequested += _ => responses++;
            screen.FeedText("\u001b[31mvalid colored output" + suffix + "\r\n");

            screen.FeedHostStatusLine("Standard output was truncated.");
            screen.FeedHostStatusLine("Shell exited with code 17.");
            var rows = screen.GetSnapshot(0).Lines;
            string Text(int row) => new string(rows[row].Select(cell => cell.Char).ToArray()).TrimEnd();
            Assert.Equal("valid colored output", Text(0));
            Assert.Equal(0x01000001u, rows[0][0].Fg);
            var notice = Enumerable.Range(1, rows.Length - 2)
                .Single(row => Text(row) == "Standard output was truncated.");
            Assert.Equal("Shell exited with code 17.", Text(notice + 1));
            Assert.Equal(0u, rows[notice][0].Fg);
            Assert.Equal("", screen.Title);
            Assert.Equal(0, titleChanges);
            Assert.Equal(0, responses);
        }
    }

    [Fact]
    public void ScalarPrefixPairsAcrossChunksAndNeverSkipsARejectedScalar()
    {
        var whole = new ProjectLifecycleProcess.Utf8Prefix(6);
        whole.Append("a\ud83d");
        whole.Append("\ude42éthen");
        var clipped = whole.Complete();
        Assert.Equal("a🙂", clipped.Text);
        Assert.Equal(5, new UTF8Encoding(false, true).GetByteCount(clipped.Text));
        Assert.True(clipped.Truncated);

        var exact = new ProjectLifecycleProcess.Utf8Prefix(4);
        exact.Append("\ud83d");
        exact.Append("\ude42");
        Assert.Equal(("🙂", false), exact.Complete());
    }
}
