using Avalonia.Controls;
using Avalonia.Input;
using LiberCode.Controls;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeContextMenuRequest()
    {
        const string fixture = "A selectable local message";
        var text = new FindTextBlock { Text = fixture, CanRefillPrompt = true };
        var refillCalls = 0;
        text.RefillPromptRequested += (_, _) => refillCalls++;
        var window = new Window { Width = 520, Height = 300, Content = new StackPanel { Children = { text } } };
        window.Show();
        try
        {
            Pump(120);
            var request = new ContextRequestedEventArgs { RoutedEvent = InputElement.ContextRequestedEvent };
            text.RaiseEvent(request);
            Pump(130);

            var menu = text.ContextMenu!;
            Require(request.Handled && menu.IsOpen && menu.Placement == PlacementMode.Bottom,
                "a managed context request without a pointer position uses the native anchor's bottom fallback");
            Require(refillCalls == 0 && text.Text == fixture && text.SelectionStart == text.SelectionEnd,
                "the opening request does not activate refill, select text, or change the message");

            menu.Close();
            Pump(160);
            Require(!menu.IsOpen && refillCalls == 0, "closing an inert menu does not commit an action");
        }
        finally { window.Close(); }
    }
}
