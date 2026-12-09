using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ServerBrowserPassiveProjectionTests
{
    [Fact]
    public void NativeTextPreviewDoesNotProjectFormAttributesOrFrameMarkup()
    {
        const string html = """
            <p>Account label</p><input value="fixture-username" aria-label="fixture-aria">
            <input type="password" value="fixture-password" placeholder="fixture-placeholder">
            <iframe srcdoc="<input type=password value=fixture-child>">fixture-fallback</iframe>
            <script>const value = "fixture-script";</script>
            <p>Plain visible text</p>
            """;

        var text = InertPreviewText.Extract(html, html: true);

        Assert.Contains("Account label", text, StringComparison.Ordinal);
        Assert.Contains("Plain visible text", text, StringComparison.Ordinal);
        Assert.DoesNotContain("fixture-", text, StringComparison.Ordinal);
        // Unlike an accessibility tree, this surface has no form values or refs.
    }

    [Fact]
    public void NativeTextPreviewKeepsLiteralLabelsAndNeverProjectsHrefAttributes()
    {
        const string html = """
            <p><a href="data:text/plain;charset=&quot;a,b&quot;,fixture-payload">Download</a></p>
            <p><a href="da&#9;ta:text/plain,fixture-tabbed">Resource</a></p>
            <p><a href="https://example.invalid/data:report,fixture-url">data:text/plain,label</a></p>
            """;

        var text = InertPreviewText.Extract(html, html: true);

        Assert.Contains("Download", text, StringComparison.Ordinal);
        Assert.Contains("Resource", text, StringComparison.Ordinal);
        Assert.Contains("data:text/plain,label", text, StringComparison.Ordinal);
        Assert.DoesNotContain("fixture-", text, StringComparison.Ordinal);
        Assert.DoesNotContain("charset", text, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectedDataAddressHasNoValidatedAddressOrDisplayLabel()
    {
        const string address = "data:text/plain;charset=\"a,b\",fixture-payload";

        var interpretation = PreviewAddressPolicy.Interpret(address);

        Assert.Equal("data:", interpretation.Protocol);
        Assert.Equal(PreviewAddressError.UnsupportedScheme, interpretation.Result.Error);
        Assert.Null(interpretation.Result.Address);
        Assert.Empty(PreviewAddressPolicy.RedactedDisplayLabel(address));
        Assert.DoesNotContain("fixture-payload", interpretation.ToString(), StringComparison.Ordinal);
    }
}
