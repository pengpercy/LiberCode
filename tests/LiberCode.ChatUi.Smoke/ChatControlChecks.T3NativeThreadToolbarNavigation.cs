using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeThreadToolbarNavigation()
    {
        var seed = new InMemoryOrchestrationEngine();
        seed.CreateThread("navigation-fixture", "Fixture", "First synthesis", Selection);
        seed.CreateThread("navigation-fixture", "Fixture", "Second synthesis", Selection);
        seed.CreateThread("navigation-fixture", "Fixture", "Third synthesis", Selection);
        var workspace = new MainWindowViewModel(seed, staticPreview: true);
        var order = workspace.Threads.ToArray();
        Require(order.Length == 3, "the native navigation has exactly the synthetic conversation rows");
        workspace.ActiveThread = order[0];
        var window = new MainWindow { DataContext = workspace, Width = 1220, Height = 750 };
        window.Show();
        try
        {
            Pump(160);
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var input = composer.FindControl<TextBox>("MessageInput")!;
            var previous = Navigation("LeftIcon");
            var next = Navigation("RightIcon");
            Require(AutomationProperties.GetName(previous) is { Length: > 0 } backLabel &&
                AutomationProperties.GetName(next) is { Length: > 0 } nextLabel && backLabel != nextLabel,
                "the two actual native navigation controls expose distinct accessible names");

            Require(input.Focus(), "the synthetic native editor is focused before moving");
            input.Text = "Unsent first draft";
            Pump(60);
            Click(window, previous);
            Require(workspace.ActiveThread?.ThreadId == order[0].ThreadId && workspace.ComposerText == "Unsent first draft",
                "the previous navigation control does not wrap at the first conversation");

            NextTo(1);
            Require(workspace.ComposerText.Length == 0, "the next thread has its own independent draft");
            input.Text = "Unsent second draft";
            Pump(60);
            NextTo(2);
            Require(workspace.ComposerText.Length == 0, "the third thread receives no text from its neighbor");

            Require(input.Focus(), "composer focus is reacquired before native previous navigation");
            Click(window, previous);
            Require(workspace.ActiveThread?.ThreadId == order[1].ThreadId && workspace.ComposerText == "Unsent second draft",
                "the previous control restores the second conversation and its original draft");

            Require(input.Focus(), "the real editor owns the ordinary control key before the boundary check");
            window.KeyPress(Key.E, RawInputModifiers.Control, PhysicalKey.E, null);
            window.KeyRelease(Key.E, RawInputModifiers.Control, PhysicalKey.E, null);
            Pump(80);
            Require(workspace.ActiveThread?.ThreadId == order[1].ThreadId &&
                workspace.ComposerText == "Unsent second draft" &&
                order.All(thread => seed.GetThread(thread.ThreadId)!.Turns.Count == 0),
                "the browser-only custom chord is not installed and the test never dispatched a prompt");
        }
        finally { window.Close(); }

        Button Navigation(string icon) => window.FindControl<Grid>("LeadingToolbar")!.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && button.Content is SymbolIcon symbol && symbol.IconKey == icon);

        void NextTo(int index)
        {
            var composer = window.FindControl<Composer>("ChatComposer")!;
            Require(composer.FindControl<TextBox>("MessageInput")!.Focus(), "composer receives synthetic focus before native next");
            Click(window, Navigation("RightIcon"));
            Require(workspace.ActiveThread?.ThreadId == order[index].ThreadId,
                "the native next action moves one conversation in the existing list order");
        }
    }
}
