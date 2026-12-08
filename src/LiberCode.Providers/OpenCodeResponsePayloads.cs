using System.Buffers;
using System.Text;
using System.Text.Json;

namespace LiberCode.Providers;

/// <summary>Parsing for the existing OpenCode HTTP response consumers. Never connects or sends requests.</summary>
internal static class OpenCodeResponsePayloads
{
    internal static bool IsEventStream(HttpContent content) =>
        string.Equals(content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase);

    internal static async Task<JsonElement> ReadJsonAsync(HttpContent content, CancellationToken token) =>
        ProviderWire.Parse(await content.ReadAsStringAsync(token).ConfigureAwait(false));

    internal static async Task<EventReader> OpenEventStreamAsync(HttpContent content, CancellationToken token)
    {
        if (!IsEventStream(content)) throw new InvalidDataException("Response media type is not SSE.");
        return new(await content.ReadAsStreamAsync(token).ConfigureAwait(false));
    }

    internal sealed class EventReader(Stream body) : IAsyncDisposable
    {
        // This path carries notifications/approvals, not multi-megabyte
        // response bodies. Bound complete events and unfinished lines alike.
        internal const int MaximumEventBytes = 1024 * 1024;
        internal const int ChunkBytes = 4096;

        private static readonly UTF8Encoding Utf8 = new(false, throwOnInvalidBytes: true);
        private static readonly byte[] Utf8Bom = [0xef, 0xbb, 0xbf];
        private Stream? _body = body;
        private readonly byte[] _chunk = new byte[ChunkBytes];
        private readonly ArrayBufferWriter<byte> _line = new();
        private readonly StringBuilder _data = new();
        private int _offset;
        private int _length;
        private int _frameBytes;
        private bool _hasData;
        private bool _firstLine = true;
        private bool _finished;
        private bool _skipLfAfterCr;
        private bool _lfIsInCurrentFrame;

        internal async ValueTask<string?> ReadAsync(CancellationToken token)
        {
            if (token.IsCancellationRequested)
            {
                ReleaseBody();
                token.ThrowIfCancellationRequested();
            }
            if (_finished) return null;
            var source = _body ?? throw new ObjectDisposedException(nameof(EventReader));
            // A body read may be parked even when the implementation ignores the
            // read token. Closing our owned body also releases that read.
            using var registration = token.UnsafeRegister(static state => ((EventReader)state!).ReleaseBody(), this);
            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    if (_offset == _length)
                    {
                        _length = await source.ReadAsync(_chunk.AsMemory(), token).ConfigureAwait(false);
                        _offset = 0;
                        if (_length == 0)
                        {
                            // As in SSE, EOF is not an implicit event delimiter.
                            _finished = true;
                            ReleaseBody();
                            return null;
                        }
                    }

                    if (_skipLfAfterCr)
                    {
                        _skipLfAfterCr = false;
                        if (_chunk[_offset] == (byte)'\n')
                        {
                            if (_lfIsInCurrentFrame) CountBytes(1);
                            _offset++;
                            continue;
                        }
                    }

                    var unread = _chunk.AsSpan(_offset, _length - _offset);
                    var newline = unread.IndexOfAny((byte)'\r', (byte)'\n');
                    if (newline < 0)
                    {
                        CountBytes(unread.Length);
                        _line.Write(unread);
                        _offset = _length;
                        continue;
                    }

                    CountBytes(newline + 1);
                    _line.Write(unread[..newline]);
                    var blank = _line.WrittenCount == 0;
                    _skipLfAfterCr = unread[newline] == (byte)'\r';
                    _lfIsInCurrentFrame = !blank;
                    _offset += newline + 1;
                    var payload = FinishLine();
                    if (payload is not null) return payload;
                }
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException)
            {
                ReleaseBody();
                token.ThrowIfCancellationRequested();
                throw;
            }
            catch (DecoderFallbackException)
            {
                ReleaseBody();
                throw new InvalidDataException("SSE event is not valid UTF-8.");
            }
        }

        private void CountBytes(int count)
        {
            if (count > MaximumEventBytes - _frameBytes)
            {
                ReleaseBody();
                throw new InvalidDataException("SSE event exceeded the response size limit.");
            }
            _frameBytes += count;
        }

        private string? FinishLine()
        {
            var line = _line.WrittenSpan;
            if (_firstLine)
            {
                _firstLine = false;
                if (line.StartsWith(Utf8Bom)) line = line[3..];
            }
            string? result = null;
            if (line.IsEmpty)
            {
                if (_data.Length != 0) result = _data.ToString();
                _data.Clear();
                _hasData = false;
                _frameBytes = 0;
            }
            else if (line.StartsWith("data:"u8))
            {
                if (_hasData) _data.Append('\n');
                _data.Append(Utf8.GetString(line[5..]).AsSpan().TrimStart());
                _hasData = true;
            }
            _line.Clear();
            return result;
        }

        private void ReleaseBody()
        {
            if (Interlocked.Exchange(ref _body, null) is not { } stream) return;
            try { stream.Dispose(); }
            catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
            { /* An unavailable body must not strand the owning session. */ }
        }

        public ValueTask DisposeAsync()
        {
            ReleaseBody();
            return ValueTask.CompletedTask;
        }
    }
}
