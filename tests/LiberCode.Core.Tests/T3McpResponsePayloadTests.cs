using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

/// <summary>Frozen T3 MCP response fixtures on the app's real HTTP SSE reader. No network transport is opened.</summary>
public sealed class T3McpResponsePayloadTests
{
    public static TheoryData<string> FrozenSeparators => new()
        { "\n\n", "\r\r", "\r\n\r\n", "\r\n\n", "\n\r", "\n\r\n", "\r\r\n", "\r\n\r" };

    // Frozen T3 packages/shared/src/mcpResponsePayloads.test.ts:8–72.
    [Theory]
    [MemberData(nameof(FrozenSeparators))]
    public async Task EveryChunkBoundaryPreservesMultiLineJsonCrLfAndUtf8(string separator)
    {
        foreach (var dataSplit in new[] { "\n", "\r", "\r\n" })
        {
            var bytes = Encoding.UTF8.GetBytes(": keep-alive" + separator + "data: {\"id\":1," +
                dataSplit + "data: \"result\":{\"text\":\"café😀\"}}" + separator +
                "data: {\"id\":2,\"result\":{}}\n\ndata: {\"id\":3}");
            for (var cut = 0; cut <= bytes.Length; cut++)
            {
                using var body = new SyntheticBody([bytes.AsMemory(0, cut), bytes.AsMemory(cut)]);
                using var content = Content(body);
                await using var reader = await OpenCodeResponsePayloads.OpenEventStreamAsync(content, default);
                using var first = JsonDocument.Parse(Assert.IsType<string>(await reader.ReadAsync(default)));
                using var second = JsonDocument.Parse(Assert.IsType<string>(await reader.ReadAsync(default)));
                Assert.Equal(1, first.RootElement.GetProperty("id").GetInt32());
                Assert.Equal("café😀", first.RootElement.GetProperty("result").GetProperty("text").GetString());
                Assert.Equal(2, second.RootElement.GetProperty("id").GetInt32());
                Assert.Empty(second.RootElement.GetProperty("result").EnumerateObject());
                Assert.Null(await reader.ReadAsync(default)); // unfinished last frame is not delivered
                Assert.Null(await reader.ReadAsync(default));
                Assert.True(body.IsDisposed);
            }
        }

        // The body stays open and withholds the next chunk. All 8 ways of
        // spelling the separator must emit before waiting for more bytes.
        using var stalled = new SyntheticBody([Encoding.UTF8.GetBytes("data: {\"id\":4}" + separator)], keepOpen: true);
        using var streamingContent = Content(stalled);
        await using (var reader = await OpenCodeResponsePayloads.OpenEventStreamAsync(streamingContent, default))
        {
            using var result = JsonDocument.Parse(Assert.IsType<string>(
                await reader.ReadAsync(default).AsTask().WaitAsync(TimeSpan.FromSeconds(5))));
            Assert.Equal(4, result.RootElement.GetProperty("id").GetInt32());
            Assert.False(stalled.IsDisposed);
        }
        Assert.True(stalled.IsDisposed);
    }

    // Frozen T3 :74–96. The exact upstream 8 MiB fixture is deliberately
    // rejected by the app's smaller approval/event budget, not counted as parity.
    [Fact]
    public async Task BoundedSmallChunkEventsSucceedButFrozenEightMiBStopsEarly()
    {
        var smaller = new string('x', OpenCodeResponsePayloads.EventReader.MaximumEventBytes / 2);
        using (var body = ChunkedText(smaller, 256))
        using (var content = Content(body))
        await using (var reader = await OpenCodeResponsePayloads.OpenEventStreamAsync(content, default))
        {
            using var frame = JsonDocument.Parse(Assert.IsType<string>(await reader.ReadAsync(default)));
            Assert.Equal(smaller, frame.RootElement.GetProperty("result").GetProperty("text").GetString());
            Assert.Null(await reader.ReadAsync(default));
        }

        using (var body = ChunkedText(new string('x', 8 * 1024 * 1024), 256))
        using (var content = Content(body))
        await using (var reader = await OpenCodeResponsePayloads.OpenEventStreamAsync(content, default))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAsync(default).AsTask());
            Assert.True(body.IsDisposed);
            Assert.InRange(body.BytesRead, OpenCodeResponsePayloads.EventReader.MaximumEventBytes + 1,
                OpenCodeResponsePayloads.EventReader.MaximumEventBytes + 256);
        }

        // Splitting the record into individually small lines doesn't bypass the event limit.
        var line = Encoding.ASCII.GetBytes("data: " + new string('x', 1000) + "\r\n");
        using var multiLine = new SyntheticBody(Enumerable.Repeat<ReadOnlyMemory<byte>>(line, 1200));
        using var multilineContent = Content(multiLine);
        await using var multi = await OpenCodeResponsePayloads.OpenEventStreamAsync(multilineContent, default);
        await Assert.ThrowsAsync<InvalidDataException>(() => multi.ReadAsync(default).AsTask());
        Assert.True(multiLine.IsDisposed);
    }

    // Frozen T3 :98–118. Use the actual SSE selector and the same JSON method as regular OpenCode POST.
    [Fact]
    public async Task ExactCaseInsensitiveMediaTypeSelectsSseButNotTextInsideParameter()
    {
        using var sseBytes = new SyntheticBody(["data: {\"id\":1}\n\n"u8.ToArray()]);
        using var sse = Content(sseBytes, "Text/Event-Stream; charset=utf-8");
        Assert.True(OpenCodeResponsePayloads.IsEventStream(sse));
        await using (var reader = await OpenCodeResponsePayloads.OpenEventStreamAsync(sse, default))
        {
            using var data = JsonDocument.Parse(Assert.IsType<string>(await reader.ReadAsync(default)));
            Assert.Equal(1, data.RootElement.GetProperty("id").GetInt32());
        }

        using var json = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{}}");
        json.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json; profile=\"https://example.invalid/Text/Event-Stream\"");
        Assert.False(OpenCodeResponsePayloads.IsEventStream(json));
        await Assert.ThrowsAsync<InvalidDataException>(() => OpenCodeResponsePayloads.OpenEventStreamAsync(json, default));
        var decoded = await OpenCodeResponsePayloads.ReadJsonAsync(json, default);
        Assert.Equal("2.0", decoded.GetProperty("jsonrpc").GetString());
        Assert.Equal(1, decoded.GetProperty("id").GetInt32());
        Assert.Empty(decoded.GetProperty("result").EnumerateObject());
    }

    // Frozen T3 :120–151. The fake body intentionally ignores the read token and
    // requires transport disposal to release a pending read, like the JS fixture.
    [Fact]
    public async Task CancellationDisposesStalledBodyAndNoLaterBytesCanBeAccepted()
    {
        using var body = new SyntheticBody([], keepOpen: true);
        using var content = Content(body);
        using var stop = new CancellationTokenSource();
        await using var reader = await OpenCodeResponsePayloads.OpenEventStreamAsync(content, default);
        var waiting = reader.ReadAsync(stop.Token).AsTask();
        await body.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(body.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => body.Accept("late response bytes"u8.ToArray()));
    }

    private static StreamContent Content(Stream body, string mime = "text/event-stream")
    {
        var content = new StreamContent(body);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(mime);
        return content;
    }

    private static SyntheticBody ChunkedText(string text, int size)
    {
        var bytes = Encoding.UTF8.GetBytes("data: {\"id\":1,\"result\":{\"text\":\"" + text + "\"}}\n\n");
        return new(Enumerable.Range(0, (bytes.Length + size - 1) / size)
            .Select(index => (ReadOnlyMemory<byte>)bytes.AsMemory(index * size, Math.Min(size, bytes.Length - index * size))));
    }

    private sealed class SyntheticBody(IEnumerable<ReadOnlyMemory<byte>> chunks, bool keepOpen = false) : Stream
    {
        private readonly Queue<ReadOnlyMemory<byte>> _chunks = new(chunks.Where(chunk => !chunk.IsEmpty));
        private readonly TaskCompletionSource<int> _blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsDisposed { get; private set; }
        public int BytesRead { get; private set; }
        public override bool CanRead => !IsDisposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public void Accept(ReadOnlyMemory<byte> chunk)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            _chunks.Enqueue(chunk);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            if (_chunks.TryDequeue(out var chunk))
            {
                Assert.True(chunk.Length <= buffer.Length);
                chunk.CopyTo(buffer);
                BytesRead += chunk.Length;
                return ValueTask.FromResult(chunk.Length);
            }
            if (!keepOpen) return ValueTask.FromResult(0);
            Waiting.TrySetResult();
            return new(_blocked.Task);
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            if (Waiting.Task.IsCompleted) _blocked.TrySetException(new ObjectDisposedException(nameof(SyntheticBody)));
            base.Dispose(disposing);
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
