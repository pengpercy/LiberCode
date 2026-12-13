using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDetailsFocusRecovery()
    {
        const string draft = "Keep this draft";
        var store = new InMemoryOrchestrationEngine();
        var thread = store.CreateThread("details-focus", "Fixture", "Focus return", Selection);
        var workspace = new MainWindowViewModel(store, staticPreview: true)
        {
            ActiveThread = thread, IsSidebarOpen = true, IsThreadDetailsOpen = true,
            IsRightPanelOpen = false, ComposerText = draft
        };
        var window = new MainWindow { Width = 1420, Height = 760, DataContext = workspace };
        window.Show();
        window.Activate();
        try
        {
            Pump(350);
            var pane = window.FindControl<Border>("DetailsPane")!;
            var details = (ThreadDetails)pane.Child!;
            var detailsButton = details.FindControl<Button>("EditorDropdownButton")!;
            var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var search = window.FindControl<WorkspaceSidebar>("Sidebar")!.FindControl<TextBox>("ThreadSearchField")!;
            FocusDetails();
            editor.SelectionStart = 5;
            editor.SelectionEnd = 9;
            Require(editor.SelectedText == "this" && detailsButton.IsFocused,
                "a live selection is parked in the draft while the details control owns focus");
            ToggleDetails();
            Require(!pane.IsEffectivelyVisible && !workspace.ShowInlineThreadDetails && !detailsButton.IsFocused,
                "the real details command removes the whole inline area");
            Require(editor.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), editor),
                "hiding the focused details area restores native keyboard focus to the main composer");
            Require(editor.SelectedText == "this" && editor.Text == draft && workspace.ComposerText == draft,
                "restoring the composer preserves the unsent draft and both selection endpoints");

            ToggleDetails();
            FocusDetails();
            Require(search.Focus() && search.IsFocused, "sidebar search now owns focus instead of details");
            ToggleDetails();
            Require(search.IsFocused && !editor.IsFocused && !pane.IsEffectivelyVisible,
                "closing a non-owner never redirects sidebar typing into a draft");

            ToggleDetails();
            FocusDetails();
            window.Width = 950;
            Pump(350);
            Require(workspace.IsThreadDetailsOpen && !workspace.ShowInlineThreadDetails &&
                !pane.IsEffectivelyVisible && editor.IsFocused && editor.Text == draft,
                "responsive removal recovers focus while retaining the inline details preference");
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = draft.Length;
            window.KeyTextInput("!");
            Pump(90);
            Require(editor.Text == draft + "!" && workspace.ComposerText == editor.Text &&
                workspace.ActiveThread?.ThreadId == thread.ThreadId && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "a real keystroke reaches only the original composer, with no send or conversation change");
            Console.WriteLine("Native details focus recovery: explicit close, non-owner, responsive hide and draft typing.");
            void FocusDetails()
            {
                Require(workspace.ShowInlineThreadDetails && pane.IsEffectivelyVisible && detailsButton.IsEffectivelyVisible &&
                    detailsButton.Focus() && detailsButton.IsFocused && pane.IsKeyboardFocusWithin && !editor.IsFocused,
                    "the mounted inline details button owns actual keyboard focus");
            }
            void ToggleDetails()
            {
                workspace.ToggleThreadDetailsCommand.Execute(null);
                Pump(350);
            }
        }
        finally { window.Close(); }
    }
}
