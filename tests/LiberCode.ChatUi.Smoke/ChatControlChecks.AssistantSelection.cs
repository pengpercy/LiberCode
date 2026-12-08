using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void T3NativeAssistantSelection()
    {
        const string prose = "Before 😀 cafe\u0301";
        const string code = "first line\n  second line\t🚀";
        var body = new MarkdownBody { SourceText = "Before 😀 **cafe\u0301**\n\n```txt\n" + code + "\n```" };
        var neighbor = new MarkdownBody { SourceText = "Another assistant response." };
        var window = new Window
        {
            Width = 700,
            Height = 320,
            Content = new StackPanel { Children = { body, neighbor } },
        };
        var select = typeof(MarkdownBody).GetMethod("SelectBlocks", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var copied = typeof(MarkdownBody).GetMethod("CopyBlockSelection", BindingFlags.Instance | BindingFlags.NonPublic)!;
        window.Show();
        try
        {
            Pump(50);
            Require(body.GetVisualDescendants().OfType<Button>().Any(), "the code header has real controls to exclude");
            Require((bool)select.Invoke(body, [0, 0, 1, 0])! && (string?)copied.Invoke(body, []) == prose,
                "ending at offset zero in the following block adds neither chrome nor a separator");
            Require((bool)select.Invoke(body, [1, code.Length, 0, 0])! &&
                (string?)copied.Invoke(body, []) == prose + "\n\n" + code,
                "reverse selection copies prose and literal code whitespace without code header controls or neighbor text");
            Require(!(bool)select.Invoke(body, [-1, 0, 1, 1])! && (string?)copied.Invoke(body, []) == prose + "\n\n" + code,
                "a stale block endpoint cannot replace a valid selection");
        }
        finally { window.Close(); }
    }
}
