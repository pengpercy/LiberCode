using System.Globalization;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Exact local tool-row identity and deliberately minimal, inert excerpt.</summary>
public static class ToolStepCitation
{
    // Existing persisted reply fields carry a string. A reserved bounded key
    // keeps old assistant turn IDs unchanged and does not store raw excerpts.
    private const string Reserved = "@libercode:tool-step:";
    private const string Prefix = Reserved + "v1:";
    private const int MaxIdLength = 4_096;

    public static bool CanCite(ActivityKind kind) => Label(kind) is not null;
    public static bool IsSafeActivityId(string value) => IsId(value);

    public static TurnReplyReference? Create(string threadId, ChatTurnRecord turn, string activityId)
    {
        if (!IsId(threadId) || !IsId(turn.TurnId) || !IsId(activityId)) return null;

        TurnActivityItem? match = null;
        int ordinal = 0, seen = 0;
        foreach (var item in turn.Activities)
        {
            if (CanCite(item.Kind)) seen++;
            if (!string.Equals(item.Id, activityId, StringComparison.Ordinal)) continue;
            if (match is not null) return null; // Never guess between duplicate keys.
            match = item;
            ordinal = seen;
        }

        if (match is null || Label(match.Kind) is not { } label) return null;
        // Even a rendered command line or provider-authored tool title can
        // contain passwords, tokens or private paths. Transfer only fixed
        // local kind and position, never arbitrary title/parameters/output.
        string excerpt = "Tool step " + ordinal.ToString(CultureInfo.InvariantCulture) + ": " + label;
        return new(threadId, turn.TurnId, excerpt, activityId);
    }

    public static string? StorageKey(TurnReplyReference? reference) => reference is null ? null
        : reference.ActivityId is not { } activity ? reference.TurnId
        : IsId(reference.TurnId) && IsId(activity)
            ? Prefix + reference.TurnId.Length.ToString(CultureInfo.InvariantCulture) + ":" + reference.TurnId + activity
            : null;

    public static bool TryGetStorageSource(string? key, out string turnId, out string? activityId)
    {
        turnId = "";
        activityId = null;
        if (string.IsNullOrEmpty(key)) return false;
        if (!key.StartsWith(Reserved, StringComparison.Ordinal))
        {
            turnId = key; // Historical assistant IDs remain byte-for-byte unchanged.
            return true;
        }
        if (key.Length > Prefix.Length + 5 + 2 * MaxIdLength || !key.StartsWith(Prefix, StringComparison.Ordinal)) return false;

        var content = key.AsSpan(Prefix.Length);
        var colon = content.IndexOf(':');
        if (colon is < 1 or > 4 || content[0] == '0') return false;
        for (int i = 0; i < colon; i++) if (!char.IsAsciiDigit(content[i])) return false;
        if (!int.TryParse(content[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out var turnLength)) return false;
        var identities = content[(colon + 1)..];
        if (turnLength >= identities.Length || !IsId(identities[..turnLength]) || !IsId(identities[turnLength..])) return false;
        turnId = identities[..turnLength].ToString();
        activityId = identities[turnLength..].ToString();
        return true;
    }

    private static bool IsId(ReadOnlySpan<char> value)
    {
        if (value.Length is < 1 or > MaxIdLength || value.IsWhiteSpace()) return false;
        foreach (var c in value)
            if (char.IsControl(c)) return false;
        return true;
    }

    private static string? Label(ActivityKind kind) => kind switch
    {
        ActivityKind.ReadOrSearch => "file read or search",
        ActivityKind.Command => "command",
        ActivityKind.FileEdit => "file edit",
        ActivityKind.Tool => "tool call",
        ActivityKind.Search => "search",
        _ => null
    };
}
