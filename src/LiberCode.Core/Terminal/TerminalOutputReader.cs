namespace LiberCode.Core.Terminal;

/// <summary>Frames redirected output without allocating an unbounded string for a line.</summary>
internal static class TerminalOutputReader
{
    internal static async Task PumpAsync(TextReader reader, Action<string> receive, CancellationToken ct)
    {
        var input = new char[4096];
        var line = new char[TerminalOutputBuffer.MaximumLineCharacters];
        var count = 0;
        var next = 0;
        var truncated = false;
        var skipLineFeed = false;
        while (!ct.IsCancellationRequested)
        {
            var read = await reader.ReadAsync(input.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0) break;
            for (var i = 0; i < read && !ct.IsCancellationRequested; i++)
            {
                var value = input[i];
                if (skipLineFeed)
                {
                    skipLineFeed = false;
                    if (value == '\n') continue;
                }
                if (value is '\r' or '\n')
                {
                    Emit();
                    skipLineFeed = value == '\r';
                    continue;
                }
                line[next] = value;
                if (++next == line.Length) next = 0;
                if (count < line.Length) count++;
                else truncated = true;
            }
        }
        if (!ct.IsCancellationRequested && count > 0) Emit();

        void Emit()
        {
            if (truncated)
            {
                // Reserve room for the truncation marker and keep the tail
                // without beginning on half of a UTF-16 surrogate pair.
                var start = (next + 1) % line.Length;
                var length = line.Length - 1;
                if (char.IsLowSurrogate(line[start]))
                {
                    start = (start + 1) % line.Length;
                    length--;
                }
                var first = Math.Min(length, line.Length - start);
                receive("…" + new string(line, start, first) + new string(line, 0, length - first));
            }
            else receive(new string(line, 0, count));
            count = 0;
            next = 0;
            truncated = false;
        }
    }
}
