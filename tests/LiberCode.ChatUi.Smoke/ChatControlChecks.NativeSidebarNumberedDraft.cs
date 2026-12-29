using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarNumberedDraft()
    {
        const string project = "sidebar-numbered-fixture";
        const string authored = "Unsent prompt";
        var folder = Directory.CreateTempSubdirectory("libercode-numbered-draft-");
        try
        {
            var database = Path.Combine(folder.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("project.location:" + project, folder.FullName);
            var thread = store.CreateThread(project, "Fixture", "Persisted fixture thread", Selection);
            Require(store.WriteProjectComposerDraft(project, authored, previousRevision: null) is not null,
                "a real SQLite project draft was written");
            var draftId = ReadStableDraftId();
            Require(draftId.Length > 0, "the native draft has a durable stable ID");
            var workspace = new MainWindowViewModel(store);
            var window = new MainWindow { Width = 1250, Height = 800, DataContext = workspace };
            try
            {
                window.Show();
                Pump(170);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                Click(window, PersistedRow());
                Require(workspace.ActiveThread?.ThreadId == thread.ThreadId,
                    "a real persisted sidebar button opens the thread before the keyboard assertions");
                var draft = sidebar.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                    button.Name == "SidebarDraftRow" && button.IsEffectivelyVisible);
                Require(draft is not null, "the visible ordinary native sidebar has an unsent project draft row");
                Require(draft!.TranslatePoint(new Point(0, 0), sidebar) is { } draftTop &&
                    PersistedRow().TranslatePoint(new Point(0, 0), sidebar) is { } persistedTop && draftTop.Y < persistedTop.Y,
                    "the unsent project draft actually appears above the persisted thread");
                var mac = OperatingSystem.IsMacOS();
                var mod = mac ? RawInputModifiers.Meta : RawInputModifiers.Control;
                var modKey = mac ? Key.LWin : Key.LeftCtrl;
                var label = mac ? "⌘" : "Ctrl+";
                Require(!HasBadge(draft!, label + "1") && !HasBadge(PersistedRow(), label + "2"),
                    "shortcut badges are hidden before holding the primary modifier");
                window.KeyPress(modKey, mod, PhysicalKey.None, null);
                RunTimerLoop();
                Require(HasBadge(draft!, label + "1") && HasBadge(PersistedRow(), label + "2"),
                    "holding the primary key visibly numbers the correct real buttons");
                window.KeyRelease(modKey, RawInputModifiers.None, PhysicalKey.None, null);
                Pump(80);
                Require(!HasBadge(draft!, label + "1") && !HasBadge(PersistedRow(), label + "2"),
                    "releasing primary hides both badges without navigating");
                Press(Enum.TryParse<Key>("OemOpenBrackets", out var bracket) ? bracket : Key.None,
                    PhysicalKey.BracketLeft, "{", mod | RawInputModifiers.Shift);
                Require(IsOriginalDraft(), "primary+shift+[ goes up into the original draft");
                Press(Key.D2, PhysicalKey.Digit2, "2", mod);
                Require(workspace.ActiveThread?.ThreadId == thread.ThreadId && input.Text != authored,
                    "primary+2 opens the persisted thread without borrowing the draft text");
                Press(Key.D1, PhysicalKey.Digit1, "1", mod);
                Require(IsOriginalDraft(), "primary+1 restores the same SQLite ID and authored editable draft");
                Require(store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "sidebar navigation did not send a prompt to the persisted conversation");

                Button PersistedRow() => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow row && row.Thread.ThreadId == thread.ThreadId);
                bool IsOriginalDraft() => workspace.ActiveThread is null && workspace.DraftProject?.Id == project &&
                    workspace.ComposerText == authored && input.Text == authored && ReadStableDraftId() == draftId &&
                    store.ReadProjectComposerDraft(project) is { Body: authored };
                void Press(Key key, PhysicalKey physical, string symbol, RawInputModifiers modifiers)
                {
                    window.KeyPress(key, modifiers, physical, symbol);
                    window.KeyRelease(key, modifiers, physical, symbol);
                    Pump(240);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic)!.Invoke(workspace, null);
            }

            string ReadStableDraftId()
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ConnectionString);
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT draft_id FROM project_composer_drafts WHERE project_id=$project;";
                command.Parameters.AddWithValue("$project", project);
                return command.ExecuteScalar() as string ?? "";
            }
        }
        finally { folder.Delete(recursive: true); }

        static bool HasBadge(Button row, string label) => row.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.IsEffectivelyVisible && text.Text == label);
    }
}
