using System.Text;

namespace LiberCode.Providers;

/// <summary>Bounds startup frames while retaining unread bytes already decoded by the stream.</summary>
internal sealed class ProviderStartupFrameReader(TextReader reader, int maximumCharacters = 4 * 1024 * 1024)
{
    private readonly int _maximumCharacters = maximumCharacters > 0
        ? maximumCharacters : throw new ArgumentOutOfRangeException(nameof(maximumCharacters));
    private readonly char[] _buffer = new char[4096];
    private int _position;
    private int _length;
    private bool _skipLineFeed;
    private bool _failed;

    public ValueTask<string?> ReadStartupLineAsync(CancellationToken ct) => ReadLineAsync(_maximumCharacters, ct);

    // Consumers after the handshake keep the existing turn protocol/limits. They must
    // use the same reader because a single input chunk may contain the first turn frame.
    public ValueTask<string?> ReadUnboundedLineAsync(CancellationToken ct) => ReadLineAsync(null, ct);

    private async ValueTask<string?> ReadLineAsync(int? limit, CancellationToken ct)
    {
        if (_failed) throw OutputLimitExceeded();
        StringBuilder? text = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (_position == _length)
            {
                if (limit is null && text is null && !_skipLineFeed)
                    return await reader.ReadLineAsync(ct).ConfigureAwait(false);
                _length = await reader.ReadAsync(_buffer.AsMemory(), ct).ConfigureAwait(false);
                _position = 0;
                if (_length == 0) return text?.ToString();
            }
            if (_skipLineFeed)
            {
                _skipLineFeed = false;
                if (_buffer[_position] == '\n' && ++_position == _length) continue;
            }

            var available = _buffer.AsSpan(_position, _length - _position);
            var delimiter = available.IndexOfAny('\r', '\n');
            var count = delimiter < 0 ? available.Length : delimiter;
            if (limit is { } bound && count > bound - (text?.Length ?? 0))
            {
                _failed = true;
                throw OutputLimitExceeded();
            }

            if (delimiter >= 0)
            {
                _skipLineFeed = available[delimiter] == '\r';
                _position += count + 1;
                if (text is null) return available[..count].ToString();
                return text.Append(available[..count]).ToString();
            }

            (text ??= new StringBuilder()).Append(available);
            _position += count;
        }
    }

    private static ProviderStartupOutputLimitException OutputLimitExceeded() =>
        new("Provider startup response exceeded the permitted frame size.");
}
