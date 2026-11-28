using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace LiberCode.Helpers;

/// <summary>
/// macOS 原生标题栏与交通灯位置适配工具（对齐 LiberCode 40px 一体化紧凑顶栏，兼容 x64 与 arm64）。
/// </summary>
public static class MacTitleBarInsets
{
    private const string ObjcLib = "/usr/lib/libobjc.A.dylib";

    private enum NSWindowButton : int
    {
        Close = 0,
        Miniaturize = 1,
        Zoom = 2
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGRect
    {
        public double X, Y, Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGPoint
    {
        public double X, Y;
    }

    [DllImport(ObjcLib)]
    private static extern IntPtr sel_registerName(string name);

    [DllImport(ObjcLib, EntryPoint = "objc_msgSend")]
    private static extern void objc_msgSend_void_CGPoint(IntPtr receiver, IntPtr selector, CGPoint arg1);

    [DllImport(ObjcLib, EntryPoint = "objc_msgSend")]
    private static extern void objc_msgSend_void_CGRect(IntPtr receiver, IntPtr selector, CGRect arg1);

    [DllImport(ObjcLib, EntryPoint = "objc_msgSend")]
    private static extern IntPtr objc_msgSend_IntPtr(IntPtr receiver, IntPtr selector);

    [DllImport(ObjcLib, EntryPoint = "objc_msgSend")]
    private static extern IntPtr objc_msgSend_IntPtr_nint(IntPtr receiver, IntPtr selector, nint arg1);

    [DllImport(ObjcLib, EntryPoint = "objc_msgSend")]
    private static extern CGRect objc_msgSend_CGRect(IntPtr receiver, IntPtr selector);

    [DllImport(ObjcLib, EntryPoint = "objc_msgSend_stret")]
    private static extern void objc_msgSend_stret(out CGRect ret, IntPtr receiver, IntPtr selector);

    public static void AttachTrafficLightsCentering(Window window, double titleBarHeight = 40, Action<double>? onRightUpdated = null)
    {
        if (!OperatingSystem.IsMacOS()) return;

        void Recenter()
        {
            var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero) return;
            TryCenterTrafficLights(handle, titleBarHeight);
            if (onRightUpdated is not null && TryGetTrafficLightsRight(handle, out var right))
                onRightUpdated(right);
        }

        window.Opened += (_, _) => Recenter();
        window.Resized += (_, _) => Recenter();
        window.Activated += (_, _) => Recenter();
        window.ScalingChanged += (_, _) => Recenter();
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty) Recenter();
        };
        window.ActualThemeVariantChanged += (_, _) =>
            Dispatcher.UIThread.Post(Recenter, DispatcherPriority.Background);
    }

    public static bool TryGetTrafficLightsRight(IntPtr nsWindowHandle, out double right)
    {
        right = 0;
        if (nsWindowHandle == IntPtr.Zero) return false;
        try
        {
            var selBtn = sel_registerName("standardWindowButton:");
            var selFrame = sel_registerName("frame");
            var zoomBtn = objc_msgSend_IntPtr_nint(nsWindowHandle, selBtn, (nint)NSWindowButton.Zoom);
            if (zoomBtn == IntPtr.Zero) return false;

            var rect = GetFrame(zoomBtn, selFrame);
            if (rect.Width <= 0) return false;
            right = rect.X + rect.Width;
            return right > 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryCenterTrafficLights(IntPtr nsWindowHandle, double titleBarHeight)
    {
        if (nsWindowHandle == IntPtr.Zero) return false;

        try
        {
            var selStandardWindowButton = sel_registerName("standardWindowButton:");
            var selFrame = sel_registerName("frame");
            var selSuperview = sel_registerName("superview");
            var selSetFrameOrigin = sel_registerName("setFrameOrigin:");
            var selSetFrame = sel_registerName("setFrame:");

            var buttons = new[]
            {
                objc_msgSend_IntPtr_nint(nsWindowHandle, selStandardWindowButton, (nint)NSWindowButton.Close),
                objc_msgSend_IntPtr_nint(nsWindowHandle, selStandardWindowButton, (nint)NSWindowButton.Miniaturize),
                objc_msgSend_IntPtr_nint(nsWindowHandle, selStandardWindowButton, (nint)NSWindowButton.Zoom)
            };
            if (Array.IndexOf(buttons, IntPtr.Zero) >= 0) return false;

            var titlebarView = objc_msgSend_IntPtr(buttons[0], selSuperview);
            var container = titlebarView == IntPtr.Zero ? IntPtr.Zero : objc_msgSend_IntPtr(titlebarView, selSuperview);
            var themeFrame = container == IntPtr.Zero ? IntPtr.Zero : objc_msgSend_IntPtr(container, selSuperview);
            if (themeFrame == IntPtr.Zero) return false;

            var titlebarFrame = GetFrame(titlebarView, selFrame);
            var themeFrameRect = GetFrame(themeFrame, selFrame);
            var closeFrame = GetFrame(buttons[0], selFrame);
            var spacing = GetFrame(buttons[1], selFrame).X - closeFrame.X;
            if (titlebarFrame.Height <= 0 || closeFrame.Height <= 0 || spacing <= 0) return false;

            var drop = Math.Max(0, (titleBarHeight - titlebarFrame.Height) / 2);
            var containerHeight = titlebarFrame.Height + drop;
            objc_msgSend_void_CGRect(container, selSetFrame, new CGRect
            {
                X = 0,
                Y = themeFrameRect.Height - containerHeight,
                Width = themeFrameRect.Width,
                Height = containerHeight
            });
            objc_msgSend_void_CGRect(titlebarView, selSetFrame, new CGRect
            {
                Width = themeFrameRect.Width,
                Height = titlebarFrame.Height
            });

            var left = Math.Max(0, (titleBarHeight - closeFrame.Height) / 2);
            for (var i = 0; i < buttons.Length; i++)
            {
                var frame = GetFrame(buttons[i], selFrame);
                objc_msgSend_void_CGPoint(buttons[i], selSetFrameOrigin, new CGPoint { X = left + i * spacing, Y = frame.Y });
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static CGRect GetFrame(IntPtr view, IntPtr selFrame)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
        {
            objc_msgSend_stret(out var rect, view, selFrame);
            return rect;
        }

        return objc_msgSend_CGRect(view, selFrame);
    }
}
