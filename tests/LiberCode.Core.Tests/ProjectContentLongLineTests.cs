using LiberCode.Core.Preview;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProjectContentLongLineTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task FindsFrozenWholeWordHitsPastTheLinePreview(bool wholeWord, bool useRegex)
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.True(ProjectContentSearch.IsSupported);
        var root = Directory.CreateTempSubdirectory("libercode-content-frozen-long-line-");
        try
        {
            var lines = new[] { new string(' ', 600) + "needle", new string(' ', 600) + "needleSuffix",
                new string(' ', 505) + "needleé", new string(' ', 506) + "needle " + new string('x', 100) };
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "long.ts"), string.Join('\n', lines));
            var result = await ProjectContentSearch.SearchAsync(root.FullName, "needle", matchCase: true,
                wholeWord: wholeWord, useRegex: useRegex);
            Assert.False(result.RootUnavailable);
            Assert.False(result.IsIncomplete);
            Assert.False(result.IsLiteralFallback);
            (int LineNumber, int Start)[] expected = wholeWord ? [(1, 600), (4, 506)]
                : [(1, 600), (2, 600), (3, 505), (4, 506)];
            Assert.Equal(expected, result.Matches.Select(match => (match.LineNumber, Assert.Single(match.Ranges).Start)));
            Assert.All(result.Matches, match =>
            {
                var range = Assert.Single(match.Ranges);
                Assert.Equal("needle", lines[match.LineNumber - 1][range.Start..range.End]);
            });
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task DisplayRangesRespectAClippedSurrogateAndKeepLaterSourceMatches()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.True(ProjectContentSearch.IsSupported);
        var fixture = Directory.CreateTempSubdirectory("libercode-content-highlight-");
        try
        {
            // Exactly 39 UTF-16 units lie between the end of this emoji and
            // the first hit. The normal 40-unit crop starts on its low surrogate.
            var line = new string('x', 500) + "\U0001F680" + new string('y', 38) +
                " needle " + new string('z', 206) + "\U0001F680" + new string('z', 104) + " needle";
            await File.WriteAllTextAsync(Path.Combine(fixture.FullName, "long.ts"), line + "\n");
            var result = await ProjectContentSearch.SearchAsync(fixture.FullName, "n[e]edle", matchCase: true,
                wholeWord: true, useRegex: true);
            Assert.False(result.RootUnavailable);
            Assert.False(result.IsLiteralFallback);
            var hit = Assert.Single(result.Matches);
            Assert.StartsWith("…", hit.DisplaySnippet);
            Assert.EndsWith("…", hit.DisplaySnippet);
            Assert.DoesNotContain(hit.DisplaySnippet, char.IsSurrogate);
            var display = Assert.Single(hit.DisplayMatchRanges);
            Assert.Equal(new FileWordRange(40, 46), display);
            Assert.Equal("needle", hit.DisplaySnippet[display.Start..display.End]);
            Assert.Equal(2, hit.Ranges.Count);
            Assert.Equal(line.IndexOf("needle", StringComparison.Ordinal), hit.Ranges[0].Start);
            Assert.Equal(line.LastIndexOf("needle", StringComparison.Ordinal), hit.Ranges[1].Start);
            var opened = await ProjectContentSearch.OpenVerifiedPreviewAsync(fixture.FullName, hit);
            Assert.Equal(line + "\n", opened?.Text);
        }
        finally { fixture.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WholeWordsUseFullUtf16LineAcrossAndBeyondTheFormer4096ColumnCutoff(bool useRegex)
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.True(ProjectContentSearch.IsSupported);
        var root = Directory.CreateTempSubdirectory("libercode-content-long-line-owner-");
        try
        {
            // The first two tokens end exactly at the former cutoff, but the
            // following real Unicode letter/combining mark makes them non-words.
            var boundary = new string(' ', 4090);
            var after = new string('x', 4200) + "😀 ";
            var lines = new[] { boundary + "needlez", boundary + "needle\u0301",
                new string(' ', 4094) + "needle downstream", after + "needle tail" };
            var file = Path.Combine(root.FullName, "long.ts");
            var original = string.Join('\n', lines);
            await File.WriteAllTextAsync(file, original);
            var result = await ProjectContentSearch.SearchAsync(root.FullName, useRegex ? "n[e]edle" : "needle",
                matchCase: true, wholeWord: true, useRegex: useRegex);
            Assert.False(result.RootUnavailable);
            Assert.False(result.IsLiteralFallback);
            Assert.Equal([3, 4], result.Matches.Select(match => match.LineNumber));
            Assert.False(result.IsIncomplete);
            Assert.Equal(new FileWordRange(4094, 4100), Assert.Single(result.Matches[0].Ranges));
            var beyond = result.Matches[1];
            Assert.Equal(new FileWordRange(4203, 4209), Assert.Single(beyond.Ranges));
            // Line is the compatibility surface of the bounded display snippet;
            // its local character index must not be used for source navigation.
            Assert.All(result.Matches, hit =>
            {
                Assert.InRange(hit.Line.Length, "needle".Length, 256);
                Assert.Contains("needle", hit.Line);
                Assert.DoesNotContain("\uFFFD", hit.Line);
            });
            Assert.Contains("😀 needle tail", beyond.Line);
            var opened = Assert.IsType<VerifiedProjectContentPreview>(
                await ProjectContentSearch.OpenVerifiedPreviewAsync(root.FullName, beyond));
            Assert.Equal(file, opened.FullPath);
            Assert.Equal(original, opened.Text);
            var span = Assert.Single(beyond.Ranges);
            Assert.Equal("needle", opened.Text.Split('\n')[beyond.LineNumber - 1][span.Start..span.End]);

            await File.WriteAllTextAsync(file, original.Replace("needle tail", "needle TAIL", StringComparison.Ordinal));
            Assert.Null(await ProjectContentSearch.OpenVerifiedPreviewAsync(root.FullName, beyond));
        }
        finally { root.Delete(recursive: true); }
    }
}
