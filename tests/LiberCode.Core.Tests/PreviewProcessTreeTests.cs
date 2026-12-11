using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PreviewProcessTreeTests
{
    [Fact]
    public void OlderChildAndItsSubtreeAreNotOwnedByTheNewParent()
    {
        var snapshot = new LocalPreviewPorts.ProcessStamp[]
        {
            new(new(20, 5000), 1),
            new(new(21, 4000), 20),
            new(new(22, 5100), 20),
            new(new(23, 5200), 21)
        };
        var root = snapshot[0].Identity;
        LocalPreviewPorts.ProcessStamp? Read(int pid) => snapshot.FirstOrDefault(row => row.Identity.Pid == pid);
        int[] Children(int pid) => snapshot.Where(row => row.Parent == pid).Select(row => row.Identity.Pid).ToArray();
        Assert.Equal(new[] { 20, 22 }, LocalPreviewPorts.ReadTreeFromSnapshot(root, Read, Children, default).Select(row => row.Pid));
        Assert.False(LocalPreviewPorts.BelongsToOwner(snapshot[3].Identity, root, Read, default));
        Assert.True(LocalPreviewPorts.BelongsToOwner(snapshot[2].Identity, root, Read, default));
    }

    [Fact]
    public void MissingRootSelectsNothingButEqualStartTicksRemainValid()
    {
        var snapshot = new LocalPreviewPorts.ProcessStamp[] { new(new(10, 1000), 1), new(new(11, 1100), 10) };
        LocalPreviewPorts.ProcessStamp? Read(int pid) => snapshot.FirstOrDefault(row => row.Identity.Pid == pid);
        int[] Children(int pid) => snapshot.Where(row => row.Parent == pid).Select(row => row.Identity.Pid).ToArray();
        Assert.Empty(LocalPreviewPorts.ReadTreeFromSnapshot(new(99, 0), Read, Children, default));
        snapshot[1] = new(new(11, 1000), 10);
        var root = snapshot[0].Identity;
        Assert.Equal(new[] { 10, 11 }, LocalPreviewPorts.ReadTreeFromSnapshot(root, Read, Children, default).Select(row => row.Pid));
        Assert.True(LocalPreviewPorts.BelongsToOwner(snapshot[1].Identity, root, Read, default));
    }
}
