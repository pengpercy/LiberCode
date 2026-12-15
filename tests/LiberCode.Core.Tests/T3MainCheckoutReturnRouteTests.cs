using System.Reflection;
using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3MainCheckoutReturnRouteTests
{
    // Frozen T3 15a3ce8d5633, BranchToolbar.logic.test.ts:142–170.
    [Theory]
    [InlineData("/repo", "/repo/.t3/worktrees/feature-a", "/repo", false)]
    [InlineData("/repo/packages/app", "/repo/.t3/worktrees/feature-a", "/repo", false)]
    [InlineData("/repo/packages/app", null, "/repo", true)]
    [InlineData("/repo/packages/app", "/repo/.t3/worktrees/feature-a", null, false)]
    [InlineData("/repo/packages/app", null, null, true)]
    public void ReusesMainCheckoutWithoutKeepingItAsSecondaryWorktree(
        string projectDirectory, string? activeWorktreePath, string? projectCheckoutRoot, bool staysInActiveCheckout)
    {
        var checkout = PlatformPath("/repo");
        // Lookup allows the identical executable fixture to build before the route resolver exists.
        var routeType = typeof(GitLocalBranchRename).Assembly.GetType("LiberCode.Core.Git.BranchCheckoutReturn");
        Assert.NotNull(routeType);
        var resolve = routeType.GetMethod("Resolve", BindingFlags.Public | BindingFlags.Static,
            null, [typeof(string), typeof(string), typeof(string), typeof(bool), typeof(string)], null);
        Assert.NotNull(resolve);

        var result = resolve.Invoke(null,
            [PlatformPath(projectDirectory), PlatformPath(activeWorktreePath), PlatformPath(projectCheckoutRoot), true, checkout]);
        Assert.NotNull(result);
        Assert.Equal(checkout, Assert.IsType<string>(Read(result, "CheckoutDirectory")));
        Assert.Null(Read(result, "NextWorktreePath"));
        Assert.True(Assert.IsType<bool>(Read(result, "ReuseExistingWorktree")));
        Assert.Equal(staysInActiveCheckout, Assert.IsType<bool>(Read(result, "StaysInActiveCheckout")));
    }

    private static object? Read(object result, string name)
    {
        var property = result.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(property);
        return property.GetValue(result);
    }

    // Keep exact frozen paths on Linux/macOS; use the same topology on Windows.
    private static string? PlatformPath(string? path) =>
        path is null || !OperatingSystem.IsWindows() ? path : "C:" + path.Replace('/', '\\');
}
