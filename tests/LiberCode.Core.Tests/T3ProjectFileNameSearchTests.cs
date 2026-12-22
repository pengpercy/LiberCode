using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ProjectFileNameSearchTests
{
    [Fact]
    public void FrozenPickerMatchesOrderedCharactersAndKeepsCallerOrder()
    {
        var entries = new[]
        {
            "src/TestFlags.tsx",
            "src/SubtestFlow.tsx",
            "src/useSubtestFlags.ts",
            "src/useSubtestFlags/useTabActivity.ts",
        };
        var search = new ProjectFileNameSearch("testf");
        Assert.Equal(entries, entries.Where(search.Matches));
        var highlight = new ProjectFileNameSearch("tsfl");
        Assert.Equal([0, 2, 4, 5], Assert.IsType<int[]>(highlight.FindMatchIndices("TestFlags.tsx")));
        Assert.Equal([4, 6, 8, 9], Assert.IsType<int[]>(highlight.FindMatchIndices(entries[0])));
    }

    [Theory]
    [InlineData(" td ", "src/Test Data.ts", true)]
    [InlineData("fle", "File.cs", true)]
    [InlineData("elf", "File.cs", false)]
    [InlineData("fll", "File.cs", false)]
    [InlineData("src/Test Data.ts", "src/Test Data.ts", true)]
    public void MatchesOnlyForwardAvailableCharacters(string query, string path, bool expected) =>
        Assert.Equal(expected, new ProjectFileNameSearch(query).Matches(path));

    [Fact]
    public void Utf16OffsetsSpanWholeMatchedRunesAndNoMatchIsDistinct()
    {
        var query = new ProjectFileNameSearch("🐱f");
        Assert.Equal([1, 2, 4], Assert.IsType<int[]>(query.FindMatchIndices("a🐱-File.cs")));
        Assert.Null(query.FindMatchIndices("f🐱ile.cs"));
    }
    [Theory]
    [InlineData("*.ts", "src/file.TS", true)]
    [InlineData("*.ts *.tsx", "src/file.tsx", true)]
    [InlineData("*.ts !/src/", "src/file.ts", false)]
    [InlineData("*.ts !/src/", "pkg/SRC/file.ts", false)]
    [InlineData("*.ts !/src/", "src.ts", true)]
    [InlineData("*.ts !/src/", "src-other/file.ts", true)]
    [InlineData("*.ts !/src/", "pkg/file.txt", false)]
    [InlineData("*.{ts,tsx}", "src/page.TSX", true)]
    [InlineData("*.{ts}", "file.ts", true)]
    [InlineData("*.{ts,tsx}", "file.md", false)]
    [InlineData("*.{ts,tsx} !/src/", "src/file.tsx", false)]
    public void FilterOnlyExpressionsMatchExtensionsAndWholeAncestorNames(string query, string file, bool expected)
    {
        var search = new ProjectFileNameSearch(query);
        Assert.True(search.HasFilePathFilters);
        Assert.Equal(expected, search.MatchesFilteredRelativeFile(file));
        Assert.Null(search.FindMatchIndices(file));
    }

    [Theory]
    [InlineData("*.{ts,}")]
    [InlineData("*.{ts,{js}}")]
    [InlineData("*.{ts,../html}")]
    [InlineData("src/{main}.ts")]
    [InlineData("foo{bar}.ts")]
    [InlineData("game/[id]")]
    [InlineData("*.ts !/../")]
    [InlineData("*.ts !/nested/src/")]
    [InlineData("look *.ts")]
    public void UnsupportedFormsKeepLiteralMatching(string query)
    {
        var search = new ProjectFileNameSearch(query);
        Assert.False(search.HasFilePathFilters);
        Assert.True(search.Matches(query));
    }


    [Fact]
    public void CompletesOnlyTheLiteralCommonLeafOfAdmittedScopedFiles()
    {
        Assert.Equal("src/api/Open", new ProjectFileNameSearch("src/api/op")
            .CompleteScopedFilename(["src/api/OpenAI", "src/api/OpenSourced"]));
        Assert.Equal("src/api/cache.ts", new ProjectFileNameSearch("src/api/cac")
            .CompleteScopedFilename(["src/api/cache.ts"]));
        Assert.Null(new ProjectFileNameSearch("src/api/Op").CompleteScopedFilename(["src/api/Open", "src/api/Opal"]));
        Assert.Null(new ProjectFileNameSearch("src/api/o").CompleteScopedFilename(["src/api/openAI", "src/api/OpenSource"]));
        Assert.Null(new ProjectFileNameSearch("src/api/op").CompleteScopedFilename(["src/api/my-OpenAI"]));
        Assert.Null(new ProjectFileNameSearch("src/api/op").CompleteScopedFilename(["vendor/src/api/OpenAI"]));
        Assert.Null(new ProjectFileNameSearch("src/api/").CompleteScopedFilename(["src/api/OpenAI"]));
        Assert.Null(new ProjectFileNameSearch("op").CompleteScopedFilename(["src/api/OpenAI"]));
        Assert.Null(new ProjectFileNameSearch("src/api/o").CompleteScopedFilename(["src/api/o😀"]));
        Assert.Null(new ProjectFileNameSearch("src/api/o").CompleteScopedFilename(["src/api/o pen"]));
        Assert.Null(new ProjectFileNameSearch("src/api/o").CompleteScopedFilename(
            Enumerable.Range(0, 257).Select(index => "src/api/open" + index).ToArray()));
        Assert.Null(new ProjectFileNameSearch("src/api/o").CompleteScopedFilename(["src/api/" + new string('o', 129)]));
        var longParent = string.Join("/", new string('x', 126), new string('y', 127), new string('z', 127), new string('m', 127));
        var atLimit = new ProjectFileNameSearch(longParent + "/a");
        Assert.True(atLimit.HasScopedDirectoryPrefix);
        Assert.Null(atLimit.CompleteScopedFilename([longParent + "/abcd"]));
    }
}
