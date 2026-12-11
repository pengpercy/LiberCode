using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeConversationHeaderRename()
    {
        Exercise(finishWithEnter: false);
        Exercise(finishWithEnter: true);

        static void Exercise(bool finishWithEnter)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var folder = Directory.CreateTempSubdirectory("libercode-title-rename-");
            try
            {
                var path = Path.Combine(folder.FullName, "fixture.sqlite");
                using var firstStore = new SqliteOrchestrationEngine(path);
                var thread = firstStore.CreateThread("rename-fixture", "Fixture", "New thread", Selection);
                using var otherStore = new SqliteOrchestrationEngine(path);
                var first = new MainWindowViewModel(firstStore) { ActiveThread = firstStore.GetThread(thread.ThreadId) };
                var other = new MainWindowViewModel(otherStore) { ActiveThread = otherStore.GetThread(thread.ThreadId) };
                var secondWindow = new MainWindow { Width = 1180, Height = 740, DataContext = other };
                var window = new MainWindow { Width = 1180, Height = 740, DataContext = first };
                try
                {
                    secondWindow.Show();
                    window.Show();
                    Pump(200);
                    Require(first.ActiveThread?.Title == "New thread" && other.ActiveThread?.Title == "New thread",
                        "both real native workspaces open the persisted initial title");
                    Start();
                    var editor = TitleEditor();
                    Require(editor is { IsEffectivelyVisible: true, IsFocused: true, Text: "New thread" },
                        "actual header double click focuses the editor on the original title");
                    ConcurrentTitle("Fix login redirect");
                    Require(editor.IsFocused && editor.Text == "New thread",
                        "the updated conversation does not remake the live edit or alter its baseline");
                    var outside = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                    if (finishWithEnter) Enter();
                    else
                    {
                        var point = Center(outside, window);
                        window.MouseMove(point);
                        window.MouseDown(point, MouseButton.Left);
                        window.MouseUp(point, MouseButton.Left);
                        Pump(120);
                    }
                    Require(!TitleEditor().IsEffectivelyVisible && CurrentTitle() == "Fix login redirect" &&
                        (finishWithEnter ? Header().IsFocused : outside.IsFocused) &&
                        !first.IsOverlayOpen && window.OwnedWindows.All(child => !child.IsVisible),
                        "ending an untouched title preserves the concurrent persisted rename, correct focus, and never opens a menu");

                    Start();
                    editor = TitleEditor();
                    Require(editor.IsFocused && editor.Text == "Fix login redirect", "a new header edit starts from the latest title");
                    editor.SelectAll();
                    window.KeyTextInput("My edited title");
                    Pump(75);
                    Require(editor.Text == "My edited title", "actual input dispatch records an explicitly authored title");
                    ConcurrentTitle("Another concurrent title");
                    Require(editor.IsFocused && editor.Text == "My edited title", "the external rewrite does not replace authored input");
                    Enter();
                    Require(!TitleEditor().IsEffectivelyVisible && Header().IsFocused &&
                        CurrentTitle() == "My edited title" && first.ActiveThread?.ThreadId == thread.ThreadId &&
                        !first.IsOverlayOpen && window.OwnedWindows.All(child => !child.IsVisible),
                        "explicitly edited title wins on Enter, restores header focus and preserves the original conversation");
                }
                finally
                {
                    window.Close();
                    secondWindow.Close();
                    var close = typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!;
                    close.Invoke(first, null);
                    close.Invoke(other, null);
                }

                string CurrentTitle() => otherStore.GetThread(thread.ThreadId)!.Title;
                Button Header() => window.FindControl<Button>("ConversationTitleButton")!;
                TextBox TitleEditor() => window.FindControl<TextBox>("ConversationTitleEditor")!;
                void Start()
                {
                    var header = Header();
                    Require(header is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                        "the actual main-window conversation title offers inline rename");
                    var point = Center(header!, window);
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                    Pump(120);
                }
                void ConcurrentTitle(string title)
                {
                    other.RenameThread(other.ActiveThread!, title);
                    var refreshed = firstStore.GetThread(thread.ThreadId)!;
                    Require(refreshed.Title == title && CurrentTitle() == title,
                        "a second native workspace really committed the concurrent title to SQLite");
                    var row = first.Threads.Single(item => item.ThreadId == thread.ThreadId);
                    first.Threads[first.Threads.IndexOf(row)] = refreshed;
                    first.ActiveThread = refreshed;
                    Pump(85);
                }
                void Enter()
                {
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Pump(130);
                }
            }
            finally { folder.Delete(recursive: true); }
        }
    }
}
