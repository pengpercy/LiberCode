using Avalonia;
using Avalonia.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeChatCanvasLayout()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("chat-canvas-layout-fixture", "Fixture", "Fixture chat", Selection);
        engine.AppendTurn(thread.ThreadId, "A synthetic message", "A synthetic reply", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true)
        {
            ActiveThread = engine.GetThread(thread.ThreadId),
            IsRightPanelOpen = false,
            IsThreadDetailsOpen = true,
            ComposerText = "Unsent draft"
        };
        var window = new MainWindow { Width = 1600, Height = 760, DataContext = workspace };
        window.Show();
        try
        {
            Pump(240);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var details = window.FindControl<Border>("DetailsPane")!;
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            var turns = timeline.FindControl<ItemsControl>("TurnList")!;
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var input = composer.FindControl<TextBox>("MessageInput")!;

            var fullWidth = turns.Bounds.Width;
            Require(workspace.ShowInlineThreadDetails && details.IsEffectivelyVisible && details.Bounds.Width > 280 &&
                sidebar.IsEffectivelyVisible && Math.Abs(fullWidth - 736) < 1,
                "a wide native window keeps the capped chat column and an inline details card with the sidebar visible");
            AssertDisjoint(details, scroll, composer, window);

            window.Width = 1270;
            Pump(210);
            Require(workspace.ShowInlineThreadDetails && details.IsEffectivelyVisible &&
                turns.Bounds.Width < fullWidth - 2 && scroll.Bounds.Width > 640,
                "the inline card keeps a readable but narrower chat column when the native window shrinks");
            AssertDisjoint(details, scroll, composer, window);

            window.Width = 1170;
            Pump(210);
            Require(!workspace.ShowInlineThreadDetails && !details.IsEffectivelyVisible &&
                workspace.IsThreadDetailsOpen && scroll.IsEffectivelyVisible && input.IsEffectivelyVisible &&
                turns.Bounds.Width > 700,
                "below the inline threshold, the card yields its lane without forgetting its preference or clipping the composer");

            window.Width = 1600;
            Pump(210);
            Require(workspace.ShowInlineThreadDetails && details.IsEffectivelyVisible &&
                Math.Abs(turns.Bounds.Width - fullWidth) < 1 && input.Text == "Unsent draft" &&
                engine.GetThread(thread.ThreadId)!.Turns.Count == 1,
                "widening restores the preferred card without switching or sending the conversation");
        }
        finally { window.Close(); }
    }

    private static void AssertDisjoint(Control card, Control scroll, Control composer, Window window)
    {
        var cardStart = card.TranslatePoint(default, window)!.Value.X;
        var scrollEnd = scroll.TranslatePoint(new Point(scroll.Bounds.Width, 0), window)!.Value.X;
        var composerEnd = composer.TranslatePoint(new Point(composer.Bounds.Width, 0), window)!.Value.X;
        Require(scrollEnd <= cardStart + 1 && composerEnd <= cardStart + 1,
            "the timeline viewport and composer stay beside, not beneath, the inline card");
    }
}
