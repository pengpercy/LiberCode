namespace LiberCode.Core.Projects;

/// <summary>Window-local warning presentation over pressure already supplied by the caller.</summary>
public sealed class HostPressureDismissals
{
    private static readonly HostPressureKind[] Kinds =
        [HostPressureKind.Memory, HostPressureKind.Cpu, HostPressureKind.Io, HostPressureKind.Disk];
    private readonly Dictionary<(string Host, HostPressureKind Kind), DateTimeOffset?> _hidden = new();

    public void Hide(string host, HostPressureKind kinds, DateTimeOffset? until)
    {
        foreach (var kind in Kinds)
            if ((kinds & kind) != 0)
                _hidden[(host, kind)] = until;
    }

    public void Observe(IEnumerable<(string Host, HostPressureKind Kinds)> readings, DateTimeOffset now)
    {
        if (_hidden.Count == 0) return;

        var current = new Dictionary<string, HostPressureKind>(StringComparer.Ordinal);
        foreach (var (host, kinds) in readings)
            current[host] = current.GetValueOrDefault(host) | kinds;

        // An until-clear mute ends when this exact kind clears; another severe
        // resource on the same machine must not keep that mute alive.
        foreach (var (key, until) in _hidden.ToArray())
            if (until is { } expiry ? expiry <= now : (current.GetValueOrDefault(key.Host) & key.Kind) == 0)
                _hidden.Remove(key);
    }

    public HostPressureKind Visible(string host, HostPressureKind kinds, DateTimeOffset now)
    {
        foreach (var kind in Kinds)
            if (_hidden.TryGetValue((host, kind), out var until) && (until is null || now < until.Value))
                kinds &= ~kind;
        return kinds;
    }
}
