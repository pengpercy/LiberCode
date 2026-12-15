using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeFileTreeReloadTests
{
    [Fact]
    public async Task MutationDuringInitialAndTrailingReadsPublishesOnlyThirdRead()
    {
        // Frozen T3 useDirectoryEntries.browser.test.tsx:122–139.
        var sequence = new LocalFileTreeReadSequence();
        var gates = Enumerable.Range(0, 3)
            .Select(_ => new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        List<long> starts = [];
        List<string> published = [];
        var active = 0;
        var peak = 0;

        var first = Start(sequence.Request());
        Assert.True(sequence.IsPending);
        Assert.Equal(0, sequence.Request());
        Assert.Equal(1, active);
        var second = Start(await Settle(first, 0, "old.txt"));
        Assert.Equal(new long[] { 1, 2 }, starts);
        Assert.Empty(published);
        Assert.Equal(0, sequence.Request());
        Assert.Equal(0, sequence.Request());
        Assert.True(sequence.IsPending);
        var third = Start(await Settle(second, 1, "interim.txt"));
        Assert.Equal(new long[] { 1, 2, 4 }, starts);
        Assert.Empty(published);
        Assert.Equal(0, await Settle(third, 2, "latest.txt"));
        Assert.Equal(new[] { "latest.txt" }, published);
        Assert.Equal(1, peak);
        Assert.Equal(0, active);
        Assert.False(sequence.IsPending);

        (long Read, Task<string> Result) Start(long read)
        {
            Assert.NotEqual(0, read);
            starts.Add(read);
            peak = Math.Max(peak, ++active);
            return (read, gates[starts.Count - 1].Task);
        }

        async Task<long> Settle((long Read, Task<string> Result) job, int index, string result)
        {
            gates[index].SetResult(result);
            var value = await job.Result;
            active--;
            var (publish, next) = sequence.Complete(job.Read);
            if (publish) published.Add(value);
            return next;
        }
    }

    [Fact]
    public void OlderOrDuplicateCompletionDoesNotFinishTheCurrentRead()
    {
        var sequence = new LocalFileTreeReadSequence();
        var first = sequence.Request();
        Assert.Equal(0, sequence.Request());
        var next = sequence.Complete(first).Next;
        Assert.NotEqual(first, next);
        Assert.Equal((false, 0L), sequence.Complete(first));
        Assert.True(sequence.IsPending);
        Assert.Equal((true, 0L), sequence.Complete(next));
        Assert.Equal((false, 0L), sequence.Complete(next));
        Assert.False(sequence.IsPending);
    }

    [Fact]
    public void RefreshingRootRereadsPreviouslyLoadedSurvivingChildrenWithoutOpeningNewFolders()
    {
        using var fixture = new LocalTreeFixture();
        fixture.Write("src/lib/old.ts");
        fixture.Write("closed/leave.ts");
        var root = fixture.Temp.FullName;
        var lib = Path.Combine("src", "lib");
        HashSet<string> loaded = new(StringComparer.Ordinal) { "src", lib };

        var first = LocalFileTreeListing.Read(root, loaded, CancellationToken.None);
        Assert.Equal("old.ts", Assert.Single(first[lib]).Name);
        Assert.False(first.ContainsKey("closed"));

        File.Delete(Path.Combine(root, lib, "old.ts"));
        fixture.Write("src/lib/new.ts");
        fixture.Write("sibling.txt");
        var latest = LocalFileTreeListing.Read(root, loaded, CancellationToken.None);
        Assert.Equal(new[] { "closed", "src", "sibling.txt" }, latest[""].Select(row => row.Name));
        Assert.Equal("lib", Assert.Single(latest["src"]).Name);
        Assert.Equal("new.ts", Assert.Single(latest[lib]).Name);
        Assert.False(latest.ContainsKey("closed"));

        File.Delete(Path.Combine(root, lib, "new.ts"));
        Directory.Delete(Path.Combine(root, lib));
        fixture.Write("src/lib");
        var changedKind = LocalFileTreeListing.Read(root, loaded, CancellationToken.None);
        Assert.False(Assert.Single(changedKind["src"]).IsDirectory);
        Assert.False(changedKind.ContainsKey(lib));
    }

    [Fact]
    public void ReloadDoesNotRecursivelyFollowAliasEvenWhenThatFolderWasPreviouslyLoaded()
    {
        if (OperatingSystem.IsWindows()) return; // creating Unix filesystem aliases needs no extra privileges
        using var fixture = new LocalTreeFixture();
        fixture.Write("outside/secret.ts");
        var root = fixture.Temp.CreateSubdirectory("project").FullName;
        Directory.CreateSymbolicLink(Path.Combine(root, "link"), Path.Combine(fixture.Temp.FullName, "outside"));
        var sections = LocalFileTreeListing.Read(root, new HashSet<string> { "link" }, CancellationToken.None);
        Assert.Equal("link", Assert.Single(sections[""]).Name);
        Assert.False(sections.ContainsKey("link"));
    }

    [Fact]
    public async Task TopLevelIgnoreFallbackReadsOnlyBoundedOrdinaryUtf8Names()
    {
        using var fixture = new LocalTreeFixture();
        var root = fixture.Temp.FullName;
        var ignore = Path.Combine(root, ".gitignore");
        await File.WriteAllTextAsync(ignore, "\uFEFF# no\r\n/.env\r\nnode_modules/\r\n*.log\r\n!keep\r\nsrc/hidden\r\n");
        var names = await LocalFileTreeListing.ReadTopLevelIgnoreNamesAsync(root, CancellationToken.None);
        Assert.Equal(new[] { ".env", "node_modules" }, names.Order(StringComparer.Ordinal));
        Assert.True(names.Contains(".ENV"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OversizedIgnoreFallbackCannotPublishPartialNames(bool byteLimit)
    {
        using var fixture = new LocalTreeFixture();
        var root = fixture.Temp.FullName;
        var contents = byteLimit ? ".env\n#" + new string('x', 64 * 1024)
            : ".env\n" + string.Concat(Enumerable.Repeat("#\n", 4096));
        await File.WriteAllTextAsync(Path.Combine(root, ".gitignore"), contents);
        Assert.Empty(await LocalFileTreeListing.ReadTopLevelIgnoreNamesAsync(root, CancellationToken.None));
    }

    [Fact]
    public async Task IgnoreFallbackDoesNotFollowAProjectSuppliedGitignoreAlias()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new LocalTreeFixture();
        var root = fixture.Temp.CreateSubdirectory("project").FullName;
        var outside = Path.Combine(fixture.Temp.FullName, "outside.txt");
        await File.WriteAllTextAsync(outside, "outside-name\n");
        File.CreateSymbolicLink(Path.Combine(root, ".gitignore"), outside);
        Assert.Empty(await LocalFileTreeListing.ReadTopLevelIgnoreNamesAsync(root, CancellationToken.None));
    }

    private sealed class LocalTreeFixture : IDisposable
    {
        public DirectoryInfo Temp { get; } = Directory.CreateTempSubdirectory("libercode-file-tree-reload-");

        public void Write(string relative)
        {
            var path = Path.Combine(Temp.FullName, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "fixture");
        }

        public void Dispose() => Temp.Delete(recursive: true);
    }
}
