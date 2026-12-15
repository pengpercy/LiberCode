using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace LiberCode.Controls;

public sealed class SessionRowButton : Button
{
    private bool _previewHitPlane;

    protected override Type StyleKeyOverride => typeof(Button);

    internal bool PreviewHitPlane
    {
        get => _previewHitPlane;
        set
        {
            if (_previewHitPlane == value) return;
            _previewHitPlane = value;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        // A Fluent Button's normal input surface is its presenter. During a
        // preview that paint can move, so keep the row interactive at its
        // original bounds without allowing the translated presenter to hit.
        if (_previewHitPlane)
            context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
    }
}
