using System.Text;

namespace LiberCode.Core.Terminal;

public enum TerminalMouseTracking { Off, PressAndRelease, ButtonMotion, AllMotion }
public enum TerminalMouseEncoding { Legacy, Utf8, Sgr, SgrPixels }
public enum TerminalMouseAction { Press, Release, Motion }
public enum TerminalMouseButton { None, Left, Middle, Right }
[Flags]
public enum TerminalMouseModifiers { None = 0, Shift = 4, Alt = 8, Control = 16 }

public readonly record struct TerminalMouseReporting(TerminalMouseTracking Tracking, TerminalMouseEncoding Encoding,
    long Revision);

/// <summary>Exact mounted viewport in device pixels, bounded by its current cell grid.</summary>
public readonly record struct TerminalMousePixelGeometry(int Columns, int Rows, double CellWidth, double CellHeight,
    double Width, double Height)
{
    internal bool IsValid(int columns, int rows) => Columns == columns && Rows == rows &&
        Columns is >= 20 and <= 240 && Rows is >= 5 and <= 120 &&
        CellWidth is > 0 and <= 256 && CellHeight is > 0 and <= 256 &&
        Width is > 0 and <= 32768 && Height is > 0 and <= 32768 &&
        Width <= Columns * CellWidth && Height <= Rows * CellHeight;
}

public sealed partial class VtScreenBuffer
{
    private TerminalMouseReporting _mouseReporting;
    private (TerminalMouseEncoding Encoding, int Button, int Row, int Column)? _lastMouseMotion;

    public TerminalMouseReporting MouseReporting { get { lock (_sync) return _mouseReporting; } }

    /// <summary>Retire duplicate-motion history when the mounted input owner changes.</summary>
    public void ResetMouseReportHistory()
    {
        lock (_sync) _lastMouseMotion = null;
    }

    // A queued pixel packet must not survive a change to its painted geometry.
    // Ordinary cell-mode packets retain their original revision behavior.
    public void InvalidateMousePixelGeometry()
    {
        lock (_sync)
        {
            if (_mouseReporting.Encoding != TerminalMouseEncoding.SgrPixels) return;
            _mouseReporting = _mouseReporting with { Revision = _mouseReporting.Revision + 1 };
            _lastMouseMotion = null;
        }
    }

    /// <summary>Formats only an owned real pointer action. Coordinates are zero-based; pixel mode requires exact mounted geometry.</summary>
    public byte[]? EncodeMouseReport(TerminalMouseAction action, TerminalMouseButton button, int row, int column,
        TerminalMouseModifiers modifiers = TerminalMouseModifiers.None, long? expectedRevision = null,
        TerminalMousePixelGeometry? pixels = null)
    {
        lock (_sync)
        {
            var (tracking, encoding, revision) = _mouseReporting;
            if ((expectedRevision is { } expected && revision != expected) || tracking == TerminalMouseTracking.Off ||
                (encoding == TerminalMouseEncoding.SgrPixels
                    ? !OperatingSystem.IsLinux() || pixels is not { } geometry || !geometry.IsValid(_cols, _rows) ||
                        row < 0 || column < 0 || row >= geometry.Height || column >= geometry.Width
                    : pixels is not null || (uint)row >= (uint)_rows || (uint)column >= (uint)_cols) ||
                (modifiers & ~(TerminalMouseModifiers.Shift | TerminalMouseModifiers.Alt | TerminalMouseModifiers.Control)) != 0)
                return null;

            var encodedButton = button switch
            {
                TerminalMouseButton.Left => 0,
                TerminalMouseButton.Middle => 1,
                TerminalMouseButton.Right => 2,
                TerminalMouseButton.None => 3,
                _ => -1
            };
            if (encodedButton < 0 || action is not (TerminalMouseAction.Press or TerminalMouseAction.Release or TerminalMouseAction.Motion))
                return null;
            if (action == TerminalMouseAction.Motion)
            {
                if (tracking == TerminalMouseTracking.PressAndRelease ||
                    tracking == TerminalMouseTracking.ButtonMotion && button == TerminalMouseButton.None) return null;
                encodedButton += 32;
            }
            else
            {
                if (button == TerminalMouseButton.None) return null;
                _lastMouseMotion = null;
                if (action == TerminalMouseAction.Release && encoding is not (TerminalMouseEncoding.Sgr or TerminalMouseEncoding.SgrPixels)) encodedButton = 3;
            }
            encodedButton |= (int)modifiers;

            var x = (long)column + 1;
            var y = (long)row + 1;
            if (encoding == TerminalMouseEncoding.Legacy && (x > 223 || y > 223) ||
                encoding == TerminalMouseEncoding.Utf8 && (x > 2015 || y > 2015)) return null;

            if (action == TerminalMouseAction.Motion)
            {
                var motion = (encoding, encodedButton, row, column);
                if (_lastMouseMotion == motion) return null;
                _lastMouseMotion = motion;
            }

            return encoding switch
            {
                TerminalMouseEncoding.Legacy => [0x1b, (byte)'[', (byte)'M',
                    (byte)(encodedButton + 32), (byte)(x + 32), (byte)(y + 32)],
                TerminalMouseEncoding.Utf8 => Encoding.UTF8.GetBytes(
                    $"\x1B[M{(char)(encodedButton + 32)}{(char)(x + 32)}{(char)(y + 32)}"),
                _ => Encoding.ASCII.GetBytes(FormattableString.Invariant(
                    $"\x1B[<{encodedButton};{x};{y}{(action == TerminalMouseAction.Release ? 'm' : 'M')}"))
            };
        }
    }

    internal bool OwnsMousePacket(ReadOnlySpan<byte> packet, long expectedRevision, TerminalMousePixelGeometry? pixels = null)
    {
        lock (_sync)
        {
            if (_mouseReporting.Revision != expectedRevision || _mouseReporting.Tracking == TerminalMouseTracking.Off)
                return false;
            var pixelMode = _mouseReporting.Encoding == TerminalMouseEncoding.SgrPixels;
            if (pixelMode ? !OperatingSystem.IsLinux() || pixels is not { } geometry || !geometry.IsValid(_cols, _rows)
                : pixels is not null) return false;
            var maxX = pixelMode ? (int)Math.Ceiling(pixels!.Value.Width) : _cols;
            var maxY = pixelMode ? (int)Math.Ceiling(pixels!.Value.Height) : _rows;
            if (_mouseReporting.Encoding is TerminalMouseEncoding.Sgr or TerminalMouseEncoding.SgrPixels)
            {
                if (packet.Length is < 9 or > 32 || !packet.StartsWith("\u001b[<"u8) ||
                    packet[^1] is not ((byte)'M' or (byte)'m')) return false;
                var field = 0;
                var digits = 0;
                long value = 0;
                foreach (var item in packet[3..^1])
                {
                    if (item == (byte)';')
                    {
                        if (digits == 0 || field >= 2 || value > (field == 0 ? 63 : maxX) ||
                            (field == 1 && value == 0)) return false;
                        field++;
                        value = 0;
                        digits = 0;
                    }
                    else
                    {
                        if (item is < (byte)'0' or > (byte)'9' || ++digits > 10) return false;
                        value = value * 10 + item - (byte)'0';
                    }
                }
                return field == 2 && digits != 0 && value > 0 && value <= maxY;
            }
            if (packet.Length < 6 || !packet.StartsWith("\u001b[M"u8)) return false;
            if (_mouseReporting.Encoding == TerminalMouseEncoding.Legacy)
                return packet.Length == 6 && packet[3] is >= 32 and <= 95 &&
                    packet[4] >= 33 && packet[4] - 32 <= _cols && packet[5] >= 33 && packet[5] - 32 <= _rows;

            packet = packet[3..];
            for (var field = 0; field < 3; field++)
            {
                if (Rune.DecodeFromUtf8(packet, out var item, out var used) != System.Buffers.OperationStatus.Done ||
                    item.Value < (field == 0 ? 32 : 33) ||
                    item.Value > (field == 0 ? 95 : Math.Min(2015, field == 1 ? _cols : _rows) + 32)) return false;
                packet = packet[used..];
            }
            return packet.IsEmpty;
        }
    }

    private static bool IsSimpleDecMouseParameters(ReadOnlySpan<char> parameters)
    {
        foreach (var part in parameters.Split(';'))
        {
            var value = parameters[part];
            if (value.IsEmpty) return false;
            foreach (var ch in value)
                if (!char.IsAsciiDigit(ch)) return false;
        }
        return !parameters.IsEmpty;
    }

    private void ApplyTerminalMouseMode(int parameter, bool enable)
    {
        var (tracking, encoding, revision) = _mouseReporting;
        var nextTracking = parameter switch
        {
            1000 => TerminalMouseTracking.PressAndRelease,
            1002 => TerminalMouseTracking.ButtonMotion,
            1003 => TerminalMouseTracking.AllMotion,
            _ => TerminalMouseTracking.Off
        };
        if (nextTracking != TerminalMouseTracking.Off)
        {
            if (enable) tracking = nextTracking;
            else if (tracking == nextTracking) tracking = TerminalMouseTracking.Off;
        }
        var nextEncoding = parameter switch
        {
            1005 => TerminalMouseEncoding.Utf8,
            1006 => TerminalMouseEncoding.Sgr,
            1016 when OperatingSystem.IsLinux() => TerminalMouseEncoding.SgrPixels,
            _ => TerminalMouseEncoding.Legacy
        };
        if (nextEncoding != TerminalMouseEncoding.Legacy)
        {
            if (enable) encoding = nextEncoding;
            else if (encoding == nextEncoding) encoding = TerminalMouseEncoding.Legacy;
        }
        if (tracking == _mouseReporting.Tracking && encoding == _mouseReporting.Encoding) return;
        _mouseReporting = new(tracking, encoding, revision + 1);
        _lastMouseMotion = null;
    }

    private void ResetTerminalMouseMode()
    {
        _mouseReporting = new(TerminalMouseTracking.Off, TerminalMouseEncoding.Legacy, _mouseReporting.Revision + 1);
        _lastMouseMotion = null;
    }
}
