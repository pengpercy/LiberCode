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
    private bool _closed;

    /// <summary>Append a line and return true only if the caller needs to schedule a new publication.</summary>
    public bool Append(string line)
    {
        lock (_gate)
        {
            if (_closed) return false;
            if (line.Length > MaximumLineCharacters)
            {
                var start = line.Length - MaximumLineCharacters + 1;
                if (char.IsLowSurrogate(line[start])) start++;
                line = "…" + line[start..];
            }
            _lines.Enqueue(line);
            _length += line.Length + 1;
            while (_lines.Count > MaximumLines || _length > MaximumCharacters)
                _length -= _lines.Dequeue().Length + 1;
            if (_publicationPending) return false;
            _publicationPending = true;
            return true;
        }
    }

    /// <summary>Claims one queued UI update and lets later lines request the next update.</summary>
    public bool TryReadPendingPublication(out string output)
    {
        lock (_gate)
        {
            output = "";
            if (_closed || !_publicationPending) return false;
            _publicationPending = false;
            output = string.Join('\n', _lines);
            return true;
        }
    }

    /// <summary>Retires a disposed terminal's unpublished in-memory transcript.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
            _publicationPending = false;
            _lines.Clear();
            _length = 0;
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
