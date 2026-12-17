using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerUsageShortcut()
    {
        Visit(enabled: false);
        Visit(enabled: true);

        static void Visit(bool enabled)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            const string project = "lc-usage-shortcut";
            const string setting = "keybindings:usage.open";
            const string word = "word";
            var root = Directory.CreateTempSubdirectory("lc-native-usage-shortcut-");
            try
            {
                var db = Path.Combine(root.FullName, "fixture.db");
                using var store = new SqliteOrchestrationEngine(db);
                store.WriteSetting("project.location:" + project, root.FullName);
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                if (enabled) store.WriteSetting(setting, "mod+e");
                var thread = store.CreateThread(project, "Fixture", "Literal selected draft", Selection);
                store.WriteComposerDraft(thread.ThreadId, word);
                var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var opened = 0;
                var usageSelections = 0;
                vm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(MainWindowViewModel.IsSettingsOpen) && vm.IsSettingsOpen) opened++;
                };
                vm.Settings.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(SettingsViewModel.SelectedPage) && vm.Settings.SelectedPage?.Name == "Usage")
                        usageSelections++;
                };
                var main = new MainWindow { Width = 1200, Height = 820, DataContext = vm };
                main.Show();
                main.Activate();
                try
                {
                    var input = main.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                    WaitFor(() => main.IsActive && input.IsEffectivelyVisible && input.IsEffectivelyEnabled &&
                        input.Bounds.Width > 0 && input.Bounds.Height > 0 && input.Text == word &&
                        vm.ActiveThread?.ThreadId == thread.ThreadId && !vm.IsSettingsOpen,
                        "actual foreground main composer owns the exact literal and durable draft");
                    var point = Center(input, main);
                    Require(main.InputHitTest(point) is Visual hit &&
                        (ReferenceEquals(hit, input) || input.IsVisualAncestorOf(hit)),
                        "native pointer targets the actual message editor");
                    main.MouseMove(point);
                    main.MouseDown(point, MouseButton.Left);
                    main.MouseUp(point, MouseButton.Left);
                    WaitFor(() => input.IsFocused, "actual message editor owns keyboard focus after the physical click");
                    var select = Application.Current!.PlatformSettings!.HotkeyConfiguration.SelectAll.First(key => key.Key == Key.A);
                    var selectModifier = select.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    main.KeyPress(Key.A, selectModifier, PhysicalKey.A, null);
                    main.KeyRelease(Key.A, selectModifier, PhysicalKey.A, null);
                    using var fresh = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                    WaitFor(() => input.IsFocused && input.SelectedText == word && fresh.ReadComposerDraft(thread.ThreadId) == word,
                        "the actual platform selection gesture selected the entire authored literal word before testing Mod+E");
                    Require(fresh.ReadSetting(setting) == (enabled ? "mod+e" : null) && SettingsWindows().Length == 0 &&
                        opened == 0 && usageSelections == 0, "the actual opt-in value and unopened settings are independently observed");

                    if (enabled)
                        Console.WriteLine("W1105 native preflight: opt-in mod+e, actual focused Composer with literal word selected and unchanged durable draft.");
                    var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    main.KeyPress(Key.E, primary, PhysicalKey.E, null);
                    main.KeyRelease(Key.E, primary, PhysicalKey.E, null);
                    if (!enabled)
                    {
                        Pump(160);
                        Require(SettingsWindows().Length == 0 && opened == 0 && usageSelections == 0 && input.IsFocused &&
                            input.SelectedText == word && !vm.IsSettingsOpen,
                            "missing binding leaves the actual main editor and its selection alone");
                    }
                    else
                    {
                        WaitFor(() => SettingsWindows() is { Length: 1 } windows && windows[0].IsEffectivelyVisible &&
                            ReferenceEquals(windows[0].DataContext, vm.Settings) && vm.Settings.SelectedPage?.Name == "Usage" &&
                            windows[0].GetVisualDescendants().OfType<AccountUsageSettingsView>().Any(view => view.IsEffectivelyVisible),
                            "W1105 red: configured physical Mod+E must open the real owned Settings Usage page from the selected Composer.");
                        Pump(160);
                        Require(SettingsWindows().Length == 1 && opened == 1 && usageSelections == 1,
                            "one physical chord opens exactly one actual owned settings window and usage-page visit");
                        SettingsWindows().Single().Close();
                        WaitFor(() => !vm.IsSettingsOpen && input.IsFocused,
                            "closing the actual Settings returns focus to the original main control");
                        Console.WriteLine("W1105 native composer Usage shortcut: one real Settings Usage visit, original word preserved; missing binding does not capture.");
                    }
                    Require((input.Text ?? "") == word && vm.ComposerText == word && fresh.ReadComposerDraft(thread.ThreadId) == word &&
                        vm.ActiveThread?.ThreadId == thread.ThreadId && fresh.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                        fresh.ReadComposerQueue().Count == 0, "the usage shortcut does not format, clear, queue or send the original literal draft");

                    SettingsWindow[] SettingsWindows() => main.OwnedWindows.OfType<SettingsWindow>().Where(owned => owned.IsVisible).ToArray();
                }
                finally
                {
                    foreach (var child in main.OwnedWindows.ToArray()) child.Close();
                    main.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
                }
            }
            finally { root.Delete(recursive: true); }
        }
    }
}
