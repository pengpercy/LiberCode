using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorkflowConflict()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-workflow-conflict-");
        var database = Path.Combine(temp.FullName, "editor.db");
        var first = new SqliteWorkflowDesktopStore(database);
        var second = new SqliteWorkflowDesktopStore(database);
        const string seed = "initial | delay | 0", next = "external | delay | 0";
        const string mine = "local | delay | 0", other = "newer | delay | 0";
        first.SaveDefinition(seed);
        var type = typeof(MainWindow).Assembly.GetType("LiberCode.Views.LocalWorkflowWindow", throwOnError: true)!;
        var window = (Window)type.GetConstructor([typeof(SqliteWorkflowDesktopStore)])!.Invoke([first]);
        window.Show();
        window.Activate();
        try
        {
            Pump(180);
            T Find<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
            var editor = Find<TextBox>("WorkflowEditor");
            var save = Find<Button>("WorkflowSave");
            var preview = Find<Button>("WorkflowPreview");
            var confirm = Find<Button>("WorkflowConfirm");
            var status = Find<TextBlock>("WorkflowStatus");
            Require(editor.Text == seed && first.ReadRecent().Count == 0, "the real editor opened the saved local workflow");
            second.SaveDefinition(next);
            Wait(() => editor.Text == next, "the mounted clean workflow editor follows another writer without reopening");
            var reload = Find<Button>("WorkflowReload");
            Require(!reload.IsVisible && save.IsEnabled, "following a clean change does not create a conflict");
            editor.Text = mine;
            Pump(80);
            Click(window, preview);
            Require(confirm.IsVisible && editor.Focus(), "the unsaved workflow has an explicit preview but no run");
            editor.SelectionStart = 1;
            editor.SelectionEnd = 4;
            second.SaveDefinition(other);
            Wait(() => reload.IsVisible && !confirm.IsVisible, "the stale preview is revoked when another definition lands");
            Require(editor.Text == mine && editor.SelectedText == "oca" && editor.IsFocused &&
                !save.IsEnabled && !preview.IsEnabled && first.ReadDefinition() == other &&
                status.Text is { Length: > 0 }, "the conflict preserves the unsaved text, selection and external definition");

            Click(window, reload);
            Require(!reload.IsVisible && editor.Text == other && save.IsEnabled && preview.IsEnabled,
                "explicit discard reloads the saved definition without a run");
            editor.Text = mine;
            Pump(80);
            Click(window, save);
            RunTimerLoop();
            Require(second.ReadDefinition() == mine && editor.Text == mine && !reload.IsVisible &&
                status.Text is "工作流已保存。" or "Workflow saved.", "an editor's own save never appears as an outside change");

            // No message pump between the other writer and the real click handler:
            // polling cannot prevent this race. The conditional SQL write must.
            editor.Text = next;
            second.SaveDefinition(seed);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(reload.IsVisible && first.ReadDefinition() == seed && editor.Text == next,
                "a last-moment external save cannot be overwritten by a stale editor");
            second.SaveDefinition(mine);
            Wait(() => !reload.IsVisible && save.IsEnabled, "a return to baseline clears the warning without dropping edits");
            Require(editor.Text == next && first.ReadRecent().Count == 0 && second.ReadDefinition() == mine,
                "neither preview, refresh nor conflict resolution executes or silently persists the draft");
            Console.WriteLine("Native workflow: clean follow, dirty conflict, reload, own save and atomic last-moment collision.");
        }
        finally
        {
            window.Close();
            Pump(100);
            temp.Delete(recursive: true);
        }

        static void Wait(Func<bool> done, string message)
        {
            var elapsed = Stopwatch.StartNew();
            // Render-only headless pumping does not deliver native dispatcher timers.
            while (!done() && elapsed.Elapsed < TimeSpan.FromSeconds(5)) RunTimerLoop();
            Pump(60);
            Require(done(), message);
        }
    }
}
