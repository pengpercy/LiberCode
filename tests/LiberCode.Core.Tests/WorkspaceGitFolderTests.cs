using System.Diagnostics;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WorkspaceGitFolderTests
{
    [Fact]
    public async Task SaveRechecksTheContainingFolderWithoutChangingAnUnrelatedNote()
    {
        var root = Directory.CreateTempSubdirectory("workspace-note-");
        try
        {
            var archive = root.CreateSubdirectory("archive");
            var notes = archive.CreateSubdirectory("notes");
            var path = Path.Combine(notes.FullName, "draft.txt");
            await File.WriteAllTextAsync(path, "original");
            var snapshot = await WorkspaceTextEdit.ReadAsync(path, notes.FullName);
            Assert.NotNull(snapshot);

            // Synthetic directory shape only. No Git repository, registration or control data.
            await File.WriteAllTextAsync(Path.Combine(archive.FullName, "HEAD"), "fixture");
            archive.CreateSubdirectory("objects");
            notes.CreateSubdirectory(".git");
            var result = await WorkspaceTextEdit.SaveAsync(snapshot!, "user draft");
            Assert.NotEqual(WorkspaceTextSaveOutcome.Saved, result);
            Assert.Equal("original", await File.ReadAllTextAsync(path));
            Assert.Single(notes.EnumerateFiles());
            Assert.Null(await WorkspaceTextEdit.ReadAsync(path, root.FullName));
            Assert.Null(await WorkspaceTextEdit.ReadAsync(path, notes.FullName));
            Assert.Equal(WorkspaceTextCreateStatus.Unavailable,
                (await WorkspaceTextCreate.CreateAsync(notes.FullName, "second.txt", "user draft")).Status);
            Assert.False(File.Exists(Path.Combine(notes.FullName, "second.txt")));

            var sibling = Path.Combine(root.FullName, "ordinary.txt");
            await File.WriteAllTextAsync(sibling, "original");
            var good = await WorkspaceTextEdit.ReadAsync(sibling, root.FullName);
            Assert.NotNull(good);
            Assert.Equal(WorkspaceTextSaveOutcome.Saved, await WorkspaceTextEdit.SaveAsync(good!, "new note"));
            Assert.Equal("new note", await File.ReadAllTextAsync(sibling));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task CreationRejectsControlNamesBeforeCreatingAnyParentButAllowsOrdinarySiblings()
    {
        var root = Directory.CreateTempSubdirectory("workspace-creation-names-");
        try
        {
            foreach (var part in new[] { ".git", ".GIT", ".gıt", ".git. ", "GIT~1" })
            {
                var blocked = await WorkspaceTextCreate.CreateAsync(root.FullName, $"notes/{part}/note.txt", "note");
                Assert.Equal(WorkspaceTextCreateStatus.Unavailable, blocked.Status);
                Assert.Empty(root.EnumerateFileSystemInfos());
            }

            foreach (var relative in new[] { ".github/note.txt", ".gitignore", "vendor/lib.git/readme.txt" })
            {
                var allowed = await WorkspaceTextCreate.CreateAsync(root.FullName, relative, "note");
                Assert.Equal(WorkspaceTextCreateStatus.Created, allowed.Status);
                Assert.Equal("note", await File.ReadAllTextAsync(allowed.Path!));
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task OrdinaryNotesNamedLikeGitEntriesAreStillEditable()
    {
        var root = Directory.CreateTempSubdirectory("workspace-sibling-notes-");
        try
        {
            foreach (var name in new[] { "HEAD", "refs", "objects" })
                await File.WriteAllTextAsync(Path.Combine(root.FullName, name), "chapter");
            var path = Path.Combine(root.FullName, "refs");
            var note = await WorkspaceTextEdit.ReadAsync(path, root.FullName);
            Assert.NotNull(note);
            Assert.Equal(WorkspaceTextSaveOutcome.Saved, await WorkspaceTextEdit.SaveAsync(note!, "index"));
            Assert.Equal("index", await File.ReadAllTextAsync(path));
            var sibling = await WorkspaceTextCreate.CreateAsync(root.FullName, "chapter/note.txt", "sibling");
            Assert.Equal(WorkspaceTextCreateStatus.Created, sibling.Status);
            Assert.Equal("sibling", await File.ReadAllTextAsync(sibling.Path!));

            var docs = root.CreateSubdirectory("ordinary-directories");
            docs.CreateSubdirectory("HEAD");
            docs.CreateSubdirectory("refs");
            var ordinary = Path.Combine(docs.FullName, "note.txt");
            await File.WriteAllTextAsync(ordinary, "before");
            var editable = await WorkspaceTextEdit.ReadAsync(ordinary, docs.FullName);
            Assert.NotNull(editable);
            Assert.Equal(WorkspaceTextSaveOutcome.Saved, await WorkspaceTextEdit.SaveAsync(editable!, "after"));
            Assert.Equal("after", await File.ReadAllTextAsync(ordinary));
            var second = await WorkspaceTextCreate.CreateAsync(docs.FullName, "chapter/second.txt", "second");
            Assert.Equal(WorkspaceTextCreateStatus.Created, second.Status);
            Assert.Equal("second", await File.ReadAllTextAsync(second.Path!));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task RegisteredNestedCheckoutCanCreateAndEditOrdinaryText()
    {
        var root = Directory.CreateTempSubdirectory("workspace-nested-notes-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        try
        {
            var seed = Path.Combine(root.FullName, "seed");
            var bare = Path.Combine(root.FullName, "fixture.git");
            var checkout = Path.Combine(bare, "projects", "notes");
            await Git(root.FullName, "init", "--template=", "-qb", "main", seed);
            await Git(seed, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "commit", "--allow-empty", "-qm", "isolated fixture");
            await Git(root.FullName, "clone", "--template=", "--bare", "--no-local", "-q", "--", seed, bare);
            await Git(bare, "worktree", "add", "-q", "--detach", checkout, "HEAD");
            var created = await WorkspaceTextCreate.CreateAsync(checkout, "docs/note.txt", "one", token);
            Assert.Equal(WorkspaceTextCreateStatus.Created, created.Status);
            var path = Path.Combine(checkout, "docs", "note.txt");
            Assert.Equal(path, created.Path);
            var note = await WorkspaceTextEdit.ReadAsync(path, checkout, token);
            Assert.NotNull(note);
            Assert.Equal(WorkspaceTextSaveOutcome.Saved, await WorkspaceTextEdit.SaveAsync(note!, "two", token));
            Assert.Equal("two", await File.ReadAllTextAsync(path, token));
            var unregistered = Directory.CreateDirectory(Path.Combine(bare, "projects", "other"));
            var refused = await WorkspaceTextCreate.CreateAsync(unregistered.FullName, "note.txt", "test", token);
            Assert.Equal(WorkspaceTextCreateStatus.Unavailable, refused.Status);
            Assert.Empty(unregistered.EnumerateFileSystemInfos());
        }
        finally { root.Delete(recursive: true); }

        async Task Git(string directory, params string[] args)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = directory };
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["GIT_ALLOW_PROTOCOL"] = "file";
            start.Environment["GIT_TERMINAL_PROMPT"] = "0";
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("core.hooksPath=" + Path.Combine(root.FullName, "no-hooks"));
            foreach (var arg in args) start.ArgumentList.Add(arg);
            var result = await ProjectMachine.RunProcessAsync(start, null, token);
            Assert.True(result.ExitCode == 0, result.StdErr);
        }
    }
}
