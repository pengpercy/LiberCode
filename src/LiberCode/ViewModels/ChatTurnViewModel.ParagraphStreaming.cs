using System.Diagnostics;
using Avalonia.Threading;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    private const int ParagraphIdleMilliseconds = 800;
    private const int ParagraphMinimumIntervalMilliseconds = 400;
    private const int ParagraphTextLimit = 32 * 1024;
    internal bool ParagraphResponseStreaming { get; init; }

    private string _presentedStreamingText = "";
    private long? _paragraphDeliveredAt;
    private IDisposable? _paragraphIdle;
    private long _paragraphRevision;

    // This property is consumed only by the live Markdown surface and its
    // selection/Find projection. Provider state, raw StreamingText and work
    // log finalization continue to consume the original unfiltered text.
    public string PresentedStreamingText => ParagraphResponseStreaming ? _presentedStreamingText : StreamingText;

    private void UpdatePresentedStreamingText(string previous, string current)
    {
        if (!ParagraphResponseStreaming)
        {
            OnPropertyChanged(nameof(PresentedStreamingText));
            return;
        }

        var revision = ++_paragraphRevision;
        StopParagraphIdle();
        // The first native slice supports a bounded append-only LF display
        // stream. Unknown syntax or a provider rewrite is shown immediately;
        // never guess at a truncated/reordered Markdown source.
        if (!IsLive || !current.StartsWith(previous, StringComparison.Ordinal) ||
            !TryParagraphBoundary(current, out var boundary))
        {
            _paragraphDeliveredAt = null;
            PublishParagraphText(current);
            return;
        }

        var now = Stopwatch.GetTimestamp();
        if (boundary > _presentedStreamingText.Length &&
            (_paragraphDeliveredAt is null ||
             Stopwatch.GetElapsedTime(_paragraphDeliveredAt.Value, now).TotalMilliseconds >= ParagraphMinimumIntervalMilliseconds))
        {
            _paragraphDeliveredAt = now;
            PublishParagraphText(current[..boundary]);
        }

        if (revision != _paragraphRevision || !IsLive || StreamingText != current || _presentedStreamingText == current) return;
        // The timer belongs to this exact live model and raw snapshot. An
        // earlier tick cannot deliver into a superseding snapshot or view.
        IDisposable? timer = null;
        timer = DispatcherTimer.RunOnce(() =>
        {
            if (revision != _paragraphRevision || !ReferenceEquals(_paragraphIdle, timer)) return;
            _paragraphIdle = null;
            if (!IsLive || StreamingText != current) return;
            _paragraphDeliveredAt = Stopwatch.GetTimestamp();
            PublishParagraphText(current);
        }, TimeSpan.FromMilliseconds(ParagraphIdleMilliseconds));
        _paragraphIdle = timer;
    }

    private void FinishPresentedStreamingText()
    {
        if (!ParagraphResponseStreaming) return;
        ++_paragraphRevision;
        StopParagraphIdle();
        _paragraphDeliveredAt = null;
        PublishParagraphText(StreamingText);
    }

    private void StopParagraphIdle()
    {
        var previous = _paragraphIdle;
        _paragraphIdle = null;
        previous?.Dispose();
    }

    private void PublishParagraphText(string text)
    {
        if (_presentedStreamingText == text) return;
        _presentedStreamingText = text;
        OnPropertyChanged(nameof(PresentedStreamingText));
    }

    // A deliberately narrow literal subset: ordinary prose with LF blank
    // lines and unindented triple-backtick fences. Lists, tables, headings,
    // inline formatting, CR and unsupported source remain unfiltered.
    private static bool TryParagraphBoundary(string text, out int boundary)
    {
        boundary = 0;
        if (text.Length > ParagraphTextLimit) return false;
        var inFence = false;
        var hadContent = false;
        var offset = 0;
        while (offset < text.Length)
        {
            var newline = text.IndexOf('\n', offset);
            var complete = newline >= 0;
            var end = complete ? newline : text.Length;
            var line = text.AsSpan(offset, end - offset);
            if (line.Contains('\r')) return false;
            if (inFence)
            {
                if (line.SequenceEqual("```".AsSpan()) && complete)
                    inFence = false;
                else if (line.StartsWith("```".AsSpan(), StringComparison.Ordinal) && complete)
                    return false;
                foreach (var ch in line)
                    if (char.IsControl(ch) && ch != '\t') return false;
            }
            else if (line.StartsWith("```".AsSpan(), StringComparison.Ordinal))
            {
                foreach (var ch in line[3..])
                    if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_' or '+'))
                        return false;
                inFence = true;
                hadContent = true;
            }
            else if (line.IsEmpty || line.Trim(' ').IsEmpty)
            {
                if (complete && hadContent) boundary = newline + 1;
            }
            else
            {
                if (line[0] is ' ' or '\t' or '-' or '+' or '#' or '>' or '|' ||
                    char.IsAsciiDigit(line[0]) || line.Trim().SequenceEqual("$$".AsSpan()))
                    return false;
                // Display math can span blank lines. Preserve the complete
                // raw snapshot rather than holding part of a formula; fenced
                // literal dollars still use the existing bounded fence path.
                foreach (var ch in line)
                    if (char.IsControl(ch) || ch is '`' or '~' or '*' or '_' or '[' or ']' or '<' or '>' or '\\' or '|')
                        return false;
                hadContent = true;
            }

            if (!complete) break;
            offset = newline + 1;
        }
        return true;
    }
}
