using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalOutputBufferTests
{
    [Fact]
    public async Task FramerDrainsLargeUnterminatedLineAndPreservesOrdinaryLineBoundaries()
    {
        using var reader = new SyntheticReader(8 * 1024 * 1024, "tail\r\n\r\nbody\runtouched", 4096);
        var output = new List<string>();
        await TerminalOutputReader.PumpAsync(reader, output.Add, default);

        Assert.Equal(4, output.Count);
        Assert.Equal(TerminalOutputBuffer.MaximumLineCharacters, output[0].Length);
        Assert.StartsWith("…", output[0]);
        Assert.EndsWith("tail", output[0]);
        Assert.Equal(["", "body", "untouched"], output.Skip(1));

        using var splitReader = new SyntheticReader(0, "x\r\ny\nz\r\n", 1);
        output.Clear();
        await TerminalOutputReader.PumpAsync(splitReader, output.Add, default);
        Assert.Equal(["x", "y", "z"], output);
    }

    [Fact]
    public async Task ConcurrentStreamFloodNeedsOnePublicationAndDoesNotLoseTheExitLine()
    {
        var buffer = new TerminalOutputBuffer();
        var posts = 0;
        void Receive(string text)
        {
            if (buffer.Append(text)) Interlocked.Increment(ref posts);
        }

        var noisy = new string('x', 1024);
        using var stdout = new StringReader(string.Concat(Enumerable.Repeat(noisy + "\n", 700)) + "stdout tail\n");
        using var stderr = new StringReader(string.Concat(Enumerable.Repeat(noisy + "\n", 700)) + "stderr tail\n");
        await Task.WhenAll(Task.Run(() => TerminalOutputReader.PumpAsync(stdout, Receive, default)),
            Task.Run(() => TerminalOutputReader.PumpAsync(stderr, Receive, default)));
        Receive("Terminal exited (code 7).");

        Assert.Equal(1, posts);
        var text = buffer.ReadForPublication();
        Assert.InRange(text.Length, 1, TerminalOutputBuffer.MaximumCharacters);
        Assert.InRange(text.Split('\n').Length, 1, TerminalOutputBuffer.MaximumLines);
        Assert.EndsWith("Terminal exited (code 7).", text);
        Receive("a new update after a reader takes the batch");
        Assert.Equal(2, posts);
    }

    private sealed class SyntheticReader(int fillCount, string suffix, int pieceSize) : TextReader
    {
        private int _remaining = fillCount;
        private int _offset;

        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var maximum = Math.Min(pieceSize, buffer.Length);
            if (_remaining > 0)
            {
                var count = Math.Min(maximum, _remaining);
                buffer.Span[..count].Fill('x');
                _remaining -= count;
                return ValueTask.FromResult(count);
            }
            var length = Math.Min(maximum, suffix.Length - _offset);
            suffix.AsSpan(_offset, length).CopyTo(buffer.Span);
            _offset += length;
            return ValueTask.FromResult(length);
        }
    }
}
