using System.Text;

namespace LiberCode.Core.Terminal;

/// <summary>Exact mounted-grid mouse tracking mode for bounded Linux SGR cell wheel presses.</summary>
public readonly record struct TerminalTrackedWheelMode(int Surface, long MouseRevision, int Columns, int Rows);

public sealed partial class VtScreenBuffer
{
    public TerminalTrackedWheelMode? CaptureTrackedWheelMode()
    {
        lock (_sync)
            return OperatingSystem.IsLinux() && _mouseReporting.Tracking != TerminalMouseTracking.Off &&
                _mouseReporting.Encoding == TerminalMouseEncoding.Sgr &&
                _cols is >= 20 and <= 240 && _rows is >= 5 and <= 120
                ? new(_dragSurface, _mouseReporting.Revision, _cols, _rows) : null;
    }

    // A wheel is a press without a corresponding release. Button 64/65 is
    // admitted only by this typed route, not the general pointer packet validator.
    internal byte[]? EncodeTrackedWheel(TerminalTrackedWheelMode expected, int row, int column, int rows)
    {
        lock (_sync)
        {
            if (CaptureTrackedWheelMode() != expected || rows == 0 ||
                rows < -expected.Rows || rows > expected.Rows ||
                (uint)row >= (uint)expected.Rows || (uint)column >= (uint)expected.Columns) return null;
            var press = Encoding.ASCII.GetBytes(FormattableString.Invariant(
                $"\x1b[<{(rows > 0 ? 64 : 65)};{column + 1};{row + 1}M"));
            var bytes = new byte[Math.Abs(rows) * press.Length];
            for (var offset = 0; offset < bytes.Length; offset += press.Length)
                press.AsSpan().CopyTo(bytes.AsSpan(offset));
            return bytes;
        }
    }
}
