using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using System.Diagnostics;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void LocalWorkflowAcceptance(Window mainWindow, string databasePath, RawInputModifiers mod)
    {
        var failures = OperatingSystem.IsMacOS() ? "linux" : "macos";
        var definition = $"check | platform | {failures}\nblocked | delay | 1 | check\nindependent | delay | 0";
        var workflow = Open();
        Find<TextBox>(workflow, "WorkflowEditor").Text = definition;
        Pump(100);
        Click(workflow, Find<Button>(workflow, "WorkflowSave"));
        var store = new SqliteWorkflowDesktopStore(databasePath + ".workflows");
        Require(store.ReadDefinition() == definition, "editing and Save use the local persistent workflow store");
        Click(workflow, Find<Button>(workflow, "WorkflowPreview"));
        Require(Find<Button>(workflow, "WorkflowConfirm").IsVisible && store.ReadRecent().Count == 0, "preview has no execution side effect");
        Click(workflow, Find<Button>(workflow, "WorkflowCancel"));
        Require(!Find<Button>(workflow, "WorkflowConfirm").IsVisible && store.ReadRecent().Count == 0, "cancel before confirmation executes nothing");
        Click(workflow, Find<Button>(workflow, "WorkflowPreview"));
        Click(workflow, Find<Button>(workflow, "WorkflowConfirm"));
        Wait(() => store.ReadRecent().Any(entry => entry.State == "Failed"), "a real mismatched platform action fails");
        Wait(() => Find<StackPanel>(workflow, "WorkflowSteps").Children.OfType<TextBlock>().Any(row =>
            row.Text is "blocked · 被阻止" or "blocked · Blocked"), "failure's dependent step is projected as blocked");

        Find<TextBox>(workflow, "WorkflowEditor").Text = "wait | delay | 30000";
        Pump(100);
        Click(workflow, Find<Button>(workflow, "WorkflowPreview"));
        Click(workflow, Find<Button>(workflow, "WorkflowConfirm"));
        Wait(() => store.ReadRecent().Any(entry => entry.State == "Running"), "confirmed run has a durable in-flight record");
        Click(workflow, Find<Button>(workflow, "WorkflowCancel"));
        Wait(() => store.ReadRecent().Any(entry => entry.State == "Cancelled"), "running delay can be cancelled");
        Wait(() => !Find<Button>(workflow, "WorkflowCancel").IsVisible, "cancelled run restores editor");
        workflow.Close();
        Pump(120);
        _ = store.BeginRun("orphan | delay | 1");

        workflow = Open();
        Require(Find<TextBox>(workflow, "WorkflowEditor").Text == definition, "reopening loads saved definition rather than unsaved edits");
        Require(store.ReadRecent().Select(entry => entry.State).ToHashSet().SetEquals(["Failed", "Cancelled", "Interrupted"]),
            "reopening projects orphan as interrupted without rerunning any old workflow");
        Require(Find<StackPanel>(workflow, "WorkflowHistory").Children.Count == 3, "durable history remains visible in actual workflow window");
        workflow.Close();
        Pump(110);
        Console.WriteLine("Local workflows: saved editor, non-operational preview, confirmed platform check, blocked dependency, cancellation, non-replaying restart history.");

        Window Open()
        {
            Press(mainWindow, Key.P, mod | RawInputModifiers.Shift);
            Window? palette = null;
            Wait(() => (palette = Owned("PaletteSearchBox")) is not null, "open actual command palette");
            Find<TextBox>(palette!, "PaletteSearchBox").Text = "local workflow";
            Pump(90);
            Press(palette!, Key.Enter, RawInputModifiers.None);
            Window? result = null;
            Wait(() => (result = Owned("WorkflowEditor")) is not null, "open actual desktop workflow editor");
            return result!;
        }

        Window? Owned(string exists) => mainWindow.OwnedWindows.FirstOrDefault(win => win.IsVisible &&
            win.GetVisualDescendants().OfType<Control>().Any(control => control.Name == exists));

        static T Find<T>(Window window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

        static void Press(Window target, Key key, RawInputModifiers modifiers)
        {
            target.KeyPress(key, modifiers, default, null);
            if (target.IsVisible) target.KeyRelease(key, modifiers, default, null);
            Pump(90);
        }
        static void Wait(Func<bool> condition, string label)
        {
            var deadline = Stopwatch.StartNew();
            while (!condition() && deadline.Elapsed < TimeSpan.FromSeconds(6)) Pump(25);
            Require(condition(), label);
        }
    }
}
