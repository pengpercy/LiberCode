using Avalonia;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    public static readonly StyledProperty<bool> EnablePlainEqualsHeadingsProperty =
        AvaloniaProperty.Register<MarkdownBody, bool>(nameof(EnablePlainEqualsHeadings));

    public bool EnablePlainEqualsHeadings
    {
        get => GetValue(EnablePlainEqualsHeadingsProperty);
        set => SetValue(EnablePlainEqualsHeadingsProperty, value);
    }

    private bool _renderedPlainEqualsHeadings;
}
