using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AssistantMarkdownProseDirectionTests
{
    [Theory]
    [InlineData("תתקן את זה:\n```ts\nexport function useCheckout(props: CheckoutProps) {\n  return props.items.length;\n}\n```\nותריץ שוב")]
    [InlineData("לערוך את `apps/web/src/chat.tsx` או להשאיר `useMemo`?")]
    public void FrozenHebrewCaseExcludesCodeFromDirection(string source)
        => Assert.Equal(ProseDirection.RightToLeft, TranscriptMarkdown.ResolveProseDirection(source));

    [Fact]
    public void CodeOnlyHasNoDirectionAndEnglishNeighborDoes()
    {
        Assert.Null(TranscriptMarkdown.ResolveProseDirection("```ts\nexport const value = 1;\n```"));
        Assert.Equal(ProseDirection.LeftToRight, TranscriptMarkdown.ResolveProseDirection("A final English reply."));
    }

    [Fact]
    public void ManyUnmatchedInlineRunsLeaveDirectionUnchanged()
    {
        var source = "Plain text " + string.Join(" ", Enumerable.Range(1, 32).Select(width => new string('`', width)));
        Assert.Null(TranscriptMarkdown.ResolveProseDirection(source));
    }
}
