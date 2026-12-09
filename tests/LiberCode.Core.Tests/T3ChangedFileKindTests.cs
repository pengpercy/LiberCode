using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ChangedFileKindTests
{
    [Theory]
    [InlineData("src/contest.py", ChangedFileKind.Code)]
    [InlineData("test/fixtures/pr.json", ChangedFileKind.Mocks)]
    [InlineData("src/MockTransport.ts", ChangedFileKind.Mocks)]
    [InlineData("pnpm-lock.yaml", ChangedFileKind.Generated)]
    [InlineData("convex/_generated/api.d.ts", ChangedFileKind.Generated)]
    [InlineData("src/agent.eval.ts", ChangedFileKind.Tests)]
    [InlineData("__mocks__/Button.stories.tsx", ChangedFileKind.Mocks)]
    [InlineData("README.md", ChangedFileKind.Docs)]
    [InlineData(@"test\notes.json", ChangedFileKind.Code)]
    [InlineData("test/fixtures/packages.lock.json", ChangedFileKind.Generated)]
    [InlineData("src/Mockup.ts", ChangedFileKind.Code)]
    [InlineData("src/Latest.java", ChangedFileKind.Code)]
    [InlineData("src/FooTest.java", ChangedFileKind.Tests)]
    [InlineData("src/requirements-dev.txt", ChangedFileKind.Code)]
    public void UsesGitPathConventionsRatherThanFileIo(string path, ChangedFileKind expected) =>
        Assert.Equal(expected, ChangedFileClassifier.Classify(path));
}
