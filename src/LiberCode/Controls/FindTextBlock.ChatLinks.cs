using Avalonia;
using Avalonia.Controls.Documents;
using Avalonia.Data;
using Avalonia.Media;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

public sealed partial class FindTextBlock
{
    public static readonly StyledProperty<string?> ChatPlainTextProperty =
        AvaloniaProperty.Register<FindTextBlock, string?>(nameof(ChatPlainText));

    /// <summary>Render a plain authored chat message, with HTTP(S) resources as explicit links.</summary>
    public string? ChatPlainText
    {
        get => GetValue(ChatPlainTextProperty);
        set => SetValue(ChatPlainTextProperty, value);
    }

    public static readonly StyledProperty<bool> UseChatProseDirectionProperty =
        AvaloniaProperty.Register<FindTextBlock, bool>(nameof(UseChatProseDirection));

    public bool UseChatProseDirection
    {
        get => GetValue(UseChatProseDirectionProperty);
        set => SetValue(UseChatProseDirectionProperty, value);
    }

    private FlowDirection? _ownedProseDirection;
    private IDisposable? _proseDirectionValue;

    private void ApplyChatPlainTextDirection()
    {
        var direction = (UseChatProseDirection ? ChatProseDirection.Resolve(ChatPlainText) : null) switch
        {
            ProseDirection.RightToLeft => FlowDirection.RightToLeft,
            ProseDirection.LeftToRight => FlowDirection.LeftToRight,
            _ => (FlowDirection?)null
        };
        if (_ownedProseDirection == direction) return;
        _ownedProseDirection = direction;
        _proseDirectionValue?.Dispose();
        // The contextual direction can override inheritance, not an explicit
        // direction supplied by another owner on this text control.
        _proseDirectionValue = direction is { } chosen
            ? SetValue(FlowDirectionProperty, chosen, BindingPriority.StyleTrigger)
            : null;
    }

    public static readonly StyledProperty<bool> RenderAuthoredStrikethroughProperty =
        AvaloniaProperty.Register<FindTextBlock, bool>(nameof(RenderAuthoredStrikethrough));

    public bool RenderAuthoredStrikethrough
    {
        get => GetValue(RenderAuthoredStrikethroughProperty);
        set => SetValue(RenderAuthoredStrikethroughProperty, value);
    }

    private AuthoredContextLabelProjection? _authoredContextLabels;
    private AuthoredStrikeProjection? _authoredStrike;
    private AuthoredWebLinkProjection? _authoredWebLinks;
    private AuthoredFileCodeProjection? _authoredFileCode;
    private AuthoredHardBreakProjection? _authoredHardBreaks;

    private void RenderChatPlainText(string? source)
    {
        _findSpans = null;
        _inlineLabels = null;
        _authoredContextLabels = RenderAuthoredStrikethrough && source is not null
            ? AuthoredContextLabelProjection.TryCreate(source) : null;
        _authoredWebLinks = _authoredContextLabels is null && RenderAuthoredStrikethrough && source is not null
            ? AuthoredWebLinkProjection.TryCreate(source) : null;
        _authoredFileCode = _authoredContextLabels is null && _authoredWebLinks is null && RenderAuthoredStrikethrough && source is not null
            ? AuthoredFileCodeProjection.TryCreate(source) : null;
        _authoredStrike = _authoredContextLabels is null && _authoredWebLinks is null && _authoredFileCode is null && RenderAuthoredStrikethrough && source is not null
            ? AuthoredStrikeProjection.TryCreate(source) : null;
        var hardBreaks = _authoredContextLabels is null && _authoredWebLinks is null && _authoredFileCode is null &&
            _authoredStrike is null && RenderAuthoredStrikethrough && source is not null
            ? AuthoredHardBreakProjection.TryCreate(source) : null;
        if (_authoredHardBreaks?.HasSameSource(hardBreaks) == true)
            hardBreaks = _authoredHardBreaks;
        else if (_authoredHardBreaks is not null || hardBreaks is not null)
            RetireHardBreakSelection();
        _authoredHardBreaks = hardBreaks;
        source = _authoredContextLabels?.Display ?? _authoredStrike?.Display ?? _authoredHardBreaks?.Display ?? source;
        var inlines = new InlineCollection();
        if (_authoredHardBreaks is null && !string.IsNullOrEmpty(source))
        {
            var plain = 0;
            var offset = 0;
            var projectedIndex = 0;
            TranscriptMarkdown.CodeFence? fence = null;
            for (var i = 0; i < source.Length;)
            {
                if (i == 0 || source[i - 1] is '\r' or '\n')
                {
                    var newline = source.AsSpan(i).IndexOfAny('\r', '\n');
                    var lineEnd = newline < 0 ? source.Length : i + newline;
                    var line = source.AsSpan(i, lineEnd - i);
                    if (fence is { } current)
                    {
                        if (TranscriptMarkdown.IsClosingFence(line, current)) fence = null;
                        i = lineEnd + 1;
                        continue;
                    }
                    if (TranscriptMarkdown.ReadFence(line) is { } opened)
                    {
                        fence = opened;
                        i = lineEnd + 1;
                        continue;
                    }
                }
                if (_authoredWebLinks is { } projection && projectedIndex < projection.Links.Count &&
                    projection.Links[projectedIndex].RawStart == i)
                {
                    var link = projection.Links[projectedIndex++];
                    if (i > plain)
                    {
                        AddProse(source, plain, i);
                        offset += i - plain;
                    }
                    AddInlineLabel(offset++, link.Label);
                    inlines.Add(new InlineUIContainer(ChatBrowserLink.Build(this, link.Label, link.Destination)));
                    plain = i = link.RawEnd;
                    continue;
                }
                if (_authoredFileCode is { } code && code.RawStart == i)
                {
                    if (i > plain)
                    {
                        AddProse(source, plain, i);
                        offset += i - plain;
                    }
                    AddInlineLabel(offset++, code.Label);
                    inlines.Add(new InlineUIContainer(BuildAuthoredFileCodePill(code, source)));
                    plain = i = code.RawEnd;
                    continue;
                }
                if (ChatWebUrls.EndOfInertTag(source, i) is var tagEnd && tagEnd > i) { i = tagEnd; continue; }
                if (TranscriptMarkdown.TryReadInlineCode(source, i, out _, out var codeEnd)) { i = codeEnd; continue; }
                if (!ChatWebUrls.TryReadBare(source, i, out var end, out var uri)) { i++; continue; }

                // A display projection must not synthesize a new link target.
                if ((_authoredStrike is { } projected && !projected.IsUnchangedRawLink(i, end, uri)) ||
                    (_authoredContextLabels is { } context && !context.IsUnchangedRawLink(i, end, uri)))
                {
                    i = end;
                    continue;
                }
                // Authored messages and steers have no bound assistant turn.
                // Keep hosted thread references selectable, never external links.
                if (source.AsSpan(i).StartsWith(NativeThreadLinks.HostedPrefix, StringComparison.Ordinal))
                {
                    i = end;
                    continue;
                }
                if (i > plain)
                {
                    AddProse(source, plain, i);
                    offset += i - plain;
                }
                var label = source[i..end];
                AddInlineLabel(offset++, label);
                inlines.Add(new InlineUIContainer(ChatBrowserLink.Build(this, label, uri)));
                plain = i = end;
            }

            if ((inlines.Count > 0 || _authoredStrike is not null) && plain < source.Length)
                AddProse(source, plain, source.Length);
        }
        if (inlines.Count > 0)
        {
            SetCurrentValue(TextProperty, null);
            Inlines = inlines;
        }
        else
        {
            Inlines = null;
            SetCurrentValue(TextProperty, source);
        }

        void AddProse(string text, int start, int end)
        {
            if (_authoredStrike is { } projection)
            {
                foreach (var span in projection.Strikes)
                {
                    if (span.End <= start) continue;
                    if (span.Start >= end) break;
                    if (span.Start > start) inlines.Add(new Run(text[start..span.Start]));
                    var styledEnd = Math.Min(span.End, end);
                    inlines.Add(new Run(text[Math.Max(start, span.Start)..styledEnd])
                    { TextDecorations = Avalonia.Media.TextDecorations.Strikethrough });
                    start = styledEnd;
                }
            }
            if (start < end) inlines.Add(new Run(text[start..end]));
        }
    }

    private int AuthoredDisplayOffset(int layoutOffset)
    {
        var expanded = layoutOffset;
        if (_inlineLabels is not null)
            foreach (var (layoutIndex, label) in _inlineLabels)
            {
                if (layoutIndex >= layoutOffset) break;
                expanded += label.Length - 1;
            }
        return expanded;
    }
}
