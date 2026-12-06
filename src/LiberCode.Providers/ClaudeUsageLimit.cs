using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Providers;

// Evidence is scoped to one submitted root turn, not the persistent query or account.
internal sealed partial class ClaudeUsageLimit
{
    private const string UnknownWindow = "unknown";
    private static readonly TimeSpan MaxCooldown = TimeSpan.FromDays(30);
    private readonly Dictionary<string, DateTimeOffset?> _blocked = new(StringComparer.Ordinal);
    private (string Window, DateTimeOffset? ResetAt)? _assistantRejection;
    private bool _authenticationFailed;

    internal void Observe(JsonElement frame)
    {
        switch (frame.Text("type"))
        {
            case "rate_limit_event":
                var info = frame.Field("rate_limit_info");
                var window = Window(info);
                var status = info.Text("status");
                if (status is "allowed" or "allowed_warning" || HasOverage(info))
                {
                    _blocked.Remove(window);
                    if (_assistantRejection?.Window == window) _assistantRejection = null;
                }
                else if (status == "rejected")
                {
                    _blocked[window] = Reset(info);
                }
                break;
            case "assistant":
                var error = frame.Text("error");
                if (error == "authentication_failed") _authenticationFailed = true;
                _assistantRejection = null;
                if (error != "rate_limit") break;
                var native = frame.Field("api_error_params").Field("rate_limit_info");
                if (!HasOverage(native))
                    _assistantRejection = native.Text("status") == "rejected"
                        ? (Window(native), Reset(native))
                        : (UnknownWindow, null);
                break;
        }
    }

    internal ProviderStreamEvent? Terminal(JsonElement frame, DateTimeOffset receivedAt)
    {
        if (frame.Text("type") != "result" || _authenticationFailed) return null;
        var reason = frame.Text("terminal_reason");
        if (reason is not (null or "api_error" or "blocking_limit")) return null;
        var apiStatus = frame.Field("api_error_status");
        var status = apiStatus.ValueKind == JsonValueKind.Number && apiStatus.TryGetInt32(out var code) ? code : (int?)null;
        var failed = frame.Field("is_error").ValueKind == JsonValueKind.True ||
            frame.Text("subtype") is { } subtype && subtype.StartsWith("error_", StringComparison.Ordinal) ||
            reason == "blocking_limit" || reason == "api_error" && status is 429 or 503;
        if (!failed) return null;

        var gatewayReset = GatewayReset(frame, status, reason, receivedAt);
        if (status is not (null or 429) && gatewayReset is null) return null;
        if (status != 429 && gatewayReset is null && _assistantRejection is null && _blocked.Count == 0 && reason != "blocking_limit")
            return null;

        var windows = _blocked
            .Where(v => !(v.Key == UnknownWindow && v.Value is null && gatewayReset is not null))
            .Select(v => v.Value).ToList();
        if (_assistantRejection is { } assistant &&
            !_blocked.ContainsKey(assistant.Window) &&
            !(assistant.Window == UnknownWindow && assistant.ResetAt is null && gatewayReset is not null))
            windows.Add(assistant.ResetAt);
        if (gatewayReset is not null) windows.Add(gatewayReset);

        // An unknown independent window blocks automatic continuation; don't invent its reset.
        DateTimeOffset? reset = windows.Count > 0 && windows.All(v => v is not null) ? windows.Max() : null;
        if (reset is { } absolute && absolute - receivedAt > MaxCooldown) reset = null;
        return new ProviderStreamEvent(ProviderStreamEventKind.Error, "Claude usage limit reached.",
            UsageLimit: new ProviderUsageLimit(reset));
    }

    private static string Window(JsonElement info) => info.Text("rateLimitType") is { Length: > 0 and <= 80 } s ? s : UnknownWindow;

    private static bool HasOverage(JsonElement info) => info.Text("overageStatus") is "allowed" or "allowed_warning" ||
        info.Field("isUsingOverage").ValueKind == JsonValueKind.True ||
        info.Field("overageInUse").ValueKind == JsonValueKind.True;

    private static DateTimeOffset? Reset(JsonElement info)
    {
        var value = info.Field("resetsAt");
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var seconds) ||
            seconds <= 0 || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds()) return null;
        return DateTimeOffset.FromUnixTimeSeconds(seconds);
    }

    private static DateTimeOffset? GatewayReset(JsonElement result, int? status, string? reason, DateTimeOffset now)
    {
        if (reason != "api_error" || result.Text("result") is not { Length: > 0 and <= 4096 } text ||
            !text.StartsWith("API Error:", StringComparison.Ordinal)) return null;
        Match match;
        if (status == 503)
        {
            if (!Gateway503().IsMatch(text)) return null;
            match = CooldownAtEnd().Match(text);
        }
        else if (status == 429)
        {
            if (text.StartsWith("API Error: Request rejected (429) · All credentials for model ", StringComparison.Ordinal))
            {
                match = Gateway429Prefix().Match(text);
                if (!match.Success) match = Gateway429Suffix().Match(text);
            }
            else match = CooldownAtEnd().Match(text);
        }
        else return null;
        if (!match.Success) return null;
        static int Read(Group group) => int.TryParse(group.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        var seconds = Read(match.Groups["h"]) * 3600L + Read(match.Groups["m"]) * 60L + Read(match.Groups["s"]);
        return seconds > 0 && seconds <= MaxCooldown.TotalSeconds && now <= DateTimeOffset.MaxValue.AddSeconds(-seconds)
            ? now.AddSeconds(seconds)
            : null;
    }

    [GeneratedRegex(@"^API Error: 503 \[[^\]\r\n]+\] \[429\]: \{""type"":""error"",""error"":\{""type"":""rate_limit_error"",")]
    private static partial Regex Gateway503();

    [GeneratedRegex(@"\(reset after (?:(?<h>\d{1,6})h ?)?(?:(?<m>\d{1,6})m ?)?(?:(?<s>\d{1,6})s)?\)\.?$")]
    private static partial Regex CooldownAtEnd();

    [GeneratedRegex(@"^API Error: Request rejected \(429\) · All credentials for model [^\s()]+ are cooling down(?: via provider [^\s()]+)? \(reset after (?:(?<h>\d{1,6})h ?)?(?:(?<m>\d{1,6})m ?)?(?:(?<s>\d{1,6})s)?\)")]
    private static partial Regex Gateway429Prefix();

    [GeneratedRegex(@"^API Error: Request rejected \(429\) · All credentials for model [^\s()]+ are cooling down(?: via provider [^\s()]+)? \(last error: [^\r\n]*\) \(reset after (?:(?<h>\d{1,6})h ?)?(?:(?<m>\d{1,6})m ?)?(?:(?<s>\d{1,6})s)?\)\.?$")]
    private static partial Regex Gateway429Suffix();
}
