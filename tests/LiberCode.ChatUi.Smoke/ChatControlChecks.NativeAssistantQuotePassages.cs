using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAssistantQuotePassages()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "lc-quote-paragraphs";
        const string first = "First paragraph here.", second = "Second paragraph\nwith a line break.", third = "Third.";
        const string source = first + "\n\n" + second + "\n\n   \n\n" + third;
        var root = Directory.CreateTempSubdirectory("lc-native-quote-passages-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.sqlite"));
            store.WriteSetting("project.location:" + project, root.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(project, "Fixture", "Three passages", Selection);
            var turn = store.AppendTurn(thread.ThreadId, "Choose a passage", source, Selection);
            var peer = store.CreateThread(project, "Fixture", "Other conversation", Selection);
            store.WriteComposerDraft(peer.ThreadId, "Other native draft.");
            var workspace = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var window = new MainWindow { Width = 1200, Height = 830, DataContext = workspace };
            window.Show();
            window.Activate();
            try
            {
                var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
                MarkdownBody? mounted = null;
                WaitFor(() => (mounted = timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(
                        body => body.IsEffectivelyVisible && body.SourceText == source && body.Turn?.Record.TurnId == turn.TurnId)) is not null,
                    "actual normal completed assistant reply has the exact frozen source");
                FindTextBlock[] rows = [];
                WaitFor(() =>
                {
                    rows = mounted!.GetVisualDescendants().OfType<FindTextBlock>()
                        .Where(row => row.IsEffectivelyVisible && row.Bounds.Width > 0 && row.Bounds.Height > 0).ToArray();
                    return rows.Select(Text).SequenceEqual([first, second, third]);
                }, "the actual native renderer has exactly three visible prose passages with second newline intact");
                Require(source[0..21] == first && source[23..58] == second && source[65..71] == third &&
                    store.GetThread(thread.ThreadId)!.Turns.Single().AssistantMarkdown == source,
                    "frozen UTF-16 coordinates and the independent stored source agree");
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Headless clipboard unavailable.");
                clipboard.SetTextAsync("passage clipboard sentinel").GetAwaiter().GetResult();
                var a = At(rows[0], 0);
                var z = At(rows[0], 5);
                window.MouseMove(a);
                window.MouseDown(a, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(z, RawInputModifiers.LeftMouseButton);
                window.MouseUp(z, MouseButton.Left, RawInputModifiers.None);
                WaitFor(() => rows[0].IsFocused && rows[0].SelectedText == "First",
                    "real physical input selects prose in this owned rendered reply");
                window.MouseMove(a);
                window.MouseDown(a, MouseButton.Right);
                window.MouseUp(a, MouseButton.Right);
                ContextMenu? menu = null;
                WaitFor(() => (menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .SingleOrDefault(value => value.IsOpen)) is not null,
                    "native context menu appears on the exact source via real pointer");
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "passage clipboard sentinel",
                    "the lookup has not written to the native clipboard");
                Console.WriteLine("W1103 native preflight: completed owned reply mounts all three exact frozen passages and its real context menu.");
                var choose = menu!.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == "ChooseAssistantQuotePassage");
                Require(choose is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "W1103 red: the mounted multi-paragraph assistant reply must offer an owned passage chooser.");
                var options = choose!.Items.OfType<MenuItem>().Where(item => item.Name == "AssistantQuotePassage").ToArray();
                Require(options.Length == 3 && options.Select(option => option.Header as string).SequenceEqual([first, second, third]),
                    "native chooser has the three exact ordered text passages, including a real line break");
                Activate(choose);
                WaitFor(() => choose.IsSubMenuOpen && options[1].IsEffectivelyVisible && options[1].Bounds.Width > 0 && options[1].Bounds.Height > 0,
                    "the actual native submenu lays out the second owned passage");
                Activate(options[1]);
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var note = composer.FindControl<TextBox>("CitationCommentInput")!;
                const string authored = "Keep this newline.";
                WaitFor(() => note.IsEffectivelyVisible && note.IsFocused && (note.Text ?? "") == "" &&
                    workspace.CitationCommentQuote == second,
                    "actual second passage opens its exact owned comment editor and grants native focus");
                window.KeyTextInput(authored);
                WaitFor(() => note.Text == authored, "actual text input edits the selected passage's independent note");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                WaitFor(() => !note.IsEffectivelyVisible && store.ReadComposerDraft(thread.ThreadId) is { } draft &&
                    draft.EndsWith("\n" + authored, StringComparison.Ordinal) &&
                    AssistantQuoteLink.Parse(draft.Split('\n')[0]) is { } marker &&
                    marker.LocateLocal(thread.ThreadId, turn.TurnId, source) == (23, 58) &&
                    marker.Selector is { Text: second, Start: 22, End: 57 },
                    "real Enter-safe draft save retains an owned canonical citation with document offsets 23–58");

                // Reopening then leaving the reply must not apply another action to its replacement.
                window.MouseMove(a);
                window.MouseDown(a, MouseButton.Right);
                window.MouseUp(a, MouseButton.Right);
                WaitFor(() => window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .Any(value => value.IsOpen), "real quote context can be reopened before leaving its owner");
                var sibling = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var other = sibling.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow row && row.Thread.ThreadId == peer.ThreadId);
                var persisted = store.ReadComposerDraft(thread.ThreadId);
                Click(window, other);
                if (workspace.ActiveThread?.ThreadId != peer.ThreadId) Click(window, other);
                WaitFor(() => workspace.ActiveThread?.ThreadId == peer.ThreadId,
                    "actual sidebar route leaves the quote owner after native popup dismissal");
                Require(!note.IsEffectivelyVisible && store.ReadComposerDraft(thread.ThreadId) == persisted &&
                    store.GetThread(thread.ThreadId)!.Turns.Single().AssistantMarkdown == source &&
                    store.ReadComposerDraft(peer.ThreadId) == "Other native draft." && store.ReadComposerQueue().Count == 0 &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "passage clipboard sentinel",
                    "no stale menu auto-applies a comment or copy to another thread, and no provider/spool action occurs");
                Console.WriteLine("W1103 native paragraph quote: actual second passage saves an owned citation with exact UTF-16 offsets 23–58.");

                static string Text(FindTextBlock row) => row.Text ?? row.Inlines?.Text ?? "";

                Point At(FindTextBlock row, int offset)
                {
                    var caret = row.TextLayout.HitTestTextPosition(offset);
                    return row.TranslatePoint(new Point(row.Padding.Left + caret.Left + (offset == 0 ? .5 : -.5),
                        row.Padding.Top + caret.Center.Y), window)
                        ?? throw new InvalidOperationException("The mounted paragraph has no pointer coordinates.");
                }

                static void Activate(MenuItem item)
                {
                    var target = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("No native menu popup.");
                    var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), target)
                        ?? throw new InvalidOperationException("No exact native menu item position.");
                    target.MouseMove(point);
                    target.MouseDown(point, MouseButton.Left);
                    target.MouseUp(point, MouseButton.Left);
                    Pump(100);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
