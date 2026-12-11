using System.Diagnostics;
using System.Security.Cryptography;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitRollbackPreflightTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-rollback-preflight-");
    private readonly GitRollbackPreflight _preflight = new();
    private string Checkout => Path.Combine(_fixture.FullName, "checkout");

    [PosixFact]
    public async Task ReadyCheckLeavesHeadRefIndexAndWorktreeUntouched()
    {
        var expected = await CreateCheckoutAsync();
        var path = expected.CheckoutRoot;
        var index = Path.Combine(expected.CommonGitDirectory, "index");
        var branch = Path.Combine(expected.CommonGitDirectory, "refs", "heads", "fixture");
        var head = Path.Combine(expected.CommonGitDirectory, "HEAD");
        var file = Path.Combine(path, "tracked.txt");
        var before = new[] { index, branch, head, file }.Select(File.ReadAllBytes).ToArray();
        var lastIndexWrite = File.GetLastWriteTimeUtc(index);
        var objectsBefore = ObjectInventory(expected);
        Assert.NotEmpty(objectsBefore);

        Assert.Equal(GitRollbackPreflightStatus.Ready, await _preflight.InspectAsync(path, expected));
        Assert.Equal(GitRollbackPreflightStatus.InvalidExpectation,
            await _preflight.InspectAsync(path, new(expected.CheckoutRoot, expected.CommonGitDirectory,
                expected.BranchReference, expected.Tip, expected.Checkpoint)));
        Assert.Equal(GitRollbackPreflightStatus.InvalidExpectation,
            await _preflight.InspectAsync(path, expected with { Checkpoint = expected.Tip }));
        var sameTip = Assert.IsType<GitRollbackExpectation>(await _preflight.CaptureExpectationAsync(path, expected.Tip));
        Assert.Equal(GitRollbackPreflightStatus.AlreadyAtCheckpoint, await _preflight.InspectAsync(path, sameTip));

        Assert.Equal(lastIndexWrite, File.GetLastWriteTimeUtc(index));
        Assert.Equal(objectsBefore, ObjectInventory(expected));
        var after = new[] { index, branch, head, file }.Select(File.ReadAllBytes).ToArray();
        for (var i = 0; i < before.Length; i++) Assert.Equal(before[i], after[i]);
        Assert.Equal(expected.Tip, await Git("rev-parse", "HEAD"));
        Assert.Equal("", await Git("status", "--porcelain=v1"));
    }

    [PosixFact]
    public async Task InvalidMissingUnrelatedAndMovedTargetsAreRefused()
    {
        var expected = await CreateCheckoutAsync();
        var path = expected.CheckoutRoot;
        var rootCommit = await Git("commit-tree", await Git("rev-parse", "HEAD^{tree}"), "-m", "orphan fixture");
        Assert.Equal(GitRollbackPreflightStatus.InvalidExpectation,
            await _preflight.InspectAsync(path, expected with { Checkpoint = "HEAD~1" }));
        Assert.Equal(GitRollbackPreflightStatus.CheckpointMissing,
            await InspectCheckpoint(new string('0', expected.Tip.Length)));
        Assert.Equal(GitRollbackPreflightStatus.CheckpointMissing,
            await InspectCheckpoint(await Git("rev-parse", "HEAD:tracked.txt")));
        Assert.Equal(GitRollbackPreflightStatus.CheckpointIsNotAncestor,
            await InspectCheckpoint(rootCommit));
        Assert.Equal(GitRollbackPreflightStatus.CheckoutChanged,
            await _preflight.InspectAsync(path, expected with { CommonGitDirectory = path }));
        Assert.Equal(GitRollbackPreflightStatus.CheckoutChanged,
            await _preflight.InspectAsync(path, expected with { BranchReference = "refs/heads/other" }));
        var child = Directory.CreateDirectory(Path.Combine(path, "nested")).FullName;
        Assert.Equal(GitRollbackPreflightStatus.CheckoutChanged, await _preflight.InspectAsync(child, expected));
        async Task<GitRollbackPreflightStatus> InspectCheckpoint(string checkpoint)
        {
            var captured = Assert.IsType<GitRollbackExpectation>(await _preflight.CaptureExpectationAsync(path, checkpoint));
            return await _preflight.InspectAsync(path, captured);
        }
    }

    [PosixFact]
    public async Task DamagedCheckpointIsAnInspectionFailureRatherThanAnAbsentCommit()
    {
        var expected = await CreateCheckoutAsync();
        var checkout = expected.CheckoutRoot;
        var index = Path.Combine(expected.CommonGitDirectory, "index");
        var objectPath = Path.Combine(expected.CommonGitDirectory, "objects",
            expected.Checkpoint[..2], expected.Checkpoint[2..]);
        var objectBackup = Path.Combine(_fixture.FullName, "original-checkpoint-object");
        var indexBefore = await File.ReadAllBytesAsync(index);
        File.Move(objectPath, objectBackup);
        try
        {
            Assert.Equal(GitRollbackPreflightStatus.CheckpointMissing, await _preflight.InspectAsync(checkout, expected));
            await Git("config", "core.fsyncObjectFiles", "true");
            Assert.Equal(GitRollbackPreflightStatus.CheckpointMissing, await _preflight.InspectAsync(checkout, expected));
            await File.WriteAllTextAsync(objectPath, "damaged storage fixture");
            Assert.True(await _preflight.InspectAsync(checkout, expected) == GitRollbackPreflightStatus.InspectionFailed,
                "A storage read error must not be presented as an absent checkpoint.");
            Assert.Equal("damaged storage fixture", await File.ReadAllTextAsync(objectPath));
            Assert.Equal(indexBefore, await File.ReadAllBytesAsync(index));
            Assert.Equal(expected.Tip, await Git("rev-parse", "HEAD"));
        }
        finally
        {
            File.Delete(objectPath);
            File.Move(objectBackup, objectPath);
        }
        Assert.Equal(GitRollbackPreflightStatus.Ready, await _preflight.InspectAsync(checkout, expected));
    }

    [PosixFact]
    public async Task ChangedHeadCannotInheritAnEarlierConfirmationOrWriteAnyGitObjects()
    {
        var confirmed = await CreateCheckoutAsync();
        var path = confirmed.CheckoutRoot;
        // Only this disposable fixture advances HEAD. The preflight receives
        // the original frozen confirmation and must not recreate it implicitly.
        await Git("commit", "--allow-empty", "-m", "tip moved locally");
        var newTip = await Git("rev-parse", "HEAD");
        Assert.NotEqual(confirmed.Tip, newTip);
        var objectsBefore = ObjectInventory(confirmed);
        var newIndex = await File.ReadAllBytesAsync(Path.Combine(confirmed.CommonGitDirectory, "index"));
        var currentFile = await File.ReadAllBytesAsync(Path.Combine(path, "tracked.txt"));

        Assert.Equal(GitRollbackPreflightStatus.TipChanged, await _preflight.InspectAsync(path, confirmed));
        Assert.Equal(GitRollbackPreflightStatus.InvalidExpectation,
            await _preflight.InspectAsync(path, confirmed with { Tip = newTip }));
        Assert.Equal(newTip, await Git("rev-parse", "HEAD"));
        Assert.Equal(objectsBefore, ObjectInventory(confirmed));
        Assert.Equal(newIndex, await File.ReadAllBytesAsync(Path.Combine(confirmed.CommonGitDirectory, "index")));
        Assert.Equal(currentFile, await File.ReadAllBytesAsync(Path.Combine(path, "tracked.txt")));
    }

    [PosixTheory]
    [InlineData("tracked")]
    [InlineData("staged")]
    [InlineData("untracked")]
    public async Task DirtyCheckoutIsRefusedWithoutConsumingChanges(string state)
    {
        var expected = await CreateCheckoutAsync();
        var path = expected.CheckoutRoot;
        var file = Path.Combine(path, state == "untracked" ? "new.txt" : "tracked.txt");
        if (state == "untracked") await Git("config", "status.showUntrackedFiles", "no");
        await File.WriteAllTextAsync(file, "still here");
        if (state == "staged") await Git("add", "--", "tracked.txt");
        var index = Path.Combine(expected.CommonGitDirectory, "index");
        var before = await File.ReadAllBytesAsync(index);

        Assert.Equal(GitRollbackPreflightStatus.DirtyCheckout, await _preflight.InspectAsync(path, expected));
        Assert.Equal("still here", await File.ReadAllTextAsync(file));
        Assert.Equal(before, await File.ReadAllBytesAsync(index));
        Assert.Equal(expected.Tip, await Git("rev-parse", "HEAD"));
    }

    [PosixFact]
    public async Task RepositoryExternalFilterConfigurationIsRejectedBeforeStatus()
    {
        var expected = await CreateCheckoutAsync();
        await Git("config", "filter.fixture.clean", "unused-fake-helper");
        Assert.Equal(GitRollbackPreflightStatus.ExternalFilterConfigured,
            await _preflight.InspectAsync(expected.CheckoutRoot, expected));
    }

    [PosixTheory]
    [InlineData("--assume-unchanged")]
    [InlineData("--skip-worktree")]
    public async Task IndexFlagsThatMaskTrackedEditsPreventReady(string option)
    {
        var expected = await CreateCheckoutAsync();
        await Git("update-index", option, "--", "tracked.txt");
        var file = Path.Combine(expected.CheckoutRoot, "tracked.txt");
        await File.WriteAllTextAsync(file, "must not be hidden");
        var index = Path.Combine(expected.CommonGitDirectory, "index");
        var snapshot = await File.ReadAllBytesAsync(index);

        Assert.Equal(GitRollbackPreflightStatus.IndexMasksTrackedChanges,
            await _preflight.InspectAsync(expected.CheckoutRoot, expected));
        Assert.Equal("must not be hidden", await File.ReadAllTextAsync(file));
        Assert.Equal(snapshot, await File.ReadAllBytesAsync(index));
    }

    [PosixTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SamePathAndHistoryCannotHideCheckoutOrMetadataReplacement(bool onlyMetadata)
    {
        var confirmed = await CreateCheckoutAsync();
        var path = confirmed.CheckoutRoot;
        Assert.Equal(GitRollbackPreflightStatus.Ready, await _preflight.InspectAsync(path, confirmed));

        if (onlyMetadata)
        {
            var replica = Path.Combine(_fixture.FullName, "metadata-source");
            await GitAt(_fixture.FullName, "clone", "--local", "--no-hardlinks", "--", path, replica);
            Directory.Move(confirmed.CommonGitDirectory, Path.Combine(_fixture.FullName, "old-git"));
            Directory.Move(Path.Combine(replica, ".git"), confirmed.CommonGitDirectory);
        }
        else
        {
            var moved = Path.Combine(_fixture.FullName, "old-checkout");
            Directory.Move(path, moved);
            await GitAt(_fixture.FullName, "clone", "--local", "--no-hardlinks", "--", moved, path);
        }

        // Both filesystems' directory paths and all Git facts still match.
        var replacement = Assert.IsType<GitRollbackExpectation>(
            await _preflight.CaptureExpectationAsync(path, confirmed.Checkpoint));
        Assert.Equal(confirmed.CheckoutRoot, replacement.CheckoutRoot);
        Assert.Equal(confirmed.CommonGitDirectory, replacement.CommonGitDirectory);
        Assert.Equal(confirmed.BranchReference, replacement.BranchReference);
        Assert.Equal(confirmed.Tip, replacement.Tip);
        Assert.Equal(confirmed.Checkpoint, await Git("rev-parse", "HEAD~1"));
        var index = Path.Combine(replacement.CommonGitDirectory, "index");
        var snapshot = await File.ReadAllBytesAsync(index);
        Assert.Equal(GitRollbackPreflightStatus.CheckoutChanged, await _preflight.InspectAsync(path, confirmed));
        Assert.Equal(snapshot, await File.ReadAllBytesAsync(index));
        Assert.Equal(confirmed.Tip, await Git("rev-parse", "HEAD"));
        Assert.Equal(GitRollbackPreflightStatus.Ready, await _preflight.InspectAsync(path, replacement));
    }

    [PosixTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LinkedWorktreeMustRetainItsOwnAdminDirectoryEvenWithSameHeadAndSharedGitDirectory(bool retargetGitfile)
    {
        var primary = await CreateCheckoutAsync();
        var linkedPath = Path.Combine(_fixture.FullName, "linked");
        await Git("worktree", "add", "-b", "linked-fixture", "--", linkedPath);
        var root = await GitAt(linkedPath, "rev-parse", "--show-toplevel");
        var admin = await GitAt(root, "rev-parse", "--absolute-git-dir");
        var confirmed = Assert.IsType<GitRollbackExpectation>(
            await _preflight.CaptureExpectationAsync(root, primary.Checkpoint));
        Assert.Equal(primary.CommonGitDirectory, confirmed.CommonGitDirectory);
        Assert.NotEqual(confirmed.CommonGitDirectory, admin);
        Assert.Equal(GitRollbackPreflightStatus.Ready, await _preflight.InspectAsync(root, confirmed));

        // Change only the disposable worktree's admin binding, while keeping
        // its physical checkout, common repository, branch, tip and files.
        var gitfile = Path.Combine(root, ".git");
        var currentAdmin = admin;
        if (retargetGitfile)
        {
            // A moved directory keeps its inode; its admin path is still a
            // different binding and its relative commondir remains valid.
            currentAdmin = Path.Combine(Path.GetDirectoryName(admin)!, "relocated-linked");
            Directory.Move(admin, currentAdmin);
            await File.WriteAllTextAsync(gitfile, $"gitdir: {currentAdmin}\n");
        }
        else
        {
            // The old inode remains alive elsewhere, preventing reuse. The
            // replacement has the original admin pathname and identical files.
            var original = Path.Combine(_fixture.FullName, "old-linked-admin");
            Directory.Move(admin, original);
            Directory.CreateDirectory(admin);
            foreach (var file in Directory.EnumerateFiles(original, "*", SearchOption.AllDirectories))
            {
                var destination = Path.Combine(admin, Path.GetRelativePath(original, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination);
            }
        }

        var fresh = Assert.IsType<GitRollbackExpectation>(
            await _preflight.CaptureExpectationAsync(root, confirmed.Checkpoint));
        Assert.Equal(confirmed.CheckoutRoot, fresh.CheckoutRoot);
        Assert.Equal(confirmed.CommonGitDirectory, fresh.CommonGitDirectory);
        Assert.Equal(confirmed.BranchReference, fresh.BranchReference);
        Assert.Equal(confirmed.Tip, fresh.Tip);
        Assert.Equal(currentAdmin, await GitAt(root, "rev-parse", "--absolute-git-dir"));
        var index = Path.Combine(currentAdmin, "index");
        var tracked = new[] { index, Path.Combine(currentAdmin, "HEAD"), gitfile, Path.Combine(root, "tracked.txt"),
            Path.Combine(fresh.CommonGitDirectory, "refs", "heads", "linked-fixture") };
        var content = tracked.Select(File.ReadAllBytes).ToArray();
        var indexWrite = File.GetLastWriteTimeUtc(index);
        var objects = ObjectInventory(fresh);

        Assert.Equal(GitRollbackPreflightStatus.CheckoutChanged, await _preflight.InspectAsync(root, confirmed));
        Assert.Equal(GitRollbackPreflightStatus.Ready, await _preflight.InspectAsync(root, fresh));
        Assert.Equal(indexWrite, File.GetLastWriteTimeUtc(index));
        Assert.Equal(objects, ObjectInventory(fresh));
        for (var i = 0; i < tracked.Length; i++) Assert.Equal(content[i], File.ReadAllBytes(tracked[i]));
    }

    [Fact]
    public async Task UnsupportedFilesystemIdentityCannotProduceAConfirmation()
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) return;
        Directory.CreateDirectory(Checkout);
        Assert.Null(await _preflight.CaptureExpectationAsync(Checkout, new string('a', 40)));
    }

    private static string[] ObjectInventory(GitRollbackExpectation expected)
    {
        var objects = Path.Combine(expected.CommonGitDirectory, "objects");
        return Directory.EnumerateFiles(objects, "*", SearchOption.AllDirectories)
            .Select(file => $"{Path.GetRelativePath(objects, file)}:{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))}")
            .Order(StringComparer.Ordinal).ToArray();
    }

    private async Task<GitRollbackExpectation> CreateCheckoutAsync()
    {
        Directory.CreateDirectory(Checkout);
        await Git("init", "-b", "fixture");
        await Git("config", "user.name", "Local fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.hooksPath", Path.Combine(Checkout, ".disabled-fixture-hooks"));
        await File.WriteAllTextAsync(Path.Combine(Checkout, "tracked.txt"), "checkpoint bytes");
        await Git("add", "--", "tracked.txt");
        await Git("commit", "-m", "checkpoint");
        var checkpoint = await Git("rev-parse", "HEAD");
        await File.WriteAllTextAsync(Path.Combine(Checkout, "tracked.txt"), "new committed head bytes");
        await Git("add", "--", "tracked.txt");
        await Git("commit", "-m", "head");
        var root = await Git("rev-parse", "--show-toplevel");
        return Assert.IsType<GitRollbackExpectation>(await _preflight.CaptureExpectationAsync(root, checkpoint));
    }

    private Task<string> Git(params string[] args) => GitAt(Checkout, args);

    private async Task<string> GitAt(string workingDirectory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = workingDirectory };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_fixture.FullName, ".absent-global-config");
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var result = await ProjectMachine.RunProcessAsync(start, null, CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n');
    }

    private sealed class PosixFactAttribute : FactAttribute
    {
        public PosixFactAttribute()
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Skip = "Requires POSIX device/inode identity.";
        }
    }

    private sealed class PosixTheoryAttribute : TheoryAttribute
    {
        public PosixTheoryAttribute()
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Skip = "Requires POSIX device/inode identity.";
        }
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
