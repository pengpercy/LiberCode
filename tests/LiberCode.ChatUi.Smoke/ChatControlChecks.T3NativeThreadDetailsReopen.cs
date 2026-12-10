using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeThreadDetailsReopen()
    {
        const string host = "Synthetic details host";
        var seed = new InMemoryOrchestrationEngine();
        var thread = seed.CreateThread("details-reopen-fixture", "Fixture", "Details fixture thread", Selection)
            with { DeviceLabel = host };
        var store = new InMemoryOrchestrationEngine([thread]);
        var workspace = new MainWindowViewModel(store, staticPreview: true)
        {
            ActiveThread = thread,
            IsRightPanelOpen = false,
            ComposerText = "Synthetic unsent text"
        };
        // This width selects the actual narrow popup rather than the inline card.
        // Although the details control attaches, static preview returns before
        // inspector-path resolution or Git collection in RefreshThreadDetails.
        var window = new MainWindow { Width = 950, Height = 640, DataContext = workspace };
        var toolbar = window.FindControl<Button>("ClosedPanelDetailsButton")!;
        var popup = window.FindControl<Popup>("DetailsPopup")!;
        window.Show();
        try
        {
            Pump(120);
            Require(!popup.IsOpen && toolbar.IsEffectivelyVisible, "the narrow thread detail starts closed");
            Toggle();
            Require(IsDetailsVisible(), "the actual narrow details popup shows the current synthetic thread's label");
            Toggle();
            Require(!popup.IsOpen, "normal close dismisses the details popup");
            Toggle();
            Require(IsDetailsVisible() && workspace.ActiveThread?.ThreadId == thread.ThreadId &&
                workspace.ComposerText == "Synthetic unsent text" && !workspace.IsDetailsGitAvailable &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "normal reopen shows details again without changing the thread, draft, or Git availability");
        }
        finally { popup.IsOpen = false; window.Close(); }

        bool IsDetailsVisible() => popup.IsOpen && popup.Child is ThreadDetails details &&
            details.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == host);

        void Toggle()
        {
            toolbar.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(120);
        }
    }
}
