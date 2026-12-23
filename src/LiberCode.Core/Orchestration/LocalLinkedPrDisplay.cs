using System.Globalization;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Orchestration;

public sealed record LocalLinkedPrOwner(string ThreadId, string ProjectId, string Checkout, int Request, long Visit);
public sealed record LocalLinkedPrReceipt(string ProjectId, string Checkout, int Request,
    ComposerPullRequestMatches.Identity Key, PullRequestDetail Detail);
public enum LocalLinkedPrState { Open, Draft, Merged, Closed }
public sealed record LocalLinkedPrStatus(int Number, string Title, LocalLinkedPrState State, string Provider);

/// <summary>Passive display only: exact own local link plus one already admitted current repository observation.</summary>
public static class LocalLinkedPrDisplay
{
    public const int MaximumReceipts = 80;

    public static LocalLinkedPrStatus? Resolve(LocalLinkedPrOwner owner,
        IReadOnlyList<LocalPullRequestPaletteLink> links, IReadOnlyList<LocalLinkedPrReceipt> receipts)
    {
        if (links.Count != 1 || receipts.Count > MaximumReceipts ||
            string.IsNullOrEmpty(owner.ThreadId) || string.IsNullOrEmpty(owner.ProjectId) ||
            !Path.IsPathFullyQualified(owner.Checkout)) return null;
        var link = links[0];
        if (link.ThreadId != owner.ThreadId || link.ProjectId != owner.ProjectId || link.Number <= 0 ||
            ComposerPullRequestMatches.Repository.FromVerifiedRoute("github.com/" + link.Repository)
                is not { Host: "github.com" } repository) return null;
        var key = new ComposerPullRequestMatches.Identity(repository, link.Number);
        var matches = receipts.Where(receipt => receipt.ProjectId == owner.ProjectId &&
            receipt.Request == owner.Request && ProjectWorkspace.PathComparer.Equals(receipt.Checkout, owner.Checkout) &&
            receipt.Key == key).Take(2).ToArray();
        if (matches.Length != 1 ||
            ComposerPullRequestMatches.FromRepositorySnapshot(repository, matches[0].Detail) is not { } admitted ||
            admitted.Key != key) return null;

        var detail = matches[0].Detail;
        var state = detail.State.ToUpperInvariant() switch
        {
            "MERGED" => LocalLinkedPrState.Merged,
            "CLOSED" => LocalLinkedPrState.Closed,
            "OPEN" when detail.ObservedDraft is true => LocalLinkedPrState.Draft,
            "OPEN" when detail.ObservedDraft is false => LocalLinkedPrState.Open,
            _ => (LocalLinkedPrState?)null
        };
        if (state is null) return null;
        var title = string.Concat(detail.Title.Take(160).Select(ch =>
            char.IsControl(ch) || char.GetUnicodeCategory(ch) == UnicodeCategory.Format ? ' ' : ch)).Trim();
        if (title.Length > 0 && char.IsHighSurrogate(title[^1])) title = title[..^1].TrimEnd();
        return title.Length == 0 ? null : new(link.Number, title, state.Value, "GitHub");
    }
}
