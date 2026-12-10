namespace LiberCode.Core.Terminal;

/// <summary>Maps an explicit cursor key to the corresponding VT sequence without any transport.</summary>
public static class TerminalCursorKeyEncoding
{
    public static string? Encode(char direction, bool applicationCursorKeys, bool controlOnly)
    {
        if (direction is not ('A' or 'B' or 'C' or 'D')) return null;
        // xterm uses CSI with parameter 5 for Ctrl+Arrow even in application-cursor mode.
        if (controlOnly) return $"\u001b[1;5{direction}";
        return $"\u001b{(applicationCursorKeys ? 'O' : '[')}{direction}";
    }
}
