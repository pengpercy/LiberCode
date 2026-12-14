using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    public static readonly StyledProperty<bool> IsStreamingReplyProperty =
        AvaloniaProperty.Register<MarkdownBody, bool>(nameof(IsStreamingReply));

    public bool IsStreamingReply
    {
        get => GetValue(IsStreamingReplyProperty);
        set => SetValue(IsStreamingReplyProperty, value);
    }

    private bool InsideMarkdownDisclosure { get; init; }
    private int _pendingDisclosureLine = -1;

    private sealed record LiveFold(int Line, int BlockIndex, Action<string> Update);
    private LiveFold? _liveFold;

    private Control BuildDisclosure(string label, string source, int? liveLine)
    {
        var indicator = new TextBlock { Text = "▸", Width = 14 };
        var header = new MarkdownDisclosureToggle
        {
            Classes = { "ghost", "markdownDisclosureToggle" },
            HorizontalAlignment = HorizontalAlignment.Left, IsChecked = false,
            Padding = new Thickness(5, 2),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 4,
                Children = { indicator, new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap } }
            }
        };
        AutomationProperties.SetName(header, label);
        var panel = new StackPanel { Spacing = 4, Children = { header } };
        MarkdownBody? rendered = null;
        if (liveLine is { } line)
            _liveFold = new(line, _renderedBlocks.Count, text =>
            {
                source = text;
                if (header.IsChecked == true) RefreshBody();
            });
        header.IsCheckedChanged += (_, _) =>
        {
            var expanded = header.IsChecked == true;
            indicator.Text = expanded ? "▾" : "▸";
            if (rendered is not null) rendered.IsVisible = expanded;
            if (expanded) RefreshBody();
        };

        void RefreshBody()
        {
            if (rendered is null)
            {
                // Existing passive Markdown renderer: no URL, file chip, image
                // loading or provider action gets enabled by disclosure markup.
                rendered = new MarkdownBody
                {
                    InertAttachment = true, InsideMarkdownDisclosure = true, JoinGitLabProse = JoinGitLabProse,
                    Margin = new Thickness(19, 0, 0, 4), SourceText = source
                };
                panel.Children.Add(rendered);
            }
            else rendered.SourceText = source;
            foreach (var text in rendered._findBlocks)
                text.IsTabStop = false; // text still selectable by pointer
        }
        return panel;
    }

    private sealed class MarkdownDisclosureToggle : ToggleButton
    {
        protected override Type StyleKeyOverride => typeof(ToggleButton);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (!e.Handled && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
            {
                e.Handled = true;
                if (IsEffectivelyEnabled) IsChecked = IsChecked != true;
                return;
            }
            base.OnKeyDown(e);
        }
    }
}
