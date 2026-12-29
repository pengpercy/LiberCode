using System.Buffers;
using System.Globalization;
using System.Text;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // A passive display receipt, not a PR route, action, cache, or lookup.
    internal sealed record LocalPrHoverObservation(PullRequestItemViewModel Row, string Text);

    internal LocalPrHoverObservation? ObserveLocalPrHover(string url, int number)
    {
        if (IsStaticPreview || IsImportedPreview || IsOrchestrationClosing || IsOverlayOpen || IsSettingsOpen ||
            _showingOfflinePullRequestList || number <= 0 || ActiveThread is not { LocalSideChatParentId: null } ||
            _pullRequestNumberRepository is not { } loaded || CurrentPullRequestNumberLookupOwner() != loaded.Owner ||
            ComposerPullRequestMatches.Repository.FromVerifiedRoute(loaded.Route) is not { Host: "github.com" } route ||
            url != $"https://github.com/{route.Path}/pull/{number.ToString(CultureInfo.InvariantCulture)}") return null;
        var expected = new ComposerPullRequestMatches.Identity(route, number);
        // The prior raw-snapshot uniqueness bit is stamped before display
        // deduplication; it does not depend on a head SHA or an action grant.
        // The completed number-repository receipt is published only after the
        // whole existing list read, so an in-flight/partially replaced list
        // cannot provide a tooltip even when old row objects remain mounted.
        var matches = InspectorRecentPullRequests.Where(row => row.Number == number).Take(2).ToArray();
        if (matches is not [var only] || only.Url != url || !only.HasUnambiguousPrSeenHeadObservation ||
            only.PaletteObservation is not { } observation || observation.Key != expected ||
            observation.Request != loaded.Owner.Request || observation.ProjectId != loaded.Owner.ProjectId ||
            !ProjectWorkspace.PathComparer.Equals(observation.Directory, loaded.Owner.Checkout) ||
            ComposerPullRequestMatches.FromRepositorySnapshot(route, only.Model)?.Key != expected ||
            !IsPrHoverLiteralTitle(only.Title) || only.Model.State is not ("OPEN" or "CLOSED" or "MERGED") ||
            only.Model.State == "OPEN" && only.Model.ObservedDraft is null) return null;
        return new(only, only.Title + "\n" + only.StateLabel + "\n" + url);
    }

    private static bool IsPrHoverLiteralTitle(string title)
    {
        if (title.Length is 0 or > 160 || title.Trim() != title) return false;
        for (var i = 0; i < title.Length;)
        {
            if (Rune.DecodeFromUtf16(title.AsSpan(i), out var rune, out var consumed) != OperationStatus.Done ||
                rune.Value == 0xfffd || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate) return false;
            i += consumed;
        }
        return true;
    }
}
