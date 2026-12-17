using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFindReopenVisibleOccurrence()
    {
        const string raw = " needle ";
        const string token = "needle";
        const string first = "First needle appears in this ordinary reply.";
        const string second = "Second needle is still in the same reply.";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var paragraphs = new[] { first }
            .Concat(Enumerable.Range(1, 36).Select(i => $"Interior paragraph {i} has an ordinary status update."))
            .Append(second)
            .Concat(Enumerable.Range(1, 28).Select(i => $"Trailing paragraph {i} keeps the transcript scrollable."))
            .ToArray();
        var markdown = string.Join("\n\n", paragraphs);
        var projected = string.Join('\n', paragraphs);
        var firstOffset = projected.IndexOf(token, StringComparison.Ordinal);
        var secondOffset = projected.LastIndexOf(token, StringComparison.Ordinal);
        var fixture = Directory.CreateTempSubdirectory("lc-find-viewport-");
        try
        {
            using var engine = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "history.sqlite"));
            var thread = engine.CreateThread("fixture", "Fixture", "Viewport Find", Selection);
            var turn = engine.AppendTurn(thread.ThreadId, "Check the transcript.", markdown, Selection);
            var workspace = new MainWindowViewModel(engine, staticPreview: true)
            {
                ActiveThread = engine.GetThread(thread.ThreadId),
                IsRightPanelOpen = false
            };
            var window = new MainWindow { Width = 1080, Height = 620, DataContext = workspace };
            var routedFinds = 0;
            window.AddHandler(InputElement.KeyDownEvent, (_, args) =>
            {
                if (args.Key == Key.F && args.Handled) routedFinds++;
            }, RoutingStrategies.Bubble, handledEventsToo: true);
            window.Show();
            window.Activate();
            try
            {
                var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
                var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
                var input = timeline.FindControl<TextBox>("ThreadFindField")!;
                var composer = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                WaitFor(() => window.IsActive && composer.IsEffectivelyVisible && composer.Bounds.Height > 0 &&
                    scroll.Extent.Height > 2 * scroll.Viewport.Height && Viewport() is not null,
                    "the real main-window transcript has a mounted scrollable assistant reply");
                FocusComposer();
                PressFind();
                WaitFor(() => routedFinds == 1 && input.IsEffectivelyVisible && input.IsFocused,
                    "the actual primary Find shortcut focuses the transcript Find field");
                window.KeyTextInput(raw);
                WaitFor(() => input.Text == raw && workspace.ThreadFindQuery == raw &&
                    !workspace.IsThreadFindPending && workspace.ThreadFindCount == "1/2" &&
                    ExactHit(0, firstOffset) && Visible(first),
                    "typed whitespace is preserved and the first occurrence is initially visible and active");

                FocusComposer();
                var before = scroll.Offset.Y;
                for (var step = 0; step < 48 && !OnlySecondVisible(); step++)
                {
                    window.MouseWheel(Center(Viewport()!, window), new Vector(0, -1), RawInputModifiers.None);
                    Pump(45);
                }
                Pump(500);
                WaitFor(() => OnlySecondVisible() && scroll.Offset.Y > before && !workspace.IsThreadFindPending,
                    "real downward wheel steps expose only the second occurrence in the same mounted reply");
                Require(composer.IsFocused && !input.IsFocused && workspace.IsThreadFindOpen &&
                    workspace.ThreadFindCount == "1/2" && ExactHit(0, firstOffset) &&
                    input.Text == raw && workspace.ThreadFindQuery == raw,
                    "wheel motion does not itself advance Find, change the query, or focus its field");

                Console.WriteLine("W1090 native preflight: wheel clipped the first hit and exposed the second in the same reply; the raw query and first active hit are unchanged.");
                var scrolled = scroll.Offset.Y;
                PressFind();
                WaitFor(() => routedFinds == 2 && input.IsFocused && !workspace.IsThreadFindPending &&
                    workspace.ThreadFindCount is "1/2" or "2/2",
                    "the actual second Find shortcut refocuses the query and settles");
                Require(input.Text == raw && workspace.ThreadFindQuery == raw &&
                    workspace.ThreadFindCount == "2/2" && ExactHit(1, secondOffset),
                    "W1090 red: reopening Find selects the second visible occurrence in the same reply without altering the raw query.");
                Pump(420);
                Require(OnlySecondVisible() && Math.Abs(scroll.Offset.Y - scrolled) < 2 &&
                    engine.GetThread(thread.ThreadId)!.Turns is [{ AssistantMarkdown: var persisted }] && persisted == markdown,
                    "reopening Find does not navigate away, mutate the reply, or add a turn");
                Console.WriteLine("W1090 native Find reopen: raw spaced query, exact visible second occurrence, no scroll or transcript change.");

                ScrollContentPresenter? Viewport() =>
                    scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault(p =>
                        ReferenceEquals(p.FindAncestorOfType<ScrollViewer>(), scroll) && p.Bounds.Height > 0 && p.Bounds.Width > 0);

                Point? Glyph(string paragraph)
                {
                    var viewport = Viewport();
                    var block = timeline.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(text =>
                        text.IsEffectivelyVisible && (text.Text ?? text.Inlines?.Text) == paragraph &&
                        text.FindAncestorOfType<MarkdownBody>() is { } body && body.SourceText == markdown);
                    if (viewport is null || block is null) return null;
                    var bounds = block.TextLayout.HitTestTextPosition(paragraph.IndexOf(token, StringComparison.Ordinal));
                    return block.TranslatePoint(new Point(block.Padding.Left + bounds.Center.X,
                        block.Padding.Top + bounds.Center.Y), viewport);
                }

                bool Visible(string paragraph) =>
                    Glyph(paragraph) is { } p && Viewport() is { } clip &&
                    p.X >= 0 && p.X < clip.Bounds.Width && p.Y >= 0 && p.Y < clip.Bounds.Height;

                bool OnlySecondVisible() => Glyph(first) is { Y: < -4 } && Visible(second);

                bool ExactHit(int occurrence, int offset) => workspace.ActiveThreadFindHit is { IsUser: false } hit &&
                    hit.TurnId == turn.TurnId && hit.Occurrence == occurrence && hit.Offset == offset;

                void FocusComposer()
                {
                    var point = Center(composer, window);
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                    WaitFor(() => composer.IsFocused, "actual pointer focuses the ordinary composer");
                }

                void PressFind()
                {
                    var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    window.KeyPress(Key.F, modifier, PhysicalKey.F, "f");
                    window.KeyRelease(Key.F, modifier, PhysicalKey.F, "f");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
