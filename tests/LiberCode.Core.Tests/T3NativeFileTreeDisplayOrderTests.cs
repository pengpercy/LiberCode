using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeFileTreeDisplayOrderTests
{
    // Frozen T3 apps/mobile-nitro/src/features/files/fileTree.test.ts:6.
    [Fact]
    public void DirectoriesComeFirstAndNamesSortCaseInsensitivelyWithNumericRuns()
    {
        (string Name, bool Directory)[] rows =
        [
            ("file10.ts", false), ("z2", true), ("alpha.txt", false),
            ("z10", true), ("File2.ts", false), ("Assets", true),
        ];
        Array.Sort(rows, (a, b) => FileTreeDisplayOrder.Compare(a.Name, a.Directory, b.Name, b.Directory));
        Assert.Equal(new[] { "Assets", "z2", "z10", "alpha.txt", "File2.ts", "file10.ts" },
            rows.Select(row => row.Name).ToArray());
    }
    [Fact]
    public void FrozenTopLevelAndNestedDisplayOrderArePreserved()
    {
        (string Name, bool Directory)[] root = [("README.md", false), ("src", true), ("assets", true), (".gitignore", false)];
        Array.Sort(root, (a, b) => FileTreeDisplayOrder.Compare(a.Name, a.Directory, b.Name, b.Directory));
        Assert.Equal(new[] { "assets", "src", ".gitignore", "README.md" }, root.Select(row => row.Name).ToArray());

        string[] children = ["b.ts", "a.ts"];
        Array.Sort(children, (a, b) => FileTreeDisplayOrder.Compare(a, false, b, false));
        Assert.Equal(new[] { "a.ts", "b.ts" }, children);
    }
}
