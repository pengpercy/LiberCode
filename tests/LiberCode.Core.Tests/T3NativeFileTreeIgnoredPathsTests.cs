using System.Diagnostics;
using System.Text;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeFileTreeIgnoredPathsTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("libercode-files-ignored-");

    [Fact]
    public async Task IgnoreRulesNeverTurnExactTrackedPathsIntoDimmedRowsOrClassifyNamesAsGlobs()
    {
        var root = _temp.CreateSubdirectory("workspace").FullName;
        await GitAsync(root, "init", "-q");
        Write(root, "i/page.ts");
        Write(root, "[id]/page.ts");
        Write(root, "tracked.txt");
        Write(root, "partlyTracked/keep.txt");
        Write(root, "partlyTracked/other.txt");
        Write(root, ".env");
        Write(root, "ordinary");
        if (!OperatingSystem.IsWindows()) Write(root, ":(draft).md");
        await GitAsync(root, "add", "-f", "--", "tracked.txt", "i/page.ts", "partlyTracked/keep.txt");
        Write(root, ".gitignore", "tracked.txt\npartlyTracked/\n.env\n/\\[id\\]/page.ts\n");

        var rootEntries = OperatingSystem.IsWindows()
            ? new[] { ".env", "ordinary", "tracked.txt", "i", "[id]", "partlyTracked" }
            : new[] { ".env", "ordinary", "tracked.txt", "i", "[id]", "partlyTracked", ":(draft).md" };
        var before = IndexBytes(root);
        var top = await Read(root, ".", rootEntries);
        Assert.NotNull(top);
        Assert.Equal(new[] { ".env" }, top.Order());
        var bracketed = await Read(root, "[id]", ["[id]/page.ts"]);
        Assert.NotNull(bracketed);
        Assert.Equal(new[] { "[id]/page.ts" }, bracketed.Order());
        var tracked = await Read(root, "i", ["i/page.ts"]);
        Assert.NotNull(tracked);
        Assert.Empty(tracked);
        var mixed = await Read(root, "partlyTracked", ["partlyTracked/keep.txt", "partlyTracked/other.txt"]);
        Assert.NotNull(mixed);
        Assert.Equal(new[] { "partlyTracked/other.txt" }, mixed.Order());
        Assert.Equal(before, IndexBytes(root));
        Assert.False(File.Exists(Path.Combine(root, ".git", "index.lock")));
    }

    [Fact]
    public async Task StageZeroGitlinkAloneChangesWhichRepositoryClassifiesNestedPaths()
    {
        var root = _temp.CreateSubdirectory("workspace").FullName;
        await GitAsync(root, "init", "-q");
        Write(root, ".gitignore", "node_modules/\n");
        Write(root, "tracked.txt");
        Write(root, "node_modules/pkg/index.js");
        await GitAsync(root, "init", "-q", "node_modules/pkg");
        await GitAsync(root, "init", "-q", "sub");
        Write(root, "sub/.gitignore", "dist/\n");
        Write(root, "sub/dist/out.js");
        await GitAsync(root, "init", "-q", "sub/dist");
        var gitlink = (await GitAsync(root, "hash-object", "tracked.txt")).Trim();
        await GitAsync(root, "update-index", "--add", "--cacheinfo", $"160000,{gitlink},sub");

        var nested = await Read(root, "node_modules/pkg", ["node_modules/pkg/index.js"]);
        Assert.NotNull(nested);
        Assert.Equal(new[] { "node_modules/pkg/index.js" }, nested.Order());
        var linked = await Read(root, "sub", ["sub/.gitignore", "sub/dist"]);
        Assert.NotNull(linked);
        Assert.Equal(new[] { "sub/dist" }, linked.Order());
        var nestedInLinked = await Read(root, "sub/dist", ["sub/dist/out.js"]);
        Assert.NotNull(nestedInLinked);
        Assert.Equal(new[] { "sub/dist/out.js" }, nestedInLinked.Order());
    }

    [Theory]
    [InlineData("core.splitIndex", "true")]
    [InlineData("core.sparseCheckout", "true")]
    [InlineData("include.path", "external.cfg")]
    public async Task UnsupportedOrExternalMetadataDoesNotProduceDecoration(string key, string value)
    {
        var root = _temp.CreateSubdirectory("workspace").FullName;
        await GitAsync(root, "init", "-q");
        Write(root, ".gitignore", ".env\n");
        Write(root, ".env");
        await GitAsync(root, "config", "--local", key, value);
        Assert.Null(await Read(root, ".", [".env"]));
        Assert.True(File.Exists(Path.Combine(root, ".env")));
        Assert.False(File.Exists(Path.Combine(root, ".git", "index.lock")));
    }

    [Fact]
    public async Task ExternalGitMarkerIsNotFollowed()
    {
        var root = _temp.CreateSubdirectory("workspace").FullName;
        var external = _temp.CreateSubdirectory("other").FullName;
        await GitAsync(external, "init", "-q");
        Write(root, ".git", $"gitdir: {Path.Combine(external, ".git")}\n");
        Write(root, ".gitignore", ".env\n");
        Write(root, ".env");
        Assert.Null(await Read(root, ".", [".env"]));
    }

    [Fact]
    public async Task GitDiagnosticCapAppliesIndependentlyOfStrictUtf8Stdout()
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _temp.FullName };
        start.ArgumentList.Add("--definitely-not-a-libercode-git-option");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var strictUtf8 = new UTF8Encoding(false, true);
        var unbounded = await ProjectMachine.RunProcessAsync(start, null, deadline.Token, strictUtf8, 1024);
        Assert.NotEqual(0, unbounded.ExitCode);
        Assert.True(Encoding.UTF8.GetByteCount(unbounded.StdErr) > 16);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            ProjectMachine.RunProcessAsync(start, null, deadline.Token, strictUtf8, 1024, maximumGitErrorBytes: 16));
        Assert.Contains("16 bytes", error.Message, StringComparison.Ordinal);
        Assert.False(error.Message.Contains("--definitely-not", StringComparison.Ordinal));
    }

    private static Task<HashSet<string>?> Read(string root, string directory, string[] paths) =>
        LocalFileTreeIgnoredPaths.ReadAsync(root, Path.Combine(root, directory), paths, CancellationToken.None);

    private static byte[] IndexBytes(string root) => File.ReadAllBytes(Path.Combine(root, ".git", "index"));

    private static void Write(string root, string path, string contents = "fixture")
    {
        var fullPath = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, contents);
    }

    private static async Task<string> GitAsync(string root, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await ProjectMachine.RunProcessAsync(start, null, deadline.Token);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut;
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
