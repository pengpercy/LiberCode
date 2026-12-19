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

    private void RenderChatPlainText(string? source)
    {
        _findSpans = null;
        _inlineLabels = null;
        var inlines = new InlineCollection();
        if (!string.IsNullOrEmpty(source))
        {
            var plain = 0;
            var offset = 0;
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
                if (ChatWebUrls.EndOfInertTag(source, i) is var tagEnd && tagEnd > i) { i = tagEnd; continue; }
                if (TranscriptMarkdown.TryReadInlineCode(source, i, out _, out var codeEnd)) { i = codeEnd; continue; }
                if (!ChatWebUrls.TryReadBare(source, i, out var end, out var uri)) { i++; continue; }

                // Authored messages and steers have no bound assistant turn.
                // Keep hosted thread references selectable, never external links.
                if (source.AsSpan(i).StartsWith(NativeThreadLinks.HostedPrefix, StringComparison.Ordinal))
                {
                    i = end;
                    continue;
                }
                if (i > plain)
                {
                    inlines.Add(new Run(source[plain..i]));
                    offset += i - plain;
                }
                var label = source[i..end];
                AddInlineLabel(offset++, label);
                inlines.Add(new InlineUIContainer(ChatBrowserLink.Build(this, label, uri)));
                plain = i = end;
            }

            if (inlines.Count > 0 && plain < source.Length) inlines.Add(new Run(source[plain..]));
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
    }
}
