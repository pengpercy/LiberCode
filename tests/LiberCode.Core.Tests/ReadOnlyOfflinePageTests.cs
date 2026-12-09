using System.Net;
using System.Text.RegularExpressions;
using LiberCode.Core.Sync;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ReadOnlyOfflinePageTests
{
    [Theory]
    [InlineData(true, "en")]
    [InlineData(false, "zh-Hans")]
    public void OfflinePageReopensAsOnlyPlainTextWithoutExternalDependencies(bool english, string language)
    {
        const string body = "只公开这段文字\n<script>alert(1)</script></article><img src=https://fixture.invalid/pixel>\nhttps://fixture.invalid/";
        var page = ReadOnlyOfflinePage.RenderApprovedExcerpt(body, english);

        Assert.Contains($"<html lang=\"{language}\">", page);
        Assert.Contains("width=device-width, initial-scale=1", page);
        Assert.Contains("overflow-wrap: anywhere", page);
        Assert.Contains("color-scheme", page);
        Assert.Contains("default-src 'none'", page);
        Assert.DoesNotContain("<script", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<iframe", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<object", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<a ", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<form", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<link", page, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(body, WebUtility.HtmlDecode(Regex.Match(page, """<article[^>]*>(.*?)</article>""", RegexOptions.Singleline).Groups[1].Value));
        if (english) Assert.Contains("Revoking access in LiberCode does not remove copies", page);
        else Assert.Contains("撤销共享不会删除已经保存或转发的副本", WebUtility.HtmlDecode(page));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\0")]
    public void MissingOrMalformedExcerptIsNeverExported(string body)
        => Assert.Throws<ArgumentException>(() => ReadOnlyOfflinePage.RenderApprovedExcerpt(body, english: true));

    [Fact]
    public void OversizedExcerptIsRejectedRatherThanSilentlyTruncated()
        => Assert.Throws<ArgumentException>(() => ReadOnlyOfflinePage.RenderApprovedExcerpt(
            new string('x', ReadOnlyOfflinePage.MaximumExcerptLength + 1), english: true));
}
