using System.Diagnostics;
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
        private readonly ITransform? _transform = content.RenderTransform;
        private readonly MatrixTransform _offset = new();
        private long _started;

        public void Start()
        {
            // Animate only the popup surface, keeping the trigger and the popup window at their final size.
            _started = Stopwatch.GetTimestamp();
            content.SetCurrentValue(Visual.RenderTransformProperty, _offset);
            ApplyProgress(0);
            topLevel.RequestAnimationFrame(NextFrame);
        }

        private void NextFrame(TimeSpan _)
        {
            if (popup.GetValue(OpeningProperty) != this) return;
            var fraction = Math.Min(1, Stopwatch.GetElapsedTime(_started).TotalMilliseconds / 175);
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
            content.SetCurrentValue(Visual.OpacityProperty, _opacity * progress);
            _offset.Matrix = (_transform?.Value ?? Matrix.Identity) * Matrix.CreateTranslation(0, -5 * (1 - progress));
        }

        public void Restore()
        {
            content.SetCurrentValue(Visual.OpacityProperty, _opacity);
            content.SetCurrentValue(Visual.RenderTransformProperty, _transform);
        }
    }
}
