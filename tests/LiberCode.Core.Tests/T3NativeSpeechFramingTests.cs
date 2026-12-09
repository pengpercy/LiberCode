using System.Buffers.Binary;
using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

/// <summary>Verifies native local stdin framing, not T3 Float32/JSON request compatibility.</summary>
public sealed class T3NativeSpeechFramingTests
{
    [Fact]
    public async Task AByteUnalignedMemorySliceIsWrittenExactlyAsNativePcmWithTheExistingWaveHeader()
    {
        // T3 speech.test.ts:13 asserts exact payload from an unaligned request slice.
        byte[] pool = [0xAA, 0xBB, 0xCC, 0x00, 0x20, 0x00, 0xC0, 0xDD];
        using var output = new MemoryStream();
        await ComposerMediaCapture.WritePcmWaveAsync(output, pool.AsMemory(3, 4), CancellationToken.None);
        var result = output.ToArray();
        Assert.Equal("RIFF"u8.ToArray(), result[..4]);
        Assert.Equal(40, BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(4)));
        Assert.Equal("WAVEfmt "u8.ToArray(), result[8..16]);
        Assert.Equal(16, BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(16)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(result.AsSpan(20)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(result.AsSpan(22)));
        Assert.Equal(16_000, BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(24)));
        Assert.Equal(32_000, BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(28)));
        Assert.Equal(2, BinaryPrimitives.ReadInt16LittleEndian(result.AsSpan(32)));
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(result.AsSpan(34)));
        Assert.Equal("data"u8.ToArray(), result[36..40]);
        Assert.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(result.AsSpan(40)));
        Assert.Equal(pool[3..7], result[44..]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(120 * 16_000 * 2 + 2)]
    public async Task EmptyPartialOrOverBudgetPcmIsRejectedBeforeAnyBytesAreWritten(int length)
    {
        // T3 speech.test.ts:42 partly corresponds: missing/partial input fails, no T3 options header exists.
        using var output = new MemoryStream();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await
            ComposerMediaCapture.WritePcmWaveAsync(output, new byte[length], CancellationToken.None));
        Assert.Equal(0, output.Length);
    }
}
