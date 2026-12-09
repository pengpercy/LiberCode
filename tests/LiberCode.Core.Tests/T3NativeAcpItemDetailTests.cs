using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeAcpItemDetailTests
{
    // T3 15a3ce8 client-runtime work-log/itemDetail.test.ts:313; :304 adjacent preservation.
    [Fact]
    public void ExplicitTextContentPreservesOrderAndLargeNumericLiteral()
    {
        const string notification = """
            {"method":"session/update","params":{"sessionId":"fixture-session","update":{
              "sessionUpdate":"tool_call_update","toolCallId":"recorded-fixture","kind":"execute","status":"completed",
              "content":[{"type":"content","content":{"type":"text","text":"Synthetic first line."}},
                         {"type":"content","content":{"type":"text","text":"{\"id\":1234567890123456789,\"label\":\"fixture\"}"}}]
            }}}
            """;
        var projection = Assert.IsType<ProviderStreamEvent>(AcpClientDriver.ParseAcpNotificationLine(notification));
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, projection.Kind);
        Assert.Equal("Synthetic first line.\n{\"id\":1234567890123456789,\"label\":\"fixture\"}", projection.Detail);
    }
}
