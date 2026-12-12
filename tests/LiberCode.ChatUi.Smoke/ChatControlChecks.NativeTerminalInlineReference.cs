using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTerminalInlineReference()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var temp = Directory.CreateTempSubdirectory("lc-terminal-inline-");
        try
        {
            var db = Path.Combine(temp.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:terminal-fixture", temp.FullName);
            var owner = store.CreateThread("terminal-fixture", "Fixture", "Investigate", Selection);
            var other = store.CreateThread("terminal-fixture", "Fixture", "Other", Selection);
            store.WriteComposerDraft(owner.ThreadId, "alpha beta");
            var workspace = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            using var terminal = new TerminalTab("inert-terminal", "Build", "");
            var route = typeof(MainWindowViewModel).GetMethod("CurrentInteractiveTerminalRoute", hidden)!.Invoke(workspace, []);
            typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!.SetValue(terminal, route);
            workspace.Terminals.Add(terminal);
            workspace.ActiveTerminal = terminal;
            workspace.IsTerminalOpen = true;
            var window = new MainWindow { Width = 1240, Height = 940, DataContext = workspace };
            try
            {
                window.Show();
                Pump(280);
                var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                var canvas = window.FindControl<TerminalDrawer>("Terminal")!.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                Require(editor.Text == "alpha beta" && canvas.IsEffectivelyVisible && ReferenceEquals(canvas.Session, terminal) &&
                    terminal.WorkingDirectory is null, "the native editor and an inert output-only terminal are mounted");
                Quote("error: foo", 6);
                var first = store.ReadTerminalDraftReferences(owner.ThreadId).Single();
                Require(first is { Text: "error: foo", LineStart: 7, LineEnd: 7 },
                    "the menu captured only visibly selected cells on terminal line seven");
                Require(editor.Text == $"alpha {first.Marker} beta" && editor.CaretIndex == 7 + first.Marker.Length,
                    "a terminal reference inserted mid-prompt separates both words and places the caret before beta");

                // The terminal now displays different output at exactly the same coordinates.
                Quote("hint: bar", 0);
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                var references = reopened.ReadTerminalDraftReferences(owner.ThreadId);
                Require(references is [{ Text: "hint: bar", LineStart: 7, LineEnd: 7 }, { Text: "error: foo" }] &&
                    references[1] == first && references[0].Id != first.Id,
                    "two independent snapshots of line seven survive re-opening in prompt order");
                var expected = $"{references[0].Marker} alpha {first.Marker} beta";
                Require(editor.Text == expected && workspace.ComposerText == expected &&
                    editor.CaretIndex == references[0].Marker.Length + 1 &&
                    reopened.ReadComposerDraft(owner.ThreadId) == expected &&
                    reopened.ReadTerminalDraftReferences(other.ThreadId).Count == 0 &&
                    reopened.ListThreads().All(thread => thread.Turns.Count == 0) && reopened.ReadComposerQueue().Count == 0,
                    "the original owner alone retains both inline snapshots; nothing was sent or queued");

                void Quote(string text, int caret)
                {
                    Require(editor.Focus(), "place the draft insertion point before moving to the terminal");
                    editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = caret;
                    terminal.ScreenBuffer.FeedText("\x1b[7;1H\x1b[2K" + text);
                    Pump(85);
                    var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                    var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                    Point Cell(int col) => canvas.TranslatePoint(new Point(14 + (col + .5) * width, 10 + 6.5 * height), window)
                        ?? throw new InvalidOperationException("The native terminal is not mounted.");
                    window.MouseDown(Cell(0), MouseButton.Left, RawInputModifiers.None);
                    window.MouseMove(Cell(text.Length - 1), RawInputModifiers.LeftMouseButton);
                    window.MouseUp(Cell(text.Length - 1), MouseButton.Left, RawInputModifiers.None);
                    Pump(55);
                    var menu = canvas.ContextMenu!;
                    menu.Open(canvas);
                    Pump(80);
                    var action = menu.Items.OfType<MenuItem>().Single();
                    Require(menu.IsOpen && action.IsEnabled, "the real terminal menu offers the current selection");
                    action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    menu.Close();
                    Pump(100);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { temp.Delete(recursive: true); }
    }
}
