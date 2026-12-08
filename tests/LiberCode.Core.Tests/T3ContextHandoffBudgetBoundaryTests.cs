using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ContextHandoffBudgetBoundaryTests
{
    [Fact]
    public void ManyVisibleItemsAreBoundedAsRawUtf8RatherThanAsAnEscapedJsonFrame()
    {
        const string mixed = "\u0000\\\"🧪界";
        var unit = string.Concat(Enumerable.Repeat(mixed, 15));
        var turns = Enumerable.Range(0, 500).Select(i => Turn($"entry-{i:D3}", unit)).ToArray();
        var plan = ProviderHandoffPlanner.Plan(turns, "synthetic-scope", checkpoint: null);
        var text = Assert.IsType<string>(plan.Context);

        Assert.Equal("full_thread_summary", plan.Strategy);
        Assert.Null(plan.NativeSessionId);
        Assert.InRange(new UTF8Encoding(false, true).GetByteCount(text), 1, 16_000);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(text).Length > 16_000);
        Assert.Contains("Earlier visible turns omitted", text, StringComparison.Ordinal);
        Assert.DoesNotContain("entry-000", text, StringComparison.Ordinal);
        Assert.Contains("entry-498", text, StringComparison.Ordinal);
        Assert.Contains("entry-499", text, StringComparison.Ordinal);
        Assert.EndsWith(unit, text, StringComparison.Ordinal);
    }

    [Fact]
    public void ShortDemandRetainsExactIndentationAndMultilingualVisibleContent()
    {
        const string question = "Preserve every line.\n\n  And this indentation.\n";
        const string answer = "Partial work: 日本語 🧪 مرحبا\n";
        var turn = Turn(question, answer);
        var text = Assert.IsType<string>(ProviderHandoffPlanner.Plan([turn], "synthetic-scope", null).Context);
        Assert.Contains("User:\n" + question, text, StringComparison.Ordinal);
        Assert.EndsWith(answer, text, StringComparison.Ordinal);
        Assert.DoesNotContain("omitted to fit", text, StringComparison.Ordinal);
    }

    private static ChatTurnRecord Turn(string user, string assistant) =>
        new("fixture", user, assistant, "Fixture Provider", "fixture-model", "", "", [], []);
}
