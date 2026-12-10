using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3WorkspaceBasenameReferenceTests
{
    [Fact]
    public void SelectsExactFilenameFromRecordedReferencesBeforeSimilarName()
    {
        InlineFileReference similar = new("ChatView.test.tsx", "/fixture/apps/web/src/components/ChatView.test.tsx", null, "", "");
        InlineFileReference exact = new("ChatView.tsx", "/fixture/apps/web/src/components/ChatView.tsx", null, "", "");
        var item = new TurnActivityItem("activity", ActivityKind.FileEdit, "ChatView.tsx", "", "");

        Assert.Same(exact, TimelineToolOutput.MatchReferencedFile(item, [similar, exact]));
        Assert.Null(TimelineToolOutput.MatchReferencedFile(item, [similar]));
    }
}
