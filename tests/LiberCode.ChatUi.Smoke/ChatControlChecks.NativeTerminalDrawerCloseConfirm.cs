using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTerminalDrawerCloseConfirm()
    {
        // Frozen terminalCloseConfirm.test.ts:41: enabled Cancel and disabled
        // bypass. The native surface under test is only the single bottom toolbar.
        const string preference = "client.terminal.confirmDrawerClose";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var scratch = Directory.CreateTempSubdirectory("libercode-terminal-close-confirm-");
        try
        {
            Run(reopened: false);
            Run(reopened: true);

            void Run(bool reopened)
            {
                var persisted = reopened ? "false" : null;
                using var store = new SqliteOrchestrationEngine(Path.Combine(scratch.FullName, "terminal-close.db"));
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                store.WriteSetting("project.location:fixture", scratch.FullName);
                var thread = store.CreateThread("fixture", "Fixture", "Terminal close", Selection);
                var workspace = new MainWindowViewModel(store)
                {
                    ActiveThread = thread, IsRightPanelOpen = false, IsTerminalOpen = true
                };
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
                using var target = RegisterDrawerEntryTab(workspace, "inert-original");
                var window = new MainWindow { Width = 1240, Height = 850, DataContext = workspace };
                try
                {
                    window.Show();
                    window.Activate();
                    var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
                    var close = drawer.FindControl<Button>("TerminalCloseButton")!;
                    var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                    WaitFor(() => window.IsActive && close.IsEffectivelyVisible && close.IsEffectivelyEnabled &&
                        canvas.IsEffectivelyVisible && ReferenceEquals(canvas.Session, target) &&
                        workspace.ActiveThread?.ThreadId == thread.ThreadId && workspace.Terminals.Count == 1,
                        "the real mounted single drawer owns exactly one inert terminal and its toolbar");
                    Require(target.WorkingDirectory is null && store.ReadSetting(preference) == persisted,
                        "fixture uses a display-only tab and the exact stored preference, never a real terminal");

                    if (persisted == "false")
                    {
                        Hit(window, close);
                        WaitFor(() => !workspace.Terminals.Contains(target), "physical Close bypasses confirmation when saved false");
                        Require(!window.OwnedWindows.Any(dialog => dialog.IsVisible) && !workspace.IsTerminalOpen,
                            "disabled preference keeps the original immediate close behavior");
                        return;
                    }

                    var prompt = Open("native terminal drawer close confirmation red: real toolbar Close with default preference opens confirmation without consuming the exact inert tab");
                    Hit(prompt, prompt.GetVisualDescendants().OfType<Button>().Single(button => button.IsCancel));
                    WaitFor(() => !prompt.IsVisible && window.IsActive && StillOwns(),
                        "physical cancellation leaves the one exact tab and visible route untouched");

                    prompt = Open("the same live terminal may be prompted again after cancellation");
                    using var replacement = RegisterDrawerEntryTab(workspace, "inert-replacement");
                    WaitFor(() => ReferenceEquals(canvas.Session, replacement), "the mounted canvas genuinely rebinds while the modal is open");
                    Hit(prompt, Accept(prompt));
                    WaitFor(() => !prompt.IsVisible && window.IsActive, "the stale visible dialog is dismissed");
                    Require(workspace.Terminals.Contains(target) && workspace.Terminals.Contains(replacement) &&
                            ReferenceEquals(workspace.ActiveTerminal, replacement) && ReferenceEquals(canvas.Session, replacement),
                        "approval with a stale terminal cannot consume either the original or replacement");

                    workspace.ActiveTerminal = target;
                    workspace.Terminals.Remove(replacement);
                    WaitFor(() => StillOwns(), "the exact original terminal is intentionally mounted again");
                    prompt = Open("a fresh owner can request its own confirmation");
                    drawer.IsVisible = false;
                    Pump(60);
                    drawer.IsVisible = true;
                    WaitFor(() => StillOwns(), "the drawer returned from a genuinely hidden owner visit");
                    Hit(prompt, Accept(prompt));
                    WaitFor(() => !prompt.IsVisible && window.IsActive && StillOwns(),
                        "an approval from the previous visible owner visit cannot close a reappeared drawer");

                    prompt = Open("current owner may perform explicitly confirmed terminal close");
                    Hit(prompt, Accept(prompt));
                    WaitFor(() => !prompt.IsVisible && !workspace.Terminals.Contains(target) && !workspace.IsTerminalOpen,
                        "matching physical approval closes exactly the consented terminal once");
                    Require(store.ReadSetting(preference) is null && store.GetThread(thread.ThreadId)?.Turns.Count == 0,
                        "terminal close does not rewrite preference or launch a conversation action");

                    workspace.Settings.OpenPage("Chat");
                    var settings = new SettingsWindow { Width = 1050, Height = 900, DataContext = workspace.Settings };
                    try
                    {
                        settings.Show(window);
                        settings.Activate();
                        CheckBox? option = null;
                        WaitFor(() => settings.IsActive &&
                            (option = settings.GetVisualDescendants().OfType<CheckBox>().SingleOrDefault(control =>
                                control.Name == "ConfirmTerminalDrawerCloseOption" && control.IsEffectivelyVisible))
                                is { IsEnabled: true, IsChecked: true },
                            "the actual Chat settings mounts the default-on bottom drawer confirmation checkbox");
                        var checkbox = option!;
                        checkbox.BringIntoView();
                        Pump(70);
                        Hit(settings, checkbox);
                        WaitFor(() => checkbox.IsChecked == false && store.ReadSetting(preference) == "false",
                            "a physical settings click persists opt-out for the next drawer visit");
                    }
                    finally { settings.Close(); }

                    bool StillOwns() => workspace.Terminals.Contains(target) && workspace.IsTerminalOpen &&
                        ReferenceEquals(workspace.ActiveTerminal, target) && ReferenceEquals(canvas.Session, target) &&
                        drawer.IsEffectivelyVisible;

                    Window Open(string marker)
                    {
                        Hit(window, close);
                        Window? found = null;
                        WaitFor(() => StillOwns() && (found = window.OwnedWindows.SingleOrDefault(dialog => dialog.IsVisible)) is not null,
                            marker);
                        return found!;
                    }
                }
                finally
                {
                    foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close();
                    window.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
                }
            }
        }
        finally { scratch.Delete(recursive: true); }

        static Button Accept(Window prompt) => prompt.GetVisualDescendants().OfType<Button>()
            .Single(button => button.Classes.Contains("primary") && button.IsEffectivelyVisible);

        static void Hit(Window window, Button button)
        {
            WaitFor(() => button.IsEffectivelyVisible && button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                window.InputHitTest(Center(button, window)) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                "the actual button owns the mounted pointer hit");
            Click(window, button);
        }
    }
}
