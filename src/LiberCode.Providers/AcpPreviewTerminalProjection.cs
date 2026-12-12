using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Providers;

/// <summary>Passively displays an agent-owned ACP v2 terminal; none of its fields grant execution authority.</summary>
internal sealed class AcpPreviewTerminalProjection
{
    private const int MaximumTerminals = 32;
    private const int MaximumEncodedChunk = 128 * 1024;
    private readonly Dictionary<string, Terminal> _terminals = new(StringComparer.Ordinal);

    internal ProviderStreamEvent? Observe(JsonElement update, string kind)
    {
        if (update.Text("terminalId") is not { Length: > 0 and <= 512 } id || id.Any(char.IsControl)) return null;
        var snapshot = kind == "terminal_update";
        var explicitCommand = update.Text("command");
        var registered = false;
        if (!_terminals.TryGetValue(id, out var terminal))
        {
            // A raw chunk cannot claim, resume, or retarget an independent
            // terminal. Only a typed snapshot after admission can open it.
            if (!snapshot || explicitCommand is not { Length: > 0 and <= 2048 } command ||
                command.Any(char.IsControl) || _terminals.Count >= MaximumTerminals) return null;
            terminal = new(command);
            _terminals.Add(id, terminal);
            registered = true;
        }
        if (terminal.Finished || explicitCommand is not null && explicitCommand != terminal.Command) return null;

        var data = snapshot ? update.Field("output").Text("data") : update.Text("data");
        var previous = terminal.Output;
        if (data is { Length: <= MaximumEncodedChunk })
        {
            byte[]? bytes = null;
            try { bytes = Convert.FromBase64String(data); }
            catch (FormatException) { }
            if (bytes is not null)
            {
                if (snapshot)
                {
                    terminal.Decoder.Reset();
                    terminal.Output = "";
                }
                terminal.Append(bytes, flush: false);
            }
        }

        var exit = update.Field("exitStatus").Field("exitCode");
        if (snapshot && exit.ValueKind == JsonValueKind.Number && exit.TryGetInt32(out var code))
        {
            terminal.Append(ReadOnlySpan<byte>.Empty, flush: true);
            // Keep the identity until the prompt ends so replay cannot reopen it.
            terminal.Finished = true;
            return Event(ProviderStreamEventKind.ToolCallCompleted, code);
        }

        return registered || terminal.Output != previous ? Event(ProviderStreamEventKind.ToolCallStarted, null) : null;

        ProviderStreamEvent Event(ProviderStreamEventKind operation, int? exitCode) =>
            new(operation, terminal.Command, Detail: terminal.Output, ActivityId: "acp-terminal:" + id,
                Activity: ActivityKind.Command, ToolFailed: exitCode is not null and not 0)
            {
                CommandExitCode = exitCode,
            };
    }

    private sealed class Terminal(string command)
    {
        internal string Command { get; } = command;
        internal Decoder Decoder { get; } = Encoding.UTF8.GetDecoder();
        internal string Output { get; set; } = "";
        internal bool Finished { get; set; }

        internal void Append(ReadOnlySpan<byte> bytes, bool flush)
        {
            var characters = new char[bytes.Length + 4];
            var length = Decoder.GetChars(bytes, characters, flush);
            if (length > 0)
                Output = TimelineToolOutput.RetainTail(string.Concat(Output.AsSpan(), characters.AsSpan(0, length))) ?? "";
        }
    }
}
