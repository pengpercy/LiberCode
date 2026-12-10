namespace LiberCode.Core.Terminal;

/// <summary>Tracks one UI attachment across awaits, not a process or input queue.</summary>
public sealed class TerminalInputAttachment
{
    private object _owner = new();

    public object Capture() => _owner;

    public void Invalidate() => _owner = new();

    public bool IsCurrent(object owner) => ReferenceEquals(owner, _owner);
}
