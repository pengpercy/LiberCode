using Avalonia;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    public static readonly StyledProperty<bool> EnableWebReferenceLinksProperty =
        AvaloniaProperty.Register<MarkdownBody, bool>(nameof(EnableWebReferenceLinks));

    public bool EnableWebReferenceLinks
    {
        get => GetValue(EnableWebReferenceLinksProperty);
        set => SetValue(EnableWebReferenceLinksProperty, value);
    }

    private bool _renderedWebReferencesEnabled;
    private TranscriptMarkdown.WebReferenceLinks? _webReferences;
    private TranscriptMarkdown.WebReferenceLinks? _localPassiveReferences;
    // Opt in only from the owned complete local Files preview. It never
    // enables ordinary web/file/image actions.
    internal bool EnableLocalPassiveReferences { get; init; }

    private bool CanRenderWebReferences(string source) =>
        EnableWebReferenceLinks && !IsStreamingReply && !InertAttachment && OpenChatLinksExternally &&
        (Turn is { IsLive: false } turn && turn.SupportsCompletedWebReferences &&
             string.Equals(source, turn.AssistantMessage, StringComparison.Ordinal) ||
         Turn is null && !InsideMarkdownDisclosure &&
             PullRequestDescription is { Body: { Length: > 0 } body } &&
             string.Equals(source, body, StringComparison.Ordinal));
}
