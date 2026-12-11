using System.Text.Json;

namespace LiberCode.Core.Git;

public sealed partial class GitQuickPublication
{
    public async Task<GitQuickPublicationReceipt?> GetCurrentReceiptAsync(string checkout, CancellationToken token = default)
    {
        if (journal is null) return null;
        try
        {
            if (await ReadIdentityAsync(checkout, token) is not { } identity) return null;
            using var locked = journal.TryLock(identity, create: false);
            if (locked?.Read() is not { } receipt || !await MatchesReceiptAsync(identity, receipt, token)) return null;
            return receipt;
        }
        catch (Exception error) when (Expected(error) || error is JsonException) { return null; }
    }

    public async Task<GitQuickPublicationStatus> ResumePushConfirmedAsync(GitQuickPublicationReceipt reviewed,
        Func<bool> isCurrent, CancellationToken token = default)
    {
        var pushing = false;
        try
        {
            if (journal is null || !isCurrent() || await ReadIdentityAsync(reviewed.Checkout, token) is not { } identity ||
                !await MatchesReceiptAsync(identity, reviewed, token)) return GitQuickPublicationStatus.Stale;
            using var locked = journal.TryLock(identity, create: false);
            if (locked?.Read() != reviewed) return GitQuickPublicationStatus.Stale;
            if (reviewed.Pushed) return await CheckConfirmedDestinationAsync(reviewed, isCurrent, token);

            // Reconcile at the confirmed endpoint before writing. A dead
            // connection is not proof the earlier push failed.
            var observed = await ReadPublishedHeadAsync(reviewed, token);
            if (!observed.Available) return GitQuickPublicationStatus.RemoteUnverified;
            if (string.Equals(observed.Commit, reviewed.Commit, StringComparison.OrdinalIgnoreCase))
            {
                locked.Write(reviewed with { Pushed = true });
                return GitQuickPublicationStatus.AlreadyPushed;
            }
            if (!isCurrent() || await ReadIdentityAsync(reviewed.Checkout, token) != identity ||
                !await MatchesReceiptAsync(identity, reviewed, token) || !isCurrent())
                return GitQuickPublicationStatus.Stale;

            pushing = true;
            var push = await PushAsync(reviewed.Checkout, reviewed.Commit, reviewed.Endpoint, reviewed.Destination, token);
            var confirmed = await ReadPublishedHeadAsync(reviewed, token);
            if (!confirmed.Available) return GitQuickPublicationStatus.PushUnconfirmed;
            if (!string.Equals(confirmed.Commit, reviewed.Commit, StringComparison.OrdinalIgnoreCase))
            {
                // A concrete rejection is useful only when the post-push
                // read agrees that the previously observed destination did
                // not move; an ambiguous read cannot prove non-delivery.
                if (string.Equals(confirmed.Commit, observed.Commit, StringComparison.OrdinalIgnoreCase) &&
                    push is GitQuickPublicationStatus.PushRejectedByRemote or GitQuickPublicationStatus.PushRejectedNonFastForward)
                    return push;
                return GitQuickPublicationStatus.PushUnconfirmed;
            }
            locked.Write(reviewed with { Pushed = true });
            return GitQuickPublicationStatus.Pushed;
        }
        catch (Exception error) when (Expected(error) || error is OperationCanceledException or JsonException)
        {
            return pushing ? GitQuickPublicationStatus.PushUnconfirmed : GitQuickPublicationStatus.ReceiptUnavailable;
        }
    }

    // A durable receipt proves a previous write, not the branch's present state.
    // Confirmed receipt checks are read-only and never reuse permission to retry.
    private static async Task<GitQuickPublicationStatus> CheckConfirmedDestinationAsync(
        GitQuickPublicationReceipt receipt, Func<bool> isCurrent, CancellationToken token)
    {
        if (!isCurrent()) return GitQuickPublicationStatus.Stale;
        var observed = await ReadPublishedHeadAsync(receipt, token);
        if (!isCurrent()) return GitQuickPublicationStatus.Stale;
        if (!observed.Available) return GitQuickPublicationStatus.RemoteUnverified;
        if (observed.Commit is null) return GitQuickPublicationStatus.ConfirmedDestinationMissing;
        return string.Equals(observed.Commit, receipt.Commit, StringComparison.OrdinalIgnoreCase)
            ? GitQuickPublicationStatus.AlreadyPushed : GitQuickPublicationStatus.ConfirmedDestinationChanged;
    }

    private static async Task<(bool Available, string? Commit)> ReadPublishedHeadAsync(GitQuickPublicationReceipt receipt,
        CancellationToken token)
    {
        var observed = await GitAsync(receipt.Checkout, ["ls-remote", "--refs", "--", receipt.Endpoint, receipt.Destination],
            token, publication: true);
        if (observed.ExitCode != 0) return (false, null);
        var line = observed.StdOut.TrimEnd('\r', '\n');
        if (line.Length == 0) return (true, null);
        var parts = line.Split('\t');
        return parts.Length == 2 && IsCommit(parts[0]) && parts[1] == receipt.Destination
            ? (true, parts[0]) : (false, null);
    }

    private async Task<bool> MatchesReceiptAsync(GitRollbackExpectation identity, GitQuickPublicationReceipt receipt,
        CancellationToken token) => identity.CheckoutRoot == receipt.Checkout && identity.BranchReference == receipt.Branch &&
        identity.Tip == receipt.Commit && await ReadTargetAsync(identity, token) is { } target &&
        (target.Remote, target.Endpoint, target.Destination) == (receipt.Remote, receipt.Endpoint, receipt.Destination) &&
        (receipt.PullRemote is null && receipt.PullReference is null && receipt.ExplicitPushRemote is null
            // Older receipts cannot authorize a triangular push that was not supported when they were created.
            ? !target.IsTriangular
            : (target.PullRemote, target.PullReference, target.ExplicitPushRemote) ==
                (receipt.PullRemote, receipt.PullReference, receipt.ExplicitPushRemote));
}
