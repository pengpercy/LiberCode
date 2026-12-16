using System.Globalization;
using System.Reflection;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static async Task NativeMarkdownListRichCopy()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string before = "before native rich copy";
        var root = Directory.CreateTempSubdirectory("lc-native-rich-list-");
        try
        {
            var vectors = new (string Source, string From, string To, bool User, string Expected)[]
            {
                ("10. First\n11. Second\n12. Third\n\nAfter.", "Second", "After.", false, "11. Second\n12. Third\n\nAfter."),
                ("1. A\n2. B\n7. C\n8. D\n\nAfter.", "D", "After.", true, "8. D\n\nAfter."),
                ("1. Outer\n2. Next\n   1. Inner\n   2. Deeper\n\nAfter.", "Deeper", "After.", false, "2. 2. Deeper\n\nAfter."),
                ("1. Install\n2. Configure\n3. Deploy", "Configure", "Deploy", false, "2. Configure\n3. Deploy"),
                ("1. A\n2. B\n7. C\n8. D", "B", "C", true, "2. B\n7. C"),
                ("- Install\n- Configure\n- Deploy", "Configure", "Deploy", false, "- Configure\n- Deploy")
            };
            for (var i = 0; i < vectors.Length; i++)
            {
                var (source, from, to, user, expected) = vectors[i];
                using var store = user ? new SqliteOrchestrationEngine(Path.Combine(root.FullName, $"case{i}.db")) : null;
                MainWindowViewModel? workspace = null;
                string? threadId = null;
                Control surface;
                if (store is not null)
                {
                    var thread = store.CreateThread("fixture", "Fixture", "Rich list", Selection);
                    threadId = thread.ThreadId;
                    store.AppendTurn(thread.ThreadId, source, "Synthetic assistant prose.", Selection);
                    workspace = new MainWindowViewModel(store, staticPreview: true) { ActiveThread = store.GetThread(thread.ThreadId) };
                    typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
                    surface = new MessagesTimeline { DataContext = workspace };
                }
                else surface = new MarkdownBody { SourceText = source };
                var window = new Window { Width = 900, Height = 720, Content = surface };
                window.Show();
                window.Activate();
                try
                {
                    FindTextBlock? Find(string value) => surface.GetVisualDescendants().OfType<FindTextBlock>()
                        .SingleOrDefault(b => b.IsEffectivelyVisible && b.Bounds.Width > 0 && b.Bounds.Height > 0 &&
                            (user ? b.ChatPlainText == source : (b.Text ?? b.Inlines?.Text) == value));
                    WaitFor(() => Find(from) is not null && Find(to) is not null, "the real native selection endpoints are mounted");
                    var anchor = Find(from)!;
                    var extent = Find(to)!;
                    var start = user ? source.IndexOf(from, StringComparison.Ordinal) : 0;
                    var end = user ? source.IndexOf(to, StringComparison.Ordinal) + to.Length : to.Length;
                    var first = Position(anchor, start);
                    var last = Position(extent, end);
                    var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native clipboard");
                    await clipboard.SetTextAsync(before);
                    window.MouseMove(first);
                    window.MouseDown(first, MouseButton.Left, RawInputModifiers.None);
                    window.MouseMove(last, RawInputModifiers.LeftMouseButton);
                    window.MouseUp(last, MouseButton.Left, RawInputModifiers.None);
                    Pump(75);
                    Require(anchor.IsFocused && (user ? anchor.SelectedText == source[start..end] :
                        anchor.SelectedText == from && extent.SelectedText == to),
                        "native drag selected actual rendered endpoint glyphs");
                    var chord = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(g => g.Key == Key.C);
                    var modifier = chord.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    window.KeyPress(Key.C, modifier, PhysicalKey.C, null);
                    window.KeyRelease(Key.C, modifier, PhysicalKey.C, null);
                    Pump(75);
                    var plain = await clipboard.TryGetTextAsync();
                    Require(!string.IsNullOrEmpty(plain) && plain != before, "platform Copy returned genuine mounted text before rich assertions");
                    using var data = await clipboard.TryGetDataAsync();
                    var htmlFormat = DataFormat.CreateStringPlatformFormat("text/html");
                    var html = data is null ? null : await data.TryGetValueAsync(htmlFormat);
                    Require(plain == expected && html is not null && SerializeLists(html) == expected,
                        "W1049 red: native list selection must copy visible markers and matching semantic HTML.");
                    Require(!user ? ((MarkdownBody)surface).SourceText == source :
                        store!.GetThread(threadId!)!.Turns.Single().UserMessage == source,
                        "copy does not edit the assistant source or saved authored message");

                    Point Position(FindTextBlock block, int offset)
                    {
                        var caret = block.TextLayout.HitTestTextPosition(offset);
                        var point = new Point(block.Padding.Left + caret.Left + (offset == 0 ? 1 : -0.5),
                            block.Padding.Top + caret.Center.Y);
                        return block.TranslatePoint(point, window) ?? throw new InvalidOperationException("Detached native selection owner");
                    }
                }
                finally
                {
                    window.Close();
                    if (workspace is not null)
                        typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
                }
            }
            Console.WriteLine("Native rich list copy: six authored/rendered ranges preserve plain markers and independent semantic HTML roundtrip.");
        }
        finally { root.Delete(recursive: true); }

        static string SerializeLists(string html)
        {
            var root = XElement.Parse("<fragment>" + html + "</fragment>", LoadOptions.PreserveWhitespace);
            return string.Join("\n\n", root.Elements().Select(block => block.Name.LocalName == "p" && !block.HasElements ?
                block.Value : string.Join('\n', List(block, ""))));

            static IEnumerable<string> List(XElement list, string prefix)
            {
                var ordered = list.Name.LocalName == "ol";
                if (!ordered && list.Name.LocalName != "ul") throw new InvalidOperationException("Expected semantic list markup.");
                var ordinal = Number(list.Attribute("start"), 1);
                foreach (var item in list.Elements())
                {
                    if (item.Name.LocalName != "li") throw new InvalidOperationException("Expected semantic list item.");
                    ordinal = Number(item.Attribute("value"), ordinal);
                    var itemPrefix = prefix + (ordered ? ordinal.ToString(CultureInfo.InvariantCulture) + ". " : "- ");
                    var text = string.Concat(item.Nodes().OfType<XText>().Select(t => t.Value));
                    if (text.Length != 0) yield return itemPrefix + text;
                    foreach (var child in item.Elements())
                        foreach (var row in List(child, itemPrefix)) yield return row;
                    ordinal++;
                }
            }
            static int Number(XAttribute? value, int fallback) =>
                value is null ? fallback : int.Parse(value.Value, CultureInfo.InvariantCulture);
        }
    }
}
