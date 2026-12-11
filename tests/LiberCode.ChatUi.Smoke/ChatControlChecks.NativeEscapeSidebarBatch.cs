using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeEscapeSidebarBatch()
    {
        const string draft = "Unsent workspace draft";
        var store = new InMemoryOrchestrationEngine();
        var active = store.CreateThread("sidebar-escape", "Fixture", "Active", Selection);
        var first = store.CreateThread(active.ProjectId, "Fixture", "First marked", Selection);
        var second = store.CreateThread(active.ProjectId, "Fixture", "Second marked", Selection);
        store.AppendTurn(active.ThreadId, "Needle text", "Answer for find", Selection);
        var vm = new MainWindowViewModel(store, staticPreview: true);
        vm.SelectThreadCommand.Execute(store.GetThread(active.ThreadId));
        vm.ComposerText = draft;
        var window = new MainWindow { Width = 1200, Height = 760, DataContext = vm };
        window.Show();
        SettingsWindow? settings = null;
        try
        {
            Pump(220);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var composer = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            // Seed the real sidebar selection model; separate native controls
            // tests exercise modifier-click hit testing. Escape itself uses the window.
            vm.ToggleThreadSelection(first);
            vm.ToggleThreadSelection(second);
            Pump(130);
            Require(MarksRemain(), "two real sidebar rows are marked without navigating");
            Require(composer.Focus() && composer.IsFocused, "the active conversation composer receives native keys");

            // Open the actual owned SettingsWindow, not a stand-in pane.
            vm.IsSettingsOpen = true;
            for (var tick = 0; tick < 50 && settings is null; tick++)
            {
                Pump(20);
                settings = window.OwnedWindows.OfType<SettingsWindow>().SingleOrDefault(w => w.IsVisible);
            }
            Require(settings is not null && vm.IsSettingsOpen, "the real settings window is open");
            var settingsSearch = settings!.FindControl<TextBox>("SettingsSearch")!;
            Require(settingsSearch.Focus() && settingsSearch.IsFocused, "settings owns the Escape key");
            SidebarBatchEscape(settings!);
            Require(MarksRemain(), "Escape in actual settings never clears the chat sidebar marks");
            if (settings!.IsVisible) settings.Close();
            Pump(100);

            Require(composer.Focus() && composer.IsFocused, "the chat composer takes native focus again");
            window.KeyPress(Key.F, primary, PhysicalKey.F, "f");
            window.KeyRelease(Key.F, primary, PhysicalKey.F, "f");
            Pump(130);
            Require(vm.IsThreadFindOpen, "the higher-priority real find layer is active");
            SidebarBatchEscape(window);
            Require(!vm.IsThreadFindOpen && MarksRemain(), "the first Escape closes Find, not the sidebar multi-select");

            Require(composer.Focus() && composer.IsFocused && composer.Text == draft,
                "bare Escape starts in the unchanged conversation composer");
            composer.SelectionStart = 2;
            composer.SelectionEnd = 7;
            SidebarBatchEscape(window);
            Require(!vm.IsBatchSelection && !vm.SelectedThreads.Any() &&
                !Row(first.ThreadId).Classes.Contains("batch") && !Row(second.ThreadId).Classes.Contains("batch"),
                "plain Escape in the conversation clears the actual sidebar batch marks");
            Require(vm.ActiveThread?.ThreadId == active.ThreadId && vm.ComposerText == draft && composer.IsFocused &&
                composer.SelectionStart == 2 && composer.SelectionEnd == 7 && store.GetThread(active.ThreadId)!.Turns.Count == 1,
                "clearing marks never navigates, submits, edits the draft, or disturbs composer selection and focus");

            Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
            bool MarksRemain() => vm.SelectedThreads.Select(thread => thread.ThreadId).ToHashSet().SetEquals([first.ThreadId, second.ThreadId]) &&
                vm.ActiveThread?.ThreadId == active.ThreadId && Row(first.ThreadId).Classes.Contains("batch") &&
                Row(second.ThreadId).Classes.Contains("batch");
        }
        finally
        {
            if (settings?.IsVisible == true) settings.Close();
            window.Close();
        }
    }

    private static void SidebarBatchEscape(Window window)
    {
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        if (window.IsVisible) window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Pump(120);
    }
}
