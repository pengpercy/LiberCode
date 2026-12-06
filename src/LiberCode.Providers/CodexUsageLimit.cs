using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Contracts;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

/// <summary>One app-server turn's evidence; never infer limits from Tool/Markdown text.</summary>
internal sealed partial class CodexUsageLimit(TimeZoneInfo? zone)
{
    private const string Sharing = "subscription_sharing_usage_limit_exceeded";
    private const string Workplace = "subscription_sharing_workplace_individual_usage_limit_exceeded";
    private Evidence? _notification;
    private Window? _primary, _secondary, _individual;
    public int SnapshotVersion { get; private set; }

    public static TimeZoneInfo? ProcessZone(System.Diagnostics.ProcessStartInfo start, bool remote)
    {
        if (remote) return null; // SSH resolves local-time prose on its own host.
        if (start.Environment.TryGetValue("TZ", out var value) && !string.IsNullOrWhiteSpace(value))
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(value.TrimStart(':')); }
            catch (TimeZoneNotFoundException) { return null; }
            catch (InvalidTimeZoneException) { return null; }
        }
        return TimeZoneInfo.Local;
    }

    public void ObserveError(JsonElement body)
    {
        if (body.Field("willRetry").ValueKind == JsonValueKind.True) return;
        _notification = ReadError(body.Field("error"));
    }

    public void ObserveSnapshot(JsonElement snapshot)
    {
        if (snapshot.ValueKind != JsonValueKind.Object ||
            snapshot.Text("limitId") is { Length: > 0 } id && id != "codex") return;
        Merge(ref _primary, snapshot.Field("primary"), "usedPercent", false);
        Merge(ref _secondary, snapshot.Field("secondary"), "usedPercent", false);
        Merge(ref _individual, snapshot.Field("individualLimit"), "remainingPercent", true);
        SnapshotVersion++;
    }

    public static JsonElement ReadSnapshot(JsonElement response)
    {
        var byId = response.Field("rateLimitsByLimitId").Field("codex");
        return byId.ValueKind == JsonValueKind.Object ? byId : response.Field("rateLimits");
    }

    public (ProviderUsageLimit Limit, string? SafeMessage, bool NeedsAccountRead)? AtTerminal(JsonElement error, DateTimeOffset now)
    {
        var terminal = ReadError(error);
        var evidence = terminal;
        if (terminal is null || (!terminal.IsLimited && !terminal.Decisive &&
            _notification is { IsLimited: true } earlier &&
            (terminal.Message is null || terminal.Message == earlier.Message)))
            evidence = _notification;
        if (evidence is not { IsLimited: true }) return null;
        if (evidence.SharingCode is { } code)
            return (new(null, ObservedAt: now), code == Workplace
                ? "You reached your workspace's limit for using ChatGPT in other apps."
                : "Your ChatGPT usage limit was reached.", false);
        var reset = SnapshotReset(now) ?? MessageReset(evidence.Message, now, zone);
        return (new(reset, zone?.Id, ObservedAt: now), null, reset is null);
    }

    private DateTimeOffset? SnapshotReset(DateTimeOffset now)
    {
        var exhausted = new[] { _primary, _secondary, _individual }.OfType<Window>().Where(w => w.Exhausted).ToArray();
        if (exhausted.Length == 0 || exhausted.Any(w => w.ResetAt is null)) return null;
        var reset = exhausted.Max(w => w.ResetAt);
        return reset > now ? reset : null;
    }

    private static void Merge(ref Window? slot, JsonElement value, string percentName, bool remaining)
    {
        if (value.ValueKind == JsonValueKind.Undefined) return;
        slot = null;
        var percent = value.Field(percentName);
        if (percent.ValueKind != JsonValueKind.Number || !percent.TryGetDouble(out var amount) || !double.IsFinite(amount)) return;
        var epoch = value.Field("resetsAt");
        DateTimeOffset? reset = null;
        if (epoch.ValueKind == JsonValueKind.Number && epoch.TryGetInt64(out var seconds) &&
            seconds is > 0 and <= 253402300799)
            reset = DateTimeOffset.FromUnixTimeSeconds(seconds);
        slot = new(remaining ? amount <= 0 : amount >= 100, reset);
    }

    private static Evidence? ReadError(JsonElement error)
    {
        if (error.ValueKind != JsonValueKind.Object) return null;
        var message = error.Text("message");
        var detail = error.Text("additionalDetails");
        var info = error.Field("codexErrorInfo");
        var code = info.ValueKind == JsonValueKind.String ? info.GetString() :
            info.ValueKind == JsonValueKind.Object ? info.EnumerateObject().Select(x => x.Name).FirstOrDefault() : null;
        var statusField = info.Field("responseTooManyFailedAttempts").Field("httpStatusCode");
        int? status = statusField.ValueKind == JsonValueKind.Number && statusField.TryGetInt32(out var n) ? n : null;
        var managed = ManagedCode(error.Text("code")) ?? ManagedCode(message) ?? ManagedCode(detail);
        return new(message,
            managed is not null || code is "usageLimitExceeded" or "rateLimitExceeded" || status == 429,
            managed is not null || code is not (null or "other" or "responseTooManyFailedAttempts") || status is not null,
            managed);
    }

    private static string? ManagedCode(string? value)
    {
        if (value is Sharing or Workplace) return value;
        if (value is null || value.Length > 4096) return null;
        if (value.Contains("has reached their Subscription Sharing usage limit", StringComparison.Ordinal))
            return Sharing;
        if (!value.AsSpan().TrimStart().StartsWith("{", StringComparison.Ordinal)) return null;
        try
        {
            using var doc = JsonDocument.Parse(value);
            var code = doc.RootElement.Text("code") ?? doc.RootElement.Field("error").Text("code");
            return code is Sharing or Workplace ? code : null;
        }
        catch (JsonException) { return null; }
    }

    internal static DateTimeOffset? MessageReset(string? message, DateTimeOffset now, TimeZoneInfo? zone)
    {
        if (message is null || message.Length > 4096 || zone is null) return null;
        var match = ResetText().Match(message);
        if (!match.Success) return null;
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var date = new DateTime(local.Year, local.Month, local.Day);
        if (match.Groups[1].Success &&
            !DateTime.TryParseExact(
                $"{match.Groups[1].Value} {match.Groups[2].Value} {match.Groups[3].Value}", "MMM d yyyy",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return null;
        if (!int.TryParse(match.Groups[4].Value, out var hour) || hour is < 1 or > 12 ||
            !int.TryParse(match.Groups[5].Value, out var minute) || minute > 59) return null;
        hour = hour % 12 + (match.Groups[6].Value == "PM" ? 12 : 0);
        // Codex prints to minute precision; do not resume before that minute ends.
        if (date == DateTime.MaxValue.Date && hour == 23 && minute == 59) return null;
        var wall = date.AddMinutes(hour * 60 + minute + 1);
        if (zone.IsInvalidTime(wall)) return null;
        // At fall-back use the later occurrence rather than a premature retry.
        var offset = zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).Min() : zone.GetUtcOffset(wall);
        try
        {
            var reset = new DateTimeOffset(wall, offset).ToUniversalTime();
            return reset > now ? reset : null;
        }
        catch (ArgumentException) { return null; }
    }

    [GeneratedRegex(@"[Tt]ry again at (?:([A-Z][a-z]{2}) (\d{1,2})(?:st|nd|rd|th), (\d{4}) )?(\d{1,2}):(\d{2}) ([AP]M)\.", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ResetText();

    private sealed record Evidence(string? Message, bool IsLimited, bool Decisive, string? SharingCode);
    private sealed record Window(bool Exhausted, DateTimeOffset? ResetAt);
}
