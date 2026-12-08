using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AppLinkClassificationTests
{
    [Fact] // T3 appLinks.test.ts:6–12; classification is not permission to launch.
    public void RecognizesCustomApplicationSchemesButDoesNotAdmitThemToBrowserHandoff()
    {
        foreach (var raw in new[] { "obsidian://open?vault=vault&file=Note", "t3-thread://v2/env/thread", "mailto:a@example.com" })
        {
            Assert.Equal(AppLinkKind.ExternalAppCandidate, AppLinkClassifier.Classify(raw));
            Assert.False(ChatWebUrls.TryCreate(raw, out _));
            Assert.False(ChatWebUrls.TryReadBare(raw, 0, out _, out _));
        }
    }

    [Fact] // T3 appLinks.test.ts:14–31; HTTP(S) uses an independent browser-only route.
    public void BrowserUrlsAndNonUrlsNeverBecomeExternalApplicationCandidates()
    {
        var cases = new (string Input, AppLinkKind Kind)[]
        {
            ("https://example.com", AppLinkKind.BrowserWeb),
            ("http://example.com", AppLinkKind.BrowserWeb),
            ("javascript:alert(1)", AppLinkKind.BrowserInternal),
            ("JavaScript:alert(1)", AppLinkKind.BrowserInternal),
            ("data:text/html,x", AppLinkKind.BrowserInternal),
            ("file:///etc/passwd", AppLinkKind.BrowserInternal),
            ("blob:https://example.com/id", AppLinkKind.BrowserInternal),
            ("about:blank", AppLinkKind.BrowserInternal),
            ("view-source:https://example.com", AppLinkKind.BrowserInternal),
            ("chrome://settings", AppLinkKind.BrowserInternal),
            ("filesystem:https://example.com/temporary/a", AppLinkKind.BrowserInternal),
            ("not a url", AppLinkKind.Invalid),
            ("devtools://devtools/bundled", AppLinkKind.BrowserInternal),
            ("/home/example/path", AppLinkKind.Invalid),
        };
        foreach (var (raw, expected) in cases)
        {
            Assert.Equal(expected, AppLinkClassifier.Classify(raw));
            Assert.Equal(expected == AppLinkKind.BrowserWeb, ChatWebUrls.TryCreate(raw, out var web));
            if (web is not null) Assert.Equal("example.com", web.Host);
        }
    }
}
