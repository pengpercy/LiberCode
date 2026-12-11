using System.Globalization;
using System.Text.Json;
using LiberCode.Core.Orchestration;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

/// <summary>Correlated native Codex App Server turn/steer request and response frames.</summary>
internal static class CodexNativeSteerFrame
{
    internal enum TierReceipt { Unknown, Applied, Unsupported, Rejected }

    public static string SettingsUpdate(int id, NativeSteerRequest request) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id.ToString(CultureInfo.InvariantCulture) +
        ",\"method\":\"thread/settings/update\",\"params\":{\"threadId\":" + Quote(request.ThreadId) +
        ",\"serviceTier\":" + Quote(request.ServiceTier!) + "}}";

    public static TierReceipt ReadSettingsReply(int id, JsonElement frame)
    {
        if (!frame.IsResponse(id)) return TierReceipt.Unknown;
        var result = frame.Field("result");
        var error = frame.Field("error");
        if (error.ValueKind == JsonValueKind.Undefined && result.ValueKind == JsonValueKind.Object)
            return TierReceipt.Applied;
        if (result.ValueKind != JsonValueKind.Undefined || error.ValueKind != JsonValueKind.Object ||
            error.Field("code") is not { ValueKind: JsonValueKind.Number } code || !code.TryGetInt32(out var number) ||
            error.Text("message") is not { Length: > 0 })
            return TierReceipt.Unknown;
        return number == -32601 ? TierReceipt.Unsupported : TierReceipt.Rejected;
    }

    public static string Request(int id, NativeSteerRequest request) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id.ToString(CultureInfo.InvariantCulture) +
        ",\"method\":\"turn/steer\",\"params\":{\"threadId\":" + Quote(request.ThreadId) +
        ",\"expectedTurnId\":" + Quote(request.ExpectedTurnId) +
        (request.ClientUserMessageId is { } message ? ",\"clientUserMessageId\":" + Quote(message) : "") +
        ",\"input\":[{\"type\":\"text\",\"text\":" + Quote(request.Text) + "}]}}";

    public static NativeSteerReceipt ReadReply(int id, string line) => ReadReply(id, Parse(line));

    public static NativeSteerReceipt ReadReply(int id, JsonElement frame)
    {
        if (!frame.IsResponse(id)) return new(null);
        var result = frame.Field("result");
        var error = frame.Field("error");
        if (error.ValueKind == JsonValueKind.Object && result.ValueKind == JsonValueKind.Undefined &&
            error.Field("code").ValueKind == JsonValueKind.Number && error.Text("message") is not null)
            return new(null, Rejected: true);
        return new(error.ValueKind == JsonValueKind.Undefined ? result.Text("turnId") : null);
    }
}
