using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace LiberCode.Helpers;

[SupportedOSPlatform("macos11.0")]
internal static class MacSymbols
{
    private const string Objc = "/usr/lib/libobjc.A.dylib";

    // The keys are also the portable geometry resources. AppKit supplies the glyphs at runtime.
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["SidebarIcon"] = "sidebar.left",
        ["InspectorIcon"] = "sidebar.right",
        ["TerminalPanelIcon"] = "rectangle.bottomthird.inset.filled",
        ["DetailsIcon"] = "list.bullet.rectangle",
        ["MaximizeIcon"] = "arrow.up.left.and.arrow.down.right",
        ["RestoreIcon"] = "arrow.down.right.and.arrow.up.left",
        ["SearchIcon"] = "magnifyingglass",
        ["FolderIcon"] = "folder",
        ["FolderGit2Icon"] = "folder",
        ["PinIcon"] = "pin.fill",
        ["PinOutlineIcon"] = "pin",
        ["MonitorIcon"] = "desktopcomputer",
        ["CircleDashedIcon"] = "circle.dashed",
        ["ComposeIcon"] = "square.and.pencil",
        ["LeftIcon"] = "chevron.left",
        ["RightIcon"] = "chevron.right",
        ["ChevronIcon"] = "chevron.right",
        ["DownIcon"] = "chevron.down",
        ["UpIcon"] = "chevron.up",
        ["PlusIcon"] = "plus",
        ["CloseIcon"] = "xmark",
        ["SettingsIcon"] = "gearshape",
        ["WorkspaceSettingsIcon"] = "gearshape",
        ["BranchIcon"] = "arrow.triangle.branch",
        ["IssueIcon"] = "exclamationmark.circle",
        ["CalendarClockIcon"] = "calendar.badge.clock",
        ["CloudUploadIcon"] = "icloud.and.arrow.up",
        ["FileDiffIcon"] = "plus.forwardslash.minus",
        ["EllipsisIcon"] = "ellipsis",
        ["BotIcon"] = "cpu",
        ["ClockIcon"] = "clock",
        ["ChartIcon"] = "chart.bar",
        ["RefreshIcon"] = "arrow.clockwise",
        ["DeviceIcon"] = "laptopcomputer",
        ["CodeIcon"] = "chevron.left.forwardslash.chevron.right",
        ["TerminalIcon"] = "terminal",
        ["ArrowRightLeftIcon"] = "arrow.left.arrow.right",
        ["GitPullRequestIcon"] = "arrow.triangle.pull",
        ["CircleAlertIcon"] = "exclamationmark.circle",
        ["ChatIcon"] = "bubble.left",
        ["FileIcon"] = "doc",
        ["PenIcon"] = "pencil",
        ["PaperclipIcon"] = "paperclip",
        ["MicIcon"] = "mic",
        ["SendIcon"] = "arrow.up",
        ["LockIcon"] = "lock",
        ["ShieldIcon"] = "checkmark.shield",
        ["ShieldOffIcon"] = "shield.slash",
        ["GlobeIcon"] = "globe",
        ["CheckIcon"] = "checkmark",
        ["StarIcon"] = "star",
        ["FavoriteIcon"] = "star.fill",
        ["CopyIcon"] = "document.on.document",
        ["CopyMessageIcon"] = "square.on.square",
        ["ForkMessageIcon"] = "arrow.triangle.branch",
        ["ReplyMessageIcon"] = "arrowshape.turn.up.left",
        ["UnpinIcon"] = "pin.slash",
        ["ListIcon"] = "list.bullet",
        ["BoltIcon"] = "bolt",
        ["LinkIcon"] = "link",
        ["SpeedIcon"] = "speedometer",
        ["UltrafastIcon"] = "bolt.fill",
        ["ResetSettingIcon"] = "arrow.counterclockwise",
        ["UndoIcon"] = "arrow.uturn.backward",
        ["SettingsLanguageIcon"] = "character.bubble",
        ["SettingsMoonIcon"] = "moon",
        ["SettingsSunIcon"] = "sun.max",
        ["SettingsFilesIcon"] = "doc.on.doc",
        ["SettingsGeneralIcon"] = "gearshape",
        ["SettingsAppearanceIcon"] = "circle.lefthalf.filled",
        ["SettingsKeyboardIcon"] = "keyboard",
        ["SettingsSnapshotIcon"] = "viewfinder",
        ["SettingsThreadsIcon"] = "bubble.left.and.bubble.right",
        ["SettingsDevicesIcon"] = "iphone",
        ["SettingsProjectsIcon"] = "folder",
        ["SettingsWorktreesIcon"] = "folder.badge.gearshape",
        ["SettingsConnectionsIcon"] = "server.rack",
        ["SettingsSecretsIcon"] = "key",
        ["SettingsMaintenanceIcon"] = "wrench",
        ["SettingsLabsIcon"] = "testtube.2",
        ["SettingsAboutIcon"] = "info.circle",
        ["SettingsArchivedIcon"] = "archivebox",
        ["SettingsDiagnosticsIcon"] = "waveform.path",
        ["SettingsLicensesIcon"] = "doc.text",
    };

    // The icon controls invoke this on the UI thread. Reuse masks across views and theme changes.
    private static readonly Dictionary<string, IBrush?> Masks = new(StringComparer.Ordinal);

    public static IBrush? GetMask(string key)
    {
        if (!Names.TryGetValue(key, out var name))
            return null;
        if (!Masks.TryGetValue(name, out var mask))
            Masks[name] = mask = CreateMask(name);
        return mask;
    }

    private static IBrush? CreateMask(string name)
    {
        var pool = Send(objc_getClass("NSAutoreleasePool"), sel_registerName("new"));
        try
        {
            var symbolName = SendString(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), name);
            var image = SendTwo(objc_getClass("NSImage"), sel_registerName("imageWithSystemSymbolName:accessibilityDescription:"), symbolName, 0);
            if (image == 0)
                return null;

            // Render larger than the UI slot for a sharp template on Retina displays.
            var configuration = SendConfiguration(objc_getClass("NSImageSymbolConfiguration"),
                sel_registerName("configurationWithPointSize:weight:"), 48, 0);
            image = SendOne(image, sel_registerName("imageWithSymbolConfiguration:"), configuration);
            var tiff = Send(image, sel_registerName("TIFFRepresentation"));
            var representation = SendOne(objc_getClass("NSBitmapImageRep"), sel_registerName("imageRepWithData:"), tiff);
            const int pngFileType = 4; // NSBitmapImageFileTypePNG
            var png = SendTwo(representation, sel_registerName("representationUsingType:properties:"), pngFileType,
                Send(objc_getClass("NSDictionary"), sel_registerName("dictionary")));
            if (png == 0)
                return null;

            var data = new byte[checked((int)Send(png, sel_registerName("length")))];
            Marshal.Copy(Send(png, sel_registerName("bytes")), data, 0, data.Length);
            return CropToInk(data);
        }
        finally
        {
            Drain(pool, sel_registerName("drain"));
        }
    }

    private static IBrush? CropToInk(byte[] data)
    {
        using var pixels = SKBitmap.Decode(data);
        if (pixels is null)
            return null;

        // AppKit includes font bearings and baseline space. Trim that transparent
        // area so the existing centred Avalonia icon slots retain their alignment.
        var left = pixels.Width;
        var top = pixels.Height;
        var right = 0;
        var bottom = 0;
        for (var y = 0; y < pixels.Height; y++)
        for (var x = 0; x < pixels.Width; x++)
        {
            if (pixels.GetPixel(x, y).Alpha == 0)
                continue;
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x + 1);
            bottom = Math.Max(bottom, y + 1);
        }

        if (right <= left || bottom <= top)
            return null;

        using var cropped = new SKBitmap();
        if (!pixels.ExtractSubset(cropped, new SKRectI(left, top, right, bottom)))
            return null;
        using var encoded = cropped.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = encoded.AsStream();
        return new ImageBrush(new Bitmap(stream)) { Stretch = Stretch.Uniform }.ToImmutable();
    }

    [DllImport(Objc)]
    private static extern nint objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(Objc)]
    private static extern nint sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern void Drain(nint receiver, nint selector);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern nint SendOne(nint receiver, nint selector, nint argument);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern nint SendTwo(nint receiver, nint selector, nint first, nint second);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern nint SendString(nint receiver, nint selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string argument);

    [DllImport(Objc, EntryPoint = "objc_msgSend")]
    private static extern nint SendConfiguration(nint receiver, nint selector, double pointSize, double weight);
}
