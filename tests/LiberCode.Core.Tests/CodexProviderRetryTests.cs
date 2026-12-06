using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexProviderRetryTests
{
    [Fact]
    public void KeepsNativeProgressAndTerminalDetailWithoutFakingExhaustion()
    {
        var tracker = new CodexProviderRetry();
        var now = new DateTimeOffset(2026, 12, 6, 16, 15, 0, TimeSpan.Zero);
        var start = tracker.Observe(Parse("""{"willRetry":true,"error":{"message":"Reconnecting... 1/5","additionalDetails":"stream lost"}}"""), now);
        var third = tracker.Observe(Parse("""{"willRetry":true,"error":{"message":"Reconnecting... 3/5"}}"""), now.AddSeconds(2));
        Assert.Equal(1, start!.Attempt);
        Assert.Equal(3, third!.Attempt);
        Assert.Equal(5, third.MaxAttempts);
        Assert.Equal(now, third.StartedAt);
        Assert.Null(tracker.Observe(Parse("""{"willRetry":false,"error":{"message":"failed","additionalDetails":"503 Unable to connect"}}"""), now.AddSeconds(3)));
        var failed = tracker.Fail(Parse("""{"message":"generic fallback"}"""));
        Assert.Equal("503 Unable to connect", failed!.Detail);
        Assert.Equal(3, failed.Attempt);
        Assert.Equal(5, failed.MaxAttempts);
        Assert.Equal("completion explanation", tracker.Fail(Parse("""{"additionalDetails":"completion explanation"}"""))!.Detail);
    }

    [Fact]
    public void CountlessWaitingDoesNotRetainOldMaximumOrStoreCommonCredentials()
    {
        var tracker = new CodexProviderRetry();
        var now = DateTimeOffset.UtcNow;
        Assert.Null(tracker.Observe(Parse("""{"willRetry":false,"error":{"message":"no retries"}}"""), now));
        Assert.Null(tracker.Fail(default));
        tracker.Observe(Parse("""{"willRetry":true,"error":{"message":"Reconnecting... 5/5"}}"""), now);
        var waiting = tracker.Observe(Parse("""{"willRetry":true,"error":{"message":"waiting for network","additionalDetails":"503\nhttps://user:secret@proxy.invalid Bearer abcd api_key=123"}}"""), now);
        Assert.Equal(6, waiting!.Attempt);
        Assert.Null(waiting.MaxAttempts);
        Assert.Equal("503\nhttps://[redacted]proxy.invalid Bearer [redacted] api_key=[redacted]", waiting.Detail);
    }

    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
