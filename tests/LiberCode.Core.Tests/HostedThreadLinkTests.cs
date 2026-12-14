using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class HostedThreadLinkTests
{
    [Fact]
    public void ReadsOnlyABareThreadPathOnTheHostedApp()
    {
        Assert.True(NativeThreadLinks.ParseHosted("https://app.t3.codes/threads/env-1/thread-1") is
            { Environment: "env-1", ThreadId: "thread-1", Hosted: true });
        Assert.True(NativeThreadLinks.ParseHosted("https://app.t3.codes/threads/env.1/task.foo") is
            { Environment: "env.1", ThreadId: "task.foo", Hosted: true });
        Assert.Null(NativeThreadLinks.ParseHosted("https://app.t3.codes/threads/local/task."));
        Assert.Null(NativeThreadLinks.ParseHosted("https://app.t3.codes/threads/env-1/thread-1?prompt=go"));
        Assert.Null(NativeThreadLinks.ParseHosted("https://app.t3.codes/threads/env-1/thread-1/extra"));
        Assert.Null(NativeThreadLinks.ParseHosted("https://app.t3.codes/threads/env-1"));
        Assert.Null(NativeThreadLinks.ParseHosted("https://app.t3.codes/env-1/thread-1"));
        Assert.Null(NativeThreadLinks.ParseHosted("https://evil.test/threads/env-1/thread-1"));
    }

    [Fact]
    public void HostedIdsDecodeOnceWithNoSecondaryCandidate()
    {
        var link = Assert.IsType<NativeThreadLink>(NativeThreadLinks.ParseHosted("https://app.t3.codes/threads/local/task%253A1"));
        Assert.Equal(["task%3A1"], NativeThreadLinks.LocalCandidates(link));
        Assert.Null(NativeThreadLinks.FormatResolved(link, "task:1", "Wrong"));
        var copy = Assert.IsType<string>(NativeThreadLinks.FormatResolved(link, "task%3A1", "Literal"));
        Assert.True(TranscriptMarkdown.TryReadInlineLink(copy, 0, out var token));
        Assert.Equal(link, NativeThreadLinks.ParseHosted(token.Destination));
        Assert.Equal("话题", NativeThreadLinks.ParseHosted("https://app.t3.codes/threads/local/%E8%AF%9D%E9%A2%98")?.ThreadId);
        Assert.Empty(NativeThreadLinks.LocalCandidates(Assert.IsType<NativeThreadLink>(
            NativeThreadLinks.ParseHosted("https://app.t3.codes/threads/there/target"))));
        Assert.Null(NativeThreadLinks.Parse("https://app.t3.codes/threads/local/target"));
    }

    [Fact]
    public void RejectsOtherOriginsAndAmbiguousOrMalformedPathsBeforeNormalization()
    {
        foreach (var href in new[]
        {
            "https://app.t3.codes:443/threads/local/task", "https://user@app.t3.codes/threads/local/task",
            "https://app.t3.codes.evil.test/threads/local/task", "http://app.t3.codes/threads/local/task",
            "https://app.t3.codes/threads/local/task#hi", "https://app.t3.codes/threads/local/task?",
            "https://app.t3.codes/threads/local/../local/task", "https://app.t3.codes/threads//task",
            "https://app.t3.codes/threads/local/%FF", "https://app.t3.codes/threads/local/%00",
            "https://app.t3.codes/threads/local/%", "https://app.t3.codes/threads/local/%2Ftask",
            "https://app.t3.codes/threads/local/%2E%2E", "https://app.t3.codes/threads/local/%3Fprompt",
            "https://app.t3.codes/threads/local/" + new string('a', 513)
        }) Assert.Null(NativeThreadLinks.ParseHosted(href));
    }

    [Fact]
    public void BareTokenDoesNotPromoteRedirectTargetsEscapesOrDanglingQueries()
    {
        const string href = "https://app.t3.codes/threads/local/task.foo";
        const string redirect = "https://example.invalid/path?next=";
        Assert.False(NativeThreadLinks.TryReadHostedUrl(redirect + href, redirect.Length, out _, out _));
        Assert.True(NativeThreadLinks.TryReadHostedUrl(href + "?", 0, out var query, out _));
        Assert.Null(query);
        Assert.True(NativeThreadLinks.TryReadHostedUrl("\\<" + href + ">", 1, out var escaped, out _));
        Assert.Null(escaped);
        Assert.True(NativeThreadLinks.TryReadHostedUrl(href + ".", 0, out var prose, out var end));
        Assert.Equal("task.foo", prose?.ThreadId);
        Assert.Equal(href.Length, end);
    }
}
