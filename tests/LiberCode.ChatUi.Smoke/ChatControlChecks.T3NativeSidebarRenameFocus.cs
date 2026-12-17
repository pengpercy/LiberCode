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
    internal static void T3NativeSidebarRenameFocus(bool activateWithSpace = false, bool submenuLevels = false, bool keyboardRequest = false, bool pointerDoubleClick = false)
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

            if (pointerDoubleClick)
            {
                var clicks = new List<int>();
                var requestVersion = typeof(MainWindowViewModel).GetField("_threadSelectionRequest",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                int SelectionRequests() => (int)requestVersion.GetValue(model)!;
                sidebar.AddHandler(InputElement.PointerPressedEvent, (_, press) =>
                {
                    if (press.Source is Avalonia.Visual source &&
                        source.FindAncestorOfType<Button>(includeSelf: true)?.DataContext is ThreadRow row &&
                        row.Thread.ThreadId == beta.ThreadId)
                        clicks.Add(press.ClickCount);
                }, RoutingStrategies.Tunnel, handledEventsToo: true);
                var before = SelectionRequests();
                var p = Center(Row(beta.ThreadId), window);
                window.MouseMove(p);
                window.MouseDown(p, MouseButton.Left);
                window.MouseUp(p, MouseButton.Left);
                Pump(28);
                Require(model.ActiveThread?.ThreadId == beta.ThreadId && clicks.SequenceEqual([1]),
                    "single pointer click opens the same title without starting a rename");
                var second = Row(beta.ThreadId);
                var title = ((Grid)second.Parent!).Children.OfType<TextBox>().Single();
                Require(!title.IsEffectivelyVisible, "the first click does not show the inline title editor");
                var secondPoint = Center(second, window);
                window.MouseMove(secondPoint);
                window.MouseDown(secondPoint, MouseButton.Left);
                window.MouseUp(secondPoint, MouseButton.Left);
                Require(clicks.SequenceEqual([1, 2]) && model.ActiveThread?.ThreadId == beta.ThreadId,
                    "Two real same-row clicks delivered native count 1 and 2 while the alternate conversation became active.");
                Console.WriteLine("W1077 native preflight: real same-row native counts 1 and 2 selected the alternate conversation.");
                Pump(260);
                second = Row(beta.ThreadId);
                title = ((Grid)second.Parent!).Children.OfType<TextBox>().Single();
                Require(title.IsEffectivelyVisible && title.IsKeyboardFocusWithin,
                    "W1077 red: the second native click starts inline rename without losing focus to the composer.");
                Require(SelectionRequests() == before + 1 && !message.IsKeyboardFocusWithin &&
                    title.Text == beta.Title && title.SelectionStart != title.SelectionEnd &&
                    model.Threads.All(thread => thread.Turns.Count == 0),
                    "the title remains selected after deferred frames, with just one guarded selection and no message send");
                Console.WriteLine("W1077 sidebar double-click: the exact alternate title keeps inline rename focus.");
                return;
            }

            // Open the other conversation by its real row. Process its visual
            // replacement, then use the actual native row menu rather than
            // pretending that LiberCode implements T3's double-click binding.
            Click(window, Row(beta.ThreadId), 28);
            Require(model.ActiveThread?.ThreadId == beta.ThreadId, "the native sidebar changed to the exact conversation");
            var button = Row(beta.ThreadId);
            if (submenuLevels || keyboardRequest)
                Require(button.Focus(), "the real invoking conversation row can receive keyboard focus");
            ContextRequestedEventArgs? request = null;
            if (keyboardRequest)
            {
                window.MouseMove(new Avalonia.Point(850, 580));
                request = new ContextRequestedEventArgs { RoutedEvent = InputElement.ContextRequestedEvent };
                button.RaiseEvent(request);
            }
            else
            {
                var center = Center(button, window);
                window.MouseMove(center);
                window.MouseDown(center, MouseButton.Right);
                window.MouseUp(center, MouseButton.Right);
            }
            Pump(80);
            var menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>().Single(menu => menu.IsOpen);
            if (keyboardRequest)
            {
                Require(request?.Handled == true && menu.Placement == PlacementMode.Bottom,
                    "keyboard-invoked conversation menu is anchored to the row instead of the pointer");
                var first = menu.Items.OfType<MenuItem>().First(item => item.IsEffectivelyEnabled);
                Require(first.IsFocused, "keyboard-invoked conversation menu focuses its first enabled item");
                Press(first, Key.Escape, PhysicalKey.Escape);
                Require(!menu.IsOpen && button.IsFocused && model.ActiveThread?.ThreadId == beta.ThreadId &&
                    model.Threads.All(thread => thread.Turns.Count == 0) && model.ComposerText.Length == 0,
                    "closing the keyboard-opened conversation menu returns focus without invoking an action");
                return;
            }
            if (submenuLevels)
            {
                var copy = menu.Items.OfType<MenuItem>()
                    .Single(item => item.Header is string label && label is "复制" or "Copy");
                var path = copy.Items.OfType<MenuItem>()
                    .Single(item => item.Header is string label && label is "路径" or "Path");
                var unexpectedActivations = 0;
                path.Click += (_, _) => unexpectedActivations++;
                Require(copy.Focus(), "the real sidebar Copy submenu can be focused");
                Press(copy, Key.Right, PhysicalKey.ArrowRight);
                Require(copy.IsSubMenuOpen && path.IsFocused, "Right opens the sidebar submenu and focuses its first action");
                Press(path, Key.Left, PhysicalKey.ArrowLeft);
                Require(menu.IsOpen && !copy.IsSubMenuOpen && copy.IsFocused,
                    "Left closes just one sidebar submenu and returns its focus");
                Press(copy, Key.Enter, PhysicalKey.Enter);
                Require(copy.IsSubMenuOpen && path.IsFocused, "Enter opens the sidebar submenu and focuses its first action");
                Press(path, Key.Escape, PhysicalKey.Escape);
                Require(menu.IsOpen && !copy.IsSubMenuOpen && copy.IsFocused,
                    "Escape returns to the immediate sidebar menu parent");
                Press(copy, Key.Escape, PhysicalKey.Escape);
                Require(!menu.IsOpen && button.IsFocused && unexpectedActivations == 0,
                    "a second Escape restores the invoking conversation row without executing a command");
                return;
            }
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

        void Press(MenuItem item, Key key, PhysicalKey physical)
        {
            var host = TopLevel.GetTopLevel(item)
                ?? throw new InvalidOperationException("The real sidebar popup has no input host.");
            host.KeyPress(key, RawInputModifiers.None, physical, null);
            host.KeyRelease(key, RawInputModifiers.None, physical, null);
            Pump(145);
        }

        Button Row(string threadId) => sidebar.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == threadId);
    }
}
