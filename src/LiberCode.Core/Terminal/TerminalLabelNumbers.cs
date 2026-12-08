namespace LiberCode.Core.Terminal;

/// <summary>Finds a free human-facing sequence number without allocating a terminal/session ID.</summary>
public static class TerminalLabelNumbers
{
    public static int NextAvailable(IEnumerable<int> occupied)
    {
        var taken = occupied.ToHashSet();
        var number = 1;
        while (taken.Contains(number)) number++;
        return number;
    }
}
