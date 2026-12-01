using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace LiberCode.Controls;

public sealed class UserMessageFold : Decorator
{
    private const double PreviewHeight = 176;
    private const double FadeHeight = 28;

    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<UserMessageFold, bool>(nameof(IsExpanded));

    public static readonly DirectProperty<UserMessageFold, bool> CanCollapseProperty =
        AvaloniaProperty.RegisterDirect<UserMessageFold, bool>(nameof(CanCollapse), fold => fold.CanCollapse);

    private static readonly IBrush Fade = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = [new(Colors.Black, 0), new(Colors.Black, 1 - FadeHeight / PreviewHeight), new(Colors.Transparent, 1)]
    };

    private bool _canCollapse;

    static UserMessageFold() => AffectsMeasure<UserMessageFold>(IsExpandedProperty);

    public UserMessageFold() => ClipToBounds = true;

    public bool IsExpanded
    {
        get => GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public bool CanCollapse => _canCollapse;
    internal bool IsCollapsed => CanCollapse && !IsExpanded;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is not { } content) return default;

        // Measure the full wrapped text at the current width. Find can index the whole message.
        content.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        var natural = content.DesiredSize;
        SetAndRaise(CanCollapseProperty, ref _canCollapse, natural.Height >= 2 * PreviewHeight);
        OpacityMask = IsCollapsed ? Fade : null;
        return IsCollapsed ? natural.WithHeight(PreviewHeight) : natural;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is { } content)
            content.Arrange(new Rect(0, 0, finalSize.Width, content.DesiredSize.Height));
        return finalSize;
    }
}
