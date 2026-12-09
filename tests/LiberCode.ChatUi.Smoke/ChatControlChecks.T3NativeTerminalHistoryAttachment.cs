using Avalonia.Controls;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeTerminalHistoryAttachment()
    {
        // These are display-only tabs with no directory, launch plan, or transport.
        using var original = new TerminalTab("display-only-id", "Original screen", "");
        using var replacement = new TerminalTab("display-only-id", "Replacement screen", "");
        original.ScreenBuffer.FeedText("before mount\r\nduring mount wait");
        replacement.ScreenBuffer.FeedText("replacement");
        var canvas = new TerminalCanvas { Session = original };
        var window = new Window { Width = 620, Height = 420, Content = canvas };
        window.Show();
        try
        {
            Pump(80);
            Require(ReferenceEquals(canvas.Session, original) &&
                Line(original, 0) == "before mount" && Line(original, 1) == "during mount wait",
                "a late native canvas attaches to both already-retained rows without replaying them");
            original.ScreenBuffer.FeedText("\r\nafter mount");
            Pump(50);
            Require(Line(original, 0) == "before mount" && Line(original, 2) == "after mount",
                "a later passive delta extends the same mounted screen in order");
            original.ScreenBuffer.ClearAll();
            Require(Line(original, 0) == "" && Line(original, 2) == "",
                "explicit native clear drops stale screen rows while retaining the attachment");

            canvas.Session = replacement;
            original.ScreenBuffer.FeedText("late old fixture");
            Pump(80);
            Require(ReferenceEquals(canvas.Session, replacement) && Line(replacement, 0) == "replacement" &&
                Line(replacement, 1) == "" && Line(original, 0) == "late old fixture",
                "same display ID replacement uses only the new screen; stale old data does not enter it");
        }
        finally { window.Close(); }

        static string Line(TerminalTab tab, int row) =>
            tab.ScreenBuffer.ExtractText(row, 0, row, 30, 0).TrimEnd();
    }
}
