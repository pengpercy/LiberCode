using Avalonia;
using Avalonia.Controls;

namespace LiberCode.Controls;

// Passive two-mark layout within the Settings remaining-quota track. It uses
// the mounted width rather than a reference width or a screen coordinate.
public sealed class AccountUsageBarLayout : Panel
{
    public static readonly StyledProperty<double?> RemainingFractionProperty =
        AvaloniaProperty.Register<AccountUsageBarLayout, double?>(nameof(RemainingFraction));
    public static readonly StyledProperty<double?> PaceTickFractionProperty =
        AvaloniaProperty.Register<AccountUsageBarLayout, double?>(nameof(PaceTickFraction));

    static AccountUsageBarLayout() =>
        AffectsArrange<AccountUsageBarLayout>(RemainingFractionProperty, PaceTickFractionProperty);

    public AccountUsageBarLayout()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
    }

    public double? RemainingFraction
    {
        get => GetValue(RemainingFractionProperty);
        set => SetValue(RemainingFractionProperty, value);
    }

    public double? PaceTickFraction
    {
        get => GetValue(PaceTickFractionProperty);
        set => SetValue(PaceTickFractionProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(availableSize);
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count != 2) return finalSize;
        var width = finalSize.Width;
        var height = finalSize.Height;
        var remaining = RemainingFraction;
        var hasRemaining = IsValidFraction(remaining);
        Children[0].Arrange(new Rect(0, 0, width * (hasRemaining ? remaining.GetValueOrDefault() : 0), height));
        if (hasRemaining && PaceTickFraction is { } fraction && IsValidFraction(fraction))
        {
            var tickWidth = Math.Min(2, width);
            var x = Math.Clamp(width * fraction - tickWidth / 2, 0, width - tickWidth);
            Children[1].Arrange(new Rect(x, 0, tickWidth, height));
        }
        else Children[1].Arrange(default);
        return finalSize;
    }

    private static bool IsValidFraction(double? value) =>
        value is { } fraction && double.IsFinite(fraction) && fraction is >= 0 and <= 1;
}
