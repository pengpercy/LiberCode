using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorAddKeys()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var window = new MainWindow { Width = 1150, Height = 760, DataContext = workspace };
        var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        const string draft = "keep this local unsent draft";
        window.Show();
        try
        {
            workspace.IsRightPanelOpen = true;
            workspace.ActiveRightPanelTab = "";
            workspace.ComposerText = draft;
            Pump(260);
            var add = window.FindControl<Button>("AddPanelButton")!;
            var flyout = (Flyout)add.Flyout!;
            var menu = (StackPanel)flyout.Content!;
            var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            Require(add.IsEffectivelyVisible && editor.Focus() && editor.IsFocused &&
                !flyout.IsOpen && !workspace.IsFilesTab,
                "the real native Add launcher exists with a closed popup and Files not selected");
            var openings = 0;
            var selections = 0;
            flyout.Opened += (_, _) => openings++;
            workspace.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainWindowViewModel.ActiveRightPanelTab) && workspace.IsFilesTab)
                    selections++;
            };

            Press(window, Key.T, PhysicalKey.T, "t", modifier);
            Pump(220);
            Require(flyout.IsOpen && menu.IsEffectivelyVisible,
                "the primary T shortcut opens the actual native Add surface popup");
            var firstFocus = menu.GetVisualDescendants().OfType<Button>().SingleOrDefault(button => button.IsFocused);
            Require(firstFocus is not null && openings == 1,
                "actual keyboard focus moves into the newly opened native surface popup");

            var popupTop = TopLevel.GetTopLevel(menu)!;
            Press(popupTop, Key.T, PhysicalKey.T, "t", modifier);
            Pump(130);
            Require(flyout.IsOpen && ReferenceEquals(flyout.Content, menu) && firstFocus!.IsFocused && openings == 1,
                "a second primary T keeps the identical native popup and its selected focus");
            Press(popupTop, Key.F, PhysicalKey.F, "f", RawInputModifiers.None);
            Pump(230);
            Require(workspace.IsFilesTab && !flyout.IsOpen && selections == 1 &&
                workspace.InspectorTabs.Count(tab => tab.Id == "Files") == 1,
                "F in the retained popup opens the native Files surface exactly once and dismisses the menu");
            Require(workspace.ComposerText == draft,
                "shortcut navigation neither types into nor replaces the existing local unsent draft");
        }
        finally { window.Close(); }

        static void Press(TopLevel root, Key key, PhysicalKey physical, string symbol, RawInputModifiers mods)
        {
            root.KeyPress(key, mods, physical, symbol);
            root.KeyRelease(key, mods, physical, symbol);
        }
    }
}
