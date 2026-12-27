namespace LiberCode.Core.Terminal;

/// <summary>Exact alternate-screen cursor-wheel mode; never admits a mouse-reporting application.</summary>
public readonly record struct TerminalAlternateWheelMode(int Surface, long CursorRevision, long MouseRevision,
    int Rows, bool ApplicationCursorKeys);

public sealed partial class VtScreenBuffer
{
    public TerminalAlternateWheelMode? CaptureAlternateWheelMode()
    {
        lock (_sync)
            return _inAltScreen && _wheelAlternateAdmitted && _wheelCursorModeKnown &&
                _mouseReporting.Tracking == TerminalMouseTracking.Off && _rows is >= 5 and <= 120
                ? new(_dragSurface, _wheelCursorRevision, _mouseReporting.Revision, _rows, _applicationCursorKeys)
                : null;
    }

    internal byte[]? EncodeAlternateWheel(TerminalAlternateWheelMode expected, int rows)
    {
        lock (_sync)
        {
            if (CaptureAlternateWheelMode() != expected || rows == 0 ||
                rows < -expected.Rows || rows > expected.Rows) return null;
            var count = Math.Abs(rows);
            var bytes = new byte[count * 3];
            var middle = expected.ApplicationCursorKeys ? (byte)'O' : (byte)'[';
            var final = rows > 0 ? (byte)'A' : (byte)'B';
            for (var i = 0; i < bytes.Length; i += 3)
            {
                bytes[i] = 0x1b;
                bytes[i + 1] = middle;
                bytes[i + 2] = final;
            }
            return bytes;
        }
    }
}
