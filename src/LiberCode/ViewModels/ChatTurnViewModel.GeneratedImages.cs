using System.Text;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    private sealed record GeneratedRecord(MessageAttachment Attachment, string? SourceKey);

    private readonly string _generatedRenderPrefix = "libercode-generated-image:" + Guid.NewGuid().ToString("N") + ":";
    private readonly Dictionary<string, SentAttachmentViewModel> _generatedRenderTargets = new(StringComparer.Ordinal);
    private IReadOnlyList<GeneratedRecord> _generatedImageRecords = [];
    private IReadOnlyList<SentAttachmentViewModel> _ownedGeneratedImages = [];
    private string? _generatedProjectionSource;
    private string? _generatedProjection;

    public string AssistantDisplayMarkdown => _generatedProjection ?? AssistantMessage;

    // Reference links need the same original text in the renderer and its
    // ordinal Find projection. Generated image hosts may rewrite that text.
    internal bool SupportsCompletedWebReferences => HasReferenceLinkSource(Record);
    internal static bool HasReferenceLinkSource(ChatTurnRecord record) =>
        !record.Activities.Any(item => item.GeneratedImage?.MimeType == "image/png");

    internal SentAttachmentViewModel? ResolveGeneratedImageRenderTarget(string destination) =>
        _generatedRenderTargets.GetValueOrDefault(destination);

    internal bool IsDirectManagedImagePath(string destination, string? workspaceDirectory) =>
        LocalMarkdownImage.TargetsManagedRoot(destination, workspaceDirectory, _attachmentSnapshotRoot);

    private void SetGeneratedImages(IEnumerable<TurnActivityItem> items)
    {
        var images = items.Where(item => item.GeneratedImage?.MimeType == "image/png")
            .Select(item => new GeneratedRecord(item.GeneratedImage!, item.GeneratedImageSourceKey))
            .Distinct().Take(8).ToArray();
        var originalsEqual = _generatedImageRecords.SequenceEqual(images);
        var originalText = AssistantMessage;
        if (originalsEqual && _generatedProjectionSource == originalText) return;
        _generatedProjectionSource = originalText;
        _generatedProjection = null;
        _generatedRenderTargets.Clear();

        if (!originalsEqual)
        {
            _generatedImageRecords = images;
            var owned = images.Select(item => item.Attachment).Distinct().Select(attachment =>
                new SentAttachmentViewModel(attachment, _attachmentSnapshotRoot, generated: true)).ToArray();
            _ownedGeneratedImages = owned;
        }

        var aliases = images.SelectMany(item => new[]
            {
                (Key: item.SourceKey, item.Attachment),
                (Key: GeneratedImageMarkdown.PathIdentity(item.Attachment.FilePath), item.Attachment)
            }).Where(item => item.Key is { Length: 64 }).ToArray();
        var matches = GeneratedImageMarkdown.PlanEmbedIdentities(originalText, aliases.Select(entry => entry.Key).ToArray(),
            nativeInlineFormatting: true).Matches;
        var inlined = new HashSet<SentAttachmentViewModel>();
        if (matches.Count > 0)
        {
            var display = new StringBuilder(originalText.Length);
            var offset = 0;
            foreach (var match in matches)
            {
                var attachment = aliases[match.SavedIndex].Attachment;
                var model = _ownedGeneratedImages.First(image => image.MatchesGeneratedAttachment(attachment));
                // Only a verified and decodable snapshot may replace raw Markdown;
                // the raw provider path is never opened by this matching layer.
                if (model.Preview is null) continue;
                display.Append(originalText, offset, match.Start - offset);
                var target = _generatedRenderPrefix + match.SavedIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
                _generatedRenderTargets[target] = model;
                display.Append("![").Append(match.Alt).Append("](").Append(target).Append(')');
                offset = match.End;
                inlined.Add(model);
            }
            if (offset > 0)
                _generatedProjection = display.Append(originalText, offset, originalText.Length - offset).ToString();
        }

        GeneratedImages = _ownedGeneratedImages.Where(image => !inlined.Contains(image)).ToArray();
        OnPropertyChanged(nameof(AssistantDisplayMarkdown));
        OnPropertyChanged(nameof(GeneratedImages));
        OnPropertyChanged(nameof(HasGeneratedImages));
        OnPropertyChanged(nameof(HasFinalReply));
        OnPropertyChanged(nameof(CanForkResponse));
    }
}
