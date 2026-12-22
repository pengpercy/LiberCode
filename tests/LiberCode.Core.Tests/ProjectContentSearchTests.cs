using System.Text;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProjectContentSearchTests
{
    [Fact]
    public async Task ExplicitRegexUsesSafeProjectScanAndReportsInvalidPatternFallback()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.True(ProjectContentSearch.IsSupported);
        var root = Directory.CreateTempSubdirectory("libercode-project-content-regex-");
        try
        {
            var file = Path.Combine(root.CreateSubdirectory("src").FullName, "calls.ts");
            await File.WriteAllTextAsync(file, "call(Foo(bar));\n");
            var literal = await ProjectContentSearch.SearchAsync(root.FullName, "f[o]o", false, false);
            Assert.False(literal.IsLiteralFallback);
            Assert.Empty(literal.Matches);
            var regex = await ProjectContentSearch.SearchAsync(root.FullName, "f[o]o", false, false, useRegex: true);
            Assert.False(regex.IsLiteralFallback);
            Assert.Equal(new FileWordRange(5, 8), Assert.Single(Assert.Single(regex.Matches).Ranges));
            var fallback = await ProjectContentSearch.SearchAsync(root.FullName, "foo(", false, false, useRegex: true);
            Assert.True(fallback.IsLiteralFallback);
            var hit = Assert.Single(fallback.Matches);
            Assert.Equal(("src/calls.ts", 1, new FileWordRange(5, 9)), (hit.RelativePath, hit.LineNumber, Assert.Single(hit.Ranges)));
            Assert.Equal(file, (await ProjectContentSearch.OpenVerifiedPreviewAsync(root.FullName, hit))?.FullPath);
            await File.WriteAllTextAsync(file, "call foo(43);\n");
            Assert.Null(await ProjectContentSearch.OpenVerifiedPreviewAsync(root.FullName, hit));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("needle", true)]
    [InlineData("NEEDLE", false)]
    public async Task FindsOnlyLiteralWholeWordsInRealWorkspace(string query, bool matchCase)
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.False(ProjectContentSearch.IsSupported);
            return;
        }
        var root = Directory.CreateTempSubdirectory("libercode-content-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "words.ts"), "needleSuffix\nneedle, needle.\néneedle\n");
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "notes.md"), "needle *.ts\n");
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "fold.txt"), "ſ\ns\nK\nk\n");
            var unicode = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("wörldé\n", 150)) +
                "wörld\nWöRLD “wörld”\nWÖRLD\nwörld²\n²");
            await File.WriteAllBytesAsync(Path.Combine(root.FullName, "unicode.txt"),
                [..unicode, 0xff, 0x0a, 0xff, .."wörld"u8.ToArray(), 0xe2, 0x82, 0x0a]);
            var result = await ProjectContentSearch.SearchAsync(root.FullName, query, matchCase, wholeWord: true);
            Assert.False(result.RootUnavailable);
            Assert.False(result.IsIncomplete);
            Assert.Equal(["notes.md:1:0-6", "words.ts:2:0-6,8-14"], result.Matches
                .Select(hit => $"{hit.RelativePath}:{hit.LineNumber}:{string.Join(",", hit.Ranges.Select(range => $"{range.Start}-{range.End}"))}"));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task RefusesSymlinksAndGitMetadata()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.False(ProjectContentSearch.IsSupported);
            return;
        }
        var root = Directory.CreateTempSubdirectory("libercode-content-");
        var outside = Directory.CreateTempSubdirectory("libercode-content-outside-");
        try
        {
            var secret = Path.Combine(outside.FullName, "secret.txt");
            await File.WriteAllTextAsync(secret, "needle");
            File.CreateSymbolicLink(Path.Combine(root.FullName, "outside.txt"), secret);
            Directory.CreateSymbolicLink(Path.Combine(root.FullName, "outside"), outside.FullName);
            await File.WriteAllTextAsync(Path.Combine(root.CreateSubdirectory(".git").FullName, "metadata"), "needle");
            var result = await ProjectContentSearch.SearchAsync(root.FullName, "needle", true, true);
            Assert.False(result.RootUnavailable);
            Assert.Empty(result.Matches);
        }
        finally
        {
            root.Delete(recursive: true);
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task OpensOnlyAnUnchangedSecureSnapshot()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.False(ProjectContentSearch.IsSupported);
            return;
        }

        var root = Directory.CreateTempSubdirectory("libercode-content-verified-");
        var outside = Directory.CreateTempSubdirectory("libercode-content-outside-");
        try
        {
            const string original = "header\nneedle, needle.\n";
            var target = Path.Combine(root.FullName, "notes.md");
            await File.WriteAllTextAsync(target, original);
            var result = await ProjectContentSearch.SearchAsync(root.FullName, "needle", true, true);
            var match = Assert.Single(result.Matches);
            var snapshot = Assert.IsType<VerifiedProjectContentPreview>(
                await ProjectContentSearch.OpenVerifiedPreviewAsync(root.FullName, match));
            Assert.Equal(target, snapshot.FullPath);
            Assert.Equal(original, snapshot.Text);

            // A different current file cannot be opened using a stale hit.
            await File.WriteAllTextAsync(target, "header\nneedle, needle!\n");
            Assert.Null(await ProjectContentSearch.OpenVerifiedPreviewAsync(root.FullName, match));
            File.Delete(target);

            // Identical bytes at an external destination still do not authorize following it.
            var outsideFile = Path.Combine(outside.FullName, "notes.md");
            await File.WriteAllTextAsync(outsideFile, original);
            File.CreateSymbolicLink(target, outsideFile);
            Assert.Null(await ProjectContentSearch.OpenVerifiedPreviewAsync(root.FullName, match));
        }
        finally
        {
            root.Delete(recursive: true);
            outside.Delete(recursive: true);
        }
    }
    [Fact]
    public async Task IgnoredRowsDoNotConsumeTheAcceptedMatchBudget()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.True(ProjectContentSearch.IsSupported);
        var root = Directory.CreateTempSubdirectory("libercode-project-content-git-budget-");
        try
        {
            var setup = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = root.FullName };
            foreach (var key in setup.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.Ordinal)).ToArray())
                setup.Environment.Remove(key);
            setup.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            setup.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
            setup.Environment["GIT_TERMINAL_PROMPT"] = "0";
            foreach (var arg in new[] { "init", "-q", "--template=" }) setup.ArgumentList.Add(arg);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Assert.Equal(0, (await ProjectMachine.RunProcessAsync(setup, null, timeout.Token)).ExitCode);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, ".gitignore"), "a-ignored-*.txt\n");
            for (var i = 0; i < 6; i++)
                await File.WriteAllTextAsync(Path.Combine(root.FullName, $"a-ignored-{i}.txt"),
                    string.Concat(Enumerable.Repeat("Square\n", 100)));
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "src.ts"), "square\nSquare\n");

            var result = await ProjectContentSearch.SearchAsync(root.FullName, "Square", true, false, timeout.Token);
            Assert.False(result.IgnoreRulesUnavailable);
            Assert.False(result.IsIncomplete);
            var match = Assert.Single(result.Matches);
            Assert.Equal(("src.ts", 2), (match.RelativePath, match.LineNumber));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task UnsupportedGitAuthorityPreservesBoundedSearchWithAnExplicitFlag()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.True(ProjectContentSearch.IsSupported);
        var root = Directory.CreateTempSubdirectory("libercode-project-content-git-unsupported-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, ".git"), "gitdir: /not-an-authorized-repository\n");
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "src.ts"), "Square\n");
            var result = await ProjectContentSearch.SearchAsync(root.FullName, "Square", true, false);
            Assert.True(result.IgnoreRulesUnavailable);
            Assert.False(result.RootUnavailable);
            Assert.Equal("src.ts", Assert.Single(result.Matches).RelativePath);
        }
        finally { root.Delete(recursive: true); }
    }

}
