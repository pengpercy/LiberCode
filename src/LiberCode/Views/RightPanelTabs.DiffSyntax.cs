using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private const int MaximumDiffSyntaxCharacters = 64 * 1024;
    private const int MaximumDiffSyntaxRows = 512;
    private const int MaximumDiffSyntaxFiles = 64;

    private sealed record DiffSyntaxScope(MainWindowViewModel Owner, MainWindowViewModel.DiffReadingMemoryScope Reading,
        int Frame, long Visit, Window Window);
    private DiffSyntaxScope? _diffSyntaxScope;
    private bool _diffSyntaxQueued;
    private readonly Dictionary<DiffSyntaxTextBlock, Grid> _diffSyntaxMounted = [];
    private readonly HashSet<DiffSyntaxTextBlock> _diffSyntaxPending = [];
    private readonly Dictionary<DiffSyntaxTextBlock, DiffFileGroupViewModel> _diffSyntaxRowFiles = [];
    private readonly Dictionary<DiffFileGroupViewModel, int> _diffSyntaxFileReferences = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<DiffFileGroupViewModel, Dictionary<DiffLine, IReadOnlyList<MarkdownCodeSpan>>?> _diffSyntaxMaps =
        new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<DiffFileGroupViewModel, Dictionary<DiffLine, (int Start, int Length)>?> _diffWordMaps =
        new(ReferenceEqualityComparer.Instance);

    private void WireDiffSyntax()
    {
        // Stable layouts do not revisit their text rows. New bodies register
        // through their existing Loaded event; a frame change alone retires all
        // old coloring and makes the still-mounted rows pending.
        InspectorDiffScroll.LayoutUpdated += (_, _) => RefreshDiffSyntax();
        DataContextChanged += (_, _) => RetireDiffSyntaxScope();
        DetachedFromVisualTree += (_, _) => RetireDiffSyntaxScope();
    }

    private void InitializeDiffSyntaxRow(Grid row)
    {
        if (row.Children.OfType<DiffSyntaxTextBlock>().SingleOrDefault(text => Grid.GetColumn(text) == 2) is not { } text ||
            row.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(host => host.Name == "DiffChangeFileRow") is not
                { DataContext: DiffFileGroupViewModel }) return;
        if (_diffSyntaxMounted.TryAdd(text, row))
        {
            text.DetachedFromVisualTree += DiffSyntaxTextDetached;
            text.PropertyChanged += DiffSyntaxTextChanged;
        }
        _diffSyntaxPending.Add(text);
        QueueDiffSyntax();
    }

    private static bool IsTypeScriptDiff(DiffFileGroupViewModel file) =>
        string.Equals(System.IO.Path.GetExtension(file.RelativePath), ".ts", StringComparison.OrdinalIgnoreCase);

    private void DiffSyntaxTextDetached(object? sender, VisualTreeAttachmentEventArgs args)
    {
        if (sender is not DiffSyntaxTextBlock text || !_diffSyntaxMounted.Remove(text)) return;
        text.DetachedFromVisualTree -= DiffSyntaxTextDetached;
        text.PropertyChanged -= DiffSyntaxTextChanged;
        _diffSyntaxPending.Remove(text);
        TrackDiffSyntaxFile(text, null);
        ClearDiffTextMarks(text);
    }

    private void DiffSyntaxTextChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (sender is not DiffSyntaxTextBlock text || !_diffSyntaxMounted.ContainsKey(text) ||
            args.Property != DataContextProperty && args.Property != TextBlock.TextProperty) return;
        ClearDiffTextMarks(text);
        _diffSyntaxPending.Add(text);
        QueueDiffSyntax();
    }

    private void QueueDiffSyntax()
    {
        if (_diffSyntaxQueued) return;
        _diffSyntaxQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _diffSyntaxQueued = false;
            RefreshDiffSyntax();
        }, DispatcherPriority.Loaded);
    }

    // The existing ordinary-unified ownership guard does not depend on the
    // word wrap mode. No new read, source acquisition, or Core parser.
    private DiffSyntaxScope? CaptureDiffSyntaxScope() =>
        _workspace is { CanUseInspectorDiffWrap: true, IgnoreDiffWhitespace: false,
            CurrentDiffReadingMemoryScope: { } reading, CurrentDiffReadingMemoryFrame: { } frame } owner &&
        ReferenceEquals(DataContext, owner) && this.IsAttachedToVisualTree() &&
        InspectorDiffScroll.IsAttachedToVisualTree() && InspectorDiffScroll.IsEffectivelyVisible &&
        DiffReviewFileList.IsEffectivelyVisible && TopLevel.GetTopLevel(this) is Window { IsVisible: true } window
            ? new(owner, reading, frame, owner.ComposerDraftVisit, window) : null;

    private void ObserveDiffSyntax(string? property)
    {
        var current = CaptureDiffSyntaxScope();
        if (_diffSyntaxScope != current)
        {
            RetireDiffSyntaxScope();
            if (current is not null) QueueDiffSyntax();
        }
    }

    private void RetireDiffSyntaxScope()
    {
        _diffSyntaxScope = null;
        foreach (var file in _diffSyntaxFileReferences.Keys) file.PropertyChanged -= DiffSyntaxFileChanged;
        _diffSyntaxFileReferences.Clear();
        _diffSyntaxRowFiles.Clear();
        _diffSyntaxMaps.Clear();
        _diffWordMaps.Clear();
        foreach (var text in _diffSyntaxMounted.Keys)
        {
            ClearDiffTextMarks(text);
            _diffSyntaxPending.Add(text);
        }
    }

    private void RefreshDiffSyntax()
    {
        var current = CaptureDiffSyntaxScope();
        if (_diffSyntaxScope != current)
        {
            RetireDiffSyntaxScope();
            _diffSyntaxScope = current;
        }
        if (_diffSyntaxScope is not { } scope || _diffSyntaxPending.Count == 0) return;
        foreach (var text in _diffSyntaxPending.ToArray())
        {
            _diffSyntaxPending.Remove(text);
            ApplyDiffSyntax(scope, text);
        }
    }

    private void TrackDiffSyntaxFile(DiffSyntaxTextBlock text, DiffFileGroupViewModel? file)
    {
        if (_diffSyntaxRowFiles.TryGetValue(text, out var previous))
        {
            if (ReferenceEquals(previous, file)) return;
            _diffSyntaxRowFiles.Remove(text);
            var remaining = _diffSyntaxFileReferences[previous] - 1;
            if (remaining == 0)
            {
                _diffSyntaxFileReferences.Remove(previous);
                previous.PropertyChanged -= DiffSyntaxFileChanged;
                _diffSyntaxMaps.Remove(previous);
                _diffWordMaps.Remove(previous);
            }
            else _diffSyntaxFileReferences[previous] = remaining;
        }
        if (file is null) return;
        _diffSyntaxRowFiles[text] = file;
        if (_diffSyntaxFileReferences.TryGetValue(file, out var count))
            _diffSyntaxFileReferences[file] = count + 1;
        else
        {
            _diffSyntaxFileReferences[file] = 1;
            file.PropertyChanged += DiffSyntaxFileChanged;
        }
    }

    private void DiffSyntaxFileChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (sender is not DiffFileGroupViewModel file || args.PropertyName is not
            (nameof(DiffFileGroupViewModel.IsShown) or nameof(DiffFileGroupViewModel.IsExpanded) or
             nameof(DiffFileGroupViewModel.FullVersions) or nameof(DiffFileGroupViewModel.IsReadingFullVersions) or
             nameof(DiffFileGroupViewModel.IgnoreWhitespaceInPreview) or nameof(DiffFileGroupViewModel.PresentedRows))) return;
        _diffSyntaxMaps.Remove(file);
        _diffWordMaps.Remove(file);
        foreach (var (text, owner) in _diffSyntaxRowFiles)
        {
            if (!ReferenceEquals(owner, file)) continue;
            ClearDiffTextMarks(text);
            _diffSyntaxPending.Add(text);
        }
        QueueDiffSyntax();
    }

    private void ApplyDiffSyntax(DiffSyntaxScope scope, DiffSyntaxTextBlock text)
    {
        if (!_diffSyntaxMounted.TryGetValue(text, out var row) || row.DataContext is not DiffLine line ||
            row.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(host => host.Name == "DiffChangeFileRow") is not
                { DataContext: DiffFileGroupViewModel file } host ||
            !ReferenceEquals(text.DataContext, line) || !text.IsAttachedToVisualTree() || !row.IsVisualAncestorOf(text) ||
            !DiffReviewFileList.IsVisualAncestorOf(host) || !ReferenceEquals(TopLevel.GetTopLevel(text), scope.Window))
        {
            TrackDiffSyntaxFile(text, null);
            ClearDiffTextMarks(text);
            return;
        }
        TrackDiffSyntaxFile(text, file);
        if (!scope.Owner.CanUseInspectorDiffWrapFile(file) || file.IgnoreWhitespaceInPreview ||
            line.CutNote is not null || text.Text != line.Source || !text.IsEffectivelyVisible)
        {
            ClearDiffTextMarks(text);
            return;
        }
        if (!IsTypeScriptDiff(file))
        {
            text.SetDiffSyntax(null, null, null, null);
            if (!_diffWordMaps.TryGetValue(file, out var wordMap))
            {
                if (_diffWordMaps.Count >= MaximumDiffSyntaxFiles)
                {
                    ClearDiffTextMarks(text);
                    return;
                }
                _diffWordMaps[file] = wordMap = BuildDiffWordMap(file);
            }
            if (wordMap is null || !wordMap.TryGetValue(line, out var span))
            {
                ClearDiffTextMarks(text);
                return;
            }
            bool OwnsWord() => ReferenceEquals(_diffSyntaxScope, scope) && CaptureDiffSyntaxScope() == scope &&
                _diffSyntaxMounted.TryGetValue(text, out var mounted) && ReferenceEquals(mounted, row) &&
                ReferenceEquals(row.DataContext, line) && ReferenceEquals(text.DataContext, line) &&
                ReferenceEquals(host.DataContext, file) && text.Text == line.Source &&
                text.IsAttachedToVisualTree() && text.IsEffectivelyVisible && row.IsVisualAncestorOf(text) &&
                host.IsVisualAncestorOf(row) && DiffReviewFileList.IsVisualAncestorOf(host) &&
                ReferenceEquals(TopLevel.GetTopLevel(text), scope.Window) &&
                scope.Owner.CanUseInspectorDiffWrapFile(file) && !file.IgnoreWhitespaceInPreview &&
                _diffWordMaps.TryGetValue(file, out var current) && ReferenceEquals(current, wordMap);
            if (OwnsWord()) text.SetDiffWordMark(line, line.Source, span, line.IsAddition, OwnsWord);
            else ClearDiffTextMarks(text);
            return;
        }
        text.SetDiffWordMark(null, null, null, false, null);
        if (!_diffSyntaxMaps.TryGetValue(file, out var map))
        {
            // Bound the retained syntax maps as well as each literal patch.
            // If the cap is reached, remaining files stay ordinary text.
            if (_diffSyntaxMaps.Count >= MaximumDiffSyntaxFiles)
            {
                ClearDiffTextMarks(text);
                return;
            }
            _diffSyntaxMaps[file] = map = BuildDiffSyntaxMap(file);
        }
        if (map is null || !map.TryGetValue(line, out var spans))
        {
            ClearDiffTextMarks(text);
            return;
        }
        bool Owns() => ReferenceEquals(_diffSyntaxScope, scope) && CaptureDiffSyntaxScope() == scope &&
            _diffSyntaxMounted.TryGetValue(text, out var mounted) && ReferenceEquals(mounted, row) &&
            ReferenceEquals(row.DataContext, line) && ReferenceEquals(text.DataContext, line) &&
            ReferenceEquals(host.DataContext, file) && text.Text == line.Source &&
            text.IsAttachedToVisualTree() && text.IsEffectivelyVisible && row.IsVisualAncestorOf(text) &&
            host.IsVisualAncestorOf(row) && DiffReviewFileList.IsVisualAncestorOf(host) &&
            ReferenceEquals(TopLevel.GetTopLevel(text), scope.Window) &&
            scope.Owner.CanUseInspectorDiffWrapFile(file) && !file.IgnoreWhitespaceInPreview &&
            _diffSyntaxMaps.TryGetValue(file, out var current) && ReferenceEquals(current, map);
        if (Owns()) text.SetDiffSyntax(line, line.Source, spans, Owns);
        else ClearDiffTextMarks(text);
    }

    private static void ClearDiffTextMarks(DiffSyntaxTextBlock text)
    {
        text.SetDiffSyntax(null, null, null, null);
        text.SetDiffWordMark(null, null, null, false, null);
    }

    // Single contiguous complete displayed patch, equal-sized replacement
    // runs only. Preserve every row even beyond the 64-pair ink budget.
    // ASCII-only literal bounds avoid splitting combining/emoji/bidi glyphs.
    private static Dictionary<DiffLine, (int Start, int Length)>? BuildDiffWordMap(DiffFileGroupViewModel file)
    {
        var raw = file.Lines;
        if (file.AddedLines <= 0 || file.RemovedLines <= 0 || raw.Count is 0 or > 250 ||
            file.PresentedRows.Count != raw.Count ||
            !file.PresentedRows.Zip(raw).All(pair => ReferenceEquals(pair.First, pair.Second)) ||
            !int.TryParse(raw[0].Number, NumberStyles.None, CultureInfo.InvariantCulture, out var first) ||
            first < 1 || first > int.MaxValue - raw.Count || raw[0].Marker != " " && first != 1)
            return null;

        var oldNumber = first;
        var newNumber = first;
        var removed = 0;
        var added = 0;
        var characters = 0;
        foreach (var line in raw)
        {
            if (line.Source.Length > 1024 || line.CutNote is not null) return null;
            characters += line.Source.Length + 1;
            if (characters > MaximumDiffSyntaxCharacters) return null;
            var expected = line.IsRemoval ? oldNumber : newNumber;
            if (line.Number != expected.ToString(CultureInfo.InvariantCulture)) return null;
            if (line.IsRemoval) { oldNumber++; removed++; }
            else if (line.IsAddition) { newNumber++; added++; }
            else if (line.Marker == " ") { oldNumber++; newNumber++; }
            else return null;
        }
        if (removed != file.RemovedLines || added != file.AddedLines) return null;

        var result = new Dictionary<DiffLine, (int Start, int Length)>(ReferenceEqualityComparer.Instance);
        var pairs = 0;
        for (var cursor = 0; cursor < raw.Count;)
        {
            if (!raw[cursor].IsRemoval) { cursor++; continue; }
            var begin = cursor;
            while (cursor < raw.Count && raw[cursor].IsRemoval) cursor++;
            var middle = cursor;
            while (cursor < raw.Count && raw[cursor].IsAddition) cursor++;
            if (middle - begin != cursor - middle) continue;
            for (var i = 0; i < middle - begin && pairs < 64; i++, pairs++)
            {
                var before = raw[begin + i];
                var after = raw[middle + i];
                var a = before.Source;
                var b = after.Source;
                if (a.Any(c => c is < ' ' or > '~') || b.Any(c => c is < ' ' or > '~')) continue;
                var prefix = 0;
                var min = Math.Min(a.Length, b.Length);
                while (prefix < min && a[prefix] == b[prefix]) prefix++;
                var suffix = 0;
                while (suffix < min - prefix && a[a.Length - 1 - suffix] == b[b.Length - 1 - suffix]) suffix++;
                var aLength = a.Length - prefix - suffix;
                var bLength = b.Length - prefix - suffix;
                // Context at both ends, one nonempty bounded replacement on
                // each side. Insert/delete-only and whitespace-only edits
                // deliberately remain ordinary whole-line background.
                if (prefix == 0 || suffix == 0 || aLength <= 0 || bLength <= 0 ||
                    a.Substring(prefix, aLength).All(char.IsWhiteSpace) ||
                    b.Substring(prefix, bLength).All(char.IsWhiteSpace)) continue;
                result.Add(before, (prefix, aLength));
                result.Add(after, (prefix, bLength));
            }
        }
        return result;
    }

    private static Dictionary<DiffLine, IReadOnlyList<MarkdownCodeSpan>>? BuildDiffSyntaxMap(DiffFileGroupViewModel file)
    {
        // Accept displayed prefixes starting at line 1 on each side, using
        // only the immutable existing Git patch. A mixed hunk must also have
        // an exact complete captured interval. Never infer context or EOF;
        // missing/non-contiguous/clipped/synthetic rows stay ordinary.
        var raw = file.Lines;
        if (raw.Count is 0 or > MaximumDiffSyntaxRows || file.AddedLines <= 0 || file.RemovedLines <= 0 ||
            file.PresentedRows.Count != raw.Count ||
            !file.PresentedRows.Zip(raw).All(pair => ReferenceEquals(pair.First, pair.Second))) return null;

        if (raw.Any(line => line.Marker == " "))
        {
            if (!TryReadMixedPrefix(file, out var oldPrefix, out var newPrefix)) return null;
            var mixed = new Dictionary<DiffLine, IReadOnlyList<MarkdownCodeSpan>>(ReferenceEqualityComparer.Instance);
            return AddSide(oldPrefix, mixed, paintContext: false) && AddSide(newPrefix, mixed) ? mixed : null;
        }

        var oldLines = new List<DiffLine>();
        var newLines = new List<DiffLine>();
        var characters = 0;
        foreach (var line in raw)
        {
            if (line.Source.Length > 1024 || line.CutNote is not null ||
                line.Source.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0) return null;
            characters += line.Source.Length + 1;
            if (characters > MaximumDiffSyntaxCharacters) return null;
            List<DiffLine> side;
            if (line.IsRemoval && newLines.Count == 0) side = oldLines;
            else if (line.IsAddition && oldLines.Count > 0) side = newLines;
            else return null;
            if (line.Number != (side.Count + 1).ToString(CultureInfo.InvariantCulture)) return null;
            side.Add(line);
        }
        if (oldLines.Count != file.RemovedLines || newLines.Count != file.AddedLines) return null;
        var result = new Dictionary<DiffLine, IReadOnlyList<MarkdownCodeSpan>>(ReferenceEqualityComparer.Instance);
        return AddSide(oldLines, result) && AddSide(newLines, result) ? result : null;

        static bool TryReadMixedPrefix(DiffFileGroupViewModel mixed, out List<DiffLine> before, out List<DiffLine> after)
        {
            before = [];
            after = [];
            var rows = mixed.Lines;
            var entry = mixed.ReviewEntry;
            var captured = mixed.ReviewSourceRows;
            if (mixed.Status != "M" || mixed.IsBinary || mixed.PreviousPath is not null ||
                mixed.IsNowExecutable is not null || mixed.FullVersions is not null ||
                mixed.IsReadingFullVersions || mixed.IgnoreWhitespaceInPreview ||
                entry.PathIsWorkingDirectoryRelative || entry.IsGitLink ||
                entry.OmitsDisplayedLines || entry.LineCountsUnavailable ||
                entry.ReviewHunks.Count != 1 || entry.ReviewHunks[0].FirstRow != 0 ||
                entry.ReviewHunks[0].RowCount != rows.Count || captured.Count != rows.Count ||
                rows[0].Marker != " " || rows[^1].Marker != " ") return false;

            var distinct = new HashSet<DiffLine>(ReferenceEqualityComparer.Instance);
            var removed = 0;
            var added = 0;
            var characters = 0;
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var source = captured[i];
                if (!distinct.Add(row) || row.Source.Length > 1024 || row.CutNote is not null ||
                    row.PreviousNumber is not null || row.HasMissingNewline ||
                    row.Source.Any(c => char.IsControl(c) && c != '\t') ||
                    row.Marker != source.Marker || row.Number != source.LineNumber ||
                    row.Source != source.Content || row.MissingNewline != source.MissingNewline)
                    return false;

                // The captured context number belongs to the new side. An
                // actual deletion anchors the independent old-side numbering
                // to line 1 even if the first displayed row is shared.
                var expected = (row.IsRemoval ? before.Count + 1 : after.Count + 1)
                    .ToString(CultureInfo.InvariantCulture);
                if (row.Number != expected) return false;

                switch (row.Marker)
                {
                    case "-":
                        before.Add(row);
                        removed++;
                        break;
                    case "+":
                        after.Add(row);
                        added++;
                        break;
                    case " ":
                        before.Add(row);
                        after.Add(row);
                        break;
                    default:
                        return false;
                }

                // Shared rows occupy both literal lexer inputs. Keep the
                // original aggregate budget, including every separator.
                characters += (row.Source.Length + 1) * (row.Marker == " " ? 2 : 1);
                if (characters > MaximumDiffSyntaxCharacters) return false;
            }
            return removed == mixed.RemovedLines && added == mixed.AddedLines;
        }

        static bool AddSide(List<DiffLine> rows, Dictionary<DiffLine, IReadOnlyList<MarkdownCodeSpan>> target,
            bool paintContext = true)
        {
            // Separators describe known boundaries between displayed patch
            // rows solely for the existing lexer's state, not a reconstructed
            // file. No trailing newline or unseen continuation is added.
            var literal = new StringBuilder();
            var starts = new List<int>(rows.Count);
            foreach (var row in rows)
            {
                if (starts.Count > 0) literal.Append('\n');
                starts.Add(literal.Length);
                literal.Append(row.Source);
            }
            var source = literal.ToString();
            if (source.Length == 0) return true;
            var tokens = MarkdownCodeHighlight.Tokenize("typescript", source);
            if (tokens.Count > 8192) return false;
            var previousEnd = 0;
            foreach (var token in tokens)
            {
                if (token.Start < previousEnd || token.Length <= 0 || token.Start > source.Length - token.Length)
                    return false;
                previousEnd = token.Start + token.Length;
            }
            // Ordered lexer spans: advance past completed tokens once, then
            // intersect only those reaching this row, including a multiline
            // comment's same literal span on consecutive rows.
            var cursor = 0;
            for (var index = 0; index < rows.Count; index++)
            {
                var start = starts[index];
                var end = start + rows[index].Source.Length;
                while (cursor < tokens.Count && tokens[cursor].Start + tokens[cursor].Length <= start)
                    cursor++;
                var local = new List<MarkdownCodeSpan>();
                for (var j = cursor; j < tokens.Count && tokens[j].Start < end; j++)
                {
                    var token = tokens[j];
                    var tokenEnd = token.Start + token.Length;
                    if (tokenEnd >= source.Length) continue; // no guessed final lexical boundary
                    var begin = Math.Max(start, token.Start);
                    var finish = Math.Min(end, tokenEnd);
                    if (finish > begin) local.Add(new(begin - start, finish - begin, token.Tone));
                    if (local.Count > 2048) return false;
                }
                // Shared rows participate in both lexer states, but their
                // rendered spans belong to the new side only.
                if (local.Count > 0 && (paintContext || rows[index].Marker != " "))
                    target.Add(rows[index], local.ToArray());
            }
            return true;
        }
    }
}
