using System.Globalization;
using LiberCode.Core.Persistence;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAutoSettlePolicy()
    {
        var enrollment = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Require(AutoSettlePolicy.TryRead(null, out var absent) && !absent.Enabled && absent.Serialize() is null &&
            !absent.TryGetInactivityAnchor(enrollment.AddDays(-1000), enrollment, out _),
            "Absent preference authorizes no automatic state changes.");
        Require(AutoSettlePolicy.TryCreate(14, enrollment.ToOffset(TimeSpan.FromHours(8)), absent, out var first) && first.Enabled &&
            first.Days == 14 && first.EnrolledAtUtc == enrollment && first.EnrolledAtUtc?.Offset == TimeSpan.Zero &&
            first.Revision != Guid.Empty, "Explicitly enabling 14 days establishes the current UTC enrollment.");
        var raw = first.Serialize() ?? throw new InvalidOperationException("Missing explicit policy encoding.");
        Require(AutoSettlePolicy.TryRead(raw, out var parsed) && parsed == first, "Policy roundtrip preserves exact enrollment and revision.");
        const string fixedPolicy = """
            {"days":14,"enrolledAtUtc":"2027-01-01T00:00:00.0000000+00:00","revision":"11111111111111111111111111111111"}
            """;
        Require(AutoSettlePolicy.TryRead(fixedPolicy, out var fixedParsed) && fixedParsed.Serialize() == fixedPolicy,
            "Canonical native policy receipt has the precise persisted shape.");

        var oldActivity = enrollment.AddDays(-1000);
        Require(!first.TryGetInactivityAnchor(oldActivity, enrollment, out _) &&
            !first.TryGetInactivityAnchor(oldActivity, enrollment.AddDays(14).AddTicks(-1), out _) &&
            !first.TryGetInactivityAnchor(oldActivity, enrollment.AddDays(14), out _) &&
            first.TryGetInactivityAnchor(oldActivity, enrollment.AddDays(14).AddTicks(1), out var anchor) && anchor == enrollment,
            "Pre-enrollment inactivity cannot immediately settle; exact 14-day cutoff is strict.");
        var later = enrollment.AddDays(3).ToOffset(TimeSpan.FromHours(-5));
        Require(!first.TryGetInactivityAnchor(later, enrollment.AddDays(17), out _) &&
            first.TryGetInactivityAnchor(later, enrollment.AddDays(17).AddTicks(1), out var laterAnchor) &&
            laterAnchor == later && laterAnchor.Offset == TimeSpan.Zero,
            "Later qualifying activity restarts the inactivity clock; receipt uses its anchor rather than sweep time.");
        Require(!first.TryGetInactivityAnchor(enrollment.AddDays(100), enrollment, out _) &&
            !first.TryGetInactivityAnchor(enrollment, enrollment.AddDays(-1), out _) &&
            !first.TryGetInactivityAnchor(DateTimeOffset.MinValue, DateTimeOffset.MinValue, out _),
            "Future activity, clock rollback and lower timestamp boundary cannot authorize an early automatic transition.");

        Require(AutoSettlePolicy.TryCreate(30, enrollment.AddDays(1), first, out var changed) &&
            changed.EnrolledAtUtc == enrollment && changed.Revision != first.Revision && changed.Days == 30,
            "Threshold change updates only the intent revision and day count.");
        Require(AutoSettlePolicy.TryCreate(30, enrollment.AddDays(2), changed, out var noOp) && noOp == changed,
            "Repeating the saved threshold preserves its revision and enrollment.");
        Require(AutoSettlePolicy.TryCreate(null, enrollment.AddDays(3), changed, out var disabled) &&
            !disabled.Enabled && disabled.EnrolledAtUtc is null && disabled.Revision != changed.Revision && disabled.Serialize() is not null,
            "Explicitly disabling retains a distinct revision, not the absent state.");
        Require(AutoSettlePolicy.TryRead(disabled.Serialize(), out var parsedOff) && parsedOff == disabled &&
            !parsedOff.TryGetInactivityAnchor(oldActivity, enrollment.AddDays(1000), out _),
            "An explicitly disabled policy remains off even for very old activity.");
        Require(AutoSettlePolicy.TryCreate(30, enrollment.AddDays(4), parsedOff, out var again) && again.Enabled &&
            again.Revision != disabled.Revision && again.Revision != changed.Revision &&
            again.EnrolledAtUtc == enrollment.AddDays(4), "Fresh re-enable cannot reuse retired enrollment or revision.");
        Require(!again.TryGetInactivityAnchor(oldActivity, enrollment.AddDays(34), out _) &&
            again.TryGetInactivityAnchor(oldActivity, enrollment.AddDays(34).AddTicks(1), out var nextAnchor) &&
            nextAnchor == enrollment.AddDays(4), "Re-enrolled 30-day threshold uses the new opt-in epoch.");

        foreach (int days in new[] { 1, 7, 14, 30, 90 })
        {
            Require(AutoSettlePolicy.TryParseDays(days.ToString(CultureInfo.InvariantCulture), out var parsedDays) && parsedDays == days,
                $"Valid literal day boundary: {days}");
            Require(AutoSettlePolicy.TryCreate(days, enrollment, absent, out var policy) && policy.Days == days &&
                AutoSettlePolicy.TryRead(policy.Serialize(), out var restored) && restored == policy &&
                !restored.TryGetInactivityAnchor(enrollment, enrollment.AddDays(days), out _) &&
                restored.TryGetInactivityAnchor(enrollment, enrollment.AddDays(days).AddTicks(1), out _),
                $"Exact strict persisted day boundary: {days}");
        }
        foreach (int days in new[] { int.MinValue, -1, 0, 91, int.MaxValue })
            Require(!AutoSettlePolicy.TryCreate(days, enrollment, first, out var unchanged) && unchanged == first,
                $"Invalid days cannot overwrite saved policy: {days}");
        foreach (string? text in new string?[] { null, "", "0", "91", "-1", " 1", "1.0", "1e1", "١٤", "１４", "+3" })
            Require(!AutoSettlePolicy.TryParseDays(text, out var result) && result == 0,
                $"Invalid day draft is refused: {text}");
        string[] malformed =
        [
            "", "null", "true", "14", "[]", "{}", new string('x', 257),
            raw.Replace("\"days\":14", "\"days\":0"), raw.Replace("\"days\":14", "\"days\":91"),
            raw.Replace("\"days\":14", "\"days\":1.4e1"), raw.Replace("\"days\":14", "\"days\":null"),
            raw.Replace("\"days\":14", "\"days\":\"14\""), raw.Replace("\"days\":14", "\"days\":14,\"days\":14"),
            raw.Replace("\"days\":14", "\"unknown\":14"),
            raw.Replace(enrollment.ToString("O", CultureInfo.InvariantCulture), "2027-01-01T00:00:00.0000000+08:00"),
            raw.Replace(enrollment.ToString("O", CultureInfo.InvariantCulture), "2027-01-01"),
            raw.Replace(first.Revision.ToString("N"), Guid.Empty.ToString("N")),
            raw[..^1] + ",\"extra\":1}", raw[..^1] + ",\"revision\":\"" + first.Revision.ToString("N") + "\"}", raw + "{}"
        ];
        foreach (var invalid in malformed)
            Require(!AutoSettlePolicy.TryRead(invalid, out var rejected) && !rejected.Enabled &&
                !rejected.TryGetInactivityAnchor(oldActivity, enrollment.AddDays(1000), out _),
                "Unknown/corrupt persisted policy fails closed, including extreme inactivity.");

        Console.WriteLine("Native automatic settle policy accepted: explicit opt-in/retirement, strict day cutoff, enrollment and revision, malformed refusal.");
    }
}
