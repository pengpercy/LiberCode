using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorkflowSaveShortcut()
    {
        const string baseline = "one | delay | 0";
        const string next = "two | delay | 0";
        const string third = "three | delay | 0";
        const string other = "peer | delay | 0";
        var fixture = Directory.CreateTempSubdirectory("lc-workflow-save-key-");
        var path = Path.Combine(fixture.FullName, "workflow.sqlite");
        var store = new SqliteWorkflowDesktopStore(path);
        var type = typeof(MainWindow).Assembly.GetType("LiberCode.Views.LocalWorkflowWindow", throwOnError: true)!;
        var workflow = (Window)type.GetConstructor([typeof(SqliteWorkflowDesktopStore)])!.Invoke([store]);
        var mac = OperatingSystem.IsMacOS();
        var primary = mac ? RawInputModifiers.Meta : RawInputModifiers.Control;
        var foreign = mac ? RawInputModifiers.Control : RawInputModifiers.Meta;
        workflow.Show();
        workflow.Activate();
        try
        {
            var editor = Find<TextBox>("WorkflowEditor");
            var save = Find<Button>("WorkflowSave");
            var status = Find<TextBlock>("WorkflowStatus");
            var reload = Find<Button>("WorkflowReload");
            var confirm = Find<Button>("WorkflowConfirm");
            WaitFor(() => workflow.IsActive && editor.IsEffectivelyVisible && editor.IsFocused && editor.Bounds.Height > 0,
                "the real local workflow editor has its initial focus");
            Edit(baseline);
            Click(workflow, save);
            WaitFor(() => store.ReadDefinition() == baseline, "physical Save persists the baseline workflow");
            using var audit = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
            audit.Open();
            using (var command = audit.CreateCommand())
            {
                command.CommandText = """
                    CREATE TABLE save_witness (definition TEXT NOT NULL);
                    CREATE TRIGGER save_witness_au AFTER UPDATE OF definition ON workflow_editor
                    BEGIN INSERT INTO save_witness VALUES (NEW.definition); END;
                    """;
                command.ExecuteNonQuery();
            }
            Edit(next);
            foreach (var wrong in new[] { foreign, primary | RawInputModifiers.Shift,
                         primary | RawInputModifiers.Alt, primary | foreign })
            {
                Chord(wrong);
                Pump(40);
                Require(store.ReadDefinition() == baseline && editor.Text == next,
                    "wrong workflow save modifiers keep the authored edit off disk");
            }

            var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
            presenter.PreeditText = "候选";
            try
            {
                Chord(primary);
                Require(store.ReadDefinition() == baseline && editor.Text == next,
                    "an editor in IME preedit has not saved the composition");
            }
            finally { presenter.PreeditText = ""; }
            Require(!confirm.IsVisible && store.ReadRecent().Count == 0,
                "save and non-save preflight never enter the workflow execution flow");
            Console.WriteLine("W1096 native preflight: physical Save persisted the baseline and exact wrong modifier and composition chords did not.");
            try
            {
                workflow.KeyPress(Key.S, primary, PhysicalKey.S, null);
                workflow.KeyPress(Key.S, primary, PhysicalKey.S, null);
            }
            finally { workflow.KeyRelease(Key.S, primary, PhysicalKey.S, null); }
            Pump(80);
            Require(store.ReadDefinition() == next && editor.Text == next,
                "W1096 red: the exact editor primary-S chord must persist the authored valid definition.");
            Require(CountSaves() == 1, "two key-down events before release produced one real SQLite write");
            Chord(primary);
            Require(CountSaves() == 2, "release re-arms a separate intentional save without executing");


            var matcher = type.GetMethod("IsEditorSaveChord", BindingFlags.Static | BindingFlags.NonPublic)!;
            Require(matcher is not null && Matches(Key.S, KeyModifiers.Meta, true) &&
                !Matches(Key.S, KeyModifiers.Control, true) &&
                !Matches(Key.S, KeyModifiers.Meta | KeyModifiers.Shift, true) &&
                !Matches(Key.S, KeyModifiers.Meta | KeyModifiers.Control, true) &&
                Matches(Key.S, KeyModifiers.Control, false) &&
                !Matches(Key.S, KeyModifiers.Control | KeyModifiers.Alt, false) &&
                !Matches(Key.ImeProcessed, KeyModifiers.Control, false),
                "the actual save-key gate enforces every frozen modifier vector for both policy branches");

            Edit("not a workflow");
            Chord(primary);
            Require(store.ReadDefinition() == next && editor.Text == "not a workflow" &&
                status.Text == "Line 1: expected ID | action | value | optional dependencies." &&
                CountSaves() == 2 && !confirm.IsVisible,
                "invalid authored definition stays unsaved without triggering a run");

            Edit(third);
            var peer = new SqliteWorkflowDesktopStore(path);
            Require(peer.TrySaveDefinition(next, other), "the fixture stores a distinct peer definition");
            Chord(primary);
            Require(reload.IsVisible && store.ReadDefinition() == other && editor.Text == third &&
                !confirm.IsVisible && store.ReadRecent().Count == 0,
                "the same save route keeps the peer definition and authored draft without running anything");
            Console.WriteLine("W1096 native workflow save: exact focused primary chord, modifier policies, IME, validation and SQLite conflict without execution.");

            long CountSaves()
            {
                using var command = audit.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM save_witness;";
                return (long)command.ExecuteScalar()!;
            }

            bool Matches(Key key, KeyModifiers modifiers, bool useMac) =>
                matcher!.Invoke(null, [key, modifiers, useMac]) is true;

            T Find<T>(string name) where T : Control => workflow.GetVisualDescendants().OfType<T>()
                .Single(control => control.Name == name);

            void Edit(string text)
            {
                var point = Center(editor, workflow);
                workflow.MouseMove(point);
                workflow.MouseDown(point, MouseButton.Left);
                workflow.MouseUp(point, MouseButton.Left);
                WaitFor(() => editor.IsFocused, "the actual editor owns the typing focus");
                editor.SelectAll();
                workflow.KeyTextInput(text);
                WaitFor(() => editor.Text == text, "the real editor contains the exact authored workflow text");
            }

            void Chord(RawInputModifiers modifiers)
            {
                workflow.KeyPress(Key.S, modifiers, PhysicalKey.S, null);
                workflow.KeyRelease(Key.S, modifiers, PhysicalKey.S, null);
            }
        }
        finally
        {
            workflow.Close();
            Pump(80);
            fixture.Delete(recursive: true);
        }
    }
}
