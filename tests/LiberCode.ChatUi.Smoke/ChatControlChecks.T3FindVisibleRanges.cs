using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using LiberCode.Controls;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeFindVisibleRanges()
    {
        var inline = new FindTextBlock();
        var runs = inline.Inlines!;
        runs.Add(new Run("con") { FontWeight = FontWeight.Bold });
        runs.Add(new Run("st"));
        runs.Add(new Run(" a = "));
        runs.Add(new Run("c") { FontStyle = FontStyle.Italic });
        runs.Add(new Run("onst; const"));
        const string source = "const a = const; const";
        const string crlf = "first\r\nneedle";
        var multiline = new FindTextBlock { Text = crlf };
        var panel = new StackPanel { Children = { inline, multiline } };
        var window = new Window { Width = 440, Height = 250, Content = panel };
        window.Show();
        try
        {
            Pump(45);
            var occurrences = Find(inline, "const");
            Require(occurrences.SequenceEqual(new[] { (0, 5), (10, 5), (17, 5) }) &&
                    occurrences.All(span => source.Substring(span.Offset, span.Length) == "const"),
                "all three exact native visual ranges cross token boundaries where needed and retain source order");
            Require(Find(inline, "a = const").SequenceEqual(new[] { (6, 9) }),
                "changing the find query recomputes cross-run offsets instead of retaining the earlier cache");
            Require(Find(inline, "").Length == 0, "clearing find drops the previous visual ranges");
            var lineMatch = Find(multiline, "needle").Single();
            Require(lineMatch == (7, 6) && multiline.Text == crlf &&
                    multiline.Text?.Substring(lineMatch.Offset, lineMatch.Length) == "needle",
                "trailing text is selected after both original CRLF units without rewriting the native text");
        }
        finally { window.Close(); }

        static (int Offset, int Length)[] Find(FindTextBlock block, string query)
        {
            block.FindQuery = query;
            return ((int Offset, int Length)[])typeof(FindTextBlock)
                .GetMethod("FindSpans", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(block, [])!;
        }
    }
}
