namespace LiberCode.Core.Terminal;

internal interface ITerminalPtyTransport : IDisposable
{
    Stream Output { get; }
    Task<int?> Completion { get; }
    ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token);
    void Resize(int columns, int rows);
}
