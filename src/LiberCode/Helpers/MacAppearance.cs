using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;

namespace LiberCode.Helpers;

internal static class MacAppearance
{
    private const string ObjcLib = "/usr/lib/libobjc.A.dylib";

    internal static bool PrefersReducedMotion()
    {
        var workspace = SendMessage(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
        return SendBoolMessage(workspace, sel_registerName("accessibilityDisplayShouldReduceMotion")) != 0;
    }

    [DllImport(ObjcLib)]
    private static extern IntPtr objc_getClass(string name);

    [DllImport(ObjcLib)]
    private static extern IntPtr sel_registerName(string name);

    [DllImport(ObjcLib, EntryPoint = "objc_msgSend")]
    private static extern IntPtr SendMessage(IntPtr receiver, IntPtr selector);

    [DllImport(ObjcLib, EntryPoint = "objc_msgSend")]
    private static extern byte SendBoolMessage(IntPtr receiver, IntPtr selector);

    public static void Attach(Application app)
    {
        if (!OperatingSystem.IsMacOS() || app.PlatformSettings is not { } platform)
            return;

        void Refresh()
        {
            var settings = platform.GetColorValues();
            var dark = app.ActualThemeVariant == ThemeVariant.Dark;
            var increaseContrast = settings.ContrastPreference == ColorContrastPreference.High;
            var accent = settings.AccentColor1;

            // Strengthen pane boundaries with macOS Increase Contrast, then let
            // the theme dictionaries supply the normal palette again when disabled.
            void Set(string name, Color color) => app.Resources[name] = new SolidColorBrush(color);
            void SetContrastOverride(string name, string lightColor, string darkColor)
            {
                if (increaseContrast)
                    Set(name, Color.Parse(dark ? darkColor : lightColor));
                else
                    app.Resources.Remove(name);
            }

            SetContrastOverride("SidebarBackgroundBrush", "#E3E3E6", "#313133");
            SetContrastOverride("InspectorBackgroundBrush", "#EEEEF0", "#29292B");
            SetContrastOverride("SettingsBackgroundBrush", "#EFEFF1", "#272729");
            SetContrastOverride("TerminalDrawerBackgroundBrush", "#F6F6F8", "#121214");
            SetContrastOverride("WorkspaceToolbarBackgroundBrush", "#F3F3F5", "#28282A");
            SetContrastOverride("AccessoryToolbarBackgroundBrush", "#E7E7E9", "#303032");
            SetContrastOverride("WindowDividerBrush", "#7E7E83", "#838389");
            SetContrastOverride("ToolbarDividerBrush", "#36000000", "#38FFFFFF");

            var surface = app.TryGetResource("SidebarBackgroundBrush", app.ActualThemeVariant, out var background)
                && background is ISolidColorBrush sidebarBrush ? sidebarBrush.Color : Colors.Gray;
            var selection = Blend(surface, accent, dark ? 0.28 : 0.16);
            var solidText = Contrast(accent, Colors.White) >= 3 ? Colors.White : Colors.Black;
            var fill = EnsureContrast(accent, solidText, solidText == Colors.White ? Colors.Black : Colors.White, 4.5);

            // Native accent colors may be too light for small labels. Keep the hue
            // and shift the label tint to meet contrast on the selected row as well.
            var contrast = increaseContrast ? 7 : 4.5;
            var tint = EnsureContrast(accent, selection, dark ? Colors.White : Colors.Black, contrast);

            app.Resources["SystemAccentColor"] = accent;
            Set("AccentBrush", tint);
            Set("AccentFillBrush", fill);
            Set("AccentForegroundBrush", solidText);
            Set("ComposerSendBrush", fill);
            Set("InlineFileLinkBrush", tint);
            Set("SelectionFocusBrush", tint);
            Set("SelectedRowBrush", selection);
            Set("SessionRowSelectedBrush", selection);
            Set("SearchSelectionBrush", selection);
            Set("AccentSelectionBrush", selection);
            Set("AccentSurfaceBrush", Blend(surface, accent, dark ? 0.16 : 0.09));
        }

        app.ActualThemeVariantChanged += (_, _) => Refresh();
        platform.ColorValuesChanged += (_, _) => Dispatcher.UIThread.Post(Refresh);
        Refresh();
    }

    private static Color EnsureContrast(Color color, Color background, Color target, double ratio)
    {
        var result = color;
        for (var step = 1; Contrast(result, background) < ratio && step <= 10; step++)
            result = Blend(color, target, step / 10d);
        return result;
    }

    private static Color Blend(Color background, Color foreground, double fraction)
    {
        byte Channel(byte from, byte to) => (byte)Math.Round(from + (to - from) * fraction);
        return Color.FromRgb(Channel(background.R, foreground.R), Channel(background.G, foreground.G),
            Channel(background.B, foreground.B));
    }

    private static double Contrast(Color a, Color b)
    {
        static double Luminance(Color color)
        {
            static double Linear(byte channel)
            {
                var value = channel / 255d;
                return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        }

        var first = Luminance(a);
        var second = Luminance(b);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }
}
