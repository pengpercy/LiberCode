using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

/// <summary>One explicit, local handoff from a rendered chat link to the system browser.</summary>
public static class ChatBrowserLink
{
    private static readonly AttachedProperty<Action<Uri>?> LauncherProperty =
        AvaloniaProperty.RegisterAttached<Control, TopLevel, Action<Uri>?>("ChatSystemBrowserLauncher");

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
