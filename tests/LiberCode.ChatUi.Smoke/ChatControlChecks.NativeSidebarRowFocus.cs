using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarRowFocus()
    {
        // sidebarTree.browser.test.ts:37. Use real buttons, scroll viewport and routed keys.
        const string project = "row-focus";
        const string unsent = "Keep this project draft";
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var folder = Directory.CreateTempSubdirectory("sidebar-focus-keys-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(folder.FullName, "fixture.db"));
            store.WriteSetting("project.location:" + project, folder.FullName);
            var threads = Enumerable.Range(0, 12).Select(i =>
                store.CreateThread(project, "Fixture", $"Conversation {i}", Selection)).ToArray();
            Require(store.WriteProjectComposerDraft(project, unsent, previousRevision: null) is not null,
                "a distinct unsent project draft exists before keyboard navigation");
            var workspace = new MainWindowViewModel(store) { ActiveThread = threads[0] };
            var sidebar = new WorkspaceSidebar { DataContext = workspace };
            var window = new Window { Width = 390, Height = 550, Content = sidebar };
            try
            {
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
                window.Show();
                Pump(230);
                var rows = sidebar.GetVisualDescendants().OfType<Button>().Where(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") && button.DataContext is ThreadRow).ToArray();
                var draft = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Name == "SidebarDraftRow");
                var viewport = rows[0].FindAncestorOfType<ScrollContentPresenter>()!;
                var clicks = 0;
                foreach (var button in rows.Prepend(draft)) button.Click += (_, _) => clicks++;
                Require(rows.Length == threads.Length && rows[0].Focus(NavigationMethod.Tab) && rows[0].IsFocused &&
                    !InView(rows[^1]) && workspace.ActiveThread?.ThreadId == threads[0].ThreadId,
                    "the real scrollable sidebar starts with focus on the first persisted conversation");

                Press(Key.Down);
                var movedDown = rows[1].IsFocused;
                Press(Key.End);
                Console.WriteLine($"Sidebar keys: Down={movedDown}, End={rows[^1].IsFocused}, clicks={clicks}.");
                Require(movedDown && rows[^1].IsFocused && clicks == 0,
                    "native Down and End move focus to the next and final conversation without opening them");
                Require(InView(rows[^1]), "End scrolls the final row into the actual sidebar viewport");
                Press(Key.Down);
                Require(rows[^1].IsFocused, "down at the end cannot wrap to the first row");
                Press(Key.Up);
                Require(rows[^2].IsFocused, "up moves to the preceding conversation");
                Press(Key.Home);
                Require(draft.IsFocused && InView(draft), "Home includes the project draft above the persisted conversations");
                Press(Key.Up);
                Require(draft.IsFocused && rows.Prepend(draft).All(row => row.IsTabStop && row.Focusable),
                    "up at the start stays put and every row remains a Tab stop");
                Press(Key.Tab);
                Require(rows[0].IsFocused && clicks == 0 && workspace.ActiveThread?.ThreadId == threads[0].ThreadId &&
                    store.ReadProjectComposerDraft(project)?.Body == unsent && !workspace.IsBatchSelection,
                    "ordinary Tab still enters the first conversation without activating any row");
                var target = rows[0];
                if (((ThreadRow)target.DataContext!).Thread.ThreadId == threads[0].ThreadId)
                {
                    Press(Key.Down);
                    target = rows[1];
                }
                var targetId = ((ThreadRow)target.DataContext!).Thread.ThreadId;
                Press(Key.Enter);
                Require(clicks == 1 && workspace.ActiveThread?.ThreadId == targetId &&
                    store.ReadProjectComposerDraft(project)?.Body == unsent && store.ListThreads().All(t => t.Turns.Count == 0),
                    "only explicit Enter opens the focused conversation once, without sending or consuming the draft");
                Console.WriteLine("Native sidebar: focus only, viewport reveal, edge clamps, Tab retained, single Enter activation.");

                bool InView(Button row) => row.TranslatePoint(default, viewport) is { } p &&
                    p.Y >= -1 && p.Y + row.Bounds.Height <= viewport.Bounds.Height + 1;
                void Press(Key key)
                {
                    window.KeyPress(key, RawInputModifiers.None, default, null);
                    window.KeyRelease(key, RawInputModifiers.None, default, null);
                    Pump(130);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
