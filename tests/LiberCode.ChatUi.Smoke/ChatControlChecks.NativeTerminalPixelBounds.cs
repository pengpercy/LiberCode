using LiberCode.Core.Terminal;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTerminalPixelBounds()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var buffer = new VtScreenBuffer(54, 15);
        var geometry = new TerminalMousePixelGeometry(54, 15, 7.82666015625, 18, 422, 270);
        byte[]? Encode(int row, int col, TerminalMousePixelGeometry? pixels, long? revision = null) =>
            buffer.EncodeMouseReport(TerminalMouseAction.Press, TerminalMouseButton.Left, row, col,
                expectedRevision: revision, pixels: pixels);
        static bool IsExact(byte[]? actual, ReadOnlySpan<byte> expected) =>
            actual is not null && actual.AsSpan().SequenceEqual(expected);
        buffer.FeedText("\u001b[?1002;1006h");
        Require(IsExact(Encode(7, 27, null), "\u001b[<0;28;8M"u8),
            "ordinary SGR cell control has exact coordinates");
        Require(Encode(7, 27, geometry) is null, "cell encoding does not admit pixel geometry");
        buffer.FeedText("\u001b[?1016h");
        var revision = buffer.MouseReporting.Revision;
        Require(IsExact(Encode(16, 214, geometry, revision), "\u001b[<0;215;17M"u8),
            "exact frozen pixel packet encoder vector");
        Require(Encode(16, 214, null, revision) is null &&
            Encode(16, 422, geometry, revision) is null && Encode(270, 214, geometry, revision) is null &&
            Encode(-1, 214, geometry, revision) is null && Encode(16, -1, geometry, revision) is null &&
            Encode(16, 214, geometry with { Width = 900 }, revision) is null &&
            Encode(16, 214, geometry with { Height = double.NaN }, revision) is null &&
            Encode(16, 214, geometry with { Columns = 55 }, revision) is null,
            "pixel encoding refuses missing, out-of-range, nonfinite or mismatched bounds");
        buffer.InvalidateMousePixelGeometry();
        Require(Encode(16, 214, geometry, revision) is null, "pixel layout change retires stale revision");
        var next = buffer.MouseReporting.Revision;
        Require(next != revision && IsExact(Encode(16, 214, geometry, next), "\u001b[<0;215;17M"u8),
            "fresh exact geometry reports after its prior revision was retired");
        buffer.Resize(55, 15);
        Require(Encode(16, 214, geometry, next) is null &&
            Encode(16, 214, geometry, buffer.MouseReporting.Revision) is null,
            "grid resize rejects both stale revision and stale dimensions");
        buffer.FeedText("\u001b[?1002;1006;1016l\u001b[?1000h");
        Require(IsExact(Encode(7, 27, null), new byte[] { 27, 91, 77, 32, 60, 40 }),
            "frozen reset restores legacy cell family");
        Console.WriteLine("Native pixel bounds accepted: exact frozen packet, invalid geometry and stale layout rejected, legacy reset.");
    }
}
