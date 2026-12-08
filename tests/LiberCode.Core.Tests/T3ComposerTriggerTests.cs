using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ComposerTriggerTests
{
    [Theory] // Frozen packages/shared/src/composerTrigger.test.ts:27.
    [InlineData("@src", '@', "src")]
    [InlineData("#123", '#', "123")]
    [InlineData("$review", '$', "review")]
    [InlineData("/model", '/', "model")]
    public void CompletesAfterUnicodeSpace(string token, char kind, string query)
    {
        const string prefix = "日本語\u3000";
        var text = prefix + token;
        Assert.Equal(new ComposerTrigger(kind, query, prefix.Length, text.Length),
            ComposerTriggerDetection.Detect(text, text.Length));
    }

    [Theory] // T3 :45, :70, :87, :104.
    [InlineData("Run /tmp/build.sh")]
    [InlineData("/etc/hosts")]
    [InlineData("https://example.com/review")]
    [InlineData("# Heading")]
    [InlineData("https://example.com/#123")]
    [InlineData("budget $9.99")]
    [InlineData("budget $20k")]
    public void KeepsPathsUrlsHeadingsAndMoneyOutOfMenus(string text) =>
        Assert.Null(ComposerTriggerDetection.Detect(text, text.Length));

    [Theory] // T3 :52, :61, :74, :94, :108.
    [InlineData("/model", 6, '/', "model", 0)]
    [InlineData("Use /review", 11, '/', "review", 4)]
    [InlineData("Compare #8737", 13, '#', "8737", 8)]
    [InlineData("Compare (#8737), now", 14, '#', "8737", 9)]
    [InlineData("Use $review", 11, '$', "review", 4)]
    [InlineData("$", 1, '$', "", 0)]
    public void ProvidesExactNativeTriggerOffsets(string text, int caret, char kind, string query, int start) =>
        Assert.Equal(new ComposerTrigger(kind, query, start, caret), ComposerTriggerDetection.Detect(text, caret));

    [Fact]
    public void ChecksTheSlashWordBeyondTheCaret()
    {
        Assert.Null(ComposerTriggerDetection.Detect("Run /tmp/build.sh", 8));
        Assert.Equal(new ComposerTrigger('/', "model", 4, 10), ComposerTriggerDetection.Detect("Use /model now", 10));
    }

    [Theory] // T3 :117/:123/:129.
    [InlineData("docs/My File (draft).md", "[My File (draft).md](docs/My%20File%20%28draft%29.md)", "My File (draft).md")]
    [InlineData(@"C:\repo\src\index.ts", "[index.ts](C:%5Crepo%5Csrc%5Cindex.ts)", "index.ts")]
    [InlineData("pkg/__init__.py", @"[\_\_init\_\_.py](pkg/__init__.py)", "__init__.py")]
    public void SerializerRetainsExactPathsAndVisibleLabel(string path, string expected, string label)
    {
        Assert.Equal(expected, ComposerFileLink.Serialize(path));
        Assert.Equal(label, ComposerInlineTokens.FileLinksToPlainText(expected));
    }

    [Theory] // T3 :138 and :146.
    [InlineData("/side", "")]
    [InlineData("  /SIDE  why does this fail?\nline two ", "why does this fail?\nline two")]
    [InlineData("/btw check @src/a.ts", "check @src/a.ts")]
    [InlineData("/side\n    if ready:\n        print(\"go\")\n", "    if ready:\n        print(\"go\")")]
    [InlineData("/btw \n\n  retries: 3\n  timeout: 30", "  retries: 3\n  timeout: 30")]
    public void DecodesSideCommandWithoutDestroyingIndentation(string source, string expected)
    {
        Assert.True(ComposerTriggerDetection.TryParseSideChat(source, out var prompt));
        Assert.Equal(expected, prompt);
    }

    [Theory]
    [InlineData("/side-path tests")]
    [InlineData("/side/tests")]
    [InlineData("Try /side later")]
    public void DoesNotCaptureUnrelatedCommandsAndProse(string source) =>
        Assert.False(ComposerTriggerDetection.TryParseSideChat(source, out _));
}
