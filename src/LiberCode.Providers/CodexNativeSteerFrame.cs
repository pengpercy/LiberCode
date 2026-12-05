using System.Globalization;
using System.Text.Json;
using LiberCode.Core.Orchestration;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

/// <summary>Correlated native Codex App Server turn/steer request and response frames.</summary>
internal static class CodexNativeSteerFrame
{
    public static string Request(int id, NativeSteerRequest request) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id.ToString(CultureInfo.InvariantCulture) +
        ",\"method\":\"turn/steer\",\"params\":{\"threadId\":" + Quote(request.ThreadId) +
        ",\"expectedTurnId\":" + Quote(request.ExpectedTurnId) +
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
