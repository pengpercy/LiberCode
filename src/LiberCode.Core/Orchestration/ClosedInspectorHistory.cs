namespace LiberCode.Core.Orchestration;

// No paths, URLs, browser state, terminal handles or remote descriptors.
public sealed class ClosedInspectorHistory
{
    private const int Limit = 32;
    private readonly (string Owner, string Panel)[] _entries;

    private ClosedInspectorHistory(IEnumerable<(string Owner, string Panel)> entries) =>
        _entries = entries.Distinct().Take(Limit).ToArray();

    // A side entry stores the exact generated child id, not the shared tab label.
    // Shape is not authority: the live parent/child relationship is checked on reveal.
    private static bool LocalId(string id) => id.Length == 39 && id.StartsWith("thread:", StringComparison.Ordinal) &&
        id.AsSpan(7).IndexOfAnyExcept("0123456789abcdef") < 0;

    private static bool Allowed(string owner, string panel) => panel is "Diff" or "Files"
        ? owner.Length is > 0 and <= 256 && !owner.Any(char.IsControl)
        : owner != panel && LocalId(owner) && LocalId(panel);

    public static ClosedInspectorHistory Read(string? value)
    {
        // Each line uses the original single-entry encoding; no migration needed.
        if (value is not { Length: > 0 and <= (Limit * 263) }) return new([]);
        return new(value.Split('\n').Select(row => row.Split('\t'))
            .Where(fields => fields.Length == 2 && Allowed(fields[0], fields[1]))
            .Select(fields => (fields[0], fields[1])));
    }

    public string Serialize() => string.Join('\n', _entries.Select(item => $"{item.Owner}\t{item.Panel}"));

    public ClosedInspectorHistory Close(string owner, string panel) =>
        Allowed(owner, panel) ? new(_entries.Prepend((owner, panel))) : this;

    public string? Next(string owner, IReadOnlyCollection<string> open) =>
        _entries.FirstOrDefault(entry => entry.Owner == owner && !open.Contains(entry.Panel) &&
            (!LocalId(entry.Panel) || !open.Contains("Side Thread"))).Panel;

    public ClosedInspectorHistory Consume(string owner, IReadOnlyCollection<string> open) =>
        new(_entries.Where(entry => entry.Owner != owner || !open.Contains(entry.Panel)));
}
