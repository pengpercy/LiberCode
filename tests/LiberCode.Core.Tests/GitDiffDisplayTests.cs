using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitDiffDisplayTests : IDisposable
{
    private readonly DirectoryInfo _checkout = Directory.CreateTempSubdirectory("libercode-diff-display-");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ModeOnlyDiffReportsTheExecutableBitWithoutTextLines(bool makeExecutable)
    {
        await Git("init");
        await Git("config", "user.name", "Fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.hooksPath", Path.Combine(_checkout.FullName, ".disabled-test-hooks"));
        await Git("config", "core.fileMode", "false");
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, "a-tool.sh"), "echo sample\n");
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, "z-normal.txt"), "original\n");
        await Git("add", "--", "a-tool.sh", "z-normal.txt");
        if (!makeExecutable) await Git("update-index", "--chmod=+x", "--", "a-tool.sh");
        await Git("commit", "-m", "baseline");
        await Git("update-index", makeExecutable ? "--chmod=+x" : "--chmod=-x", "--", "a-tool.sh");
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, "z-normal.txt"), "replacement\n");
        var index = Path.Combine(_checkout.FullName, ".git", "index");
        var before = await File.ReadAllBytesAsync(index);
        var workspace = new GitWorkspaceService();
        var files = (await workspace.GetWorkspaceFileDiffSnapshotAsync(_checkout.FullName)).Entries;
        var mode = Assert.Single(files, file => file.RelativePath == "a-tool.sh");
        Assert.Equal(0, mode.AddedLines);
        Assert.Equal(0, mode.RemovedLines);
        Assert.Empty(mode.Lines);
        var property = typeof(GitFileDiffEntry).GetProperty("IsNowExecutable");
        Assert.True(property?.GetValue(mode) is bool enabled && enabled == makeExecutable,
            "Native Changes preserves a real executable permission change even without text changes.");
        var content = Assert.Single(files, file => file.RelativePath == "z-normal.txt");
        Assert.Null(property?.GetValue(content));
        Assert.Equal(1, content.AddedLines);
        Assert.Equal(1, content.RemovedLines);
        Assert.Equal(before, await File.ReadAllBytesAsync(index));
    }

    [Fact]
    public async Task RealGitClassifiesPureRenamesAndBinaryChangesAndPreservesSourceMarkers()
    {
        const string oldName = "旧 文件.cs";
        const string newName = "新 文件.cs";
        await Git("init");
        await Git("config", "user.name", "Fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.hooksPath", Path.Combine(_checkout.FullName, ".disabled-test-hooks"));
        await Git("config", "diff.renames", "false");
        await Git("config", "color.ui", "always");
        await Git("config", "diff.external", Path.Combine(_checkout.FullName, ".must-not-execute"));
        await Git("config", "diff.fixture.textconv", Path.Combine(_checkout.FullName, ".must-not-execute-textconv"));
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, ".gitattributes"), "image.dat diff=fixture\n");
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, oldName), "File kept byte-for-byte.\n");
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, "source.cs"), "-- original source marker\n");
        await File.WriteAllBytesAsync(Path.Combine(_checkout.FullName, "image.dat"), [0, 1, 0, 2]);
        await Git("add", "--", ".");
        await Git("commit", "-m", "base");
        await Git("mv", "--", oldName, newName);
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, "source.cs"), "++ new source marker\n");
        await File.WriteAllBytesAsync(Path.Combine(_checkout.FullName, "image.dat"), [0, 1, 0, 3]);

        var raw = await new GitWorkspaceService().GetUnifiedDiffAsync(_checkout.FullName);
        var rows = UnifiedDiffParser.Parse(raw);
        var moved = Assert.Single(rows, row => row.Kind == ParsedDiffLineKind.Rename);
        Assert.Equal(oldName, moved.PreviousPath);
        Assert.Equal(newName, moved.Content);
        Assert.Equal("", moved.Prefix);
        var binary = Assert.Single(rows, row => row.Kind == ParsedDiffLineKind.Binary);
        Assert.Contains("image.dat", binary.Content);
        Assert.Equal("", binary.LineNumber);
        Assert.Contains(rows, row => row is { Kind: ParsedDiffLineKind.Source, Prefix: "-", LineNumber: "1", Content: "-- original source marker" });
        Assert.Contains(rows, row => row is { Kind: ParsedDiffLineKind.Source, Prefix: "+", LineNumber: "1", Content: "++ new source marker" });
        Assert.DoesNotContain('\u001b', raw);
        Assert.Single(UnifiedDiffParser.Parse(raw, 1));
    }

    [Fact]
    public async Task RealGitDecodesQuotedPrintablePathsInARenameWithoutSourceRows()
    {
        if (OperatingSystem.IsWindows()) return; // Quotes and backslashes are not legal filename characters here.
        const string previous = """旧 "quoted" file.cs""";
        const string current = """新 folder\name file.cs""";
        await SetupMetadataFixture();
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, previous), "unchanged\n");
        await Git("add", "--", previous);
        await Git("commit", "-m", "add source");
        await Git("mv", "--", previous, current);

        var patch = await new GitWorkspaceService().GetUnifiedDiffAsync(_checkout.FullName);
        Assert.Contains("""rename from "旧 \"quoted\" file.cs" """.TrimEnd(), patch);
        Assert.Contains("""rename to "新 folder\\name file.cs" """.TrimEnd(), patch);
        var rename = Assert.Single(UnifiedDiffParser.Parse(patch));
        Assert.Equal(new ParsedDiffLine("", "", current, ParsedDiffLineKind.Rename, previous), rename);
    }

    [Fact]
    public void RenamePathsKeepControlEscapesVisibleRatherThanInsertingControlCharacters()
    {
        const string patch = """
            diff --git "a/old\tpath" "b/new\rpath"
            similarity index 100%
            rename from "old\tpath"
            rename to "new\rpath"
            """;
        var rename = Assert.Single(UnifiedDiffParser.Parse(patch));
        Assert.Equal(ParsedDiffLineKind.Rename, rename.Kind);
        Assert.Equal("\"old\\tpath\"", rename.PreviousPath);
        Assert.Equal("\"new\\rpath\"", rename.Content);
    }

    [Fact]
    public void EncodedBinaryPayloadIsNeverRenderedAsSource()
    {
        const string patch = """
            diff --git a/image.dat b/image.dat
            index 321..123 100644
            GIT binary patch
            literal 4
            +encode-not-source
            -encode-not-source
            diff --git a/source b/source
            --- a/source
            +++ b/source
            @@ -1 +1 @@
            -old text
            +new text
            """;
        var parsed = UnifiedDiffParser.Parse(patch);
        Assert.Equal(3, parsed.Count);
        Assert.Equal(ParsedDiffLineKind.Binary, parsed[0].Kind);
        Assert.Contains("image.dat", parsed[0].Content);
        Assert.Equal("old text", parsed[1].Content);
        Assert.Equal("new text", parsed[2].Content);
    }

    [Fact]
    public async Task RealGitChangedBinaryRenameRetainsDecodedPathsWithoutSourceRowsEvenAtTheCap()
    {
        const string previous = "旧 archive.dat";
        const string current = "新 archive.dat";
        await SetupMetadataFixture();
        var data = new byte[8192];
        for (int index = 0; index < data.Length; index++)
            data[index] = index % 64 == 63 ? (byte)'\n' : index % 64 == 0 ? (byte)0 : (byte)('A' + index / 64 % 26);
        await File.WriteAllBytesAsync(Path.Combine(_checkout.FullName, previous), data);
        await Git("add", "--", previous);
        await Git("commit", "-m", "add binary");
        await Git("mv", "--", previous, current);
        data[77] ^= 1;
        await File.WriteAllBytesAsync(Path.Combine(_checkout.FullName, current), data);
        await Git("add", "--", current);

        var marker = await new GitWorkspaceService().GetUnifiedDiffAsync(_checkout.FullName);
        Assert.Contains("rename from " + previous, marker);
        Assert.Contains("rename to " + current, marker);
        Assert.Contains("Binary files ", marker);
        var encoded = await ProjectMachine.Local.RunAsync(_checkout.FullName, "git",
            ["-c", "core.quotepath=false", "diff", "--no-ext-diff", "--no-textconv", "--find-renames", "--binary",
                "--src-prefix=a/", "--dst-prefix=b/", "HEAD"], CancellationToken.None);
        Assert.Equal(0, encoded.ExitCode);
        Assert.Contains("GIT binary patch", encoded.StdOut);

        var expected = new ParsedDiffLine("", "", current, ParsedDiffLineKind.Binary, PreviousPath: previous);
        Assert.Equal(expected, Assert.Single(UnifiedDiffParser.Parse(marker)));
        Assert.Equal(expected, Assert.Single(UnifiedDiffParser.Parse(marker, maxLines: 1)));
        Assert.Equal(expected, Assert.Single(UnifiedDiffParser.Parse(encoded.StdOut)));
    }

    [Fact]
    public async Task RealGitShowsStagedEmptyCreationAndTrackedEmptyDeletionWithoutFakeHunks()
    {
        await SetupMetadataFixture();
        var folder = _checkout.CreateSubdirectory("nested b").FullName;
        var created = Path.Combine(folder, "新 empty.txt");
        await File.WriteAllTextAsync(created, "");
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, "with text.txt"), "actual text\n");
        await Git("add", "--", ".");
        var git = new GitWorkspaceService();
        var added = UnifiedDiffParser.Parse(await git.GetUnifiedDiffAsync(_checkout.FullName));
        var empty = Assert.Single(added, row => row.Kind == ParsedDiffLineKind.EmptyAddition);
        Assert.Equal("nested b/新 empty.txt", empty.Content);
        Assert.Equal(("", ""), (empty.LineNumber, empty.Prefix));
        Assert.Contains(added, row => row is { Kind: ParsedDiffLineKind.Source, Prefix: "+", Content: "actual text" });
        Assert.Single(UnifiedDiffParser.Parse(await git.GetUnifiedDiffAsync(_checkout.FullName), maxLines: 1));

        await Git("commit", "-m", "add files");
        File.Delete(created);
        var removal = Assert.Single(UnifiedDiffParser.Parse(await git.GetUnifiedDiffAsync(_checkout.FullName)));
        Assert.Equal(ParsedDiffLineKind.EmptyRemoval, removal.Kind);
        Assert.Equal("nested b/新 empty.txt", removal.Content);
        Assert.Equal(("", ""), (removal.LineNumber, removal.Prefix));
    }

    [Fact]
    public async Task RealGitDistinguishesBinaryDeletionAndAdditionFromTruncationAndEmptyRemoval()
    {
        await SetupMetadataFixture();
        var truncated = Path.Combine(_checkout.FullName, "truncated image.dat");
        var removed = Path.Combine(_checkout.FullName, "旧 image.dat");
        var removedEmpty = Path.Combine(_checkout.FullName, "empty.dat");
        var created = Path.Combine(_checkout.FullName, "新 image.dat");
        await File.WriteAllBytesAsync(truncated, [0, 1, 0, 2]);
        await File.WriteAllBytesAsync(removed, [0, 3, 0, 4]);
        await File.WriteAllBytesAsync(removedEmpty, []);
        await Git("add", "--", ".");
        await Git("commit", "-m", "add fixtures");
        await File.WriteAllBytesAsync(truncated, []);
        File.Delete(removed);
        File.Delete(removedEmpty);
        await File.WriteAllBytesAsync(created, new byte[129]);
        await Git("add", "--", "新 image.dat");

        var git = new GitWorkspaceService();
        var rows = UnifiedDiffParser.Parse(await git.GetUnifiedDiffAsync(_checkout.FullName));
        Assert.Equal(4, rows.Count);
        Assert.All(rows, row => Assert.Equal(("", ""), (row.LineNumber, row.Prefix)));
        Assert.Equal("新 image.dat", Assert.Single(rows, row => row.Kind == ParsedDiffLineKind.BinaryAddition).Content);
        Assert.Equal("旧 image.dat", Assert.Single(rows, row => row.Kind == ParsedDiffLineKind.BinaryRemoval).Content);
        Assert.Contains("truncated image.dat", Assert.Single(rows, row => row.Kind == ParsedDiffLineKind.Binary).Content);
        Assert.Equal("empty.dat", Assert.Single(rows, row => row.Kind == ParsedDiffLineKind.EmptyRemoval).Content);
        Assert.DoesNotContain(rows, row => row.Kind is ParsedDiffLineKind.Source or ParsedDiffLineKind.EmptyAddition);
    }

    [Fact]
    public async Task RealGitModeOnlyChangeShowsOldAndNewModesWithoutSourceLines()
    {
        if (OperatingSystem.IsWindows()) return;
        await SetupMetadataFixture();
        var executable = Path.Combine(_checkout.FullName, "tool with spaces");
        // Commit the file without the executable bit so the later chmod is a real mode change.
        await File.WriteAllTextAsync(executable, "unchanged bytes\n");
        File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await Git("config", "core.filemode", "true");
        await Git("add", "--", "tool with spaces");
        await Git("commit", "-m", "add tool");
        File.SetUnixFileMode(executable, File.GetUnixFileMode(executable) | UnixFileMode.UserExecute);
        var rows = UnifiedDiffParser.Parse(await new GitWorkspaceService().GetUnifiedDiffAsync(_checkout.FullName));
        var mode = Assert.Single(rows);
        Assert.Equal(ParsedDiffLineKind.ModeChange, mode.Kind);
        Assert.Equal("tool with spaces", mode.Content);
        Assert.Equal(("100644", "100755"), (mode.PreviousMode, mode.CurrentMode));
    }

    [Fact]
    public async Task RealGitByteIdenticalRenameWithExecutableBitChangeKeepsBothFactsInOneMetadataRow()
    {
        if (OperatingSystem.IsWindows()) return;
        await SetupMetadataFixture();
        const string previous = "tool before";
        const string current = "tool after";
        var oldPath = Path.Combine(_checkout.FullName, previous);
        var newPath = Path.Combine(_checkout.FullName, current);
        await Git("config", "core.filemode", "true");
        // Commit without the executable bit so the rename below also records a real mode change.
        await File.WriteAllTextAsync(oldPath, "unchanged bytes\n");
        File.SetUnixFileMode(oldPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await Git("add", "--", previous);
        await Git("commit", "-m", "add tool");
        await Git("mv", "--", previous, current);
        File.SetUnixFileMode(newPath, File.GetUnixFileMode(newPath) | UnixFileMode.UserExecute);

        var workspace = new GitWorkspaceService();
        var raw = await workspace.GetUnifiedDiffAsync(_checkout.FullName);
        Assert.Contains("old mode 100644", raw);
        Assert.Contains("new mode 100755", raw);
        Assert.Contains("similarity index 100%", raw);
        Assert.DoesNotContain("@@ ", raw);
        var row = Assert.Single(UnifiedDiffParser.Parse(raw, maxLines: 1));
        Assert.Equal(new ParsedDiffLine("", "", current, ParsedDiffLineKind.Rename, previous,
            PreviousMode: "100644", CurrentMode: "100755"), row);
        var summary = await workspace.GetDiffSummaryAsync(_checkout.FullName);
        Assert.Equal((0, 0), (summary.AddedLines, summary.RemovedLines));
    }

    [Fact]
    public void MetadataOnlyPathKeepsGitEscapingWithoutInterpretingControlCharacters()
    {
        const string patch = """
            diff --git "a/with\t tab" "b/with\t tab"
            new file mode 100644
            index 0000000..e69de29
            """;
        var row = Assert.Single(UnifiedDiffParser.Parse(patch));
        Assert.Equal(ParsedDiffLineKind.EmptyAddition, row.Kind);
        Assert.Equal("\"with\\t tab\"", row.Content);
        Assert.DoesNotContain('\t', row.Content);
    }

    [Theory]
    [InlineData("sha1")]
    [InlineData("sha256")]
    public async Task UnbornWorkspaceDiffIncludesStagedFilesWithoutChangingItsIndex(string objectFormat)
    {
        const string name = "first staged file.txt";
        const string untracked = "separate draft.txt";
        var root = _checkout.FullName;
        var tracked = Path.Combine(root, name);
        await Git("init", "-b", "first/topic", $"--object-format={objectFormat}");
        await File.WriteAllTextAsync(tracked, "staged version\n");
        await Git("add", "--", name);
        await File.WriteAllTextAsync(tracked, "worktree version\n");
        await File.WriteAllTextAsync(Path.Combine(root, untracked), "private draft\n");
        var index = Path.Combine(root, ".git", "index");
        var original = await File.ReadAllBytesAsync(index);
        var indexTime = File.GetLastWriteTimeUtc(index);

        var service = new GitWorkspaceService();
        var entries = await service.GetWorkspaceFileDiffsAsync(root);
        Assert.True(entries.Any(row => row.RelativePath == name),
            "The working-tree diff must include staged files before the first commit.");
        var first = Assert.Single(entries, row => row.RelativePath == name);
        Assert.Equal(("A", 1, 0), (first.Status, first.AddedLines, first.RemovedLines));
        Assert.Equal("worktree version", Assert.Single(first.Lines).Content);
        Assert.Equal("private draft", Assert.Single(Assert.Single(entries, row => row.RelativePath == untracked).Lines).Content);
        var patch = await service.GetUnifiedDiffAsync(root, name);
        Assert.Contains("+worktree version", patch);
        Assert.DoesNotContain("staged version", patch);
        Assert.DoesNotContain("private draft", patch);
        var summary = await service.GetDiffSummaryAsync(root);
        Assert.Equal((1, 0), (summary.AddedLines, summary.RemovedLines));
        Assert.Equal(name, Assert.Single(summary.Files).RelativePath);

        Assert.Equal(original, await File.ReadAllBytesAsync(index));
        Assert.Equal(indexTime, File.GetLastWriteTimeUtc(index));
        var head = await ProjectMachine.Local.RunAsync(root, "git", ["rev-parse", "--verify", "--quiet", "HEAD"], CancellationToken.None);
        Assert.Equal(1, head.ExitCode);
    }

    [Fact]
    public async Task WorkspaceDiffOmitsUnbornNestedRepositoryAndKeepsOtherChanges()
    {
        await SetupMetadataFixture();
        var readme = Path.Combine(_checkout.FullName, "README.md");
        await File.WriteAllTextAsync(readme, "# original\n");
        await Git("add", "--", "README.md");
        await Git("commit", "-m", "add tracked file");
        await Git("init", "scaffold");
        await Git("init", "committed");
        await Git("-C", "committed", "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgsign=false", "-c", $"core.hooksPath={Path.Combine(_checkout.FullName, ".disabled-test-hooks")}",
            "commit", "--allow-empty", "-m", "nested baseline");

        await File.WriteAllTextAsync(readme, "# changed\n");
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, " untracked.txt"), "untracked contents\n");
        var rows = await new GitWorkspaceService().GetWorkspaceFileDiffsAsync(_checkout.FullName);

        Assert.DoesNotContain(rows, row => row.RelativePath.StartsWith("scaffold", StringComparison.Ordinal));
        var tracked = Assert.Single(rows, row => row.RelativePath == "README.md");
        Assert.Contains(tracked.Lines, line => line is { Marker: "+", Content: "# changed" });
        var local = Assert.Single(rows, row => row.RelativePath == " untracked.txt");
        Assert.Equal(new GitFileDiffLine("1", "+", "untracked contents"), Assert.Single(local.Lines));
        var nested = Assert.Single(rows, row => row.RelativePath == "committed");
        Assert.StartsWith("Subproject commit ", Assert.Single(nested.Lines).Content);
        Assert.Equal((3, 1), (rows.Sum(row => row.AddedLines), rows.Sum(row => row.RemovedLines)));
        Assert.Equal(3, rows.Count);
    }

    [Fact]
    public async Task WorkspaceDiffOmitsOversizedUntrackedFileButKeepsTheOtherChanges()
    {
        await SetupMetadataFixture();
        var tracked = Path.Combine(_checkout.FullName, "README.md");
        await File.WriteAllTextAsync(tracked, "# original\n");
        await Git("add", "--", "README.md");
        await Git("commit", "-m", "add readme");
        await File.WriteAllTextAsync(tracked, "# tracked change\n");
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, "ordinary.txt"), "new\n");
        var oversized = Path.Combine(_checkout.FullName, "large.data");
        using (var sparse = File.Create(oversized))
            sparse.SetLength(257L * 1024 * 1024);

        var rows = await new GitWorkspaceService().GetWorkspaceFileDiffsAsync(_checkout.FullName);

        Assert.DoesNotContain(rows, row => row.RelativePath == "large.data");
        Assert.Contains(rows, row => row.RelativePath == "ordinary.txt" && row.AddedLines == 1);
        Assert.Contains(rows, row => row.RelativePath == "README.md" && row.Lines.Any(line => line.Content == "# tracked change"));
        Assert.Equal(257L * 1024 * 1024, new FileInfo(oversized).Length);
    }

    [Fact]
    public async Task RealGitBlankContextRetainsPatchPrefixesAndAccurateLineNumbers()
    {
        await SetupMetadataFixture();
        var tracked = Path.Combine(_checkout.FullName, "README.md");
        await File.WriteAllTextAsync(tracked, "# Title\n\ncommitted\n");
        await Git("add", "--", "README.md");
        await Git("commit", "-m", "add readme");
        await Git("config", "diff.noprefix", "true");
        await Git("config", "diff.mnemonicPrefix", "true");
        await Git("config", "diff.suppressBlankEmpty", "true");
        await File.WriteAllTextAsync(tracked, "# Title\n\nworking\n");

        var service = new GitWorkspaceService();
        var patch = await service.GetUnifiedDiffAsync(_checkout.FullName);
        Assert.Contains("diff --git a/README.md b/README.md", patch);
        Assert.Contains(" # Title\n \n-committed\n+working\n", patch);

        var row = Assert.Single(await service.GetWorkspaceFileDiffsAsync(_checkout.FullName));
        Assert.Contains(new GitFileDiffLine("2", " ", ""), row.Lines);
        Assert.Contains(new GitFileDiffLine("3", "-", "committed"), row.Lines);
        Assert.Contains(new GitFileDiffLine("3", "+", "working"), row.Lines);
        Assert.Equal("true", (await ProjectMachine.Local.RunAsync(_checkout.FullName, "git",
            ["config", "--get", "diff.suppressBlankEmpty"], CancellationToken.None)).StdOut.Trim());
    }

    [Fact]
    public async Task StructuredWorkspaceDiffUsesTheActualFileNameForAQuotedRename()
    {
        if (OperatingSystem.IsWindows()) return; // Quoted filenames are not legal on Windows.
        await SetupMetadataFixture();
        const string oldName = "早先 \"quoted\".txt";
        const string newName = "新文件夹/ b/后来 \"quoted\".txt";
        const string other = "café notes.md";
        var text = string.Join('\n', Enumerable.Range(1, 20).Select(n => $"common fixture {n}")) + "\n";
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, oldName), text);
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, other), "draft\n");
        await Git("add", "--", oldName, other);
        await Git("commit", "-m", "base paths");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_checkout.FullName, newName))!);
        await Git("mv", "--", oldName, newName);
        await File.AppendAllTextAsync(Path.Combine(_checkout.FullName, newName), "new content\n");
        await File.AppendAllTextAsync(Path.Combine(_checkout.FullName, other), "more\n");

        var entries = await new GitWorkspaceService().GetWorkspaceFileDiffsAsync(_checkout.FullName);
        var moved = Assert.Single(entries, row => row.Status == "R");
        Assert.Equal(newName, moved.RelativePath);
        Assert.Equal(oldName, moved.PreviousPath);
        Assert.Equal(1, moved.AddedLines);
        Assert.True(File.Exists(Path.Combine(_checkout.FullName, moved.RelativePath)));
        Assert.Single(entries, row => row.RelativePath == other && row.AddedLines == 1);
    }

    [Fact]
    public async Task StructuredWorkspaceDiffKeepsSourceLinesThatLookLikeHeaders()
    {
        await SetupMetadataFixture();
        var tracked = Path.Combine(_checkout.FullName, "literal.txt");
        await File.WriteAllTextAsync(tracked, "-- original source marker\nunchanged\n");
        await Git("add", "--", "literal.txt");
        await Git("commit", "-m", "add literal source");
        await File.WriteAllTextAsync(tracked, "++ new source marker\nunchanged\n");

        var row = Assert.Single(await new GitWorkspaceService().GetWorkspaceFileDiffsAsync(_checkout.FullName));
        Assert.Equal("literal.txt", row.RelativePath);
        Assert.Equal((1, 1), (row.AddedLines, row.RemovedLines));
        Assert.Equal(new[]
        {
            new GitFileDiffLine("1", "-", "-- original source marker"),
            new GitFileDiffLine("1", "+", "++ new source marker"),
            new GitFileDiffLine("2", " ", "unchanged")
        }, row.Lines);
    }

    [Fact]
    public async Task StructuredWorkspaceDiffPreservesTheRepeatedPathOfATrackedFile()
    {
        await SetupMetadataFixture();
        var name = OperatingSystem.IsWindows() ? "notes b/中文 文件.txt" : "notes b/中文 \"文件\".txt";
        var path = Path.Combine(_checkout.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "before\n");
        await Git("add", "--", name);
        await Git("commit", "-m", "add tracked file");
        await File.WriteAllTextAsync(path, "after\n");

        var row = Assert.Single(await new GitWorkspaceService().GetWorkspaceFileDiffsAsync(_checkout.FullName));
        Assert.Equal(name, row.RelativePath);
        Assert.Equal((1, 1), (row.AddedLines, row.RemovedLines));
        Assert.True(File.Exists(Path.Combine(_checkout.FullName, row.RelativePath)));
    }

    [Fact]
    public async Task MarksOnlyActualUntrackedFileCountOmissionAndRecountsAfterChanges()
    {
        await SetupMetadataFixture();
        var bulk = _checkout.CreateSubdirectory("many");
        for (var i = 0; i < 120; i++)
            await File.WriteAllTextAsync(Path.Combine(bulk.FullName, $"file-{i:D3}.txt"), "change\n");

        var service = new GitWorkspaceService();
        var exact = await service.GetWorkspaceFileDiffSnapshotAsync(_checkout.FullName);
        Assert.Equal(120, exact.Entries.Count);
        Assert.False(exact.OmitsUntrackedFilesAtLimit);

        await File.WriteAllTextAsync(Path.Combine(bulk.FullName, "overflow.txt"), "more\n");
        var above = await service.GetWorkspaceFileDiffSnapshotAsync(_checkout.FullName);
        Assert.Equal(120, above.Entries.Count);
        Assert.True(above.OmitsUntrackedFilesAtLimit);
        Assert.False(above.OmitsOversizedUntracked);
        Assert.False(above.OmitsDisplayedLines);

        bulk.Delete(recursive: true);
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, "note.txt"), "one\ntwo\n");
        var reduced = await service.GetWorkspaceFileDiffSnapshotAsync(_checkout.FullName);
        Assert.False(reduced.OmitsUntrackedFilesAtLimit);
        var note = Assert.Single(reduced.Entries);
        Assert.Equal(("note.txt", 2, 0), (note.RelativePath, note.AddedLines, note.RemovedLines));
    }

    private async Task SetupMetadataFixture()
    {
        await Git("init");
        await Git("config", "user.name", "Fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.hooksPath", Path.Combine(_checkout.FullName, ".disabled-test-hooks"));
        await Git("config", "diff.noprefix", "true");
        await Git("commit", "--allow-empty", "-m", "base");
    }

    private async Task Git(params string[] arguments)
    {
        var result = await ProjectMachine.Local.RunAsync(_checkout.FullName, "git", arguments, CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StdErr);
    }

    public void Dispose() => _checkout.Delete(recursive: true);
}
