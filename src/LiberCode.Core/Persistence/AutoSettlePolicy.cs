using System.Globalization;
using System.Text.Json;

namespace LiberCode.Core.Persistence;

/// <summary>Local inactivity settlement is off until explicitly enabled. An enrollment
/// boundary prevents an opt-in from immediately settling previously inactive conversations.
/// Every persisted transition has a distinct identity, including disabling and re-enabling.
/// </summary>
public readonly record struct AutoSettlePolicy
{
    public const string SettingKey = "desktop.sidebar.auto-settle-policy.v1";
    public const int MinDays = 1;
    public const int MaxDays = 90;
    public const int SuggestedDays = 7;
    private const int MaxRawLength = 256;

    public int? Days { get; }
    public DateTimeOffset? EnrolledAtUtc { get; }
    public Guid Revision { get; }
    public bool Enabled => Days.HasValue;

    private AutoSettlePolicy(int? days, DateTimeOffset? enrolledAtUtc, Guid revision)
    {
        Days = days;
        EnrolledAtUtc = enrolledAtUtc;
        Revision = revision;
    }

    public static bool TryParseDays(string? text, out int days)
    {
        days = 0;
        if (text is null || text.Length is < 1 or > 2 || !text.All(char.IsAsciiDigit) ||
            !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ||
            parsed is < MinDays or > MaxDays) return false;
        days = parsed;
        return true;
    }

    /// <summary>Missing storage is the unconfigured, disabled state. Malformed or unknown
    /// policy is not a valid setting and never authorizes automatic settlement.
    /// </summary>
    public static bool TryRead(string? raw, out AutoSettlePolicy policy)
    {
        policy = default;
        if (raw is null) return true;
        if (raw.Length is 0 or > MaxRawLength) return false;
        try
        {
            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 2 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
                if (property.Name is not ("days" or "enrolledAtUtc" or "revision") || !seen.Add(property.Name))
                    return false;
            if (seen.Count != 3) return false;

            var revisionElement = root.GetProperty("revision");
            if (revisionElement.ValueKind != JsonValueKind.String ||
                revisionElement.GetString() is not { } revisionText ||
                !Guid.TryParseExact(revisionText, "N", out var revision) || revision == Guid.Empty ||
                revisionText != revision.ToString("N")) return false;

            var daysElement = root.GetProperty("days");
            var enrollmentElement = root.GetProperty("enrolledAtUtc");
            if (daysElement.ValueKind == JsonValueKind.Null && enrollmentElement.ValueKind == JsonValueKind.Null)
            {
                policy = new(null, null, revision);
                return true;
            }

            if (daysElement.ValueKind != JsonValueKind.Number ||
                !TryParseDays(daysElement.GetRawText(), out var days) ||
                enrollmentElement.ValueKind != JsonValueKind.String ||
                enrollmentElement.GetString() is not { } enrollmentText ||
                !DateTimeOffset.TryParseExact(enrollmentText, "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var enrolledAtUtc) || enrolledAtUtc.Offset != TimeSpan.Zero ||
                enrollmentText != enrolledAtUtc.ToString("O", CultureInfo.InvariantCulture)) return false;

            policy = new(days, enrolledAtUtc, revision);
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException) { return false; }
    }

    /// <summary>Creates the next explicit policy intent. The caller must compare-and-swap
    /// against the exact raw prior setting. Changing the day count during one continuously
    /// enabled period preserves its enrollment; starting a new period establishes a new one.
    /// </summary>
    public static bool TryCreate(int? days, DateTimeOffset now, AutoSettlePolicy previous,
        out AutoSettlePolicy policy)
    {
        policy = previous;
        if (days is < MinDays or > MaxDays) return false;
        if (days == previous.Days) return true;
        DateTimeOffset? enrollment = days is null ? null : previous.EnrolledAtUtc ?? now.ToUniversalTime();
        policy = new(days, enrollment, Guid.NewGuid());
        return true;
    }

    /// <summary>Returns null only for the absent, unconfigured state. Explicitly disabled
    /// policies retain their revision to distinguish later stale observations.
    /// </summary>
    public string? Serialize()
    {
        if (Revision == Guid.Empty) return null;
        var revision = Revision.ToString("N");
        if (Days is not { } days || EnrolledAtUtc is not { } enrollment)
            return $"{{\"days\":null,\"enrolledAtUtc\":null,\"revision\":\"{revision}\"}}";
        return FormattableString.Invariant(
            $"{{\"days\":{days},\"enrolledAtUtc\":\"{enrollment:O}\",\"revision\":\"{revision}\"}}");
    }

    /// <summary>Time-only eligibility. Callers must additionally prove current conversation
    /// ownership, activity/settlement state, and all protected lifecycle exclusions, and
    /// recheck them transactionally before writing. Equality with the cutoff is not eligible.
    /// </summary>
    public bool TryGetInactivityAnchor(DateTimeOffset activityAt, DateTimeOffset now, out DateTimeOffset anchor)
    {
        anchor = default;
        if (Days is not { } days || EnrolledAtUtc is not { } enrollment || Revision == Guid.Empty) return false;
        var latest = activityAt > enrollment ? activityAt.ToUniversalTime() : enrollment;
        // Comparing elapsed ticks avoids underflow near the minimum supported timestamp.
        if (now.UtcTicks - latest.UtcTicks <= TimeSpan.FromDays(days).Ticks) return false;
        anchor = latest;
        return true;
    }
}
