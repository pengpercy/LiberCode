using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using LiberCode.Controls;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeMarkdownDisclosure()
    {
        const string source = """
            <details><summary>First</summary>

            Hidden one

            </details>

            <details><summary>Second</summary>

            Hidden two

            </details>

            <details data-fixture="inert"><summary>Raw Attribute</summary>

            Unsupported markup stays plain

            </details>

            ```text
            <details><summary>Literal</summary>
            </details>
            ```
            """;
        var markdown = new MarkdownBody { SourceText = source, OpenChatLinksExternally = true };
        var window = new Window { Width = 720, Height = 500, Content = markdown };
        window.Show();
        try
        {
            Pump(200);
            var headers = markdown.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Classes.Contains("markdownDisclosureToggle")).ToArray();
            Require(headers.Select(AutomationProperties.GetName).SequenceEqual(["First", "Second"]),
                "the two Markdown details become named native disclosure controls rather than literal HTML");
            Require(Visible("Unsupported markup stays plain") &&
                markdown.GetVisualDescendants().OfType<FindTextBlock>().Any(text =>
                    (text.Inlines?.Text ?? text.Text)?.Contains("<details><summary>Literal</summary>", StringComparison.Ordinal) == true),
                "adjacent attribute-bearing HTML does not acquire a toggle and fenced markup stays literal");
            Require(!Visible("Hidden one") && !Visible("Hidden two"), "both disclosure bodies initially remain collapsed");
            Click(window, headers[0]);
            Require(Visible("Hidden one") && !Visible("Hidden two") && headers[0].IsFocused,
                "a real click opens only the first disclosure and focuses its header");
            Press(Key.Tab, PhysicalKey.Tab);
            Require(headers[1].IsFocused, "native Tab moves from the first disclosure to the second");
            Press(Key.Enter, PhysicalKey.Enter);
            Require(Visible("Hidden one") && Visible("Hidden two") && headers[1].IsFocused,
                "native Enter opens the second disclosure without losing the focused header");
            Press(Key.Enter, PhysicalKey.Enter);
            Require(Visible("Hidden one") && !Visible("Hidden two") && headers[1].IsFocused,
                "native Enter collapses the same body independently without moving focus");
        }
        finally { window.Close(); }

        bool Visible(string literal) => markdown.GetVisualDescendants().OfType<FindTextBlock>()
            .Any(text => text.IsEffectivelyVisible && (text.Inlines?.Text ?? text.Text) == literal);
        void Press(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.None, physical, null);
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
            Pump(120);
        }
    }
}
