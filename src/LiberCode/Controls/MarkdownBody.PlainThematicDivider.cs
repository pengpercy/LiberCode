using Avalonia;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    public static readonly StyledProperty<bool> EnablePlainThematicDividersProperty =
        AvaloniaProperty.Register<MarkdownBody, bool>(nameof(EnablePlainThematicDividers));

    public bool EnablePlainThematicDividers
    {
        get => GetValue(EnablePlainThematicDividersProperty);
        set => SetValue(EnablePlainThematicDividersProperty, value);
    }

    private bool _renderedPlainThematicDividers;
}
