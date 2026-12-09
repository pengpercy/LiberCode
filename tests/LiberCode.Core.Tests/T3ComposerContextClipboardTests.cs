using System.Text.Json;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ComposerContextClipboardTests
{
    [Fact] // T3 composerContextClipboard.test.ts:11; no rich markup is republished in the native format.
    public void DecodesContextCarriedByRichBrowserHtmlButDoesNotInterpretOrRepublishIt()
    {
        const string raw = """{"version":1,"source":{"environmentId":"env"},"records":[]}""";
        const string rich = """<p><strong>Important</strong> <a href="https://example.com">link</a></p>""";
        var imported = ComposerContextClipboard.DecodeHtml($"""<div data-t3-context-fragment="{Uri.EscapeDataString(raw)}">{rich}</div>""");
        Assert.Equal(ComposerContextClipboard.Decode(raw), imported);
        var outgoing = ComposerContextClipboard.EncodeHtml("Important link", imported!);
        Assert.Contains("Important link", outgoing);
        Assert.DoesNotContain(rich, outgoing);
        Assert.Equal(imported, ComposerContextClipboard.DecodeHtml(outgoing));
    }

    [Fact] // T3 :22, escaped content/strict decoding/ordinary clipboard.
    public void EscapesCapturedTerminalTextAndRejectsInvalidEncoding()
    {
        const string text = "<script> & café";
        var fragment = Assert.IsType<ComposerContextClipboard.Fragment>(ComposerContextClipboard.Decode(Terminal(text)));
        var encoded = ComposerContextClipboard.EncodeHtml(text, fragment);
        Assert.Contains("&lt;script&gt; &amp; café", encoded);
        Assert.DoesNotContain("<script>", encoded);
        Assert.Equal(fragment, ComposerContextClipboard.DecodeHtml(encoded));
        Assert.Null(ComposerContextClipboard.DecodeHtml("""<pre data-t3-context-fragment="%ZZ">bad</pre>"""));
        Assert.Null(ComposerContextClipboard.DecodeHtml("""<pre data-t3-context-fragment="%FF">bad</pre>"""));
        Assert.Null(ComposerContextClipboard.DecodeHtml("<p>Ordinary clipboard</p>"));
    }

    [Fact] // T3 :49; both allowed HTML attribute quote forms.
    public void RetainsApostropheInEitherWrapperQuoteStyle()
    {
        const string text = "error: can't find module";
        var raw = Terminal(text);
        var fragment = Assert.IsType<ComposerContextClipboard.Fragment>(ComposerContextClipboard.Decode(raw));
        Assert.Equal(fragment, ComposerContextClipboard.DecodeHtml(ComposerContextClipboard.EncodeHtml(text, fragment)));
        Assert.Equal(fragment, ComposerContextClipboard.DecodeHtml(
            $"<pre data-t3-context-fragment='{Uri.EscapeDataString(raw)}'>x</pre>"));
    }

    [Fact] // T3 :76; fragment source round-trip and forward rejection of unsupported/invalid records.
    public void DropsMalformedRecordsWithoutChangingTheValidSourceOrSkill()
    {
        const string raw = """
            {"version":1,"source":{"environmentId":"env-1","threadId":"thread-1"},"records":[
             {"version":1,"contextId":"ctx-1","kind":"skill","label":"$x","name":"x"},
             {"version":1,"contextId":"ctx-2","kind":"image","label":"bad"}]}
            """;
        var decoded = Assert.IsType<ComposerContextClipboard.Fragment>(ComposerContextClipboard.Decode(raw));
        using var json = JsonDocument.Parse(decoded.Json);
        Assert.Equal("thread-1", json.RootElement.GetProperty("source").GetProperty("threadId").GetString());
        Assert.Equal("ctx-1", Assert.Single(json.RootElement.GetProperty("records").EnumerateArray()).GetProperty("contextId").GetString());
        Assert.Equal("$x", decoded.SingleLiteral);
    }

    private static string Terminal(string text) => JsonSerializer.Serialize(new
    {
        version = 1,
        source = new { environmentId = "env-1" },
        records = new[] { new
        {
            version = 1, kind = "terminal", contextId = "terminal", label = "Build \"failure\"",
            terminalId = "main", terminalLabel = "Main", lineStart = 1, lineEnd = 1, text
        } }
    });
}
