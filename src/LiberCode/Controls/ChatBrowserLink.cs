using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

/// <summary>One explicit, local handoff from a rendered chat link to the system browser.</summary>
public static class ChatBrowserLink
{
    private static readonly AttachedProperty<Action<Uri>?> LauncherProperty =
        AvaloniaProperty.RegisterAttached<Control, TopLevel, Action<Uri>?>("ChatSystemBrowserLauncher");
    private static readonly AttachedProperty<FindTextBlock?> MarkdownCopyParagraphProperty =
        AvaloniaProperty.RegisterAttached<Control, Button, FindTextBlock?>("ChatMarkdownCopyParagraph");

    // An instance-scoped launching seam allows a real headless click to be
    // verified without opening a browser or replacing a global process hook.
    public static void SetLauncher(TopLevel window, Action<Uri>? launcher) => window.SetValue(LauncherProperty, launcher);

    internal static Button Build(FindTextBlock paragraph, string label, Uri uri, Action<Uri>? openInPreview = null, Func<Uri, Task<bool>>? routePlainChatLink = null)
    {
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        text.Bind(TextBlock.FontFamilyProperty, paragraph.GetObservable(TextBlock.FontFamilyProperty));
        text.Bind(TextBlock.FontSizeProperty, paragraph.GetObservable(TextBlock.FontSizeProperty));
        text.Bind(TextBlock.FontWeightProperty, paragraph.GetObservable(TextBlock.FontWeightProperty));
        text[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("MainInfoTextBrush");
        var linear = openInPreview is null ? LinearIssueLink.Parse(uri) : null;
        var isPullRequest = label.StartsWith("PR #", StringComparison.OrdinalIgnoreCase);
        var isIssue = label.StartsWith("Issue #", StringComparison.OrdinalIgnoreCase);
        var iconKey = linear is not null ? "IssueIcon"
            : isPullRequest ? "GitPullRequestIcon"
            : isIssue ? "IssueIcon"
            : "GlobeIcon";
        var icon = new SymbolIcon
        {
            IconKey = iconKey, Classes = { "icon" },
            Width = 11, Height = 11, VerticalAlignment = VerticalAlignment.Center
        };
        icon[!SymbolIcon.StrokeProperty] = new DynamicResourceExtension("InlineFileLinkBrush");
        Control content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { icon, text } };
        var link = new InlineLinkButton(text)
        {
            Content = content, Padding = new Thickness(3, 1), Classes = { "ghost", "chatWebLink" },
            VerticalContentAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand)
        };
        link[!Button.ForegroundProperty] = new DynamicResourceExtension("MainInfoTextBrush");
        AutomationProperties.SetName(link, linear is null ? label
            : $"{label} (Linear: {linear.Host}/{linear.Workspace}/{linear.Key})");
        ToolTip.SetTip(link, uri.AbsoluteUri);
        ToolTip.SetShowDelay(link, 600);
        if (FormatMarkdown(label, uri) is { } markdown)
            AttachMarkdownCopyMenu(paragraph, link, label, uri, markdown);
        link.Click += async (_, args) =>
        {
            args.Handled = true;
            if (!link.IsEffectivelyVisible || TopLevel.GetTopLevel(link) is not { } window ||
                !ChatWebUrls.TryCreate(uri.AbsoluteUri, out var verified)) return;
            if (openInPreview is not null)
            {
                openInPreview(verified);
                return;
            }
            if (routePlainChatLink is not null && link.ActivationModifiers == KeyModifiers.None &&
                await routePlainChatLink(uri)) return;
            if (link.IsEffectivelyVisible && ReferenceEquals(window, TopLevel.GetTopLevel(link)))
                OpenApproved(window, verified);
        };
        return link;
    }

    private static void AttachMarkdownCopyMenu(FindTextBlock paragraph, Button link, string label, Uri uri, string markdown)
    {
        var copy = new MenuItem { Name = "CopyChatLinkAsMarkdown", Header = UiText.T("复制链接为 Markdown") };
        var menu = new ContextMenu { Items = { copy } };
        TopLevel? openingOwner = null;
        link.SetValue(MarkdownCopyParagraphProperty, paragraph);

        bool OwnsCurrentLink(TopLevel owner) => OwnsCurrentMarkdownLink(paragraph, link, owner);

        link.ContextRequested += (_, args) =>
        {
            if (TopLevel.GetTopLevel(link) is not { Clipboard: not null } root || !OwnsCurrentLink(root)) return;
            args.Handled = true;
            ToolTip.SetIsOpen(link, false);
            openingOwner = root;
            menu.Open(link);
        };
        menu.Closed += (_, _) => openingOwner = null;
        link.DetachedFromVisualTree += (_, _) =>
        {
            openingOwner = null;
            if (menu.IsOpen) menu.Close();
        };
        copy.Click += async (_, args) =>
        {
            args.Handled = true;
            if (!menu.IsOpen || openingOwner is not { Clipboard: { } clipboard } owner ||
                !OwnsCurrentLink(owner) || FormatMarkdown(label, uri) != markdown) return;
            menu.Close();
            if (!OwnsCurrentLink(owner)) return;
            if (!await WindowClipboardWrites.TryCopyTextAsync(owner, clipboard, markdown))
                Trace.TraceWarning("Unable to copy chat link as Markdown.");
        };
    }

    internal static bool OwnsMarkdownCopyPointerSource(FindTextBlock paragraph, object? source)
    {
        if (source is not Visual hit ||
            (hit as Button ?? hit.FindAncestorOfType<Button>()) is not { } link ||
            TopLevel.GetTopLevel(paragraph) is not { Clipboard: not null } root) return false;
        return OwnsCurrentMarkdownLink(paragraph, link, root);
    }

    private static bool OwnsCurrentMarkdownLink(FindTextBlock paragraph, Button link, TopLevel root) =>
        ReferenceEquals(link.GetValue(MarkdownCopyParagraphProperty), paragraph) &&
        link.IsAttachedToVisualTree() && link.IsEffectivelyVisible && link.IsEffectivelyEnabled &&
        ReferenceEquals(TopLevel.GetTopLevel(link), root) && paragraph.IsVisualAncestorOf(link) &&
        paragraph.Inlines?.Any(inline => inline is InlineUIContainer container && ReferenceEquals(container.Child, link)) == true;

    private static string? FormatMarkdown(string label, Uri uri)
    {
        var destination = uri.OriginalString;
        if (label.Length is 0 or > 4096 || label.Any(char.IsControl) ||
            !ChatWebUrls.TryCreate(destination, out var verified) ||
            !string.Equals(verified.AbsoluteUri, uri.AbsoluteUri, StringComparison.Ordinal) ||
            destination.AsSpan().IndexOfAny('<', '>') >= 0 || HasMarkdownEntity(destination))
            return null;

        var output = new StringBuilder(label.Length + destination.Length + 6).Append('[');
        foreach (var character in label)
        {
            if (character is '\\' or '[' or ']' or '`' or '*' or '_' or '~' or '<' or '>' or '&' or '!' or '|')
                output.Append('\\');
            output.Append(character);
        }
        output.Append("](<").Append(destination).Append(">)");
        // Keep the result inside the native inline link parser's existing cap.
        return output.Length <= 8192 ? output.ToString() : null;
    }

    private static bool HasMarkdownEntity(string destination)
    {
        // Markdown character references can rewrite even an angle-quoted
        // href. Don't silently recode the authored URI to fit the serializer.
        for (var index = destination.IndexOf('&'); index >= 0; index = destination.IndexOf('&', index + 1))
        {
            var field = destination.AsSpan(index + 1, Math.Min(33, destination.Length - index - 1));
            var end = field.IndexOf(';');
            if (end <= 0 || !char.IsAsciiLetter(field[0]) && field[0] != '#') continue;
            var possible = true;
            foreach (var character in field[1..end])
                if (!char.IsAsciiLetterOrDigit(character)) { possible = false; break; }
            if (possible) return true;
        }
        return false;
    }

    internal static void OpenApproved(TopLevel window, Uri uri, Action? reportFailure = null)
    {
        if (!ChatWebUrls.TryCreate(uri.AbsoluteUri, out var verified)) return;
        try
        {
            if (window.GetValue(LauncherProperty) is { } launch) launch(verified);
            else Process.Start(new ProcessStartInfo(verified.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException or NotSupportedException)
        {
            if (reportFailure is null)
                Trace.TraceWarning("Unable to open link in the system browser: {0}", error.GetType().Name);
            else
                reportFailure();
        }
    }
}
