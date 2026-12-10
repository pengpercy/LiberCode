using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WorkspaceTextEditTests
{
    [Fact]
    public async Task WorkspaceSaveLeavesReadOnlyTextUnchangedAndAllowsRetryAfterRestoringAccess()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-workspace-readonly-");
        var path = Path.Combine(folder.FullName, "file.txt");
        try
        {
            await File.WriteAllTextAsync(path, "current contents");
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
            var snapshot = await WorkspaceTextEdit.ReadAsync(path, folder.FullName);
            Assert.NotNull(snapshot);
            var refused = await WorkspaceTextEdit.SaveAsync(snapshot!, "user draft");
            Assert.Equal(WorkspaceTextSaveOutcome.Unavailable, refused);
            Assert.Equal("current contents", await File.ReadAllTextAsync(path));
            Assert.Single(folder.EnumerateFiles());

            File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
            var saved = await WorkspaceTextEdit.SaveAsync(snapshot!, "user draft");
            Assert.Equal(WorkspaceTextSaveOutcome.Saved, saved);
            Assert.Equal("user draft", await File.ReadAllTextAsync(path));
        }
        finally
        {
            if (File.Exists(path)) File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
            folder.Delete(recursive: true);
        }
    }
}
