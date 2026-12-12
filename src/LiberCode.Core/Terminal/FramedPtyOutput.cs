using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Threading.Channels;

namespace LiberCode.Core.Terminal;

internal enum NativePtyInputMode : byte { Unknown = 0, Canonical = 1, Noncanonical = 2 }

/// <summary>Single-reader local PTY stream. Child bytes cannot impersonate broker mode replies.</summary>
internal sealed class FramedPtyOutput : Stream
{
    private readonly ConcurrentDictionary<int, TaskCompletionSource<NativePtyInputMode>> _pending = new();
    private readonly Channel<ReadOnlyMemory<byte>> _terminal = Channel.CreateBounded<ReadOnlyMemory<byte>>(
        new BoundedChannelOptions(32) { SingleReader = true, SingleWriter = true });
    private readonly CancellationToken _lifetime;
    private ReadOnlyMemory<byte> _current;
    internal Task Completion { get; }
    private int _sequence;
    private int _ended;

    internal FramedPtyOutput(Stream wire, CancellationToken lifetime)
    {
        _lifetime = lifetime;
        Completion = PumpAsync(wire);
    }

    internal async ValueTask<NativePtyInputMode> ProbeAsync(Func<ReadOnlyMemory<byte>, CancellationToken, Task> write,
        CancellationToken cancel)
    {
        if (Volatile.Read(ref _ended) != 0 || cancel.IsCancellationRequested) return NativePtyInputMode.Unknown;
        var id = Interlocked.Increment(ref _sequence);
        var completion = new TaskCompletionSource<NativePtyInputMode>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(id, completion)) return NativePtyInputMode.Unknown;
        try
        {
            if (Volatile.Read(ref _ended) != 0) return NativePtyInputMode.Unknown;
            var packet = new byte[9];
            packet[0] = 3;
            BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), 4);
            BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(5), id);
            await write(packet, cancel).ConfigureAwait(false);
            return await completion.Task.WaitAsync(cancel).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
        { return NativePtyInputMode.Unknown; }
        finally { _pending.TryRemove(id, out _); }
    }

    private async Task PumpAsync(Stream wire)
    {
        Exception? failure = null;
        try
        {
            var header = new byte[5];
            while (await wire.ReadAsync(header.AsMemory(0, 1), _lifetime).ConfigureAwait(false) != 0)
            {
                await wire.ReadExactlyAsync(header.AsMemory(1), _lifetime).ConfigureAwait(false);
                var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1));
                if (header[0] == 1 && length is > 0 and <= 8192)
                {
                    var data = new byte[length];
                    await wire.ReadExactlyAsync(data, _lifetime).ConfigureAwait(false);
                    await _terminal.Writer.WriteAsync(data, _lifetime).ConfigureAwait(false);
                }
                else if (header[0] == 3 && length == 5)
                {
                    var reply = new byte[5];
                    await wire.ReadExactlyAsync(reply, _lifetime).ConfigureAwait(false);
                    var id = BinaryPrimitives.ReadInt32BigEndian(reply);
                    var mode = reply[4] is <= 2 ? (NativePtyInputMode)reply[4] : NativePtyInputMode.Unknown;
                    if (_pending.TryRemove(id, out var receipt)) receipt.TrySetResult(mode);
                }
                else throw new IOException("Unexpected framed PTY data.");
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException)
        {
            if (!_lifetime.IsCancellationRequested) failure = error;
        }
        finally
        {
            Volatile.Write(ref _ended, 1);
            foreach (var (id, _) in _pending)
                if (_pending.TryRemove(id, out var receiver)) receiver.TrySetResult(NativePtyInputMode.Unknown);
            _terminal.Writer.TryComplete(failure);
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length == 0) return 0;
        while (_current.IsEmpty)
        {
            if (!await _terminal.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false)) return 0;
            _terminal.Reader.TryRead(out _current);
        }
        var count = Math.Min(buffer.Length, _current.Length);
        _current[..count].CopyTo(buffer);
        _current = _current[count..];
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
