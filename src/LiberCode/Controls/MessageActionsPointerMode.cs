using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace LiberCode.Controls;

/// <summary>
/// Timeline-local touch fallback for actions which normally use hover or
/// keyboard focus. It never changes row geometry or the window's pointer mode.
/// </summary>
public sealed class MessageActionsPointerMode : AvaloniaObject
{
    private const string TouchClass = "touchMessageActions";

    public static readonly AttachedProperty<bool> EnableProperty =
        AvaloniaProperty.RegisterAttached<MessageActionsPointerMode, Control, bool>("Enable");

    static MessageActionsPointerMode() =>
        EnableProperty.Changed.AddClassHandler<Control>((timeline, _) =>
        {
            if (GetEnable(timeline))
            {
                timeline.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
                timeline.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
                timeline.DetachedFromVisualTree += OnDetached;
            }
            else
            {
                timeline.RemoveHandler(InputElement.PointerPressedEvent, OnPressed);
                timeline.RemoveHandler(InputElement.PointerMovedEvent, OnMoved);
                timeline.DetachedFromVisualTree -= OnDetached;
                timeline.Classes.Set(TouchClass, false);
            }
        });

    public static bool GetEnable(Control element) => element.GetValue(EnableProperty);
    public static void SetEnable(Control element, bool value) => element.SetValue(EnableProperty, value);

    private static void OnPressed(object? sender, PointerPressedEventArgs args)
    {
        if (sender is not Control timeline) return;
        var isFirstTouch = args.Pointer.Type == PointerType.Touch && !timeline.Classes.Contains(TouchClass);
        // On a platform that reports pointer enter before a touch press, CSS
        // hover can temporarily expose a rail. First contact must still not
        // invoke a rail action before a touch user has intentionally seen it.
        if (isFirstTouch && IsInsideActionRail(args.Source as Visual, timeline))
            args.Handled = true;
        Observe(timeline, args.Pointer.Type);
    }

    private static void OnMoved(object? sender, PointerEventArgs args)
    {
        if (sender is Control timeline && args.Pointer.Type == PointerType.Mouse)
            Observe(timeline, args.Pointer.Type);
    }

    private static void Observe(Control timeline, PointerType pointer)
    {
        if (pointer is PointerType.Touch or PointerType.Mouse)
            timeline.Classes.Set(TouchClass, pointer == PointerType.Touch);
    }

    private static bool IsInsideActionRail(Visual? source, Control timeline)
    {
        for (var current = source; current is not null && !ReferenceEquals(current, timeline); current = current.GetVisualParent())
            if (current is Control row && (row.Classes.Contains("userMessageActions") || row.Classes.Contains("assistantActions")))
                return true;
        return false;
    }

    private static void OnDetached(object? sender, VisualTreeAttachmentEventArgs args)
    {
        if (sender is Control timeline) timeline.Classes.Set(TouchClass, false);
    }
}
