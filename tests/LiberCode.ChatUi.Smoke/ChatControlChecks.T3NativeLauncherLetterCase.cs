using System.Reflection;
using Avalonia.Input;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeLauncherLetterCase()
    {
        var classify = typeof(RightPanelTabs).GetMethod("ClassifyLauncherKey", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<bool, Key, KeyModifiers, string?, string?>>();
        // Only classify literals. Never issue the classified Terminal or other panel command.
        Require(classify(true, Key.T, KeyModifiers.None, "t") == "Terminal" &&
                classify(true, Key.T, KeyModifiers.Shift, "T") == "Terminal" &&
                classify(true, Key.T, KeyModifiers.None, "T") == "Terminal",
            "the guide classifies lowercase, Shift-uppercase and Caps Lock-uppercase launcher letters consistently");
        Require(classify(true, Key.A, KeyModifiers.None, "a") is null &&
                classify(true, Key.A, KeyModifiers.Shift, "A") is null &&
                classify(true, Key.T, KeyModifiers.Shift, "!") is null &&
                classify(false, Key.T, KeyModifiers.Shift, "T") is null,
            "unmapped and shifted nonletter input, or a closed guide, are not classified");
        foreach (var modifier in new[] { KeyModifiers.Control, KeyModifiers.Alt, KeyModifiers.Meta })
        {
            Require(classify(true, Key.T, modifier, "t") is null &&
                    classify(true, Key.T, modifier | KeyModifiers.Shift, "T") is null,
                "shortcut modifiers are never classified as launcher letters");
        }
    }
}
