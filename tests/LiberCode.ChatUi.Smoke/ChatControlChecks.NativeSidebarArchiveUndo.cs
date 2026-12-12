using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarArchiveUndo()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-sidebar-archive-undo-");
        try
        {
            var database = Path.Combine(fixture.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(database);
            var first = store.CreateThread("archive", "Local fixture", "Conversation to archive", Selection);
            var peer = store.CreateThread("archive", "Local fixture", "Peer conversation", Selection);
            var other = store.CreateThread("archive", "Local fixture", "Other conversation", Selection);
            store.AppendTurn(first.ThreadId, "durable archive history", "", Selection);
            var workspace = new MainWindowViewModel(store);
            workspace.SelectThreadCommand.Execute(first);
            workspace.ComposerText = "keep my unsent draft";
            var sidebar = new WorkspaceSidebar { DataContext = workspace };
            var window = new Window { Width = 320, Height = 730, Content = sidebar };
            window.Show();
            try
            {
                Pump(180);
                Archive(first.ThreadId);
                var suppliedUndo = sidebar.FindControl<Button>("SidebarUndoArchive");
                Require(suppliedUndo is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "archiving from the native sidebar exposes a one-shot Undo action");
                var undo = suppliedUndo!;
                ClickUndo(undo);
                Pump(180);
                Require(Row(first.ThreadId) is not null && workspace.ActiveThread?.ThreadId == first.ThreadId &&
                    workspace.ComposerText == "keep my unsent draft" && !undo.IsEffectivelyVisible,
                    "Undo restores the same visible conversation and unsent draft before consuming the action");
                using (var reopened = new SqliteOrchestrationEngine(database))
                    Require(!reopened.ReadThreadUiStates()[first.ThreadId].IsArchived &&
                        reopened.GetThread(first.ThreadId)?.Turns.Single().UserMessage == "durable archive history",
                        "a fresh SQLite reader sees the same unarchived conversation and history");

                Archive(first.ThreadId);
                var destination = workspace.ActiveThread?.ThreadId == other.ThreadId ? peer : other;
                Row(destination.ThreadId)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(140);
                Require(workspace.ActiveThread?.ThreadId == destination.ThreadId, "a different native row was actively chosen after Archive");
                ClickUndo(undo);
                undo.Command?.Execute(null);
                Pump(180);
                Require(Row(first.ThreadId) is not null && workspace.ActiveThread?.ThreadId == destination.ThreadId &&
                    !undo.IsEffectivelyVisible && !store.ReadThreadUiStates()[first.ThreadId].IsArchived,
                    "one-shot Undo restores the original identity without borrowing later selection, and cannot repeat");

                workspace.RemoveThreads([store.GetThread(first.ThreadId)!], archive: false);
                Pump(100);
                Require(Row(first.ThreadId) is null && store.GetThread(first.ThreadId) is null && !undo.IsEffectivelyVisible,
                    "permanent removal never offers Archive Undo");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(workspace, []);
            }

            void ClickUndo(Button button)
            {
                var position = Center(button, window);
                window.MouseMove(position);
                window.MouseDown(position, MouseButton.Left);
                window.MouseUp(position, MouseButton.Left);
            }

            Button? Row(string threadId) => sidebar.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.IsEffectivelyVisible && button.DataContext is ThreadRow row &&
                    row.Thread.ThreadId == threadId && button.Classes.Contains("threadRow"));

            void Archive(string threadId)
            {
                var button = Row(threadId) ?? throw new InvalidOperationException("the archive target row is mounted");
                button.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = InputElement.ContextRequestedEvent });
                Pump(110);
                var menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>().Single(item => item.IsOpen);
                var archive = menu.Items.OfType<MenuItem>().Single(item => item.Header is "归档" or "Archive");
                menu.Close();
                archive.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump(150);
                var dialog = window.OwnedWindows.Single(item => item.IsVisible);
                dialog.GetVisualDescendants().OfType<Button>().Single(item => item.IsDefault)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(180);
                Require(Row(threadId) is null && workspace.ActiveThread?.ThreadId != threadId &&
                    store.ReadThreadUiStates()[threadId].IsArchived,
                    "the real context-menu Archive confirmation durably hides the selected row");
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
