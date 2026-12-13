using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeMarkdownSplitDisclosure()
    {
        // apps/mobile/src/lib/markdownDetails.test.ts:7–21, rendered by the native transcript control.
        const string source = "Short answer.\n\n<details>\n<summary>Long details</summary>\n\nA long paragraph.\n\n</details>\n\nAfter.";
        var markdown = new MarkdownBody { SourceText = source, OpenChatLinksExternally = true };
        var window = new Window { Width = 720, Height = 500, Content = markdown };
        window.Show();
        try
        {
            Pump(180);
            var headers = Headers();
            Require(headers.Length == 1, "the two-line details header must produce one native disclosure");
            var header = headers[0];
            Require(AutomationProperties.GetName(header) == "Long details" && header.IsChecked == false &&
                Visible("Short answer.") && Visible("After.") && !Visible("A long paragraph.") && !Bodies().Any(),
                "both surrounding paragraphs remain visible while the exact named body starts collapsed");
            Click(window, header);
            Require(header.IsChecked == true && header.IsFocused && Visible("A long paragraph.") &&
                Bodies().Single().SourceText == "\n\nA long paragraph.\n\n" && markdown.SourceText == source,
                "pointer expansion reveals the untrimmed body without changing the source");
            Enter();
            Require(header.IsChecked == false && header.IsFocused && !Visible("A long paragraph.") &&
                Visible("Short answer.") && Visible("After."), "Enter closes only the focused disclosure");
            Enter();
            Require(header.IsChecked == true && header.IsFocused && Visible("A long paragraph.") && Bodies().Count() == 1,
                "Enter reopens the same body exactly once");

            Show(source[..source.IndexOf("</details>", StringComparison.Ordinal)]);
            Require(Headers().Length == 0 && Visible("A long paragraph."), "an unfinished block is not silently hidden");
            Show(source);
            Require(Headers().Length == 1 && !Visible("A long paragraph.") && Visible("After."),
                "appending the closing tag replaces the literal prefix with a collapsed disclosure");
            foreach (var text in new[]
            {
                "<details open>\n<summary>Raw</summary>\nBody\n</details>",
                "<details>\n<summary class='x'>Raw</summary>\nBody\n</details>",
                "<details>\n\n<summary>Separated</summary>\nBody\n</details>",
                "Text <details>\n<summary>Inline</summary>\nBody\n</details>",
                "<details>\n<summary>Outer</summary>\n" + source + "\n</details>",
                "~~~html\n" + source + "\n~~~"
            })
            {
                Show(text);
                Require(Headers().Length == 0 && markdown.SourceText == text, "unsupported markup never gains a control");
            }
        }
        finally { window.Close(); }

        ToggleButton[] Headers() => markdown.GetVisualDescendants().OfType<ToggleButton>()
            .Where(button => button.Classes.Contains("markdownDisclosureToggle") && button.IsEffectivelyVisible).ToArray();
        IEnumerable<MarkdownBody> Bodies() => markdown.GetVisualDescendants().OfType<MarkdownBody>();
        bool Visible(string value) => markdown.GetVisualDescendants().OfType<FindTextBlock>()
            .Any(text => text.IsEffectivelyVisible && (text.Inlines?.Text ?? text.Text) == value);
        void Enter()
        {
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(100);
        }
        void Show(string text)
        {
            markdown.SourceText = text;
            Pump(110);
        }
    }
}
