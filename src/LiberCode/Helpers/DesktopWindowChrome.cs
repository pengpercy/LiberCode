using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace LiberCode.Helpers;

internal enum CaptionButtonSide
{
    Left,
    Right
}

internal static class DesktopWindowChrome
{
    public const double LinuxCaptionButtonSize = 24;
    public const double LinuxCaptionButtonSpacing = 7;
    public static Thickness LinuxCaptionMargin => new(12, 0);

    private const double CaptionSpaceFallback = 138;
    private const int CaptionButtonBounds = 5; // DWMWA_CAPTION_BUTTON_BOUNDS
    private const uint GetClientAreaAnimation = 0x1042; // SPI_GETCLIENTAREAANIMATION
    private static readonly Lazy<CaptionButtonSide> LinuxSide = new(() =>
        DetectLinuxButtonSide() ?? CaptionButtonSide.Right);
    private static bool _linuxChromeAttached;

    public static CaptionButtonSide? LinuxButtonSide => OperatingSystem.IsLinux() ? LinuxSide.Value : null;
    public static bool ButtonsOnLeft => OperatingSystem.IsMacOS() || LinuxButtonSide == CaptionButtonSide.Left;

    public static Action AttachCaptionSpace(Window window, Control left, Control right, Func<double>? contentScale = null)
    {
        // The native caption overlay is in window DIPs, independent of a
        // workspace's layout transform. Reserve the same physical space.
        double Logical(double width) => width / (contentScale?.Invoke() ?? 1);
        void Fixed()
        {
            left.Width = Logical(OperatingSystem.IsMacOS() ? 78 : 0);
            right.Width = Logical(OperatingSystem.IsWindows() ? CaptionSpaceFallback : 0);
        }
        Fixed();

        if (LinuxButtonSide is { } side)
        {
            var space = side == CaptionButtonSide.Left ? left : right;
            void RefreshLinux()
            {
                if (!window.ExtendClientAreaToDecorationsHint || window.WindowDecorations != WindowDecorations.Full ||
                    window.WindowState == WindowState.FullScreen)
                {
                    space.Width = 0;
                    return;
                }

                var count = 1 + (window.CanMinimize ? 1 : 0) + (window.CanMaximize ? 1 : 0);
                space.Width = Logical(LinuxCaptionMargin.Left + count * LinuxCaptionButtonSize +
                                      (count - 1) * LinuxCaptionButtonSpacing + LinuxCaptionMargin.Right);
            }

            RefreshLinux();
            window.PropertyChanged += (_, args) =>
            {
                if (args.Property == Window.WindowStateProperty || args.Property == Window.WindowDecorationsProperty ||
                    args.Property == Window.ExtendClientAreaToDecorationsHintProperty ||
                    args.Property == Window.CanMinimizeProperty || args.Property == Window.CanMaximizeProperty)
                    RefreshLinux();
            };
            return RefreshLinux;
        }

        if (!OperatingSystem.IsWindows())
            return Fixed;

        void Refresh()
        {
            if (window.WindowState == WindowState.Minimized)
                return;
            if (window.WindowState == WindowState.FullScreen)
            {
                right.Width = 0;
                return;
            }

            // DWM reports window-relative physical pixels. Convert the protected
            // region to client DIPs, including the maximized window's hidden border.
            var inset = CaptionSpaceFallback;
            if (window.TryGetPlatformHandle() is not { Handle: var handle } || handle == IntPtr.Zero ||
                DwmGetWindowAttribute(handle, CaptionButtonBounds, out var caption, 16) != 0 ||
                caption.Right <= caption.Left || !GetWindowRect(handle, out var frame))
            {
                right.Width = Logical(inset);
                return;
            }
            var clientRight = window.PointToScreen(new Point(window.ClientSize.Width, 0)).X;
            var width = (clientRight - frame.Left - caption.Left) / window.RenderScaling;
            if (width is >= 48 and <= 260)
                inset = Math.Ceiling(width);
            right.Width = Logical(inset);
        }

        window.Opened += (_, _) => Refresh();
        window.Activated += (_, _) => Refresh();
        window.Resized += (_, _) => Refresh();
        window.ScalingChanged += (_, _) => Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Loaded);
        window.PropertyChanged += (_, args) =>
        {
            if (args.Property == Window.WindowStateProperty)
                Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Loaded);
        };
        return Refresh;
    }

    public static bool PrefersReducedMotion()
    {
        if (OperatingSystem.IsMacOS())
            return MacAppearance.PrefersReducedMotion();
        return OperatingSystem.IsWindows() &&
            SystemParametersInfo(GetClientAreaAnimation, 0, out var enabled, 0) && enabled == 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out WinRect value, int size);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out WinRect value);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint flags);

    internal static void AttachLinuxWindowChrome()
    {
        if (LinuxButtonSide is null || _linuxChromeAttached)
            return;

        _linuxChromeAttached = true;
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<Window>((window, _) => UpdateLinuxWindowChrome(window));
        Control.LoadedEvent.AddClassHandler<Window>((window, _) => UpdateLinuxWindowChrome(window));
        TopLevel.ActualTransparencyLevelProperty.Changed.AddClassHandler<Window>((window, _) => UpdateLinuxWindowChrome(window));
        Window.WindowStateProperty.Changed.AddClassHandler<Window>((window, _) => UpdateLinuxWindowChrome(window));
        Window.WindowDecorationsProperty.Changed.AddClassHandler<Window>((window, _) => UpdateLinuxWindowChrome(window));
        Window.ExtendClientAreaToDecorationsHintProperty.Changed.AddClassHandler<Window>((window, _) => UpdateLinuxWindowChrome(window));
    }

    private static void UpdateLinuxWindowChrome(Window window)
    {
        var usesDrawnChrome = window.ExtendClientAreaToDecorationsHint && window.WindowDecorations != WindowDecorations.None;
        window.Classes.Set("linuxCsd", usesDrawnChrome);

        if (usesDrawnChrome && window.TransparencyLevelHint.Count == 0)
        {
            window.TransparencyLevelHint = [WindowTransparencyLevel.Transparent, WindowTransparencyLevel.None];
        }

        var framed = usesDrawnChrome && window.WindowState == WindowState.Normal;
        window.Classes.Set("linuxFramed", framed);
        window.Classes.Set("linuxRounded", framed && window.ActualTransparencyLevel == WindowTransparencyLevel.Transparent);
    }

    private static CaptionButtonSide? DetectLinuxButtonSide()
    {
        var desktop = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")
                       ?? Environment.GetEnvironmentVariable("DESKTOP_SESSION")
                       ?? "").ToLowerInvariant();

        if (desktop.Contains("kde") || desktop.Contains("plasma"))
        {
            const string group = "org.kde.kdecoration2";
            var left = ReadConfig("kwinrc", group, "ButtonsOnLeft") ?? "MSE";
            var right = ReadConfig("kwinrc", group, "ButtonsOnRight") ?? "HIAX";
            return GetSide(left, right, "X", "HA");
        }

        if (desktop.Contains("xfce") || desktop.Contains("xubuntu"))
        {
            var layout = ReadSetting("xfconf-query", "-c", "xfwm4", "-p", "/general/button_layout") ?? "O|SHMC";
            var columns = layout.Split('|', 2);
            return GetSide(columns[0], columns.Length == 2 ? columns[1] : "", "C", "HM");
        }

        if ((desktop.Contains("openbox") || desktop.Contains("lxde")) &&
            ReadOpenboxButtonSide() is { } openboxSide)
            return openboxSide;

        var schema = desktop switch
        {
            var name when name.Contains("cinnamon") => "org.cinnamon.desktop.wm.preferences",
            var name when name.Contains("mate") => "org.mate.Marco.general",
            var name when name.Contains("pantheon") => "org.pantheon.desktop.gala.appearance",
            var name when name.Contains("gnome") || name.Contains("unity") || name.Contains("ubuntu") =>
                "org.gnome.desktop.wm.preferences",
            _ => null
        };
        var preference = schema is null ? null : ReadSetting("gsettings", "get", schema, "button-layout");
        return ParseGSettingsLayout(
            preference
            ?? ReadConfig("gtk-4.0/settings.ini", "Settings", "gtk-decoration-layout")
            ?? ReadConfig("gtk-3.0/settings.ini", "Settings", "gtk-decoration-layout"));
    }

    private static CaptionButtonSide? ReadOpenboxButtonSide()
    {
        const string layoutFile = "openbox/rc.xml";
        foreach (var path in new[] { Path.Combine(ConfigHome, layoutFile), Path.Combine("/etc/xdg", layoutFile) })
        {
            try
            {
                var theme = XDocument.Load(path).Root?.Elements()
                    .FirstOrDefault(element => element.Name.LocalName == "theme");
                var layout = theme?.Elements().FirstOrDefault(element => element.Name.LocalName == "titleLayout")?.Value;
                if (ParseOpenboxLayout(layout) is { } side)
                    return side;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (XmlException) { }
        }
        return null;
    }

    internal static CaptionButtonSide? ParseOpenboxLayout(string? layout)
    {
        if (layout is null || layout.IndexOf('L') is not (var label and >= 0))
            return null;
        return GetSide(layout[..label], layout[(label + 1)..], "C", "IM");
    }

    internal static CaptionButtonSide? ParseGSettingsLayout(string? layout)
    {
        if (layout is null) return null;
        var sides = layout.Trim().Trim('\'', '"').Split(':', 2);
        return GetSide(sides[0], sides.Length == 2 ? sides[1] : "", "close", "minimize,maximize", commaSeparated: true);
    }

    private static CaptionButtonSide? GetSide(string left, string right, string close, string secondary, bool commaSeparated = false)
    {
        var leftButtons = GetButtons(left);
        var rightButtons = GetButtons(right);
        if (leftButtons.Contains(close)) return CaptionButtonSide.Left;
        if (rightButtons.Contains(close)) return CaptionButtonSide.Right;

        var resizeButtons = GetButtons(secondary);
        var leftCount = leftButtons.Intersect(resizeButtons).Count();
        var rightCount = rightButtons.Intersect(resizeButtons).Count();
        if (leftCount + rightCount == 0) return null;
        return leftCount > rightCount ? CaptionButtonSide.Left : CaptionButtonSide.Right;

        IEnumerable<string> GetButtons(string buttons) => commaSeparated
            ? buttons.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            : buttons.Select(button => button.ToString());
    }

    private static string ConfigHome => Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } configHome
        ? configHome
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

    private static string? ReadConfig(string file, string group, string key)
    {
        try
        {
            var inGroup = false;
            foreach (var entry in File.ReadLines(Path.Combine(ConfigHome, file)))
            {
                var line = entry.Trim();
                if (line.StartsWith('['))
                    inGroup = line == $"[{group}]";
                else if (inGroup && line.IndexOf('=') is var separator && separator >= 0 && line[..separator].Trim() == key)
                    return line[(separator + 1)..].Trim();
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    private static string? ReadSetting(string executable, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(400))
            {
                process.Kill();
                return null;
            }
            return process.ExitCode == 0 && Task.WaitAll([output, error], 50) ? output.Result.Trim() : null;
        }
        catch (Win32Exception) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (AggregateException) { return null; }
    }
}
