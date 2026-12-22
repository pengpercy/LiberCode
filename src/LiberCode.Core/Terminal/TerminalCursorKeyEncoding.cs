namespace LiberCode.Core.Terminal;

/// <summary>Maps an explicit cursor key to the corresponding VT sequence without any transport.</summary>
public static class TerminalCursorKeyEncoding
{
    public static string? Encode(char direction, bool applicationCursorKeys, bool controlOnly) =>
        Encode(direction, applicationCursorKeys, controlOnly, altOnly: false);

    public static string? Encode(char direction, bool applicationCursorKeys, bool controlOnly, bool altOnly)
    {
        if (direction is not ('A' or 'B' or 'C' or 'D')) return null;
        // xterm uses CSI with parameter 5 for Ctrl+Arrow even in application-cursor mode.
        if (controlOnly) return $"\u001b[1;5{direction}";
        // Readline word motion is an ESC-prefixed letter, independent of DECCKM.
        if (altOnly && direction is 'C' or 'D') return direction == 'D' ? "\u001bb" : "\u001bf";
        return $"\u001b{(applicationCursorKeys ? 'O' : '[')}{direction}";
    }

    // Explicit Linux terminal Alt is an xterm cursor modifier, not DECCKM.
    public static string? EncodeLinuxAltVertical(char direction) => direction is 'A' or 'B'
        ? $"\u001b[1;3{direction}"
        : null;
}
