using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen desktop preview/Manager.test.ts:785, native focused URL field slice only.
    internal static void NativePreviewAddressShortcut()
    {
        const string draft = "Leave the composer alone";
        const string previous = "http://localhost:5173/previous";
        const string editing = "localhost:5173/unsaved?mode=compact#review";
        const string replacement = "localhost:5173/revised";
        var root = Directory.CreateTempSubdirectory("preview-address-key-");
        try
        {
            var database = Path.Combine(root.FullName, "preview.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:preview-key", root.CreateSubdirectory("local").FullName);
            var thread = store.CreateThread("preview-key", "Fixture", "Preview keyboard", Selection);
            store.WriteComposerDraft(thread.ThreadId, draft);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            var window = new MainWindow { Width = 1350, Height = 800, DataContext = vm };
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            var launches = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, launches.Add);
            window.Show();
            window.Activate();
            try
            {
                vm.SelectInspectorTabCommand.Execute("Preview");
                var panel = window.FindControl<RightPanelTabs>("Inspector")!;
                var address = panel.FindControl<TextBox>("InspectorPreviewAddress")!;
                var validate = panel.FindControl<Button>("ValidateInspectorPreviewAddressButton")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Headless clipboard unavailable.");
                Pump(340);
                Require(window.IsActive && vm.Providers.Count == 0 && address.IsEffectivelyVisible && editor.Text == draft,
                    "an offline conversation mounts Preview beside its unsent composer");
                // Validate only the address text. Never press Load, Discover, or start a terminal.
                address.Text = previous;
                Pump(50);
                Click(window, validate);
                Require(vm.DisplayedPreviewAddress == previous && address.Focus(), "the previous address is validated locally");
                address.SelectAll();
                window.KeyTextInput(editing);
                Pump(60);
                Require(vm.PreviewAddress == editing && validate.Focus() && validate.IsFocused,
                    "an unvalidated address draft exists while a different Preview control owns focus");
                var previewWork = false;
                vm.PropertyChanged += (_, _) => previewWork |= vm.LocalPreviewBusy || vm.LocalPreviewFeedback != "" ||
                    vm.LocalPreviewPorts.Count > 0 || vm.DisplayedPreviewAddress != previous;
                var visits = 0;
                address.GotFocus += (_, _) => visits++;
                Down();
                Pump(70);
                Require(address.IsFocused && address.SelectedText == editing && visits == 1,
                    "Mod+L in Preview focuses and selects its current address draft");
                Collapse();
                Down();
                Pump(45);
                Require(address.IsFocused && address.SelectionStart == 3 && address.SelectionEnd == 3 && visits == 1,
                    "a held key does not refocus or overwrite a newer caret");
                Up();
                Press();
                Require(address.SelectedText == editing, "releasing the key rearms address selection");
                clipboard.SetTextAsync("not copied").GetAwaiter().GetResult();
                Edit(Key.C, PhysicalKey.C, "c");
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == editing,
                    "native Copy receives the selected draft, not the previously validated address");
                clipboard.SetTextAsync(replacement).GetAwaiter().GetResult();
                Edit(Key.V, PhysicalKey.V, "v");
                Require(address.IsFocused && address.Text == replacement && vm.PreviewAddress == replacement &&
                    vm.DisplayedPreviewAddress == previous, "one native Paste replaces only the unvalidated preview draft");

                Collapse();
                var presenter = address.GetVisualDescendants().OfType<TextPresenter>().Single();
                presenter.PreeditText = "未上屏";
                try
                {
                    Press();
                    Require(address.IsFocused && address.SelectionStart == address.SelectionEnd && address.Text == replacement,
                        "a composing address does not surrender its selection to the preview shortcut");
                }
                finally { presenter.PreeditText = ""; }
                Require(validate.Focus(), "the preview toolbar owns input again");
                Press(RawInputModifiers.Alt);
                Require(validate.IsFocused, "an extra modifier does not move focus");
                vm.OpenAddProjectCommand.Execute(null);
                Pump(140);
                var overlay = window.GetVisualDescendants().OfType<WorkspaceFlyout>().Single(f => f.IsEffectivelyVisible);
                var source = overlay.FindControl<TextBox>("ProjectSourceField")!;
                Require(vm.IsAddProjectOpen && source.Focus(), "the actual project overlay owns its search field");
                Press();
                Require(vm.IsAddProjectOpen && source.IsFocused && !address.IsFocused, "modal editing keeps keyboard ownership");
                vm.CloseOverlayCommand.Execute(null);
                Pump(130);
                Require(editor.Focus(), "the composer is visible alongside Preview");
                editor.SelectionStart = 0;
                editor.SelectionEnd = 5;
                Press();
                Require(editor.IsFocused && editor.SelectedText == "Leave" && address.Text == replacement,
                    "a visible but unfocused preview does not take the composer's selection");
                vm.ToggleRightPanelCommand.Execute(null);
                Pump(300);
                Press();
                Require(!vm.IsRightPanelOpen && !address.IsEffectivelyVisible && editor.IsFocused,
                    "the chord cannot reopen a hidden Preview");

                vm.SelectInspectorTabCommand.Execute("Preview");
                Pump(310);
                vm.Settings.OpenPage("Keybindings");
                var alternate = vm.Settings.SelectedPage!.Cards.SelectMany(c => c.Rows)
                    .Single(row => row.Name == "模型选择器备用快捷键");
                alternate.Value = "mod+l";
                Require(store.ReadSetting("keybindings:modelPicker.toggle.alternate") == "mod+l" && validate.Focus(),
                    "the existing saved picker chord can own Mod+L");
                Require(address.Focus(), "the visible address editor owns input with the alternate chord enabled");
                Collapse();
                presenter = address.GetVisualDescendants().OfType<TextPresenter>().Single();
                Key? delivered = null;
                address.AddHandler(InputElement.KeyDownEvent, (_, args) =>
                {
                    if (!args.Handled && args.PhysicalKey == PhysicalKey.L) delivered = args.Key;
                }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
                presenter.PreeditText = "未上屏";
                try
                {
                    // No layout symbol: a global shortcut would fall back to physical L.
                    foreach (var processed in new[] { Key.ImeProcessed, Key.DeadCharProcessed })
                    {
                        delivered = null;
                        window.KeyPress(processed, mod, PhysicalKey.L, null);
                        window.KeyRelease(processed, mod, PhysicalKey.L, null);
                        Pump(65);
                        Require(delivered == processed && address.IsFocused && address.Text == replacement &&
                            address.SelectionStart == 3 && address.SelectionEnd == 3 && !vm.IsModelPickerOpen &&
                            !composer.FindControl<Popup>("ModelPopup")!.IsOpen,
                            $"{processed} on physical Mod+L reaches the composing address unhandled, not the picker");
                    }
                }
                finally { presenter.PreeditText = ""; }
                address.SelectAll();
                window.KeyTextInput(editing);
                Pump(60);
                Require(address.IsFocused && vm.PreviewAddress == editing && !vm.IsModelPickerOpen,
                    "ordinary address editing resumes after preedit with the picker chord still configured");
                address.SelectAll();
                window.KeyTextInput(replacement);
                Pump(60);
                Require(vm.PreviewAddress == replacement && validate.Focus(), "the Preview toolbar regains focus");
                Press();
                Pump(150);
                Require(vm.IsModelPickerOpen && composer.FindControl<Popup>("ModelPopup")!.IsOpen && !address.IsFocused,
                    "the global picker binding wins before local Preview handling");
                using var witness = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                Require(!previewWork && launches.Count == 0 && vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft && editor.Text == draft &&
                    witness.ReadComposerDraft(thread.ThreadId) == draft && witness.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                    vm.DisplayedPreviewAddress == previous && vm.PreviewAddress == replacement && !vm.LocalPreviewBusy &&
                    vm.LocalPreviewPorts.Count == 0 && vm.LocalPreviewText == "" && vm.LocalPreviewImage is null &&
                    vm.LocalPreviewFeedback == "" && vm.Terminals.Count == 0,
                    "no validation, discovery, load, terminal, send, or composer draft mutation");
                Console.WriteLine("Native Preview Mod+L: focused draft selected once, clipboard local, IME, modal and picker ownership preserved.");

                void Collapse() => address.CaretIndex = address.SelectionStart = address.SelectionEnd = 3;
                void Down(RawInputModifiers extra = 0) => window.KeyPress(Key.L, mod | extra, PhysicalKey.L, "l");
                void Up(RawInputModifiers extra = 0) => window.KeyRelease(Key.L, mod | extra, PhysicalKey.L, "l");
                void Press(RawInputModifiers extra = 0) { Down(extra); Up(extra); Pump(65); }
                void Edit(Key key, PhysicalKey physical, string symbol)
                {
                    window.KeyPress(key, mod, physical, symbol);
                    window.KeyRelease(key, mod, physical, symbol);
                    Pump(80);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
