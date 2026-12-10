using Avalonia.Automation;
using Avalonia.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3EditorPickerLabels()
    {
        // A real visual tree resolves the dynamic resource. Static preview
        // stops the details refresh before any workspace/Git inspection.
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var details = new ThreadDetails { DataContext = workspace };
        var window = new Window { Width = 500, Height = 600, Content = details };
        window.Show();
        try
        {
            Pump(75);
            var chooser = details.FindControl<Button>("EditorDropdownButton")!;
            var label = AutomationProperties.GetName(chooser);
            Require(label is "选择编辑器" or "Choose editor",
                $"the real native editor chooser exposes its localized name: {label ?? "<missing>"}");
            Require(chooser.Flyout is Flyout { Content: StackPanel items } &&
                items.Children.OfType<Button>().Select(item => item.Content as string)
                    .SequenceEqual(new[] { "VS Code", "Rider", "Finder" }),
                "the native chooser lists its three target captions without opening or invoking them");
            Require(!workspace.IsDetailsGitAvailable, "the fixture never refreshed a Git workspace");
        }
        finally { window.Close(); }
    }
}
