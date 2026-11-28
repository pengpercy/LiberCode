using Avalonia.Controls;
using Avalonia.Interactivity;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ThreadDetails : UserControl
{
    public ThreadDetails() => InitializeComponent();

    private void SelectEditor(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Content: string editor } && DataContext is MainWindowViewModel workspace)
            workspace.DetailsEditor = editor;
    }

    private void ToggleScript(object? sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel workspace)
            workspace.IsScriptEditorOpen = !workspace.IsScriptEditorOpen;
    }
}
