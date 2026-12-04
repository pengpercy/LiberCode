namespace LiberCode.Core.Terminal;

public readonly record struct TerminalGeometry
{
    public const int MaxRows = 500;
    public const int MaxColumns = 1_000;

    private TerminalGeometry(int rows, int columns) => (Rows, Columns) = (rows, columns);
    public int Rows { get; }
    public int Columns { get; }

    public static bool TryCreate(int rows, int columns, out TerminalGeometry geometry)
    {
        var valid = rows is >= 1 and <= MaxRows && columns is >= 1 and <= MaxColumns;
        geometry = valid ? new(rows, columns) : default;
        return valid;
    }
}

public enum TerminalResizeOutcome
{
    Applied,
    Unsupported,
    InvalidSize,
    StaleSession,
    Superseded,
    BackendFailed
}

/// <summary>
/// A delegate bound to one actual terminal instance, not a lookup by tab ID.
/// It must return promptly from its synchronous portion and honor cancellation
/// before applying geometry if it performs asynchronous work first.
/// </summary>
public delegate ValueTask TerminalResizeHandler(TerminalGeometry geometry, CancellationToken token);

/// <summary>An opaque attachment lease. Reusing the visible ID does not reuse this identity.</summary>
public sealed class TerminalViewportSession
{
    internal TerminalViewportSession(string terminalId, TerminalResizeHandler? resize)
        => (TerminalId, Resize) = (terminalId, resize);

    public string TerminalId { get; }
    public bool SupportsResize => Resize is not null;
    internal TerminalResizeHandler? Resize { get; }
    internal CancellationTokenSource Lifetime { get; } = new();
    internal SemaphoreSlim Serial { get; } = new(1);
    internal long Latest { get; set; }

    internal void Retire()
    {
        try { Lifetime.Cancel(); }
        catch (AggregateException) { /* A backend callback cannot prevent revocation. */ }
        finally { Lifetime.Dispose(); }
    }
}

/// <summary>
/// Routes viewport changes to an explicitly supplied, resize-capable backend.
/// Redirected pipes and the optional Linux script wrapper attach without one;
/// unsupported transports never interpret geometry as a shell command.
/// </summary>
public sealed class TerminalViewport : IDisposable
{
    private readonly object _sync = new();
    private TerminalViewportSession? _current;
    private bool _disposed;

    public TerminalViewportSession Attach(string terminalId, TerminalResizeHandler? verifiedResize = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(terminalId);
        TerminalViewportSession? previous;
        TerminalViewportSession session;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previous = _current;
            _current = session = new(terminalId, verifiedResize);
        }
        previous?.Retire();
        return session;
    }

    public bool Detach(TerminalViewportSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_sync)
        {
            if (!ReferenceEquals(_current, session)) return false;
            _current = null;
        }
        session.Retire();
        return true;
    }

    public async ValueTask<TerminalResizeOutcome> ResizeAsync(TerminalViewportSession session, int rows, int columns,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        token.ThrowIfCancellationRequested();
        TerminalResizeHandler resize;
        CancellationTokenSource linked;
        long request;
        TerminalGeometry geometry;
        lock (_sync)
        {
            if (!ReferenceEquals(_current, session)) return TerminalResizeOutcome.StaleSession;
            if (!TerminalGeometry.TryCreate(rows, columns, out geometry)) return TerminalResizeOutcome.InvalidSize;
            if (session.Resize is not { } handler) return TerminalResizeOutcome.Unsupported;
            resize = handler;
            request = ++session.Latest;
            linked = CancellationTokenSource.CreateLinkedTokenSource(token, session.Lifetime.Token);
        }

        using (linked)
        {
            var entered = false;
            try
            {
                await session.Serial.WaitAsync(linked.Token).ConfigureAwait(false);
                entered = true;
                ValueTask operation;
                lock (_sync)
                {
                    if (!ReferenceEquals(_current, session)) return TerminalResizeOutcome.StaleSession;
                    if (request != session.Latest) return TerminalResizeOutcome.Superseded;
                    linked.Token.ThrowIfCancellationRequested();
                    // Start only if this exact lease still owns the viewport.
                    // Await outside the lock so a different lease can attach.
                    operation = resize(geometry, linked.Token);
                }
                await operation.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return Accept(TerminalResizeOutcome.Applied);
            }
            catch (OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                return Accept(TerminalResizeOutcome.BackendFailed);
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or NotSupportedException)
            {
                return Accept(TerminalResizeOutcome.BackendFailed);
            }
            finally
            {
                if (entered) session.Serial.Release();
            }

            TerminalResizeOutcome Accept(TerminalResizeOutcome outcome)
            {
                lock (_sync)
                {
                    if (!ReferenceEquals(_current, session)) return TerminalResizeOutcome.StaleSession;
                    return request == session.Latest ? outcome : TerminalResizeOutcome.Superseded;
                }
            }
        }
    }

    public void Dispose()
    {
        TerminalViewportSession? previous;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            previous = _current;
            _current = null;
        }
        previous?.Retire();
    }
}
