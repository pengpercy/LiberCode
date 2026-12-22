using System.Text.Json;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

// A passive classifier for the exact, already admitted native process. The
// stdout observer and the sequential consumer each keep their own instance:
// read-ahead may revoke authority, but must never grant it to a queued frame.
internal sealed class PiOwnedRetry(bool enabled, bool hasCompactTransport)
{
    internal enum Decision { Ordinary, Intermediate, Started, Recovered, FailedPending, Reject, TerminalFailure }
    private enum Phase { Ordinary, WaitingStart, Running, Recovered, Failed, Rejected }

    private Phase _phase;
    private bool _promptAccepted;
    private bool _agentStarted;
    private bool _approvalObserved;

    public int Attempt { get; private set; }
    public int Maximum { get; private set; }
    public bool HasObservedRetry => _phase != Phase.Ordinary;

    internal Decision Observe(JsonElement frame)
    {
        if (!enabled) return Decision.Ordinary;
        var type = frame.Text("type");
        if (_phase == Phase.Rejected) return Decision.Reject;
        if (_phase == Phase.Failed)
            return type is "agent_end" or "agent_settled" ? Decision.TerminalFailure : Decision.FailedPending;

        // A second prompt response cannot be a retry receipt. Reject before
        // the normal prompt error handler could surface arbitrary error text.
        if (_phase != Phase.Ordinary && type == "response" &&
            (frame.Text("id") == "prompt" || frame.Text("command") == "prompt")) return Reject();

        if (type == "response" && frame.Text("id") == "prompt" && frame.Text("command") == "prompt" &&
            frame.Field("success").ValueKind == JsonValueKind.True)
            _promptAccepted = true;
        if (type == "agent_start" && _promptAccepted) _agentStarted = true;
        if (type == "extension_ui_request")
        {
            _approvalObserved = true;
            if (_phase is Phase.WaitingStart or Phase.Running) return Reject();
        }

        if (type == "agent_end" && frame.Field("willRetry").ValueKind is not
            (JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False))
            return Reject();
        if (type == "agent_end" && frame.Field("willRetry").ValueKind == JsonValueKind.True)
        {
            // Never carry a possibly queued unfinished approval or a compact
            // lease through retry. This deliberately excludes all active
            // compact transports rather than reopening their admission.
            if (!_promptAccepted || !_agentStarted || _approvalObserved || hasCompactTransport ||
                _phase == Phase.WaitingStart) return Reject();
            _phase = Phase.WaitingStart;
            return Decision.Intermediate;
        }

        if ((type is "agent_end" or "agent_settled") && (_phase is Phase.WaitingStart or Phase.Running))
            return Reject(); // no matching successful retry completion

        if (type == "auto_retry_start")
        {
            if (_phase is not (Phase.WaitingStart or Phase.Running) ||
                !PositiveInteger(frame, "attempt", out var attempt) ||
                !PositiveInteger(frame, "maxAttempts", out var maximum) ||
                maximum < attempt || attempt <= Attempt || (Attempt > 0 && maximum != Maximum) ||
                frame.Field("delayMs") is not { ValueKind: JsonValueKind.Number } delay ||
                !delay.TryGetInt32(out var milliseconds) || milliseconds < 0) return Reject();
            Attempt = attempt;
            Maximum = maximum;
            _phase = Phase.Running;
            return Decision.Started;
        }

        if (type == "auto_retry_end")
        {
            if (_phase != Phase.Running || !PositiveInteger(frame, "attempt", out var attempt) ||
                attempt != Attempt) return Reject();
            switch (frame.Field("success").ValueKind)
            {
                case JsonValueKind.True:
                    _phase = Phase.Recovered;
                    return Decision.Recovered;
                case JsonValueKind.False:
                    _phase = Phase.Failed;
                    return Decision.FailedPending;
                default:
                    return Reject();
            }
        }
        return Decision.Ordinary;
    }

    // The ordinary last agent_end may be followed by agent_settled
    // while the existing exact get_state request is outstanding. Do not
    // discard contradictory retry/approval/new-work frames en route to it.
    internal bool AllowsTerminalProbeFrame(JsonElement frame) =>
        frame.ValueKind == JsonValueKind.Object && Observe(frame) == Decision.Ordinary &&
        frame.Text("type") is not ("agent_start" or "extension_ui_request" or "message_update" or
            "tool_execution_start" or "compaction_start");

    private Decision Reject()
    {
        _phase = Phase.Rejected;
        return Decision.Reject;
    }

    private static bool PositiveInteger(JsonElement frame, string name, out int value)
    {
        value = 0;
        return frame.Field(name) is { ValueKind: JsonValueKind.Number } field &&
            field.TryGetInt32(out value) && value > 0;
    }
}
