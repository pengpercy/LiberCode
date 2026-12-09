using System.Text.Json;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3SnapshotClipboardBoundaryTests
{
    // T3 copySnapshot.test.ts:11 preserves image and metadata together.
    // Native text provenance intentionally treats that image record as unsupported.
    [Fact]
    public void SnapshotMetadataIsNotReexportedWithTheVisibleTextFallback()
    {
        const string incoming = """
            {"version":1,"source":{"environmentId":"snapshot-source"},"records":[
              {"version":1,"kind":"image","contextId":"image_snapshot","label":"Snapshot",
               "attachmentId":"snapshot","name":"snapshot.png","mimeType":"image/png","sizeBytes":3,
               "source":{"kind":"snap-shot","capturedAt":"2026-01-01T00:00:00.000Z",
                         "appName":"Finder","windowTitle":"Downloads","accessibleText":"Downloads"}}]}
            """;
        const string visible = "Snapshot <&> 🐱";
        var incomingWrapper = $"""<pre data-t3-context-fragment="{Uri.EscapeDataString(incoming)}">ignored</pre>""";
        var fragment = Assert.IsType<ComposerContextClipboard.Fragment>(
            ComposerContextClipboard.DecodeHtml(incomingWrapper));
        Assert.Null(fragment.SingleLiteral);
        using var bounded = JsonDocument.Parse(fragment.Json);
        Assert.Empty(bounded.RootElement.GetProperty("records").EnumerateArray());
        Assert.Equal("snapshot-source", bounded.RootElement.GetProperty("source").GetProperty("environmentId").GetString());

        var textWrapper = ComposerContextClipboard.EncodeHtml(visible, fragment);
        Assert.Contains(">Snapshot &lt;&amp;&gt; 🐱</pre>", textWrapper, StringComparison.Ordinal);
        Assert.Equal(fragment, ComposerContextClipboard.DecodeHtml(textWrapper));
        Assert.DoesNotContain("Finder", textWrapper, StringComparison.Ordinal);
        Assert.DoesNotContain("Downloads", textWrapper, StringComparison.Ordinal);
        Assert.DoesNotContain("image_snapshot", textWrapper, StringComparison.Ordinal);
    }
}
