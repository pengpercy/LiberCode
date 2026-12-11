using System.Text.Json;
using LiberCode.Contracts;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

// Corresponds to T3 CodexTurnTokenUsage: total is thread-wide, last is one
// response. Only evidence of the admitted native turn may contribute here.
internal sealed class CodexTokenAccounting(string threadId, string turnId)
{
    private CodexTokenCounts? total;
    private CodexTokenCounts? last;
    private CodexTokenCounts? observed;
    private long? window;
    private bool hasSubagents;

    public void ObserveSubagent() => hasSubagents = true;

    public void Observe(JsonElement frame)
    {
        if (frame.Text("method") != "thread/tokenUsage/updated" ||
            frame.Field("id").ValueKind != JsonValueKind.Undefined) return;
        var body = frame.Field("params");
        if (body.Text("threadId") != threadId || body.Text("turnId") != turnId) return;

        var usage = body.Field("tokenUsage");
        var nextTotal = Read(usage.Field("total"));
        var response = Read(usage.Field("last"));
        if (response == Empty && nextTotal == Empty) return;
        var reportedWindow = ReadCount(usage, "modelContextWindow");
        // Deduplicate counters independently of an explicit capacity correction.
        if (total is { } previous && previous != Empty && nextTotal == previous && response == last)
        {
            if (reportedWindow is > 0) window = reportedWindow;
            return;
        }
        var delta = total is { } prior && nextTotal != Empty && !CountersReset(prior, nextTotal)
            ? new CodexTokenCounts(
                Delta(prior.Input, nextTotal.Input, response.Input),
                Delta(prior.CachedInput, nextTotal.CachedInput, response.CachedInput),
                Delta(prior.Output, nextTotal.Output, response.Output),
                Delta(prior.ReasoningOutput, nextTotal.ReasoningOutput, response.ReasoningOutput),
                Delta(prior.CacheWriteInput, nextTotal.CacheWriteInput, response.CacheWriteInput))
            // The first notification may arrive after resume. The historical
            // cumulative total is not the cost of this turn.
            : response;
        observed = observed is { } sum ? new(
            Sum(sum.Input, delta.Input), Sum(sum.CachedInput, delta.CachedInput), Sum(sum.Output, delta.Output),
            Sum(sum.ReasoningOutput, delta.ReasoningOutput), Sum(sum.CacheWriteInput, delta.CacheWriteInput))
            : delta;
        total = nextTotal;
        last = response;
        window = reportedWindow is > 0 ? reportedWindow : null;
    }

    public CodexTurnUsage? Report(bool completed) => observed is { } measured
        ? new(measured with
        {
            CachedInput = Bound(measured.CachedInput, measured.Input),
            ReasoningOutput = Bound(measured.ReasoningOutput, measured.Output),
            CacheWriteInput = Bound(measured.CacheWriteInput, measured.Input)
        }, last!, total!, window, completed, hasSubagents) : null;

    private static readonly CodexTokenCounts Empty = new(null, null, null, null);
    private static CodexTokenCounts Read(JsonElement obj)
    {
        var input = ReadCount(obj, "inputTokens");
        var output = ReadCount(obj, "outputTokens");
        return new(input, Bound(ReadCount(obj, "cachedInputTokens"), input), output,
            Bound(ReadCount(obj, "reasoningOutputTokens"), output), Bound(ReadCount(obj, "cacheWriteInputTokens"), input));
    }

    private static long? ReadCount(JsonElement body, string name)
    {
        var v = body.Field(name);
        return v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var value) && value >= 0 ? value : null;
    }

    private static bool CountersReset(CodexTokenCounts previous, CodexTokenCounts current) =>
        current.Input < previous.Input || current.CachedInput < previous.CachedInput ||
        current.Output < previous.Output || current.ReasoningOutput < previous.ReasoningOutput ||
        current.CacheWriteInput < previous.CacheWriteInput;

    private static long? Bound(long? value, long? parent) => value > parent ? null : value;
    private static long? Delta(long? prev, long? next, long? fallback) =>
        prev is { } before && next is { } after && after >= before ? after - before : fallback;
    private static long? Sum(long? a, long? b) =>
        a is { } first && b is { } second && first <= long.MaxValue - second ? first + second : null;
}
