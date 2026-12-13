using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDrawerEntry()
    {
        // Frozen terminalFocus.test.ts:82. Real route ownership, display-only tabs, no shell or keystrokes.
        var store = new InMemoryOrchestrationEngine();
        var a = store.CreateThread("drawer-entry", "Fixture", "First", Selection);
        var b = store.CreateThread(a.ProjectId, "Fixture", "Open without focus", Selection);
        var c = store.CreateThread(a.ProjectId, "Fixture", "Editor", Selection);
        var d = store.CreateThread(a.ProjectId, "Fixture", "Transient", Selection);
        var vm = new MainWindowViewModel(store, staticPreview: true)
        {
            ActiveThread = a, IsTerminalOpen = false, IsRightPanelOpen = false
        };

        // Only B starts with a visible drawer. A shares the checkout but
        // must not inherit a focus claim merely from the global open bit.
        using var first = RegisterDrawerEntryTab(vm, "first");
        vm.ActiveThread = c;
        using var editor = RegisterDrawerEntryTab(vm, "editor");
        vm.ActiveThread = d;
        using var transient = RegisterDrawerEntryTab(vm, "transient");
        vm.ActiveThread = b;
        using var target = RegisterDrawerEntryTab(vm, "target");
        Require(vm.Terminals.All(tab => tab.WorkingDirectory is null), "all four tabs are inert");

        var window = new MainWindow { Width = 1240, Height = 800, DataContext = vm };
        window.Show();
        window.Activate();
        try
        {
            Pump(240);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var search = sidebar.FindControl<TextBox>("ThreadSearchField")!;
            var composer = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            var focuses = 0;
            canvas.GotFocus += (_, _) => focuses++;
            void Go(string id)
            {
                var row = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow item && item.Thread.ThreadId == id);
                Click(window, row, settleMs: 280);
                Require(vm.ActiveThread?.ThreadId == id, "the real sidebar changed conversation");
            }

            Require(window.IsActive && search.Focus(), "focus starts outside the drawer");
            vm.IsTerminalOpen = true;
            Pump(320);
            Require(canvas.IsEffectivelyVisible && canvas.Bounds.Height > 0 && ReferenceEquals(canvas.Session, target) &&
                !canvas.IsFocused && focuses == 0, "the target was already open and registered but never focused");
            Go(a.ThreadId);
            Require(vm.IsTerminalOpen && ReferenceEquals(canvas.Session, first) && focuses == 0,
                "the global drawer alone does not authorize a previously closed conversation");
            Go(b.ThreadId);
            Require(vm.IsTerminalOpen && ReferenceEquals(canvas.Session, target) && canvas.IsFocused && focuses == 1,
                "explicit entry must focus the already open active terminal exactly once without prior focus");

            Require(search.Focus(), "the user moves away from the terminal");
            vm.ActiveThread = b with { Title = "Updated" };
            window.Width += 30;
            Pump(150);
            Require(!canvas.IsFocused && focuses == 1, "a snapshot and layout cannot replay a consumed entry");

            vm.ActiveThread = c;
            Pump(100);
            vm.ActiveThread = d;
            Pump(100);
            Require(ReferenceEquals(canvas.Session, transient) && focuses == 1, "passive visits never focus a terminal");
            vm.SelectThreadCommand.Execute(c);
            Require(ReferenceEquals(vm.ActiveTerminal, editor) && composer.Focus(), "the editor wins before dispatch");
            Pump(130);
            Require(composer.IsFocused && focuses == 1, "a pending entry cannot steal deliberate editor focus");

            Require(search.Focus(), "move back to the sidebar");
            vm.SelectThreadCommand.Execute(d);
            vm.Overlay = WorkspaceOverlay.Tool;
            vm.Overlay = WorkspaceOverlay.None;
            Pump(130);
            Require(ReferenceEquals(canvas.Session, transient) && focuses == 1, "a transient overlay cancels entry");
            Go(c.ThreadId);
            Require(!canvas.IsFocused && focuses == 1, "a deliberate editor preference survives leaving and returning");
            vm.SelectThreadCommand.Execute(d);
            vm.ActiveThread = c;
            vm.ActiveThread = d;
            Pump(130);
            Require(ReferenceEquals(canvas.Session, transient) && focuses == 1, "a departed visit cannot focus on passive return");
            vm.ActiveThread = c;
            drawer.IsVisible = false;
            vm.SelectThreadCommand.Execute(d);
            Pump(130);
            drawer.IsVisible = true;
            Pump(130);
            Require(!canvas.IsFocused && focuses == 1, "a hidden drawer cannot acquire focus when it reappears");
            vm.IsTerminalOpen = false;
            Pump(300);
            Go(b.ThreadId);
            Require(!vm.IsTerminalOpen && !canvas.IsFocused && focuses == 1 && vm.Terminals.Count == 4 &&
                vm.Terminals.All(tab => tab.WorkingDirectory is null) && store.ListThreads().All(thread => thread.Turns.Count == 0),
                "entry never starts or reopens a terminal, sends a message or creates a replacement tab");
        }
        finally { window.Close(); }

        NativeDrawerEntryDuringSave();
    }

    private static TerminalTab RegisterDrawerEntryTab(MainWindowViewModel vm, string id)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var route = typeof(MainWindowViewModel).GetMethod("CurrentInteractiveTerminalRoute", hidden)!.Invoke(vm, []);
        var tab = new TerminalTab(id, "Display only", "");
        typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!.SetValue(tab, route);
        vm.Terminals.Add(tab);
        vm.ActiveTerminal = tab;
        return tab;
    }

    private static void NativeDrawerEntryDuringSave()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("libercode-drawer-entry-");
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", fixture.CreateSubdirectory("empty").FullName);
            Run(moveFocus: true);
            Run(moveFocus: false);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            fixture.Delete(recursive: true);
        }

        void Run(bool moveFocus)
        {
            var folder = fixture.CreateSubdirectory(moveFocus ? "interrupted" : "normal").FullName;
            var file = Path.Combine(folder, "draft.txt");
            File.WriteAllText(file, "original");
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, $"{moveFocus}.db"));
            store.WriteSetting("project.location:local", folder);
            var a = store.CreateThread("local", "Fixture", "Editing", Selection);
            var b = store.CreateThread("local", "Fixture", "Already open", Selection);
            var vm = new MainWindowViewModel(store)
            {
                ActiveThread = a, IsSidebarOpen = true, IsRightPanelOpen = true, IsTerminalOpen = false
            };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            using var source = RegisterDrawerEntryTab(vm, "source");
            vm.ActiveThread = b;
            using var target = RegisterDrawerEntryTab(vm, "target");
            var window = new MainWindow { Width = 1280, Height = 880, DataContext = vm };
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var writes = 0;
            try
            {
                window.Show();
                window.Activate();
                Pump(240);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var search = sidebar.FindControl<TextBox>("ThreadSearchField")!;
                var canvas = window.FindControl<TerminalDrawer>("Terminal")!.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                var focuses = 0;
                canvas.GotFocus += (_, _) => focuses++;
                Require(window.IsActive && search.Focus(), "the visible drawer was never explicitly focused");
                vm.IsTerminalOpen = true;
                Pump(320);
                Require(canvas.IsEffectivelyVisible && ReferenceEquals(canvas.Session, target) && focuses == 0,
                    "the exact destination owns the existing visible display-only tab");
                Click(window, Row(a.ThreadId), settleMs: 280);
                Require(vm.ActiveThread?.ThreadId == a.ThreadId && ReferenceEquals(canvas.Session, source) && focuses == 0,
                    "the other conversation is active before editing");
                var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("draft.txt", file, null, "", ""));
                var edit = inspector.FindControl<Button>("EditInspectorText")!;
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == file && vm.CanStartInspectorTextEdit &&
                    edit.IsEffectivelyVisible && edit.IsEffectivelyEnabled && edit.Bounds.Width > 0 && edit.Bounds.Height > 0 &&
                    window.InputHitTest(Center(edit, window)) is Visual hit && (hit == edit || edit.IsVisualAncestorOf(hit)),
                    "the native inspector exposes the real local file for editing");
                Click(window, edit);
                var editor = inspector.FindControl<TextBox>("InspectorTextEditor")!;
                WaitFor(() => vm.IsInspectorTextEditing && editor.IsEffectivelyVisible && editor.Text == "original",
                    "the native file editor loaded the disposable file");
                Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = Save;
                typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(vm, writer);
                Require(editor.Focus(), "the source file editor owns focus before the sidebar click");
                editor.Text = "saved once";
                Click(window, Row(b.ThreadId), settleMs: 0);
                WaitFor(() => writes == 1 && vm.IsInspectorTextWriteLocked, "the click is waiting for its real file flush");
                Require(vm.ActiveThread?.ThreadId == a.ThreadId && File.ReadAllText(file) == "original" && !search.IsFocused,
                    "the source remains selected while the save is held");
                if (moveFocus) Require(search.Focus() && search.IsFocused, "the user deliberately moves to search during the save");
                release.TrySetResult();
                WaitFor(() => !vm.IsSavingInspectorText && vm.ActiveThread?.ThreadId == b.ThreadId,
                    "the original selection still commits once the save completes");
                Pump(160);
                Require(writes == 1 && File.ReadAllText(file) == "saved once" && vm.IsTerminalOpen &&
                    ReferenceEquals(canvas.Session, target) && canvas.IsEffectivelyVisible && vm.Terminals.Count == 2 &&
                    vm.Terminals.All(tab => tab.WorkingDirectory is null) && store.ListThreads().All(t => t.Turns.Count == 0),
                    "the real file changed once; the target remains eligible, with no shell or send");
                Require(moveFocus ? search.IsFocused && !canvas.IsFocused && focuses == 0 : canvas.IsFocused && focuses == 1,
                    "drawer entry after a held save must respect a newer focus without suppressing an uninterrupted entry");

                Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow item && item.Thread.ThreadId == id);

                async Task<WorkspaceTextSaveOutcome> Save(WorkspaceTextSnapshot snapshot, string content, CancellationToken token)
                {
                    writes++;
                    await release.Task.WaitAsync(token);
                    return await WorkspaceTextEdit.SaveAsync(snapshot, content, token);
                }
            }
            finally
            {
                release.TrySetResult();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
    }
}
