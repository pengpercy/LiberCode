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
            // This static check inspects declared labels. The Linux Zed interaction
            // smoke verifies visibility after a real, isolated executable scan.
            Require(chooser.Flyout is Flyout { Content: StackPanel items } &&
                items.Children.OfType<Button>().Select(item => item.Content as string)
                    .SequenceEqual(new[] { "VS Code", "Zed", "IntelliJ IDEA", "Rider", "WebStorm", "Finder" }),
                "the native chooser declares its editor captions without launching them");
            Require(!workspace.CanChooseWebStorm, "preview never discovers a user's WebStorm bundles");
            Require(!workspace.CanChooseLinuxZed,
                "static preview does not run editor discovery to populate the optional Zed row");
            Require(!workspace.IsDetailsGitAvailable, "the fixture never refreshed a Git workspace");
        }
        finally { window.Close(); }
    }
}
