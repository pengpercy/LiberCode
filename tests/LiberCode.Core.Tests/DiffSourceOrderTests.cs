using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class DiffSourceOrderTests
{
    [Fact]
    public void ThirtyFrozenGraphsMatchIndependentLexicalOracle()
    {
        // Frozen T3 packages/client-runtime/src/diffFileOrder.test.ts:79-130, including the PRNG stream.
        uint seed = 0x5eed1234;
        double Next() => (seed = unchecked(seed * 1_664_525u + 1_013_904_223u)) / 4294967296d;
        for (var trial = 0; trial < 30; trial++)
        {
            var count = 4 + trial % 15;
            var paths = Enumerable.Range(0, count).Select(i => $"src/f{i:00}.ts").ToArray();
            var probability = (trial % 3) switch { 0 => 0.12, 1 => 0.3, _ => 0.55 };
            var imports = new Dictionary<string, HashSet<string>>();
            var files = new List<GitFileDiffEntry>();
            foreach (var path in paths)
            {
                var lines = new List<GitFileDiffLine>();
                imports[path] = [];
                for (var i = 0; i < count; i++)
                {
                    if (paths[i] == path || Next() >= probability) continue;
                    imports[path].Add(paths[i]);
                    lines.Add(new((lines.Count + 1).ToString(), "+", $"import \"./f{i:00}\";"));
                }
                files.Add(new("M", path, lines.Count, 0, lines));
            }

            // No indegrees, priority queue, specifier parsing or cycle logic shared with production.
            var remaining = new SortedSet<string>(paths, StringComparer.Ordinal);
            var expected = new List<string>();
            while (remaining.Count != 0)
            {
                var next = remaining.FirstOrDefault(path => !imports[path].Overlaps(remaining)) ?? remaining.Min!;
                remaining.Remove(next);
                expected.Add(next);
            }
            Assert.Equal(expected, Review(files).Select(file => file.RelativePath));
        }
    }

    [Fact]
    public void RemovedImportsIndexAndDottedSourcesRankTheirOwnTests()
    {
        var a = new GitFileDiffEntry("M", "src/a.ts", 0, 1, [new("1", "-", "export {b} from './b.logic.js?url';")]);
        var b = File("src/b.logic.ts", "import './z';");
        var z = File("src/z/index.ts");
        var testA = File("src/a.browser.test.ts");
        var testB = File("src/b.logic.spec.ts");
        Assert.Equal(new[] { z, b, a, testB, testA }, Review([testA, a, testB, b, z]));
    }

    [Fact]
    public void NeverInferFromIncompleteUnsupportedOrCrossOriginContent()
    {
        var a = File("src/a.ts", "import './b';");
        var b = File("src/b.ts");
        foreach (var invalid in new[]
        {
            a with { AddedLines = 2 }, a with { OmitsDisplayedLines = true }, a with { IsBinary = true },
            a with { IsGitLink = true }, a with { LineCountsUnavailable = true }, a with { PathIsWorkingDirectoryRelative = true },
            a with { AddedLines = 0, Lines = [new("1", " ", "import './b';")] },
            File("src/a.ts", "import '../../src/b';"), File("src/a.ts", "import @alias/b;"),
            File("src/a.ts", "import './b\";"), File("src/a.ts", "// import './b';"),
            File("src/a.ts", "import './b';" + new string(' ', 4096))
        })
            Assert.Equal(new[] { invalid, b }, Review([b, invalid]));
        var other = File("src/b.js");
        Assert.Equal(new[] { a, other, b }, Review([a, b, other]));
    }

    [Fact]
    public void RenamedOrMissingModulesDoNotCrossDiffSides()
    {
        var added = File("new/a.ts", "import './z';");
        var removed = new GitFileDiffEntry("M", "new/a.ts", 0, 1, [new("1", "-", "import './z';")]);
        var z = File("new/z.ts");
        var moved = removed with { Status = "R", PreviousPath = "old/a.ts" };
        Assert.Equal(new[] { moved, z }, Review([z, moved]));
        Assert.Same(removed, Review([z with { Status = "A" }, removed])[0]);
        Assert.Same(removed, Review([z with { Status = "R", PreviousPath = "old/z.ts" }, removed])[0]);
        Assert.Same(added, Review([z with { Status = "D" }, added])[0]);
        Assert.Same(z, Review([added with { Status = "R", PreviousPath = "old/a.ts" }, z])[0]);
    }

    [Fact]
    public void SizeLimitFallsBackToStableTiersNotAPartialGraph()
    {
        var a = File("src/a.ts", "import './b';");
        var b = File("src/b.ts");
        var large = File("src/z.ts") with
        {
            AddedLines = 2048, Lines = Enumerable.Repeat(new GitFileDiffLine("1", "+", "import './b';"), 2048).ToArray()
        };
        var generated = File("pnpm-lock.yaml");
        Assert.Equal(new[] { a, b, large, generated }, Review([generated, b, a, large]));
    }

    private static GitFileDiffEntry File(string path, params string[] lines) =>
        new("M", path, lines.Length, 0, lines.Select(line => new GitFileDiffLine("1", "+", line)).ToArray());

    private static IReadOnlyList<GitFileDiffEntry> Review(IReadOnlyList<GitFileDiffEntry> files) =>
        DiffReviewOrder.GroupByDirectory(DiffSourceOrder.Order(files, static file => file,
            static file => ChangedFileClassifier.Classify(file.RelativePath)), static file => file.RelativePath);
}
