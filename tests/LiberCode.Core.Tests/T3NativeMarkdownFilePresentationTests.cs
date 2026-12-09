using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeMarkdownFilePresentationTests
{
    // Frozen T3 apps/mobile/src/lib/markdownLinks.test.ts:8,:20, shared
    // presentation only. Classifying literal strings does not open or grant a path.
    [Theory]
    [InlineData("file:///Users/julius/project/src/main.ts#L42C7", "/Users/julius/project/src/main.ts", 42, 7, "main.ts · L42:C7")]
    [InlineData("apps/mobile/src/index.ts:10", "apps/mobile/src/index.ts", 10, null, "index.ts · L10")]
    [InlineData("AGENTS.md", "AGENTS.md", null, null, "AGENTS.md")]
    [InlineData("package.json", "package.json", null, null, "package.json")]
    public void LexicalFilePositionAndExistingNameLabelComposeWithoutOpeningAnything(
        string input, string path, int? line, int? column, string label)
    {
        var position = Assert.IsType<MarkdownFilePosition>(MarkdownFileLinks.Parse(input));
        Assert.Equal(new MarkdownFilePosition(path, line, column), position);
        Assert.Equal(label, MarkdownFileLinks.FileLinkLabel(position));
    }
}
