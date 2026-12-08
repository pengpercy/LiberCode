using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitSelectiveStageTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-selective-stage-");
    private readonly GitSelectiveStage _service = new();
    private string? _canonicalRoot;
    private string Root => _canonicalRoot ?? _fixture.FullName;
    private string Index => Path.Combine(Root, ".git", "index");
    private const string Selected = "choice[1].txt";

    [PosixFact]
    public async Task StagesOnlyLiteralSelectedTextAndPreservesAnUnrelatedStagedBlob()
    {
        await CreateAsync();
        await Put(Selected, "選択 selected\nsecond line\n");
        await Put("choice1.txt", "this would match the glob\n");
        await Put("other.txt", "already staged\n");
        await Git("add", "--", "other.txt");
        await Put("other.txt", "later worktree-only edit\n");
        var before = File.ReadAllBytes(Index);
        var head = await Git("rev-parse", "HEAD");

        var offer = Assert.IsType<GitSelectiveStageOffer>(await _service.InspectAsync(Root, Selected));
        Assert.Contains("+選択 selected", offer.Patch);
        Assert.Equal(before, File.ReadAllBytes(Index));
        Assert.Equal(GitSelectiveStageResult.Staged, await _service.StageAsync(offer));

        Assert.Equal("選択 selected\nsecond line", await Git("show", ":" + Selected));
        Assert.Equal("already staged", await Git("show", ":other.txt"));
        Assert.Equal("original", await Git("show", ":choice1.txt"));
        Assert.Equal("later worktree-only edit\n", await File.ReadAllTextAsync(Path.Combine(Root, "other.txt")));
        Assert.Equal("this would match the glob\n", await File.ReadAllTextAsync(Path.Combine(Root, "choice1.txt")));
        Assert.Equal(head, await Git("rev-parse", "HEAD"));
        Assert.False(File.Exists(Index + ".lock"));
    }

    [PosixFact]
    public async Task StaleWorktreeOrSamePathIndexChangeDoesNotWriteIndex()
    {
        await CreateAsync();
        await Put(Selected, "first preview\n");
        var offer = Assert.IsType<GitSelectiveStageOffer>(await _service.InspectAsync(Root, Selected));
        var index = File.ReadAllBytes(Index);

        await Put(Selected, "changed since preview\n");
        Assert.Equal(GitSelectiveStageResult.StaleOrUnsupported, await _service.StageAsync(offer));
        Assert.Equal(index, File.ReadAllBytes(Index));

        await Git("--literal-pathspecs", "add", "--", Selected);
        await Put(Selected, "first preview\n");
        index = File.ReadAllBytes(Index);
        Assert.Equal(GitSelectiveStageResult.StaleOrUnsupported, await _service.StageAsync(offer));
        Assert.Equal(index, File.ReadAllBytes(Index));
        Assert.False(File.Exists(Index + ".lock"));
    }

    [PosixFact]
    public async Task ForeignLockBinaryAndSymlinkAreNotWritten()
    {
        await CreateAsync();
        await Put(Selected, "new text\n");
        var offer = Assert.IsType<GitSelectiveStageOffer>(await _service.InspectAsync(Root, Selected));
        var index = File.ReadAllBytes(Index);
        await File.WriteAllTextAsync(Index + ".lock", "foreign");
        Assert.Equal(GitSelectiveStageResult.IndexBusy, await _service.StageAsync(offer));
        Assert.Equal("foreign", await File.ReadAllTextAsync(Index + ".lock"));
        File.Delete(Index + ".lock");

        var path = Path.Combine(Root, Selected);
        await File.WriteAllBytesAsync(path, [0, 42, 0, 1]);
        Assert.Null(await _service.InspectAsync(Root, Selected));
        File.Delete(path);
        File.CreateSymbolicLink(path, Path.Combine(Root, "other.txt"));
        Assert.Null(await _service.InspectAsync(Root, Selected));
        Assert.Equal(GitSelectiveStageResult.StaleOrUnsupported, await _service.StageAsync(offer));
        Assert.Null(await _service.InspectAsync(Root, "../outside.txt"));
        Assert.Equal(index, File.ReadAllBytes(Index));
        Assert.False(File.Exists(Index + ".lock"));
    }

    [PosixFact]
    public async Task RefusesSplitIndexAndDoesNotReadAnUnexpectedFifo()
    {
        await CreateAsync();
        await Put(Selected, "local diff\n");
        var offer = Assert.IsType<GitSelectiveStageOffer>(await _service.InspectAsync(Root, Selected));

        await Git("update-index", "--split-index");
        var index = File.ReadAllBytes(Index);
        Assert.Null(await _service.InspectAsync(Root, Selected));
        Assert.Equal(GitSelectiveStageResult.StaleOrUnsupported, await _service.StageAsync(offer));
        Assert.Equal(index, File.ReadAllBytes(Index));
        Assert.False(File.Exists(Index + ".lock"));

        await Git("update-index", "--no-split-index");
        index = File.ReadAllBytes(Index);
        var path = Path.Combine(Root, Selected);
        File.Delete(path);
        var fifo = new ProcessStartInfo("/usr/bin/mkfifo") { WorkingDirectory = Root };
        fifo.ArgumentList.Add(path);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var made = await ProjectMachine.RunProcessAsync(fifo, null, timeout.Token);
        Assert.Equal(0, made.ExitCode);
        Assert.Null(await _service.InspectAsync(Root, Selected, timeout.Token));
        Assert.Equal(index, File.ReadAllBytes(Index));
    }

    [PosixFact]
    public async Task MovedIndexPathInLinkedCheckoutCannotStageOriginalCheckout()
    {
        await CreateAsync();
        var linked = Path.Combine(Root, "linked");
        await Git("worktree", "add", "-b", "linked-fixture", linked);
        await File.WriteAllTextAsync(Path.Combine(linked, Selected), "linked change\n");
        var baseBefore = File.ReadAllBytes(Index);
        var offer = Assert.IsType<GitSelectiveStageOffer>(await _service.InspectAsync(linked, Selected));
        Assert.Equal(GitSelectiveStageResult.Staged, await _service.StageAsync(offer));
        Assert.Equal(baseBefore, File.ReadAllBytes(Index));
        Assert.Equal("linked change", await RunGit(linked, "show", ":" + Selected));
    }

    [PosixFact]
    public async Task StagesNonadjacentHunksAndPreservesEarlierLineOffsetsAndOtherBlobs()
    {
        await CreateAsync();
        var original = Enumerable.Range(1, 75).Select(i => $"Line {i}").ToArray();
        await Put(Selected, string.Join('\n', original) + "\n");
        await Git("--literal-pathspecs", "add", "--", Selected);
        await Git("commit", "-m", "many lines");
        await Put("other.txt", "independently staged\n");
        await Git("add", "--", "other.txt");
        var checkout = original.ToList();
        checkout.InsertRange(4, ["one", "two", "three"]);
        checkout[25 + 3] = "selected middle";
        checkout.RemoveAt(45 + 3);
        checkout[62 + 2] = "selected last";
        var currentText = string.Join('\n', checkout) + "\n";
        await Put(Selected, currentText);

        var offer = Assert.IsType<GitSelectiveStageOffer>(await _service.InspectAsync(Root, Selected));
        Assert.Equal(4, offer.Hunks.Count);
        Assert.Contains("+selected middle", offer.Hunks[1].Text);
        Assert.Contains("+selected last", offer.Hunks[3].Text);
        Assert.True(await _service.IsCurrentAsync(offer));
        Assert.Equal(GitSelectiveStageResult.Staged, await _service.StageHunksAsync(offer, [3, 1]));
        original[25] = "selected middle";
        original[62] = "selected last";
        Assert.Equal(string.Join('\n', original), await Git("show", ":" + Selected));
        Assert.Equal(currentText, await File.ReadAllTextAsync(Path.Combine(Root, Selected)));
        Assert.Equal("independently staged", await Git("show", ":other.txt"));
        Assert.False(await _service.IsCurrentAsync(offer));
        Assert.False(File.Exists(Index + ".lock"));
    }

    [PosixFact]
    public async Task InvalidSelectionOrConcurrentUnrelatedIndexUpdateCannotWriteAnything()
    {
        await CreateAsync();
        await Put(Selected, "preview only\n");
        var offer = Assert.IsType<GitSelectiveStageOffer>(await _service.InspectAsync(Root, Selected));
        var original = File.ReadAllBytes(Index);
        Assert.Equal(GitSelectiveStageResult.StaleOrUnsupported, await _service.StageHunksAsync(offer, []));
        Assert.Equal(GitSelectiveStageResult.StaleOrUnsupported, await _service.StageHunksAsync(offer, [0, 0]));
        Assert.Equal(GitSelectiveStageResult.StaleOrUnsupported, await _service.StageHunksAsync(offer, [99]));
        Assert.Equal(original, File.ReadAllBytes(Index));
        await Put("other.txt", "concurrent staging\n");
        await Git("add", "--", "other.txt");
        var concurrent = File.ReadAllBytes(Index);
        Assert.False(await _service.IsCurrentAsync(offer));
        Assert.Equal(GitSelectiveStageResult.StaleOrUnsupported, await _service.StageHunksAsync(offer, [0]));
        Assert.Equal(concurrent, File.ReadAllBytes(Index));
        Assert.Equal("original", await Git("show", ":" + Selected));
        Assert.False(File.Exists(Index + ".lock"));
    }

    [PosixFact]
    public async Task DoesNotOfferTextHunksThatWouldChangeFileMode()
    {
        await CreateAsync();
        await Git("config", "core.filemode", "true");
        var path = Path.Combine(Root, Selected);
        if (OperatingSystem.IsWindows()) return;
        File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
        await Put(Selected, "change with mode\n");
        var offer = Assert.IsType<GitSelectiveStageOffer>(await _service.InspectAsync(Root, Selected));
        Assert.Empty(offer.Hunks);
        Assert.Equal(GitSelectiveStageResult.StaleOrUnsupported, await _service.StageHunksAsync(offer, [0]));
        Assert.Equal("original", await Git("show", ":" + Selected));
        Assert.False(File.Exists(Index + ".lock"));
    }

    private async Task CreateAsync()
    {
        await Git("init", "-b", "fixture");
        _canonicalRoot = await Git("rev-parse", "--show-toplevel");
        await Put(Selected, "original\n");
        await Put("choice1.txt", "original\n");
        await Put("other.txt", "original\n");
        await Git("add", "--", ".");
        await Git("commit", "-m", "base");
    }

    private Task Put(string name, string text) => File.WriteAllTextAsync(Path.Combine(Root, name), text);
    private Task<string> Git(params string[] args) => RunGit(Root, args);

    private static async Task<string> RunGit(string root, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        foreach (var arg in new[] { "-c", "user.name=Fixture", "-c", "user.email=fixture@example.com", "-c", "commit.gpgsign=false" }.Concat(args))
            start.ArgumentList.Add(arg);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await ProjectMachine.RunProcessAsync(start, null, timeout.Token);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n');
    }

    private sealed class PosixFactAttribute : FactAttribute
    {
        public PosixFactAttribute()
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
                Skip = "Exact checkout and regular-file identity is implemented on Linux and macOS.";
        }
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
