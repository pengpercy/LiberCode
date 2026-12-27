using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace LiberCode.Core.Terminal;

[Flags]
// Managed-only cell style storage; no external protocol or native ABI.
public enum TerminalCellFlags : ushort
{
    None = 0,
    Bold = 1 << 0,
    Dim = 1 << 1,
    Italic = 1 << 2,
    Underline = 1 << 3,
    Inverse = 1 << 4,
    WideContinuation = 1 << 5,
    ScalarContinuation = 1 << 6,
    Concealed = 1 << 8,
    Strikethrough = 1 << 9,
    Overline = 1 << 10
}

public readonly record struct TerminalCell(char Char, uint Fg, uint Bg, TerminalCellFlags Flags)
{
    public static readonly TerminalCell Empty = new(' ', 0, 0, TerminalCellFlags.None);
    public string? CombiningSuffix { get; init; }
    internal char ScalarTrail { get; init; }
    public bool HasWideScalar => ScalarTrail != '\0';
    internal bool IsScalarContinuation => (Flags & TerminalCellFlags.ScalarContinuation) != 0;
    internal char AddressChar => (Flags & TerminalCellFlags.WideContinuation) != 0 && !IsScalarContinuation
        ? '\ufffd' : Char;
    public int DisplayInkLength => 1 + (HasWideScalar ? 1 : 0) + (CombiningSuffix?.Length ?? 0);

    public void AppendDisplayInk(StringBuilder output)
    {
        output.Append(Char == '\0' ? ' ' : Char);
        if (HasWideScalar) output.Append(ScalarTrail);
        output.Append(CombiningSuffix);
    }
}

/// <summary>A real auto-wrap edge; the final column is exclusive and may precede wide-character padding.</summary>
public readonly record struct TerminalRowWrap(bool IsContinuation, int? WrapsToNextAfterColumn);

public sealed record TerminalRenderSnapshot(
    int Columns,
    int Rows,
    int CursorCol,
    int CursorRow,
    bool CursorVisible,
    int ScrollbackCount,
    TerminalCell[][] Lines)
{
    public IReadOnlyList<TerminalRowWrap> RowWraps { get; init; } = [];
    public IReadOnlyList<bool> KnownHardDiagnosticRows { get; init; } = [];
    public bool CursorBlock { get; init; }
    public bool CursorBlinking { get; init; }
    // Program display overrides, independent from configured terminal colors.
    public uint? DisplayForegroundRgb { get; init; }
    public uint? DisplayBackgroundRgb { get; init; }
    public long RetainedSelectionVersion { get; init; }
}

/// <summary>
/// NativeAOT-safe VT100 / xterm-256color / truecolor terminal screen buffer.
/// </summary>
public sealed partial class VtScreenBuffer
{
    private const int MaxScrollback = 2000;
    private const int MaximumCombiningSuffix = 64;
    private TerminalCell[]? _combiningRow;
    private int _combiningColumn;
    private const int MaximumCsiCharacters = 256;

    private enum ParseState
    {
        Ground,
        Escape,
        EscapeIntermediate,
        CsiEntry,
        CsiIgnore,
        OscString,
        OscEscape,
        IgnoredControlString,
        IgnoredControlStringEscape
    }

    private readonly object _sync = new();
    private uint? _displayForegroundRgb;
    private uint? _displayBackgroundRgb;
    private readonly Decoder _utf8Decoder = Encoding.UTF8.GetDecoder();
    private readonly char[] _decodeBuf = new char[4096];
    private readonly List<TerminalCell[]> _scrollback = [];
    private sealed record WrapEdge(WeakReference<TerminalCell[]> Previous, int EndColumn);
    private readonly ConditionalWeakTable<TerminalCell[], WrapEdge> _softWraps = new();
    private readonly ConditionalWeakTable<TerminalCell[], object> _unknownRowOrigin = new();
    private readonly ConditionalWeakTable<TerminalCell[], object> _erasedRowOrigin = new();
    private static readonly object UnknownRowMarker = new();
    private void MarkUnknownRow(TerminalCell[] row) =>
        _unknownRowOrigin.GetValue(row, static _ => UnknownRowMarker);
    private TerminalCell[][] _screen;
    private TerminalCell[][]? _altSavedScreen;
    private int _altSavedCursorCol;
    private int _altSavedCursorRow;
    private bool _inAltScreen;
    private int _dragSurface;

    private int _cols;
    private int _rows;
    private int _cursorCol;
    private int _cursorRow;
    private int _savedCursorCol;
    private int _savedCursorRow;
    private int _scrollTop;
    private int _scrollBottom;
    private bool _pendingWrap;
    private bool _overwriteWrapOnPrint;
    private bool _cursorVisible = true;
    private bool _cursorBlock;
    private bool _cursorBlinking;
    private bool _applicationCursorKeys;
    private long _wheelCursorRevision;
    private bool _wheelAlternateAdmitted;
    private bool _wheelCursorModeKnown = true;
    private bool _applicationKeypadKeys;
    // Until a program explicitly resets DEC 1035, a numeric OS keypad
    // result keeps its existing ordinary text path. This narrow native
    // implementation does not guess a hardware NumLock modifier mask.
    private bool _numericApplicationKeypadOptIn;
    private bool _bracketedPasteMode;
    private bool _focusReportingMode;

    private uint _currentFg;
    private uint _currentBg;
    private TerminalCellFlags _currentFlags;

    // The mounted UI supplies its exact background paint color. The
    // unmounted buffer starts with the desktop's reference light color.
    private (byte Red, byte Green, byte Blue) _reportedBackground = (0xfc, 0xfc, 0xfc);

    public void SetReportedBackground(byte red, byte green, byte blue)
    {
        lock (_sync) _reportedBackground = (red, green, blue);
    }

    private ParseState _state = ParseState.Ground;
    private readonly StringBuilder _csiBuf = new(32);
    private readonly StringBuilder _oscBuf = new(128);

    public string Title { get; private set; } = "";
    public bool ApplicationCursorKeys { get { lock (_sync) return _applicationCursorKeys; } }
    public string? EncodeApplicationKeypadDigit(int digit)
    {
        if (digit is < 0 or > 9) return null;
        lock (_sync)
            return _applicationKeypadKeys && _numericApplicationKeypadOptIn
                ? "\x1bO" + (char)('p' + digit) : null;
    }
    public string? EncodePlainKeypadCenter()
    {
        lock (_sync) return !_applicationKeypadKeys ? "\x1b[E" : null;
    }
    // Operates only on exact macOS Option or Command horizontal chords, not DECCKM.
    // The application and prompt use different protocols when the alternate screen is active.
    public string? EncodeMacHorizontalCursorKey(char direction, bool commandOnly)
    {
        if (direction is not ('C' or 'D')) return null;
        lock (_sync)
        {
            if (_inAltScreen) return $"\u001b[1;{(commandOnly ? '9' : '3')}{direction}";
            if (commandOnly) return direction == 'D' ? "\u0001" : "\u0005";
            return TerminalCursorKeyEncoding.Encode(direction, _applicationCursorKeys, controlOnly: false, altOnly: true);
        }
    }

    public int ScrollbackCount { get { lock (_sync) return _inAltScreen ? 0 : _scrollback.Count; } }
    public bool FocusReportingMode { get { lock (_sync) return _focusReportingMode; } }
    public bool BracketedPasteMode { get { lock (_sync) return _bracketedPasteMode; } }

    public event Action? Changed;
    public event Action<string>? TitleChanged;
    public event Action<byte[]>? ResponseRequested;

    public VtScreenBuffer(int cols = 100, int rows = 30)
    {
        _cols = Math.Max(20, cols);
        _rows = Math.Max(5, rows);
        _scrollTop = 0;
        _scrollBottom = _rows - 1;
        _screen = AllocateScreen(_rows, _cols);
    }

    public void Resize(int cols, int rows)
    {
        cols = Math.Max(20, cols);
        rows = Math.Max(5, rows);
        bool resized;
        lock (_sync)
        {
            if (cols == _cols && rows == _rows) return;
            resized = true;
            _retainedSelectionVersion++;
            _combiningRow = null;
            _dragSurface++;
            _screen = ResizeScreen(_screen, rows, cols);
            if (_altSavedScreen is { } primary)
                _altSavedScreen = ResizeScreen(primary, rows, cols);
            _cols = cols;
            _rows = rows;
            InvalidateMousePixelGeometry();
            _scrollTop = 0;
            _scrollBottom = _rows - 1;
            _cursorCol = Math.Clamp(_cursorCol, 0, _cols - 1);
            _cursorRow = Math.Clamp(_cursorRow, 0, _rows - 1);
            _pendingWrap = false;
        }
        if (resized) Changed?.Invoke();
    }

    private TerminalCell[][] ResizeScreen(TerminalCell[][] source, int rows, int cols)
    {
        var sized = AllocateScreen(rows, cols);
        var copyRows = Math.Min(source.Length, rows);
        for (var row = 0; row < copyRows; row++)
        {
            Array.Copy(source[row], sized[row], Math.Min(source[row].Length, cols));
            if (source[row].Length > cols) RepairScalarAtRightCrop(sized[row]);
            // Row-array identity changes here, including on height-only
            // resize. Absence of an old soft-wrap edge is not evidence.
            MarkUnknownRow(sized[row]);
        }
        return sized;
    }

    public void Feed(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return;
        string? newTitle = null;
        List<byte[]>? responses = null;

        lock (_sync)
        {
            _retainedSelectionVersion++;
            var offset = 0;
            while (offset < bytes.Length)
            {
                var chunk = bytes.Slice(offset, Math.Min(bytes.Length - offset, 2048));
                var chars = _utf8Decoder.GetChars(chunk, _decodeBuf, flush: false);
                offset += chunk.Length;
                for (var i = 0; i < chars; i++)
                {
                    // The UTF-8 decoder supplies both UTF-16 units together.
                    // A non-Ground parser still receives its original code units.
                    var ch = _decodeBuf[i];
                    if (_state == ParseState.Ground && i + 1 < chars && IsWideEmoticon(ch, _decodeBuf[i + 1]))
                        ProcessGround(ch, _decodeBuf[++i]);
                    else
                        ProcessChar(ch, ref newTitle, ref responses);
                }
            }
        }

        if (responses is not null)
        {
            foreach (var resp in responses)
                ResponseRequested?.Invoke(resp);
        }
        if (newTitle is not null)
            TitleChanged?.Invoke(newTitle);
        Changed?.Invoke();
    }

    public void FeedText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        Feed(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>Prints a trusted host status after a noninteractive producer has
    /// finished. Unfinished control data is discarded, never completed.</summary>
    public void FeedHostStatusLine(string text)
    {
        lock (_sync)
        {
            _retainedSelectionVersion++;
            _utf8Decoder.Reset();
            _state = ParseState.Ground;
            _csiBuf.Clear();
            _oscBuf.Clear();
            _currentFg = _currentBg = 0;
            _currentFlags = TerminalCellFlags.None;
            // A truncated control may have consumed the preceding CR/LF.
            // Do not overwrite the already rendered output on that row.
            if (_cursorCol != 0 || _pendingWrap)
            {
                ProcessGround('\r');
                ProcessGround('\n');
            }
            for (var i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                if (i + 1 < text.Length && IsWideEmoticon(ch, text[i + 1]))
                    ProcessGround(ch, text[++i]);
                else if (!char.IsControl(ch))
                    ProcessGround(ch);
            }
            ProcessGround('\r');
            ProcessGround('\n');
        }
        Changed?.Invoke();
    }

    public void ClearAll()
    {
        lock (_sync)
        {
            _retainedSelectionVersion++;
            _scrollback.Clear();
            _combiningRow = null;
            _dragSurface++;
            _screen = AllocateScreen(_rows, _cols);
            _cursorCol = 0;
            _cursorRow = 0;
            _pendingWrap = false;
        }
        Changed?.Invoke();
    }

    public sealed class DragRowAnchor
    {
        internal DragRowAnchor(TerminalCell[] row, int surface)
        {
            Row = row;
            Surface = surface;
        }

        internal TerminalCell[] Row { get; }
        internal int Surface { get; }
    }

    public DragRowAnchor? CaptureDragRow(int visibleRow, int scrollOffsetFromBottom)
    {
        lock (_sync)
            return DragVisibleSourceRow(visibleRow, scrollOffsetFromBottom) is { } row ? new(row, _dragSurface) : null;
    }

    public DragRowAnchor CaptureDragEndRow(int requestedRow, int scrollOffsetFromBottom, out int visibleRow)
    {
        lock (_sync)
        {
            visibleRow = Math.Clamp(requestedRow, 0, _rows - 1);
            return new(DragVisibleSourceRow(visibleRow, scrollOffsetFromBottom)!, _dragSurface);
        }
    }

    public int? FindDragRow(DragRowAnchor anchor, int scrollOffsetFromBottom)
    {
        lock (_sync)
        {
            if (anchor.Surface != _dragSurface) return null;
            for (var i = 0; i < _rows; i++)
                if (ReferenceEquals(anchor.Row, DragVisibleSourceRow(i, scrollOffsetFromBottom))) return i;
            return null;
        }
    }

    private TerminalCell[]? DragVisibleSourceRow(int row, int scrollOffsetFromBottom)
    {
        if ((uint)row >= (uint)_rows) return null;
        var scrollback = _inAltScreen ? 0 : _scrollback.Count;
        var index = scrollback - Math.Clamp(scrollOffsetFromBottom, 0, scrollback) + row;
        return index < scrollback ? _scrollback[index] : _screen[index - scrollback];
    }

    public TerminalRenderSnapshot GetSnapshot(int scrollOffsetFromBottom) =>
        GetAlignedDragSnapshot(scrollOffsetFromBottom, null, null, out _, out _);

    public TerminalRenderSnapshot GetSourceLocationSnapshot(int scrollOffsetFromBottom) =>
        GetAlignedDragSnapshot(scrollOffsetFromBottom, null, null, out _, out _, includeHardDiagnosticRows: true);

    public TerminalRenderSnapshot GetAlignedDragSnapshot(int scrollOffsetFromBottom, DragRowAnchor? start, DragRowAnchor? end,
        out int? startRow, out int? endRow, bool includeHardDiagnosticRows = false)
    {
        lock (_sync)
        {
            startRow = endRow = null;
            var totalScrollback = _inAltScreen ? 0 : _scrollback.Count;
            var clampedOffset = Math.Clamp(scrollOffsetFromBottom, 0, totalScrollback);
            var lines = new TerminalCell[_rows][];
            TerminalRowWrap[]? wraps = null;
            var hardRows = includeHardDiagnosticRows ? new bool[_rows] : null;
            TerminalCell[]? LogicalRow(int index) => index < 0 || index >= totalScrollback + _rows ? null :
                index < totalScrollback ? _scrollback[index] : _screen[index - totalScrollback];

            int? WrapEnd(TerminalCell[]? previous, TerminalCell[]? next) =>
                previous?.Length == _cols && next?.Length == _cols &&
                _softWraps.TryGetValue(next, out var edge) && edge.Previous.TryGetTarget(out var observed) &&
                ReferenceEquals(previous, observed) ? edge.EndColumn : null;

            for (var r = 0; r < _rows; r++)
            {
                var virtualIndex = totalScrollback - clampedOffset + r;
                var source = LogicalRow(virtualIndex)!;
                var previous = LogicalRow(virtualIndex - 1);
                var next = LogicalRow(virtualIndex + 1);
                var continuation = WrapEnd(previous, source).HasValue;
                var wrapsToNext = WrapEnd(source, next);
                if (hardRows is not null)
                    hardRows[r] = source.Length == _cols && !_unknownRowOrigin.TryGetValue(source, out _) &&
                        !_softWraps.TryGetValue(source, out _) &&
                        (_erasedRowOrigin.TryGetValue(source, out _) ||
                         (previous is { } adjacent ? adjacent.Length == _cols && !_unknownRowOrigin.TryGetValue(adjacent, out _) :
                            virtualIndex == 0 && totalScrollback == 0)) &&
                        (next is null || next.Length == _cols && !_unknownRowOrigin.TryGetValue(next, out _) &&
                            !_softWraps.TryGetValue(next, out _));
                if (continuation || wrapsToNext.HasValue)
                    (wraps ??= new TerminalRowWrap[_rows])[r] = new(continuation, wrapsToNext);

                if (start is not null && start.Surface == _dragSurface && ReferenceEquals(start.Row, source)) startRow = r;
                if (end is not null && end.Surface == _dragSurface && ReferenceEquals(end.Row, source)) endRow = r;
                var copy = new TerminalCell[_cols];
                Array.Copy(source, copy, Math.Min(source.Length, _cols));
                if (source.Length > _cols) RepairScalarAtRightCrop(copy);
                for (var c = source.Length; c < _cols; c++)
                    copy[c] = TerminalCell.Empty;
                lines[r] = copy;
            }

            var cursorRow = clampedOffset == 0 ? _cursorRow : -1;
            return new TerminalRenderSnapshot(
                _cols, _rows, _cursorCol, cursorRow,
                _cursorVisible && clampedOffset == 0,
                totalScrollback, lines)
            {
                CursorBlock = _cursorBlock, CursorBlinking = _cursorBlinking, RowWraps = wraps ?? [],
                KnownHardDiagnosticRows = hardRows ?? [],
                DisplayForegroundRgb = _displayForegroundRgb, DisplayBackgroundRgb = _displayBackgroundRgb,
                RetainedSelectionVersion = _retainedSelectionVersion
            };
        }
    }

    public string ExtractText(int startRow, int startCol, int endRow, int endCol, int scrollOffsetFromBottom)
        => CaptureText(startRow, startCol, endRow, endCol, scrollOffsetFromBottom).Text;

    public (int LineStart, int LineEnd, string Text) CaptureText(int startRow, int startCol, int endRow, int endCol,
        int scrollOffsetFromBottom) =>
        CaptureTextInSnapshot(GetSnapshot(scrollOffsetFromBottom), startRow, startCol, endRow, endCol, scrollOffsetFromBottom);

    public static (int LineStart, int LineEnd, string Text) CaptureTextInSnapshot(TerminalRenderSnapshot snap,
        int startRow, int startCol, int endRow, int endCol, int scrollOffsetFromBottom)
    {
        if (startRow > endRow || (startRow == endRow && startCol > endCol))
        {
            (startRow, endRow) = (endRow, startRow);
            (startCol, endCol) = (endCol, startCol);
        }

        startRow = Math.Clamp(startRow, 0, snap.Rows - 1);
        endRow = Math.Clamp(endRow, 0, snap.Rows - 1);
        var sb = new StringBuilder();
        for (var r = startRow; r <= endRow; r++)
        {
            var row = snap.Lines[r];
            var c0 = r == startRow ? Math.Clamp(startCol, 0, snap.Columns - 1) : 0;
            var c1 = r == endRow ? Math.Clamp(endCol, 0, snap.Columns - 1) : snap.Columns - 1;
            if (c0 > 0 && row[c0].IsScalarContinuation && row[c0 - 1].HasWideScalar) c0--;
            var lineSb = new StringBuilder();
            for (var c = c0; c <= c1; c++)
            {
                if ((row[c].Flags & TerminalCellFlags.WideContinuation) != 0) continue;
                row[c].AppendDisplayInk(lineSb);
            }
            sb.Append(lineSb.ToString().TrimEnd());
            if (r < endRow) sb.Append('\n');
        }
        var firstVisibleLine = snap.ScrollbackCount - Math.Clamp(scrollOffsetFromBottom, 0, snap.ScrollbackCount) + 1;
        return (firstVisibleLine + startRow, firstVisibleLine + endRow, sb.ToString());
    }

    private void ProcessChar(char ch, ref string? newTitle, ref List<byte[]>? responses)
    {
        // CAN/SUB abort an interrupted control sequence and must not enter its payload.
        if (_state != ParseState.Ground && ch is '\x18' or '\x1A')
        {
            _state = ParseState.Ground;
            return;
        }
        // CR and LF execute while a CSI is still being parsed, including
        // an oversized CSI whose payload is being ignored. Neither control
        // belongs to the parameter buffer, and neither finishes the CSI.
        if ((_state is ParseState.CsiEntry or ParseState.CsiIgnore) && (ch is '\r' or '\n'))
        {
            ProcessGround(ch);
            return;
        }
        switch (_state)
        {
            case ParseState.Ground:
                ProcessGround(ch);
                break;
            case ParseState.Escape:
                ProcessEscape(ch);
                break;
            case ParseState.EscapeIntermediate:
                if (ch == '\x1B') _state = ParseState.Escape;
                else if (ch is >= '\x30' and <= '\x7E') _state = ParseState.Ground;
                else if (ch != '\0' && ch is not (>= '\x20' and <= '\x2F'))
                {
                    _state = ParseState.Ground;
                    ProcessGround(ch);
                }
                break;
            case ParseState.CsiEntry:
                if (ch is >= '\x40' and <= '\x7E')
                {
                    ExecuteCsi(ch, ref responses);
                    _state = ParseState.Ground;
                }
                else if (ch == '\x1B')
                {
                    _state = ParseState.Escape;
                }
                else if (ch is >= '\x20' and <= '\x3F' && _csiBuf.Length < MaximumCsiCharacters)
                {
                    _csiBuf.Append(ch);
                }
                else if (ch >= '\x20')
                {
                    // Ignore the rest of an oversized/malformed sequence, not
                    // its printable-looking suffix, until a new control starts.
                    _state = ParseState.CsiIgnore;
                }
                break;
            case ParseState.CsiIgnore:
                if (ch == '\x1B') _state = ParseState.Escape;
                else if (ch is >= '\x40' and <= '\x7E') _state = ParseState.Ground;
                break;
            case ParseState.OscString:
                if (ch is '\a' or '\u009C')
                {
                    ExecuteOsc(ref newTitle, ref responses);
                    _state = ParseState.Ground;
                }
                else if (ch == '\x1B') _state = ParseState.OscEscape;
                else if (_oscBuf.Length < 512) _oscBuf.Append(ch);
                break;
            case ParseState.OscEscape:
                if (ch == '\\')
                {
                    ExecuteOsc(ref newTitle, ref responses);
                    _state = ParseState.Ground;
                }
                else
                {
                    // An ESC followed by '[' or ']' replaces the incomplete
                    // string; it is not text from the earlier OSC.
                    ProcessEscape(ch);
                }
                break;
            case ParseState.IgnoredControlString:
                // Native DCS/APC/PM/SOS get no rendering or replies. Only ST
                // (possibly split between transport reads) ends the payload.
                if (ch == '\x1B') _state = ParseState.IgnoredControlStringEscape;
                else if (ch == '\u009C') _state = ParseState.Ground;
                break;
            case ParseState.IgnoredControlStringEscape:
                if (ch == '\\') _state = ParseState.Ground;
                else ProcessEscape(ch);
                break;
        }
    }

    // Unicode 16.0 EastAsianWidth classifies the Emoticons block as W.
    // Do not infer width for other supplementary scalars, VS, or ZWJ here.
    private static bool IsWideEmoticon(char lead, char trail) =>
        char.IsSurrogatePair(lead, trail) && char.ConvertToUtf32(lead, trail) is >= 0x1F600 and <= 0x1F64F;

    private void ProcessGround(char ch, char scalarTrail = '\0')
    {
        if (char.IsControl(ch)) _combiningRow = null;
        switch (ch)
        {
            case '\x1B':
                _state = ParseState.Escape;
                return;
            case '\u009B':
                _csiBuf.Clear();
                _state = ParseState.CsiEntry;
                return;
            case '\u009D':
                _oscBuf.Clear();
                _state = ParseState.OscString;
                return;
            case '\u0090':
            case '\u0098':
            case '\u009E':
            case '\u009F':
                _state = ParseState.IgnoredControlString;
                return;
            case '\r':
                _overwriteWrapOnPrint = true;
                _cursorCol = 0;
                _pendingWrap = false;
                return;
            case '\n':
            case '\v':
            case '\f':
                LineFeed();
                return;
            case '\b':
                _overwriteWrapOnPrint = true;
                _pendingWrap = false;
                if (_cursorCol > 0) _cursorCol--;
                return;
            case '\t':
                _overwriteWrapOnPrint = true;
                _pendingWrap = false;
                var nextTab = ((_cursorCol / 8) + 1) * 8;
                _cursorCol = Math.Min(nextTab, _cols - 1);
                return;
            case '\a':
            case '\0':
            case '\x0E':
            case '\x0F':
                return;
        }

        if (ch < 0x20 || ch is >= '\x7F' and <= '\u009F') return;

        // Preserve a bounded BMP non-spacing suffix on the preceding print.
        // In particular this runs before a pending wrap and across Feed calls.
        var combining = char.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark;
        if (combining && _combiningRow is { } anchor && ReferenceEquals(anchor, _screen[_cursorRow]))
        {
            var baseCell = anchor[_combiningColumn];
            if ((baseCell.CombiningSuffix?.Length ?? 0) < MaximumCombiningSuffix)
                anchor[_combiningColumn] = baseCell with { CombiningSuffix = baseCell.CombiningSuffix + ch };
            return;
        }

        if (_overwriteWrapOnPrint)
        {
            BreakCurrentWrap();
            _overwriteWrapOnPrint = false;
        }
        var fullScalar = scalarTrail != '\0';
        var wide = fullScalar || IsWideChar(ch);
        if (_pendingWrap || (wide && _cursorCol == _cols - 1))
        {
            var wrapEnd = _pendingWrap ? _cols : _cursorCol;
            _cursorCol = 0;
            LineFeed(wrapEnd);
            _pendingWrap = false;
        }

        var destination = _screen[_cursorRow];
        ClearScalarIntersecting(destination, _cursorCol);
        if (wide && _cursorCol + 1 < _cols) ClearScalarIntersecting(destination, _cursorCol + 1);
        destination[_cursorCol] = new TerminalCell(ch, _currentFg, _currentBg, _currentFlags) { ScalarTrail = scalarTrail };
        _combiningRow = combining || char.IsWhiteSpace(ch) || !fullScalar && char.IsSurrogate(ch) ? null : destination;
        _combiningColumn = _cursorCol;
        if (wide && _cursorCol + 1 < _cols)
        {
            var extra = fullScalar ? TerminalCellFlags.ScalarContinuation : TerminalCellFlags.None;
            destination[_cursorCol + 1] = new TerminalCell(fullScalar ? scalarTrail : ' ', _currentFg, _currentBg,
                _currentFlags | TerminalCellFlags.WideContinuation | extra);
            if (_cursorCol + 2 >= _cols)
                _pendingWrap = true;
            else
                _cursorCol += 2;
        }
        else
        {
            if (_cursorCol + 1 >= _cols)
                _pendingWrap = true;
            else
                _cursorCol++;
        }
    }

    private void ProcessEscape(char ch)
    {
        switch (ch)
        {
            case '\x1B':
                _state = ParseState.Escape;
                return;
            case 'P':
            case 'X':
            case '^':
            case '_':
                _state = ParseState.IgnoredControlString;
                return;
            case '[':
                _csiBuf.Clear();
                _state = ParseState.CsiEntry;
                return;
            case ']':
                _oscBuf.Clear();
                _state = ParseState.OscString;
                return;
            case >= '\x20' and <= '\x2F':
                _state = ParseState.EscapeIntermediate;
                return;
            case '=': // DECKPAM
            case '>': // DECKPNM
                _applicationKeypadKeys = ch == '=';
                _state = ParseState.Ground;
                return;
            case '7':
                _savedCursorCol = _cursorCol;
                _savedCursorRow = _cursorRow;
                _state = ParseState.Ground;
                return;
            case '8':
                _overwriteWrapOnPrint = true;
                _cursorCol = Math.Clamp(_savedCursorCol, 0, _cols - 1);
                _cursorRow = Math.Clamp(_savedCursorRow, 0, _rows - 1);
                _pendingWrap = false;
                _state = ParseState.Ground;
                return;
            case 'M':
                ReverseIndex();
                _state = ParseState.Ground;
                return;
            case 'D':
                LineFeed();
                _state = ParseState.Ground;
                return;
            case 'E':
                _cursorCol = 0;
                LineFeed();
                _state = ParseState.Ground;
                return;
            case 'c':
                _wheelCursorRevision++;
                _wheelAlternateAdmitted = false;
                // RIS retires this wheel route even if the legacy screen state
                // still needs an explicit alternate-screen reset.
                _wheelCursorModeKnown = !_applicationCursorKeys;
                _applicationKeypadKeys = _numericApplicationKeypadOptIn = false;
                _cursorBlock = _cursorBlinking = false;
                _focusReportingMode = false;
                ResetTerminalMouseMode();
                _dragSurface++;
                _screen = AllocateScreen(_rows, _cols);
                _cursorCol = 0;
                _cursorRow = 0;
                _currentFg = 0;
                _currentBg = 0;
                _currentFlags = TerminalCellFlags.None;
                _pendingWrap = false;
                _state = ParseState.Ground;
                return;
            default:
                _state = ParseState.Ground;
                return;
        }
    }

    private void ExecuteOsc(ref string? newTitle, ref List<byte[]>? responses)
    {
        var raw = _oscBuf.ToString();
        if (raw == "11;?")
        {
            // This exact query still reports the configured theme. Per-buffer
            // display overrides do not alter the reported or saved color.
            var (red, green, blue) = _reportedBackground;
            responses ??= [];
            responses.Add(Encoding.ASCII.GetBytes(FormattableString.Invariant(
                $"\x1B]11;rgb:{red * 257:x4}/{green * 257:x4}/{blue * 257:x4}\x1B\\")));
            return;
        }
        if (raw == "110") { _displayForegroundRgb = null; return; }
        if (raw == "111") { _displayBackgroundRgb = null; return; }

        var sep = raw.IndexOf(';');
        if (sep <= 0) return;
        var code = raw[..sep];
        if (code is "10" or "11")
        {
            if (!TryReadDisplayRgb(raw.AsSpan(sep + 1), out var rgb)) return;
            if (code == "10") _displayForegroundRgb = rgb;
            else _displayBackgroundRgb = rgb;
            return;
        }
        if (code is "0" or "1" or "2")
        {
            var payload = raw[(sep + 1)..];
            Title = payload;
            newTitle = payload;
        }
    }

    private static bool TryReadDisplayRgb(ReadOnlySpan<char> value, out uint rgb)
    {
        rgb = 0;
        if (value.Length != 12 || !value.StartsWith("rgb:".AsSpan(), StringComparison.Ordinal) ||
            value[6] != '/' || value[9] != '/' ||
            !char.IsAsciiHexDigit(value[4]) || !char.IsAsciiHexDigit(value[5]) ||
            !char.IsAsciiHexDigit(value[7]) || !char.IsAsciiHexDigit(value[8]) ||
            !char.IsAsciiHexDigit(value[10]) || !char.IsAsciiHexDigit(value[11]) ||
            !byte.TryParse(value.Slice(4, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var red) ||
            !byte.TryParse(value.Slice(7, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var green) ||
            !byte.TryParse(value.Slice(10, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var blue))
            return false;
        rgb = ((uint)red << 16) | ((uint)green << 8) | blue;
        return true;
    }

    private void ExecuteCsi(char final, ref List<byte[]>? responses)
    {
        var raw = _csiBuf.ToString();
        if (final == 'q')
        {
            // DECSCUSR requires the space intermediate. Do not interpret private or
            // malformed parameters as style requests through the permissive CSI parser.
            (_cursorBlock, _cursorBlinking) = raw switch
            {
                "1 " => (true, true),
                "2 " => (true, false),
                "5 " => (false, true),
                "6 " or "0 " or " " => (false, false), // Native default: steady bar.
                _ => (_cursorBlock, _cursorBlinking)
            };
            return;
        }
        var isPrivate = raw.Length > 0 && raw[0] == '?';
        var paramStr = isPrivate ? raw[1..] : raw;
        var args = ParseParams(paramStr);
        int Arg(int index, int def) => index < args.Count && args[index] > 0 ? args[index] : def;
        int Arg0(int index, int def) => index < args.Count && args[index] >= 0 ? args[index] : def;

        if (isPrivate)
        {
            if (final is 'h' or 'l')
            {
                var enable = final == 'h';
                var ordinaryDecParameters = IsSimpleDecMouseParameters(paramStr);
                foreach (var p in args)
                {
                    switch (p)
                    {
                        case 1:
                            if (_applicationCursorKeys != enable || _wheelCursorModeKnown != ordinaryDecParameters)
                                _wheelCursorRevision++;
                            _applicationCursorKeys = enable;
                            _wheelCursorModeKnown = ordinaryDecParameters;
                            break;
                        case 25: _cursorVisible = enable; break;
                        case 66 when ordinaryDecParameters: _applicationKeypadKeys = enable; break;
                        case 1035 when ordinaryDecParameters: _numericApplicationKeypadOptIn = !enable; break;
                        case 1000 or 1002 or 1003 or 1005 or 1006 or 1016 when ordinaryDecParameters:
                            ApplyTerminalMouseMode(p, enable);
                            break;
                        case 1004: _focusReportingMode = enable; break;
                        case 47:
                        case 1047:
                        case 1049:
                            var admitWheel = ordinaryDecParameters && enable;
                            if (_wheelAlternateAdmitted != admitWheel)
                                _wheelCursorRevision++;
                            _wheelAlternateAdmitted = admitWheel;
                            SwitchAltScreen(enable);
                            break;
                        case 2004: _bracketedPasteMode = enable; break;
                    }
                }
            }
            return;
        }

        if (final is 'A' or 'B' or 'C' or 'D' or 'E' or 'F' or 'G' or '`' or 'd' or 'H' or 'f' or 'r' or 'u')
            _overwriteWrapOnPrint = true;
        switch (final)
        {
            case 'A':
                _cursorRow = Math.Max(_scrollTop, _cursorRow - Arg(0, 1));
                _pendingWrap = false;
                break;
            case 'B':
                _cursorRow = Math.Min(_scrollBottom, _cursorRow + Arg(0, 1));
                _pendingWrap = false;
                break;
            case 'C':
                _cursorCol = Math.Min(_cols - 1, _cursorCol + Arg(0, 1));
                _pendingWrap = false;
                break;
            case 'D':
                _cursorCol = Math.Max(0, _cursorCol - Arg(0, 1));
                _pendingWrap = false;
                break;
            case 'E':
                _cursorCol = 0;
                _cursorRow = Math.Min(_scrollBottom, _cursorRow + Arg(0, 1));
                _pendingWrap = false;
                break;
            case 'F':
                _cursorCol = 0;
                _cursorRow = Math.Max(_scrollTop, _cursorRow - Arg(0, 1));
                _pendingWrap = false;
                break;
            case 'G':
            case '`':
                _cursorCol = Math.Clamp(Arg(0, 1) - 1, 0, _cols - 1);
                _pendingWrap = false;
                break;
            case 'd':
                _cursorRow = Math.Clamp(Arg(0, 1) - 1, 0, _rows - 1);
                _pendingWrap = false;
                break;
            case 'H':
            case 'f':
                _cursorRow = Math.Clamp(Arg(0, 1) - 1, 0, _rows - 1);
                _cursorCol = Math.Clamp(Arg(1, 1) - 1, 0, _cols - 1);
                _pendingWrap = false;
                break;
            case 'J':
                EraseInDisplay(Arg0(0, 0));
                break;
            case 'K':
                EraseInLine(Arg0(0, 0));
                break;
            case 'L':
                InsertLines(Arg(0, 1));
                break;
            case 'M':
                DeleteLines(Arg(0, 1));
                break;
            case '@':
                InsertChars(Arg(0, 1));
                break;
            case 'P':
                DeleteChars(Arg(0, 1));
                break;
            case 'X':
                EraseChars(Arg(0, 1));
                break;
            case 'S':
                ScrollUp(Arg(0, 1));
                break;
            case 'T':
                ScrollDown(Arg(0, 1));
                break;
            case 'r':
                var top = Math.Clamp(Arg(0, 1) - 1, 0, _rows - 1);
                var bottom = Math.Clamp(Arg(1, _rows) - 1, 0, _rows - 1);
                if (top < bottom)
                {
                    _scrollTop = top;
                    _scrollBottom = bottom;
                }
                _cursorCol = 0;
                _cursorRow = 0;
                _pendingWrap = false;
                break;
            case 's':
                _savedCursorCol = _cursorCol;
                _savedCursorRow = _cursorRow;
                break;
            case 'u':
                _cursorCol = Math.Clamp(_savedCursorCol, 0, _cols - 1);
                _cursorRow = Math.Clamp(_savedCursorRow, 0, _rows - 1);
                _pendingWrap = false;
                break;
            case 'm':
                if (paramStr.Contains(':')) ApplyColonSgr(paramStr);
                else ApplySgr(args);
                break;
            case 'n':
                if (Arg0(0, 0) == 6)
                {
                    responses ??= [];
                    responses.Add(Encoding.ASCII.GetBytes($"\x1B[{_cursorRow + 1};{_cursorCol + 1}R"));
                }
                break;
        }
    }

    private void ApplyColonSgr(string raw)
    {
        // A colon sequence is one SGR parameter. Color space and extra
        // fields must not become independent styles.
        if (raw.Any(ch => !char.IsAsciiDigit(ch) && ch is not (';' or ':'))) return;
        var groups = raw.Split(';');
        for (var i = 0; i < groups.Length; i++)
        {
            var sub = groups[i].Split(':');
            var code = Number(sub[0]);
            if (code < 0) continue;
            if (code is not (38 or 48 or 58))
            {
                // These ordinary styles have no admitted colon operand.
                if (sub.Length != 1 && code is (8 or 9 or 28 or 29 or 53 or 55)) continue;
                ApplySgr([code == 4 && sub.Length > 1 && Number(sub[1]) == 0 ? 24 : code]);
                continue;
            }
            var modeIndex = 1;
            if (sub.Length == 1)
            {
                if (++i >= groups.Length) break;
                sub = groups[i].Split(':');
                modeIndex = 0;
            }
            var mode = Number(sub[modeIndex]);
            var arity = mode switch { 2 => 3, 5 => 1, _ => 0 };
            if (arity == 0) continue;
            var first = modeIndex + 1;
            if (mode == 2 && sub.Length - first >= 4) first++; // optional color space
            var values = new List<int>(arity + 2) { code, mode };
            if (sub.Length > modeIndex + 1)
            {
                if (sub.Length - first < arity) continue;
                for (var n = 0; n < arity; n++) values.Add(Number(sub[first + n]));
            }
            else if (modeIndex == 0)
            {
                if (groups.Length - i - 1 < arity) break;
                for (var n = 0; n < arity; n++) values.Add(Number(groups[++i].Split(':')[0]));
            }
            if (code != 58 && values.Count == arity + 2 && values.Skip(2).All(value => value >= 0)) ApplySgr(values);
        }

        static int Number(string value) => value.Length == 0 ? 0 :
            int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
                ? Math.Min(number, 99_999) : -1;
    }

    private void ApplySgr(List<int> args)
    {
        if (args.Count == 0)
        {
            ResetSgr();
            return;
        }

        for (var i = 0; i < args.Count; i++)
        {
            var code = args[i] < 0 ? 0 : args[i];
            switch (code)
            {
                case 0: ResetSgr(); break;
                case 1: _currentFlags |= TerminalCellFlags.Bold; break;
                case 2: _currentFlags |= TerminalCellFlags.Dim; break;
                case 3: _currentFlags |= TerminalCellFlags.Italic; break;
                case 4: _currentFlags |= TerminalCellFlags.Underline; break;
                case 7: _currentFlags |= TerminalCellFlags.Inverse; break;
                case 8: _currentFlags |= TerminalCellFlags.Concealed; break;
                case 9: _currentFlags |= TerminalCellFlags.Strikethrough; break;
                case 53: _currentFlags |= TerminalCellFlags.Overline; break;
                case 22: _currentFlags &= ~(TerminalCellFlags.Bold | TerminalCellFlags.Dim); break;
                case 23: _currentFlags &= ~TerminalCellFlags.Italic; break;
                case 24: _currentFlags &= ~TerminalCellFlags.Underline; break;
                case 27: _currentFlags &= ~TerminalCellFlags.Inverse; break;
                case 28: _currentFlags &= ~TerminalCellFlags.Concealed; break;
                case 29: _currentFlags &= ~TerminalCellFlags.Strikethrough; break;
                case 55: _currentFlags &= ~TerminalCellFlags.Overline; break;
                case >= 30 and <= 37: _currentFg = 0x01000000u | (uint)(code - 30); break;
                case 39: _currentFg = 0; break;
                case >= 40 and <= 47: _currentBg = 0x01000000u | (uint)(code - 40); break;
                case 49: _currentBg = 0; break;
                case >= 90 and <= 97: _currentFg = 0x01000000u | (uint)(code - 90 + 8); break;
                case >= 100 and <= 107: _currentBg = 0x01000000u | (uint)(code - 100 + 8); break;
                case 38:
                case 48:
                    var isFg = code == 38;
                    if (i + 2 < args.Count && args[i + 1] == 5)
                    {
                        var idx = (uint)Math.Clamp(args[i + 2], 0, 255);
                        if (isFg) _currentFg = 0x01000000u | idx;
                        else _currentBg = 0x01000000u | idx;
                        i += 2;
                    }
                    else if (i + 4 < args.Count && args[i + 1] == 2)
                    {
                        var r = (uint)Math.Clamp(args[i + 2], 0, 255);
                        var g = (uint)Math.Clamp(args[i + 3], 0, 255);
                        var b = (uint)Math.Clamp(args[i + 4], 0, 255);
                        var rgb = 0x02000000u | (r << 16) | (g << 8) | b;
                        if (isFg) _currentFg = rgb;
                        else _currentBg = rgb;
                        i += 4;
                    }
                    break;
            }
        }
    }

    private void ResetSgr()
    {
        _currentFg = 0;
        _currentBg = 0;
        _currentFlags = TerminalCellFlags.None;
    }

    private void SwitchAltScreen(bool enable)
    {
        if (enable && !_inAltScreen)
        {
            _dragSurface++;
            _altSavedScreen = _screen;
            _altSavedCursorCol = _cursorCol;
            _altSavedCursorRow = _cursorRow;
            _screen = AllocateScreen(_rows, _cols);
            _cursorCol = 0;
            _cursorRow = 0;
            _inAltScreen = true;
        }
        else if (!enable && _inAltScreen)
        {
            _dragSurface++;
            _screen = _altSavedScreen ?? AllocateScreen(_rows, _cols);
            _altSavedScreen = null;
            _cursorCol = Math.Clamp(_altSavedCursorCol, 0, _cols - 1);
            _cursorRow = Math.Clamp(_altSavedCursorRow, 0, _rows - 1);
            _inAltScreen = false;
        }
        _pendingWrap = false;
    }

    private void LineFeed(int? automaticWrapEnd = null)
    {
        _pendingWrap = false;
        _overwriteWrapOnPrint = false;
        var previous = _screen[_cursorRow];
        if (_cursorRow == _scrollBottom)
            ScrollUp(1);
        else if (_cursorRow < _rows - 1)
            _cursorRow++;
        var next = _screen[_cursorRow];
        if (ReferenceEquals(previous, next)) return;
        if (_softWraps.Remove(next)) MarkUnknownRow(next);
        // An addressed overwrite can wrap into an old, partially occupied
        // row. Its untouched suffix is not continuation text from this write.
        if (automaticWrapEnd is not { } end) return;
        if (Array.TrueForAll(next, static cell => cell.Char == ' ' &&
                (cell.Flags & TerminalCellFlags.WideContinuation) == 0))
            _softWraps.Add(next, new(new WeakReference<TerminalCell[]>(previous), end));
        else MarkUnknownRow(next);
    }

    private void BreakCurrentWrap()
    {
        var current = _screen[_cursorRow];
        if (_softWraps.Remove(current)) MarkUnknownRow(current);
        if (_cursorRow + 1 < _rows && _softWraps.TryGetValue(_screen[_cursorRow + 1], out var edge) &&
            edge.Previous.TryGetTarget(out var previous) && ReferenceEquals(current, previous))
            if (_softWraps.Remove(_screen[_cursorRow + 1])) MarkUnknownRow(_screen[_cursorRow + 1]);
    }

    private void ReverseIndex()
    {
        _pendingWrap = false;
        _overwriteWrapOnPrint = true;
        if (_cursorRow == _scrollTop)
            ScrollDown(1);
        else if (_cursorRow > 0)
            _cursorRow--;
    }

    private void ScrollUp(int count)
    {
        count = Math.Clamp(count, 1, _scrollBottom - _scrollTop + 1);
        for (var i = 0; i < count; i++)
        {
            if (!_inAltScreen && _scrollTop == 0 && _scrollBottom == _rows - 1)
            {
                _scrollback.Add(_screen[0]);
                if (_scrollback.Count > MaxScrollback)
                    _scrollback.RemoveAt(0);
            }
            for (var r = _scrollTop; r < _scrollBottom; r++)
                _screen[r] = _screen[r + 1];
            _screen[_scrollBottom] = CreateEmptyRow(_cols);
        }
    }

    private void ScrollDown(int count)
    {
        count = Math.Clamp(count, 1, _scrollBottom - _scrollTop + 1);
        for (var i = 0; i < count; i++)
        {
            for (var r = _scrollBottom; r > _scrollTop; r--)
                _screen[r] = _screen[r - 1];
            _screen[_scrollTop] = CreateEmptyRow(_cols);
        }
    }

    private void InsertLines(int count)
    {
        if (_cursorRow < _scrollTop || _cursorRow > _scrollBottom) return;
        count = Math.Min(count, _scrollBottom - _cursorRow + 1);
        for (var i = 0; i < count; i++)
        {
            for (var r = _scrollBottom; r > _cursorRow; r--)
                _screen[r] = _screen[r - 1];
            _screen[_cursorRow] = CreateEmptyRow(_cols);
        }
    }

    private void DeleteLines(int count)
    {
        if (_cursorRow < _scrollTop || _cursorRow > _scrollBottom) return;
        count = Math.Min(count, _scrollBottom - _cursorRow + 1);
        for (var i = 0; i < count; i++)
        {
            for (var r = _cursorRow; r < _scrollBottom; r++)
                _screen[r] = _screen[r + 1];
            _screen[_scrollBottom] = CreateEmptyRow(_cols);
        }
    }

    private void InsertChars(int count)
    {
        BreakCurrentWrap();
        var row = _screen[_cursorRow];
        count = Math.Min(count, _cols - _cursorCol);
        BreakScalarAtCut(row, _cursorCol);
        BreakScalarAtCut(row, _cols - count);
        for (var c = _cols - 1; c >= _cursorCol + count; c--)
            row[c] = row[c - count];
        for (var c = _cursorCol; c < _cursorCol + count; c++)
            row[c] = BlankCell();
    }

    private void DeleteChars(int count)
    {
        BreakCurrentWrap();
        var row = _screen[_cursorRow];
        count = Math.Min(count, _cols - _cursorCol);
        BreakScalarAtCut(row, _cursorCol);
        BreakScalarAtCut(row, _cursorCol + count);
        for (var c = _cursorCol; c < _cols - count; c++)
            row[c] = row[c + count];
        for (var c = _cols - count; c < _cols; c++)
            row[c] = BlankCell();
    }

    private void EraseChars(int count)
    {
        BreakCurrentWrap();
        var row = _screen[_cursorRow];
        var end = Math.Min(_cols, _cursorCol + count);
        BreakScalarAtCut(row, _cursorCol);
        BreakScalarAtCut(row, end);
        for (var c = _cursorCol; c < end; c++)
            row[c] = BlankCell();
    }

    private void EraseInDisplay(int mode)
    {
        switch (mode)
        {
            case 0:
                EraseInLine(0);
                for (var r = _cursorRow + 1; r < _rows; r++)
                    _screen[r] = CreateEmptyRow(_cols);
                break;
            case 1:
                for (var r = 0; r < _cursorRow; r++)
                    _screen[r] = CreateEmptyRow(_cols);
                EraseInLine(1);
                break;
            case 2:
            case 3:
                _dragSurface++;
                if (mode == 3) _scrollback.Clear();
                for (var r = 0; r < _rows; r++)
                {
                    _screen[r] = CreateEmptyRow(_cols);
                    _erasedRowOrigin.Add(_screen[r], UnknownRowMarker);
                }
                break;
        }
    }

    private void EraseInLine(int mode)
    {
        BreakCurrentWrap();
        var row = _screen[_cursorRow];
        var start = mode == 0 ? _cursorCol : 0;
        var end = mode == 1 ? Math.Min(_cols - 1, _cursorCol) : _cols - 1;
        BreakScalarAtCut(row, start);
        BreakScalarAtCut(row, end + 1);
        for (var c = start; c <= end; c++)
            row[c] = BlankCell();
    }

    private void ClearScalarIntersecting(TerminalCell[] row, int column)
    {
        if (row[column].IsScalarContinuation)
        {
            if (column > 0 && row[column - 1].HasWideScalar) row[column - 1] = BlankCell();
            row[column] = BlankCell();
        }
        else if (row[column].HasWideScalar)
        {
            if (column + 1 < row.Length && row[column + 1].IsScalarContinuation) row[column + 1] = BlankCell();
            row[column] = BlankCell();
        }
    }

    // Break cut pairs before shifting. Otherwise unrelated neighboring
    // glyphs can be joined into a misleading lead/continuation pair.
    private void BreakScalarAtCut(TerminalCell[] row, int column)
    {
        if (column > 0 && column < row.Length && row[column].IsScalarContinuation)
            ClearScalarIntersecting(row, column);
    }

    // A snapshot crop is never allowed to mutate the retained logical row.
    private static void RepairScalarAtRightCrop(TerminalCell[] copy)
    {
        if (copy[^1].HasWideScalar)
            copy[^1] = new TerminalCell(' ', 0, copy[^1].Bg, TerminalCellFlags.None);
    }

    private TerminalCell BlankCell() => new(' ', 0, _currentBg, TerminalCellFlags.None);

    private static TerminalCell[][] AllocateScreen(int rows, int cols)
    {
        var grid = new TerminalCell[rows][];
        for (var r = 0; r < rows; r++)
            grid[r] = CreateEmptyRow(cols);
        return grid;
    }

    private static TerminalCell[] CreateEmptyRow(int cols)
    {
        var row = new TerminalCell[cols];
        Array.Fill(row, TerminalCell.Empty);
        return row;
    }

    private static List<int> ParseParams(string paramStr)
    {
        var result = new List<int>(4);
        if (paramStr.Length == 0) return result;
        var current = -1;
        foreach (var ch in paramStr)
        {
            if (ch is ';' or ':')
            {
                result.Add(current);
                current = -1;
            }
            else if (ch >= '0' && ch <= '9')
            {
                current = current < 0 ? (ch - '0') : Math.Min(99999, current * 10 + (ch - '0'));
            }
        }
        result.Add(current);
        return result;
    }

    private static bool IsWideChar(char ch) =>
        (ch >= 0x1100 && ch <= 0x115F) ||
        (ch >= 0x2E80 && ch <= 0xA4CF && ch != 0x303F) ||
        (ch >= 0xAC00 && ch <= 0xD7A3) ||
        (ch >= 0xF900 && ch <= 0xFAFF) ||
        (ch >= 0xFE10 && ch <= 0xFE19) ||
        (ch >= 0xFE30 && ch <= 0xFE6F) ||
        (ch >= 0xFF00 && ch <= 0xFF60) ||
        (ch >= 0xFFE0 && ch <= 0xFFE6);
}
