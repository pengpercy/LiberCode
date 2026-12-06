using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Providers;

// Transport observation only: the native provider owns retries and their scheduling.
internal sealed partial class CodexProviderRetry
{
    private ProviderRetryProgress? _current;
    private string? _lastFailure;

    internal ProviderRetryProgress? Observe(JsonElement frame, DateTimeOffset at)
    {
        var error = frame.Field("error");
        if (frame.Field("willRetry").ValueKind == JsonValueKind.False)
        {
            _lastFailure = ReadDetail(error);
            return null;
        }
        if (frame.Field("willRetry").ValueKind != JsonValueKind.True) return null;
        _lastFailure = null;
        var match = CountPattern().Match(error.Text("message") ?? "");
        var attempt = 0;
        var maximum = 0;
        var explicitCount = match.Success &&
            int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out attempt)
            && int.TryParse(match.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out maximum);
        // A count-less "waiting for network" retries indefinitely; don't carry over the former /5.
        var numbered = explicitCount && attempt > 0 && maximum >= attempt;
        var previous = _current?.Attempt ?? 0;
        _current = new(numbered ? attempt : previous == int.MaxValue ? previous : previous + 1,
            numbered ? maximum : null, ReadDetail(error) ?? "", _current?.StartedAt ?? at);
        return _current;
    }

    internal ProviderRetryProgress? Fail(JsonElement completionError) => _current is { } retry
        ? retry with { Detail = ReadDetail(completionError, detailOnly: true) ?? _lastFailure ??
            ReadDetail(completionError) ?? retry.Detail }
        : null;

    private static string? ReadDetail(JsonElement error, bool detailOnly = false)
    {
        var detail = error.Text("additionalDetails");
        if (string.IsNullOrWhiteSpace(detail) && !detailOnly) detail = error.Text("message");
        if (string.IsNullOrWhiteSpace(detail)) return null;
        // Render plain text, limit response body size, and do not save common credential forms.
        detail = CredentialPattern().Replace(detail, "$1$2[redacted]");
        return new string(detail.Where(c => (!char.IsControl(c) || c is '\n' or '\t') &&
            char.GetUnicodeCategory(c) != UnicodeCategory.Format).Take(2048).ToArray()).Trim();
    }

    [GeneratedRegex(@"\b([0-9]+)\s*/\s*([0-9]+)\b", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex CountPattern();

    [GeneratedRegex("""(\b[a-z][a-z0-9+.-]*://)[^\s/@]+@|(\b(?:Bearer|Basic)\s+|\b(?:api[_-]?key|access[_-]?token|token|password)\s*["']?\s*[:=]\s*["']?)[^\s"'&,;<>]+""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex CredentialPattern();
}
