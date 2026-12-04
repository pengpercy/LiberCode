using System.Collections.Specialized;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using LiberCode.ViewModels;

namespace LiberCode.Helpers;

internal static class MacMenuLocalization
{
    public static void Attach(Application app, Window window, SettingsViewModel settings)
    {
        var isMac = OperatingSystem.IsMacOS();
        var appMenu = NativeMenu.GetMenu(app);
        var windowMenu = NativeMenu.GetMenu(window);
        var appItems = appMenu?.Items as INotifyCollectionChanged;
        // NativeMenuItem is not in the main resource tree on every exporter.
        // Preserve the original keys rather than translating an already translated title.
        var localizedHeaders = EnumerateItems(appMenu).Concat(EnumerateItems(windowMenu))
            .Where(item => item is not NativeMenuItemSeparator && item.Header is { Length: > 0 })
            .Select(item => (Item: item, Key: item.Header!))
            .ToArray();
        var refreshPending = false;
        var closed = false;

        // Avalonia adds the application actions when exporting the app menu.
        // Keep their existing native callbacks and the Services submenu intact.
        void RefreshApplicationActions()
        {
            if (appMenu is not null)
                foreach (var item in appMenu.Items.OfType<NativeMenuItem>())
                    TranslateApplicationAction(item);
        }

        void ApplicationItemsChanged(object? sender, NotifyCollectionChangedEventArgs args)
        {
            if (args.NewItems is null) return;
            foreach (var item in args.NewItems.OfType<NativeMenuItem>())
                TranslateApplicationAction(item);
        }

        void RefreshMenuBar()
        {
            if (!isMac || windowMenu is null || refreshPending) return;
            refreshPending = true;
            Dispatcher.UIThread.Post(() =>
            {
                refreshPending = false;
                // Wait until Avalonia has exported the managed headers and AppKit
                // has installed the active window's menu.
                if (!closed && window.IsActive)
                    RefreshNativeSubmenuTitles(windowMenu);
            }, DispatcherPriority.Background);
        }

        void LanguageChanged()
        {
            foreach (var (item, key) in localizedHeaders)
                item.Header = UiText.T(key);
            RefreshApplicationActions();
            RefreshMenuBar();
        }

        if (appItems is not null)
            appItems.CollectionChanged += ApplicationItemsChanged;
        settings.LanguageChanged += LanguageChanged;
        window.Activated += (_, _) => RefreshMenuBar();
        window.Closed += (_, _) =>
        {
            closed = true;
            settings.LanguageChanged -= LanguageChanged;
            if (appItems is not null)
                appItems.CollectionChanged -= ApplicationItemsChanged;
        };

        LanguageChanged();
    }

    private static IEnumerable<NativeMenuItem> EnumerateItems(NativeMenu? menu)
    {
        if (menu is null) yield break;
        foreach (var item in menu.Items.OfType<NativeMenuItem>())
        {
            yield return item;
            foreach (var child in EnumerateItems(item.Menu))
                yield return child;
        }
    }

    internal static string? ApplicationActionKey(string? header) => header switch
    {
        "Services" or "服务" or "系统服务" => "系统服务",
        "Hide LiberCode" or "隐藏 LiberCode" => "隐藏 LiberCode",
        "Hide Others" or "隐藏其他" => "隐藏其他",
        "Show All" or "全部显示" or "显示全部" => "显示全部",
        "Quit" or "Quit LiberCode" or "退出 LiberCode" => "退出 LiberCode",
        _ => null
    };

    private static void TranslateApplicationAction(NativeMenuItem item)
    {
        if (ApplicationActionKey(item.Header) is not { } key) return;
        item.Header = UiText.T(key);
        // AppKit's standard shortcut for Hide Others is Option-Command-H.
        if (key == "隐藏其他")
            item.Gesture = new KeyGesture(Key.H, KeyModifiers.Alt | KeyModifiers.Meta);
    }

    private static void RefreshNativeSubmenuTitles(NativeMenu windowMenu)
    {
        var application = Send(ObjcGetClass("NSApplication"), Selector("sharedApplication"));
        var menuBar = Send(application, Selector("mainMenu"));
        var count = Send(menuBar, Selector("numberOfItems"));
        var itemAtIndex = Selector("itemAtIndex:");
        var submenuSelector = Selector("submenu");
        var titleSelector = Selector("title");
        var utf8String = Selector("UTF8String");
        var setTitle = Selector("setTitle:");
        var itemChanged = Selector("itemChanged:");
        var applicationGroups = windowMenu.Items.OfType<NativeMenuItem>()
            .Where(item => item.Menu is not null)
            .Select(item => item.Header)
            .ToHashSet(StringComparer.Ordinal);

        // The macOS bar shows NSMenu.title, which the Avalonia exporter only
        // sets when constructing the submenu. Do not touch system menu groups.
        for (nint index = 1; index < count; index++)
        {
            var item = SendIndex(menuBar, itemAtIndex, index);
            var submenu = Send(item, submenuSelector);
            if (submenu == 0) continue;
            var title = Send(item, titleSelector);
            var header = Marshal.PtrToStringUTF8(Send(title, utf8String));
            if (header is null || !applicationGroups.Contains(header) ||
                header == Marshal.PtrToStringUTF8(Send(Send(submenu, titleSelector), utf8String)))
                continue;
            SendVoid(submenu, setTitle, title);
            SendVoid(menuBar, itemChanged, item);
        }
    }

    private const string ObjcLib = "/usr/lib/libobjc.A.dylib";

    [DllImport(ObjcLib, EntryPoint = "objc_getClass")]
    private static extern nint ObjcGetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjcLib, EntryPoint = "sel_registerName")]
    private static extern nint Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjcLib, EntryPoint = "objc_msgSend")]
    private static extern nint Send(nint receiver, nint selector);

    [DllImport(ObjcLib, EntryPoint = "objc_msgSend")]
    private static extern nint SendIndex(nint receiver, nint selector, nint index);

    [DllImport(ObjcLib, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(nint receiver, nint selector, nint arg);
}
