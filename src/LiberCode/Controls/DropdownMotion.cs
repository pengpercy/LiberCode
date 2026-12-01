using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Helpers;

namespace LiberCode.Controls;

public sealed class DropdownMotion : AvaloniaObject
{
    public static readonly AttachedProperty<bool> AnimateOpenProperty =
        AvaloniaProperty.RegisterAttached<DropdownMotion, Popup, bool>("AnimateOpen");

    public static readonly AttachedProperty<double> OpenStartOpacityProperty =
        AvaloniaProperty.RegisterAttached<DropdownMotion, Popup, double>("OpenStartOpacity", coerce: (_, value) => Math.Clamp(value, 0, 1));

    private static readonly AttachedProperty<Opening?> OpeningProperty =
        AvaloniaProperty.RegisterAttached<DropdownMotion, Popup, Opening?>("Opening");

    static DropdownMotion() => AnimateOpenProperty.Changed.AddClassHandler<Popup>((popup, _) =>
    {
        if (GetAnimateOpen(popup))
        {
            popup.Opened += Opened;
            popup.Closed += Closed;
        }
        else
        {
            popup.Opened -= Opened;
            popup.Closed -= Closed;
            Cancel(popup);
        }
    });

    public static bool GetAnimateOpen(Popup popup) => popup.GetValue(AnimateOpenProperty);
    public static void SetAnimateOpen(Popup popup, bool value) => popup.SetValue(AnimateOpenProperty, value);
    public static double GetOpenStartOpacity(Popup popup) => popup.GetValue(OpenStartOpacityProperty);
    public static void SetOpenStartOpacity(Popup popup, double value) => popup.SetValue(OpenStartOpacityProperty, value);

    private static void Opened(object? sender, EventArgs args)
    {
        if (sender is not Popup { Child: { } content } popup || DesktopWindowChrome.PrefersReducedMotion()
            || TopLevel.GetTopLevel(content) is not { } topLevel) return;
        Cancel(popup);
        var opening = new Opening(content, topLevel, popup);
        popup.SetValue(OpeningProperty, opening);
        opening.Start();
    }

    private static void Closed(object? sender, EventArgs args)
    {
        if (sender is Popup popup) Cancel(popup);
    }

    private static void Cancel(Popup popup)
    {
        var opening = popup.GetValue(OpeningProperty);
        popup.ClearValue(OpeningProperty);
        opening?.Restore();
    }

    private sealed class Opening(Visual content, TopLevel topLevel, Popup popup)
    {
        private readonly double _opacity = content.Opacity;
        private readonly double _startOpacity = GetOpenStartOpacity(popup);
        private readonly ITransform? _transform = content.RenderTransform;
        private readonly MatrixTransform _offset = new();
        private readonly double _startOffset = popup.Placement is PlacementMode.Top or PlacementMode.TopEdgeAlignedLeft
            or PlacementMode.TopEdgeAlignedRight ? 5 : -5;
        private TimeSpan? _firstFrame;

        public void Start()
        {
            // Animate only the popup surface, keeping the trigger and the popup window at their final size.
            content.SetCurrentValue(Visual.RenderTransformProperty, _offset);
            ApplyProgress(0);
            topLevel.RequestAnimationFrame(NextFrame);
        }

        private void NextFrame(TimeSpan frameTime)
        {
            if (popup.GetValue(OpeningProperty) != this) return;
            // Initial layout may take time. Give the visible transition its full duration from the first frame.
            _firstFrame ??= frameTime;
            var fraction = Math.Min(1, (frameTime - _firstFrame.Value).TotalMilliseconds / 175);
            if (fraction >= 1)
            {
                Cancel(popup);
                return;
            }
            ApplyProgress(1 - Math.Pow(1 - fraction, 3));
            topLevel.RequestAnimationFrame(NextFrame);
        }

        private void ApplyProgress(double progress)
        {
            content.SetCurrentValue(Visual.OpacityProperty, _opacity * (_startOpacity + (1 - _startOpacity) * progress));
            _offset.Matrix = (_transform?.Value ?? Matrix.Identity) * Matrix.CreateTranslation(0, _startOffset * (1 - progress));
        }

        public void Restore()
        {
            content.SetCurrentValue(Visual.OpacityProperty, _opacity);
            content.SetCurrentValue(Visual.RenderTransformProperty, _transform);
        }
    }
}
