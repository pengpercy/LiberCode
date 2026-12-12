using System.Text.Json;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

public sealed partial class AcpClientDriver
{
    private const string PreviewBusyRefusal =
        "Agent is already processing. Use steer() or followUp() to queue messages, or wait for completion.";

    private static bool IsExactPreviewBusyRefusal(JsonElement frame)
    {
        if (!UniqueObject(frame) || frame.Text("jsonrpc") != "2.0" ||
            frame.Field("method").ValueKind != JsonValueKind.Undefined ||
            frame.Field("result").ValueKind != JsonValueKind.Undefined ||
            frame.Field("id") is not { ValueKind: JsonValueKind.Number } id ||
            !id.TryGetInt32(out var actualId) || actualId != PreviewPromptRequestId)
            return false;

        var error = frame.Field("error");
        return UniqueObject(error) &&
            error.Field("code") is { ValueKind: JsonValueKind.Number } code &&
            code.TryGetInt32(out var actualCode) && actualCode == -32603 &&
            error.Text("message") == PreviewBusyRefusal;

        static bool UniqueObject(JsonElement obj)
        {
            if (obj.ValueKind != JsonValueKind.Object) return false;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in obj.EnumerateObject())
                if (names.Count >= 32 || !names.Add(field.Name)) return false;
            return true;
        }
    }

    // The single stdout pump can already have buffered an ACK or session work
    // while the turn's consumer is in backoff. Such evidence vetoes a retry.
    private sealed class PreviewBusyRetryFence(string sessionId)
    {
        private readonly object _gate = new();
        private bool _armed, _blocked, _spent;

        internal void Arm()
        {
            lock (_gate) _armed = true;
        }

        internal void Observe(string line)
        {
            lock (_gate)
            {
                if (!_armed || _blocked || _spent) return;
                var frame = Parse(line);
                if (frame.ValueKind != JsonValueKind.Object ||
                    frame.IsResponse(PreviewPromptRequestId) && !IsExactPreviewBusyRefusal(frame))
                {
                    _blocked = true;
                    return;
                }

                var method = frame.Text("method");
                var body = frame.Field("params");
                if (body.Text("sessionId") != sessionId) return;
                if (method == "session/request_permission")
                {
                    _blocked = true;
                    return;
                }
                if (method != "session/update") return;
                var update = body.Field("update");
                var kind = update.Text("sessionUpdate");
                if (kind is "available_commands_update" or "config_option_update" or "current_mode_update" ||
                    kind == "state_update" && update.Text("state") == "idle" &&
                    update.Field("stopReason").ValueKind == JsonValueKind.Undefined)
                    return;
                _blocked = true;
            }
        }

        internal Task? TryBeginRetry(Func<bool> stillAuthorized, Func<Task> beginSend)
        {
            lock (_gate)
            {
                if (!_armed || _blocked || _spent || !stillAuthorized()) return null;
                _spent = true;
                // Start, but do not wait for, the sole retry in the same
                // ordering as observations from the existing pump.
                return beginSend();
            }
        }
    }
}
