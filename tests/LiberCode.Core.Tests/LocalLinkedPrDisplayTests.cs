using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalLinkedPrDisplayTests
{
    private static readonly string Checkout = Path.GetFullPath("linked-pr-fixture");
    private static readonly LocalLinkedPrOwner Owner = new("thread", "project", Checkout, 11, 7);
    private static readonly LocalPullRequestPaletteLink Link = new("thread", "project", "example/repo", 42);
    private static readonly ComposerPullRequestMatches.Repository Repo =
        ComposerPullRequestMatches.Repository.FromVerifiedRoute("github.com/example/repo")!;
    private static readonly ComposerPullRequestMatches.Identity Key = new(Repo, 42);
    private static readonly PullRequestDetail Merged =
        new(42, "Feature PR", "MERGED", "https://github.com/example/repo/pull/42",
            "example/repo", "feature/current", "main", "", 0, 0, 0, "", null);
    private static readonly LocalLinkedPrReceipt Receipt = new("project", Checkout, 11, Key, Merged);

    [Fact]
    public void FrozenExplicitMergedLinkDoesNotRequireTheCheckoutBranchToMatchItsHead()
    {
        // The checkout can be feature/other with no current branch PR.
        // The independent linked observation's head remains feature/current.
        Assert.Equal("feature/current", Merged.HeadRefName);
        var status = Assert.IsType<LocalLinkedPrStatus>(LocalLinkedPrDisplay.Resolve(Owner, [Link], [Receipt]));
        Assert.Equal(new LocalLinkedPrStatus(42, "Feature PR", LocalLinkedPrState.Merged, "GitHub"), status);
    }

    [Theory]
    [InlineData("absent-link")]
    [InlineData("duplicate-links")]
    [InlineData("other-owner-link")]
    [InlineData("other-project-link")]
    [InlineData("other-repo-link")]
    [InlineData("other-number-link")]
    [InlineData("stale-request")]
    [InlineData("other-checkout")]
    [InlineData("other-project-receipt")]
    [InlineData("duplicate-receipts")]
    [InlineData("missing-receipt")]
    [InlineData("inventory-overflow")]
    [InlineData("foreign-provider")]
    [InlineData("mismatched-detail-url")]
    [InlineData("mismatched-detail-repo")]
    [InlineData("mismatched-detail-number")]
    [InlineData("unknown-state")]
    [InlineData("unknown-draft-state")]
    [InlineData("blank-title")]
    public void UnownedUnknownOrAmbiguousStateCannotBecomeLinkedStatus(string mode)
    {
        IReadOnlyList<LocalPullRequestPaletteLink> links = [Link];
        IReadOnlyList<LocalLinkedPrReceipt> receipts = [Receipt];
        switch (mode)
        {
            case "absent-link": links = []; break;
            case "duplicate-links": links = [Link, Link with { Number = 43 }]; break;
            case "other-owner-link": links = [Link with { ThreadId = "neighbor" }]; break;
            case "other-project-link": links = [Link with { ProjectId = "neighbor" }]; break;
            case "other-repo-link": links = [Link with { Repository = "other/repo" }]; break;
            case "other-number-link": links = [Link with { Number = 43 }]; break;
            case "stale-request": receipts = [Receipt with { Request = 10 }]; break;
            case "other-checkout": receipts = [Receipt with { Checkout = Path.Combine(Checkout, "other") }]; break;
            case "other-project-receipt": receipts = [Receipt with { ProjectId = "other" }]; break;
            case "duplicate-receipts": receipts = [Receipt, Receipt with { Detail = Merged with { State = "CLOSED" } }]; break;
            case "missing-receipt": receipts = []; break;
            case "inventory-overflow": receipts = Enumerable.Repeat(Receipt, LocalLinkedPrDisplay.MaximumReceipts + 1).ToArray(); break;
            case "foreign-provider": receipts = [Receipt with { Key = new(new("gitlab.com", "example/repo"), 42) }]; break;
            case "mismatched-detail-url": receipts = [Receipt with { Detail = Merged with { Url = Merged.Url + "?x=1" } }]; break;
            case "mismatched-detail-repo": receipts = [Receipt with { Detail = Merged with { Repository = "other/repo" } }]; break;
            case "mismatched-detail-number": receipts = [Receipt with { Detail = Merged with { Number = 43 } }]; break;
            case "unknown-state": receipts = [Receipt with { Detail = Merged with { State = "UNKNOWN" } }]; break;
            case "unknown-draft-state": receipts = [Receipt with { Detail = Merged with { State = "OPEN", ObservedDraft = null } }]; break;
            case "blank-title": receipts = [Receipt with { Detail = Merged with { Title = "\u202e\n" } }]; break;
            default: throw new ArgumentException(nameof(mode));
        }
        Assert.Null(LocalLinkedPrDisplay.Resolve(Owner, links, receipts));
    }

    [Theory]
    [InlineData("OPEN", false, LocalLinkedPrState.Open)]
    [InlineData("OPEN", true, LocalLinkedPrState.Draft)]
    [InlineData("CLOSED", null, LocalLinkedPrState.Closed)]
    public void ExactOtherStatesRemainPassiveAndNeverReturnActionAuthority(string state, bool? draft, LocalLinkedPrState expected)
    {
        var receipt = Receipt with { Detail = Merged with { State = state, ObservedDraft = draft } };
        var status = Assert.IsType<LocalLinkedPrStatus>(LocalLinkedPrDisplay.Resolve(Owner, [Link], [receipt]));
        Assert.Equal(expected, status.State);
        Assert.Equal("GitHub", status.Provider);
    }

    [Fact]
    public void CurrentReceiptWinsOnlyOverNonmatchingRetiredObservationsAndSanitizesStatusTitle()
    {
        var current = Receipt with { Detail = Merged with { Title = "Feature\u202e PR\n" } };
        var stale = Receipt with { Request = 10, Detail = Merged with { State = "CLOSED" } };
        Assert.Equal(new LocalLinkedPrStatus(42, "Feature  PR", LocalLinkedPrState.Merged, "GitHub"),
            LocalLinkedPrDisplay.Resolve(Owner, [Link], [stale, current]));
        Assert.Null(LocalLinkedPrDisplay.Resolve(Owner with { ThreadId = "neighbor" }, [Link], [current]));
        Assert.Null(LocalLinkedPrDisplay.Resolve(Owner with { Request = 12 }, [Link], [current]));
    }
}
