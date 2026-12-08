using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native subsets of frozen apps/web/src/contextMenuFallback.keyboard.browser.test.ts:46, :65.
    // The headless window routes synthetic input to the same controls as the
    // sidebar and chat menus; only counters observe clicks.
    internal static void T3NativeContextMenuKeyboard()
    {
        var activations = 0;
        var disabledActivations = 0;
        var cancel = new MenuItem { Header = "Unavailable", IsEnabled = false };
        var edit = new MenuItem { Header = "Rename fixture" };
        cancel.Click += (_, _) => disabledActivations++;
        edit.Click += (_, _) => activations++;
        var origin = new Button { Content = "Selected fixture thread" };
        var menu = new ContextMenu { Items = { cancel, edit } };
        origin.ContextMenu = menu;
        var window = new Window { Content = origin, Width = 420, Height = 250 };
        window.Show();
        try
        {
            Open();
            Press(Key.Escape, PhysicalKey.Escape);
            Require(!menu.IsOpen && activations == 0 && disabledActivations == 0,
                "native Escape dismisses the inert context menu without activating a row");

            Open();
            Press(Key.Enter, PhysicalKey.Enter);
            Require(!menu.IsOpen && activations == 1 && disabledActivations == 0,
                "native Enter activates the focused enabled action exactly once and closes the menu");
        }
        finally
        {
            menu.Close();
            window.Close();
        }

        void Open()
        {
            Require(origin.Focus(), "the fixture origin can be focused");
            menu.Open(origin);
            Pump(100);
            Require(menu.IsOpen && edit.Focus(), "the enabled item can be focused in the native context menu");
            Pump(30);
        }

        void Press(Key key, PhysicalKey physical)
        {
            var host = TopLevel.GetTopLevel(edit) ?? window;
            host.KeyPress(key, RawInputModifiers.None, physical, null);
            host.KeyRelease(key, RawInputModifiers.None, physical, null);
            Pump(145);
        }
    }
}
