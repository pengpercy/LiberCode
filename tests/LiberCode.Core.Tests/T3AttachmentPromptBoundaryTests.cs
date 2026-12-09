using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AttachmentPromptBoundaryTests
{
    [Fact]
    public void FormattingAtT3InputLengthKeepsPromptAndEveryProvidedPath()
    {
        // In-memory descriptors only: formatting neither opens paths nor submits a provider turn.
        var body = new string('x', 120_000);
        MessageAttachment[] attachments =
        [
            new("spec.pdf", "application/pdf", "/synthetic/spec.pdf"),
            new("diagram.png", "image/png", "/synthetic/diagram.png"),
        ];

        var text = ProviderAttachmentInput.WithFilePaths(body, attachments);

        Assert.Equal(body + "\n\nAttached files (local paths):\n- \"/synthetic/spec.pdf\"\n- \"/synthetic/diagram.png\"", text);
        Assert.Equal(body, ProviderAttachmentInput.WithFilePaths(body, []));
    }
}
