using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteHeldShortcut()
    {
        // Headless emits two raw downs and one up. This is not OS physical autorepeat.
        Run(configured: false);
        Run(configured: true);
        Console.WriteLine("W1158 native palette accepted: held opening keys stay open, and owner close or workspace detach retires the actual palette.");

        static void Run(bool configured)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            const string draft = "The original draft has not been sent.";
            var fixture = Directory.CreateTempSubdirectory("lc-palette-held-shortcut-");
            try
            {
                using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "desktop.db"));
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                if (configured) store.WriteSetting("keybindings:commandPalette.toggle", "mod+k");
                var checkout = fixture.CreateSubdirectory("project");
                store.WriteSetting("project.location:held-palette-fixture", checkout.FullName);
                var active = store.CreateThread("held-palette-fixture", "Fixture", "Held shortcut owner", Selection);
                store.WriteComposerDraft(active.ThreadId, draft);
                var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(active.ThreadId) };
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var main = new MainWindow { DataContext = vm, Width = 1250, Height = 820 };
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                var modifiers = configured ? mod : mod | RawInputModifiers.Shift;
                var key = configured ? Key.K : Key.P;
                var physical = configured ? PhysicalKey.K : PhysicalKey.P;
                var symbol = configured ? "K" : "P";
                main.Show();
                main.Activate();
                try
                {
                    var sidebar = main.FindControl<WorkspaceSidebar>("Sidebar")!;
                    var outside = sidebar.FindControl<Button>("SidebarPullRequestsButton")!;
                    var input = main.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                    WaitFor(() => main.IsActive && outside.IsEffectivelyVisible && outside.IsEffectivelyEnabled &&
                        input.Text == draft, "owner starts on its existing unsent native conversation");
                    Require(outside.Focus() && outside.IsFocused && !input.IsFocused, "the exact shortcut originates outside an editable control");
                    var route = vm.ActiveRightPanelTab;
                    var originalFile = vm.ActiveInspectorFile;
                    var locations = store.ReadProjectLocations().OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();

                    main.KeyPress(key, modifiers, physical, symbol);
                    Window? popup = null;
                    WaitFor(() => (popup = CurrentPopup()) is not null &&
                        popup.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "PaletteSearchBox" && box.IsFocused),
                        "one raw opening down mounts the actual native palette with keyboard focus");
                    Require(vm.ActiveThread?.ThreadId == active.ThreadId && input.Text == draft && !vm.IsProjectDraftOpen,
                        "the opening shortcut did not change the original route or draft");
                    if (!configured)
                        Console.WriteLine("W1158 native preflight: opening default keydown mounted the real owner palette before any key release.");

                    var owner = popup!;
                    var beforeClose = 0;
                    owner.Closed += (_, _) => beforeClose++;
                    var repeats = 0;
                    KeyEventArgs? routedRepeat = null;
                    KeyEventArgs? handledBubble = null;
                    owner.AddHandler(InputElement.KeyDownEvent, (_, args) =>
                    {
                        if (args.Key != key) return;
                        repeats++;
                        routedRepeat = args;
                    }, RoutingStrategies.Tunnel, handledEventsToo: true);
                    owner.AddHandler(InputElement.KeyDownEvent, (_, args) =>
                    {
                        if (args.Key == key && args.Handled) handledBubble = args;
                    }, RoutingStrategies.Bubble, handledEventsToo: true);
                    // The tunnel observer may run before a later handler at
                    // the same Window. Inspect the same routed event afterward.
                    bool RepeatWasHandled() => routedRepeat is { } evt &&
                        (evt.Handled || ReferenceEquals(evt, handledBubble));
                    // Exactly the same physical key and modifiers, before any key-up.
                    owner.KeyPress(key, modifiers, physical, symbol);
                    Pump(125);

                    if (!configured)
                        Console.WriteLine($"W1158 observed held key: repeat events={repeats}, handled={RepeatWasHandled()}, visible={owner.IsVisible}, closes={beforeClose}.");
                    if (!configured && !owner.IsVisible && !ReferenceEquals(CurrentPopup(), owner) && beforeClose == 1)
                        Console.WriteLine("W1158 native old outcome: a synthetic release-free repeat retired the actual popup.");
                    Require(repeats == 1 && RepeatWasHandled() && owner.IsVisible && ReferenceEquals(CurrentPopup(), owner) && beforeClose == 0,
                        "W1158 red: held opening shortcut repeat must be handled without closing or replacing the native palette.");
                    CheckUnchanged();
                    if (!configured)
                    {
                        // Shift can be released before the still-held P. This
                        // repeat must not be reinterpreted as the Files chord.
                        owner.KeyPress(key, mod, physical, "p");
                        Pump(100);
                        Require(repeats == 2 && RepeatWasHandled() && ReferenceEquals(CurrentPopup(), owner) &&
                            !owner.GetVisualDescendants().OfType<Button>().Any(b =>
                                b.Name == "PaletteAddProjectMode" && b.IsEffectivelyVisible),
                            "a repeat with changed modifiers cannot switch to a different palette mode");
                    }

                    owner.KeyRelease(key, modifiers, physical, symbol);
                    Pump(80);
                    Require(owner.IsVisible && ReferenceEquals(CurrentPopup(), owner) && beforeClose == 0,
                        "the matching raw key-up itself does not dispatch or close the palette");

                    if (configured)
                    {
                        main.DataContext = null;
                        WaitFor(() => !owner.IsVisible && main.IsVisible && beforeClose == 1,
                            "detaching the actual workspace retires its palette without closing the main window");
                    }
                    else
                    {
                        main.Close();
                        WaitFor(() => !owner.IsVisible && !main.IsVisible && beforeClose == 1,
                            "closing the actual owner retires its held-key palette exactly once without a result");
                    }
                    Require(store.ReadComposerDraft(active.ThreadId) == draft && store.ReadComposerQueue().Count == 0 &&
                        store.ListThreads().Count == 1 && store.GetThread(active.ThreadId)!.Turns.Count == 0 &&
                        store.ReadProjectLocations().OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(locations),
                        "owner teardown registered no project, sent no message and preserved the durable draft");

                    Window? CurrentPopup() => main.OwnedWindows.SingleOrDefault(window => window.IsVisible &&
                        window.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "PaletteSearchBox"));
                    void CheckUnchanged() => Require(vm.ActiveThread?.ThreadId == active.ThreadId && !vm.IsProjectDraftOpen &&
                        !vm.IsAddProjectOpen && vm.ActiveRightPanelTab == route && ReferenceEquals(vm.ActiveInspectorFile, originalFile) &&
                        input.Text == draft && store.ReadComposerDraft(active.ThreadId) == draft && store.ReadComposerQueue().Count == 0,
                        "a held repeat changes neither route, preview, current draft nor queue");
                }
                finally
                {
                    foreach (var popup in main.OwnedWindows.ToArray()) popup.Close();
                    if (main.IsVisible) main.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
                }
            }
            finally { fixture.Delete(recursive: true); }
        }
    }
}
