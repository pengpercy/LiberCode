namespace LiberCode.Core.Terminal;

/// <summary>A bounded transcript with one outstanding UI publication at a time.</summary>
public sealed class TerminalOutputBuffer
{
    public const int MaximumLineCharacters = 4096;
    public const int MaximumCharacters = 65_536;
    public const int MaximumLines = 300;

    private readonly Lock _gate = new();
    private readonly Queue<string> _lines = new();
    private int _length;
    private bool _publicationPending;

    /// <summary>Append a line and return true only if the caller needs to schedule a new publication.</summary>
    public bool Append(string line)
    {
        if (line.Length > MaximumLineCharacters)
        {
            var start = line.Length - MaximumLineCharacters + 1;
            if (char.IsLowSurrogate(line[start])) start++;
            line = "…" + line[start..];
        }
        lock (_gate)
        {
            _lines.Enqueue(line);
            _length += line.Length + 1;
            while (_lines.Count > MaximumLines || _length > MaximumCharacters)
                _length -= _lines.Dequeue().Length + 1;
            if (_publicationPending) return false;
            _publicationPending = true;
            return true;
        }
    }

    public string ReadForPublication()
    {
        lock (_gate)
        {
            _publicationPending = false;
            return string.Join('\n', _lines);
        }
    }
}
