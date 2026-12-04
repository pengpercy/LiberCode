namespace LiberCode.Contracts;

public enum ReadOnlySyncVersionDisposition
{
    NoCommonVersion,
    Selected,
    InvalidOffer,
}

public readonly record struct ReadOnlySyncVersionResult
{
    internal ReadOnlySyncVersionResult(ReadOnlySyncVersionDisposition disposition, int? version)
    {
        Disposition = disposition;
        Version = version;
    }

    public ReadOnlySyncVersionDisposition Disposition { get; }
    public int? Version { get; }
}

/// <summary>Chooses a version for the LiberCode read-only synchronization contract.</summary>
/// <remarks>
/// An offer names exact positive versions, not a range. Ordering and duplicates
/// do not affect selection; empty offers have no overlap. Oversized or invalid
/// offers are rejected as a whole rather than implicitly downgrading. The result
/// grants neither authorization nor replay compatibility for a session or cursor.
/// </remarks>
public static class ReadOnlySyncVersionNegotiation
{
    public const int MaxOfferEntries = 64;

    public static ReadOnlySyncVersionResult Negotiate(ReadOnlySpan<int> clientOffer, ReadOnlySpan<int> serverOffer)
    {
        if (!IsValidOffer(clientOffer) || !IsValidOffer(serverOffer))
            return new(ReadOnlySyncVersionDisposition.InvalidOffer, null);

        var highest = 0;
        foreach (var version in clientOffer)
            if (version > highest && serverOffer.Contains(version))
                highest = version;

        return highest == 0
            ? new(ReadOnlySyncVersionDisposition.NoCommonVersion, null)
            : new(ReadOnlySyncVersionDisposition.Selected, highest);
    }

    private static bool IsValidOffer(ReadOnlySpan<int> versions)
    {
        if (versions.Length > MaxOfferEntries) return false;
        foreach (var version in versions)
            if (version <= 0) return false;
        return true;
    }
}
