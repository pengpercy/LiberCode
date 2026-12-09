using System.Reflection;
using Avalonia.Styling;
using LiberCode;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeThemeBootChoice()
    {
        // Invoke the actual selector shared by before-window startup and runtime
        // settings notifications. The returned variant is never applied to the
        // application, the current system preference, or persistent storage.
        var select = typeof(App).GetMethod("ResolveDeviceTheme", BindingFlags.Static | BindingFlags.NonPublic)!;
        Require(Choose(null) == ThemeVariant.Default && Choose("跟随系统") == ThemeVariant.Default,
            "missing preference and follow-system delegate to the native window theme");
        Require(Choose("浅色") == ThemeVariant.Light && Choose("深色") == ThemeVariant.Dark,
            "an explicit native preference has the same fixed variant on both presentation paths");
        Require(Choose(" t3-chat ") == ThemeVariant.Default && Choose("rosewood") == ThemeVariant.Default &&
            Choose("深色 ") == ThemeVariant.Default,
            "a stored non-native or malformed preference cannot become an explicit native variant");

        ThemeVariant Choose(string? name) => (ThemeVariant)select.Invoke(null, [name])!;
    }
}
