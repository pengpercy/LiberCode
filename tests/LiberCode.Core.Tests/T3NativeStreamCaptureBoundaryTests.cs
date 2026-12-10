using System.Text;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeStreamCaptureBoundaryTests
{
    // Partial overlap with frozen collectStreamText.test.ts:10. Native terminal
    // framing has a UTF-16 line budget and keeps a suffix, not a UTF-8 stream prefix.
    [Fact]
    public async Task TruncationMarkerAppearsOnceWithoutSplittingTheSurvivingUnicodeTail()
    {
        var cap = TerminalOutputBuffer.MaximumLineCharacters;
        var exactlyAtLimit = new string('界', cap);
        var surviving = new string('界', cap - 3) + "Z";
        // The nominal retained suffix begins at the emoji's low surrogate.
        var overLimit = "xx😀" + surviving;
        using var source = new StringReader(exactlyAtLimit + "\n" + overLimit + "\nnext");
        var frames = new List<string>();

        await TerminalOutputReader.PumpAsync(source, frames.Add, default);

        Assert.Equal([exactlyAtLimit, "…" + surviving, "next"], frames);
        Assert.True(Encoding.UTF8.GetByteCount(frames[0]) > cap);
        Assert.Equal(cap - 1, frames[1].Length);
    }
}
