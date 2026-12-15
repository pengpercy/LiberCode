using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    private bool TryBuildNativeThreadInline(FindTextBlock paragraph, string text, int start, bool[]? literalLines, int firstLine,
        out Inline? inline, out string? inlineLabel, out int end)
    {
        inline = null;
        inlineLabel = null;
        end = start;
        NativeThreadLink? link;
        string? written = null;
        if (text[start] == '[' && TranscriptMarkdown.TryReadInlineLink(text, start, out var parsed))
        {
            var hosted = parsed.Destination.StartsWith(NativeThreadLinks.HostedPrefix, StringComparison.Ordinal);
            link = hosted ? NativeThreadLinks.ParseHosted(parsed.Destination) : NativeThreadLinks.Parse(parsed.Destination);
            if (link is null && !hosted) return false;
            written = parsed.Label;
            end = parsed.End;
        }
        else if (!NativeThreadLinks.TryReadHostedUrl(text, start, out link, out end) &&
                 !NativeThreadLinks.TryReadAutolink(text, start, out link, out end))
            return false;

        if (link is null)
        {
            inline = new Run(written ?? text[start..end]);
            return true;
        }
        var codeOrUnverified = firstLine < 0 || literalLines is null ||
            written is not null && (written.Contains('<') || HasUnmatchedCodeMarker(written));
        if (!codeOrUnverified)
        {
            var startLine = firstLine + text.AsSpan(0, start).Count('\n');
            var spanLines = 1 + text.AsSpan(start, end - start).Count('\n');
            codeOrUnverified = startLine + spanLines > literalLines!.Length ||
                literalLines.AsSpan(startLine, spanLines).Contains(true);
        }
        if (codeOrUnverified)
        {
            inline = new Run(text[start..end]);
            return true;
        }
        var fallback = written is null ? "" : NativeThreadLinks.LabelText(written);
        if (string.IsNullOrWhiteSpace(fallback))
            fallback = UiText.T(link.IsLocal ? "会话已不可用" : "另一台设备上的会话");
        if (!link.IsLocal)
        {
            inline = new Run(fallback);
            return true;
        }

        inlineLabel = fallback;
        inline = new InlineUIContainer(BuildNativeThreadButton(paragraph, link, fallback));
        return true;
    }

    private static bool HasUnmatchedCodeMarker(string label)
    {
        for (var index = 0; index < label.Length; index++)
        {
            if (label[index] != (char)96) continue;
            if (!TranscriptMarkdown.TryReadInlineCode(label, index, out _, out var end)) return true;
            index = end - 1;
        }
        return false;
    }

    private Control BuildNativeThreadButton(FindTextBlock paragraph, NativeThreadLink destination, string fallback)
    {
        var text = new TextBlock { Text = fallback, VerticalAlignment = VerticalAlignment.Center };
        text.Bind(TextBlock.FontFamilyProperty, paragraph.GetObservable(TextBlock.FontFamilyProperty));
        text.Bind(TextBlock.FontSizeProperty, paragraph.GetObservable(TextBlock.FontSizeProperty));
        text[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("MainInfoTextBrush");
        var unavailable = new TextBlock { Text = fallback, VerticalAlignment = VerticalAlignment.Center };
        unavailable.Bind(TextBlock.FontFamilyProperty, paragraph.GetObservable(TextBlock.FontFamilyProperty));
        unavailable.Bind(TextBlock.FontSizeProperty, paragraph.GetObservable(TextBlock.FontSizeProperty));
        unavailable.Bind(TextBlock.ForegroundProperty, paragraph.GetObservable(TextBlock.ForegroundProperty));
        var button = new InlineLinkButton(text)
        {
            Name = "NativeThreadLink", Content = text, IsEnabled = false, IsVisible = false, Padding = new Thickness(2, 0),
            Classes = { "ghost", "chatWebLink" }, Cursor = new Cursor(StandardCursorType.Hand),
        };
        AutomationProperties.SetName(button, fallback);
        var owner = Turn;
        MainWindowViewModel? Workspace() => ReferenceEquals(Turn, owner)
            ? this.FindAncestorOfType<MessagesTimeline>()?.DataContext as MainWindowViewModel : null;
        var surface = new Panel { Children = { unavailable, button } };
        surface.AttachedToVisualTree += (_, _) =>
        {
            var thread = owner is null ? null : Workspace()?.ResolveNativeThreadLink(owner, destination);
            var title = thread is null ? fallback : NativeThreadLinks.SafeTitle(thread.Title);
            text.Text = title;
            AutomationProperties.SetName(button, title);
            var available = thread is not null;
            unavailable.IsVisible = !available;
            button.IsVisible = available;
            button.IsEnabled = available;
        };
        button.Click += (_, args) =>
        {
            args.Handled = true;
            if (button.IsEffectivelyVisible && owner is not null)
                Workspace()?.OpenNativeThreadLink(owner, destination);
        };

        var copy = new MenuItem { Header = UiText.T("复制会话链接") };
        copy.Click += async (_, _) =>
        {
            if (owner is not null && Workspace()?.ResolveNativeThreadLink(owner, destination) is { } thread &&
                NativeThreadLinks.FormatResolved(destination, thread.ThreadId, thread.Title) is { } serialized &&
                TopLevel.GetTopLevel(button)?.Clipboard is { } clipboard)
            {
                try { await clipboard.SetTextAsync(serialized); }
                catch (Exception error) when (error is IOException or InvalidOperationException or NotSupportedException) { }
            }
        };
        button.ContextMenu = new ContextMenu { Items = { copy } };
        return surface;
    }
}
