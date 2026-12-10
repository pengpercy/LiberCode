using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeSidebarRenameFocus(bool activateWithSpace = false)
    {
        var seed = new InMemoryOrchestrationEngine();
        var alpha = seed.CreateThread("rename-focus-fixture", "Fixture", "Alpha fixture", Selection);
        var beta = alpha with { ThreadId = "rename-focus-beta", Title = "Beta fixture" };
        var engine = new InMemoryOrchestrationEngine([alpha, beta]);
        var model = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = alpha };
        var sidebar = new WorkspaceSidebar { DataContext = model };
        var composer = new Composer { DataContext = model };
        Grid.SetColumn(composer, 1);
        var window = new Window
        {
            Width = 1000, Height = 700,
            Content = new Grid { ColumnDefinitions = new("325,*"), Children = { sidebar, composer } }
        };
        window.Show();
        try
        {
            Pump(150);
            var message = composer.FindControl<TextBox>("MessageInput")!;
            Require(message.Focus() && message.IsKeyboardFocusWithin,
                "the existing composer is focused explicitly before native navigation");

            // Open the other conversation by its real row. Process its visual
            // replacement, then use the actual native row menu rather than
            // pretending that LiberCode implements T3's double-click binding.
            Click(window, Row(beta.ThreadId), 28);
            Require(model.ActiveThread?.ThreadId == beta.ThreadId, "the native sidebar changed to the exact conversation");
            var button = Row(beta.ThreadId);
            var center = Center(button, window);
            window.MouseMove(center);
            window.MouseDown(center, MouseButton.Right);
            window.MouseUp(center, MouseButton.Right);
            Pump(32);
            var menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>().Single(menu => menu.IsOpen);
            var rename = menu.Items.OfType<MenuItem>()
                .Single(item => item.Header is string label && label is "重命名" or "Rename");
            Require(rename.IsEnabled, "the actual sidebar popup exposes the rename action");
            if (activateWithSpace)
            {
                var activations = 0;
                rename.Click += (_, _) => activations++;
                Require(rename.Focus(), "the real sidebar menu has a focusable Rename action");
                Pump(60);
                var host = TopLevel.GetTopLevel(rename)
                    ?? throw new InvalidOperationException("The real sidebar popup has no input host.");
                host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                Pump(145);
                Require(!menu.IsOpen && activations == 1,
                    "Space activates the actual focused sidebar action and closes its menu exactly once");
            }
            else
            {
                menu.Close();
                rename.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }

            var input = ((Grid)button.Parent!).Children.OfType<TextBox>().Single();
            Pump(220);
            Require(input.IsEffectivelyVisible && input.IsKeyboardFocusWithin && !message.IsKeyboardFocusWithin &&
                input.Text == beta.Title && model.ActiveThread?.ThreadId == beta.ThreadId,
                "the next native frames leave the real rename input visible and focused without redirecting to the composer");

            model.MarkUnread(alpha);
            Pump(100);
            Require(ReferenceEquals(button, Row(beta.ThreadId)) && input.IsKeyboardFocusWithin &&
                model.Threads.All(thread => thread.Turns.Count == 0) && model.ComposerText.Length == 0,
                "an unrelated sidebar update does not remount the rename editor or submit a message");
        }
        finally { window.Close(); }

        Button Row(string threadId) => sidebar.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == threadId);
    }
}
