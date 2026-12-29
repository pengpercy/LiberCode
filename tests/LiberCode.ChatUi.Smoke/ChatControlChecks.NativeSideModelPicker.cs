using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeConfiguredSideModelPicker() => NativeSideModelPicker(configured: true);

    internal static void NativeSideModelPicker(bool configured = false)
    {
        // Frozen useChatShortcuts.browser.test.tsx:208: the side composer owns
        // its picker shortcut and never routes a stop to the parent.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string mainDraft = "keep the main draft";
        const string replyDraft = "keep the unsent side reply";
        var fixture = Directory.CreateTempSubdirectory("lc-side-model-");
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", fixture.CreateSubdirectory("empty").FullName);
            var database = Path.Combine(fixture.FullName, "settings.db");
            using var seed = new SqliteOrchestrationEngine(database);
            const string bindingKey = "keybindings:modelPicker.toggle";
            const string customBinding = "mod+shift+j";
            var modelKey = configured ? Key.J : Key.M;
            var modelPhysicalKey = configured ? PhysicalKey.J : PhysicalKey.M;
            var modelSymbol = configured ? "J" : "M";
            if (configured)
            {
                seed.WriteSetting(bindingKey, customBinding);
                seed.WriteSetting("keybindings:modelPicker.toggle.alternate", "off");
            }
            var original = new ModelSelection("fixture-side", ProviderDriverKind.Codex, "test-a", "low");
            var changed = original with { ModelId = "test-b", Effort = "high" };
            var instance = new ProviderInstanceInfo(original.InstanceId, original.Driver, "Inert model catalog", "", true, true,
                [new("test-a", "Test A", original.Driver, ["low", "high"], "low"),
                 new("test-b", "Test B", original.Driver, ["low", "high"], "low")],
                new ProviderConfiguration(BinaryPath: Path.Combine(fixture.FullName, "not-a-provider")));
            seed.WriteSetting("project.location:fixture", fixture.CreateSubdirectory("checkout").FullName);
            seed.WriteSetting("providers.configured",
                JsonSerializer.Serialize(new List<ProviderInstanceInfo> { instance }, LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            var parent = seed.CreateThread("fixture", "Fixture", "Parent", original);
            var child = seed.CreateLocalSideChat(parent.ThreadId, parent.ProjectId, "Side", original,
                parent.RuntimeMode, parent.InteractionMode)!;
            seed.WriteComposerDraft(parent.ThreadId, mainDraft);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var vm = new MainWindowViewModel(seed);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(instance) }]);
            vm.ActiveThread = vm.Threads.Single(t => t.ThreadId == parent.ThreadId);

            var stops = 0;
            var stop = vm.StopPreviewTurnCommand;
            var inertStop = new RelayCommand<ComposerStopTarget?>(_ => stops++);
            typeof(MainWindowViewModel).GetFields(hidden).Single(field => ReferenceEquals(field.GetValue(vm), stop)).SetValue(vm, inertStop);
            Require(ReferenceEquals(vm.StopPreviewTurnCommand, inertStop), "the main stop command is inert and observable");
            var window = new MainWindow { Width = 1360, Height = 810, DataContext = vm };
            window.Show();
            window.Activate();
            try
            {
                vm.OpenRelatedThreadCommand.Execute(vm.Threads.Single(t => t.ThreadId == child.ThreadId));
                var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                var side = inspector.FindControl<TextBox>("SideReplyInput")!;
                var main = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                WaitFor(() => window.IsActive && side.IsEffectivelyVisible && main.IsEffectivelyVisible &&
                    vm.IsSideThreadTab && vm.SideThread?.ThreadId == child.ThreadId && main.Text == mainDraft, "mount the real parent and side editors");
                if (configured)
                {
                    Require(peer.ReadSetting(bindingKey) == customBinding, "the configured native chord is already persisted before opening the side editor");
                    var sideToolbar = inspector.FindControl<Button>("SideModelButton")!;
                    Require(sideToolbar.Focus(NavigationMethod.Tab) && sideToolbar.IsFocused,
                        "actual non-editor side toolbar owns real keyboard focus");
                    Press(modelKey, modelPhysicalKey, modelSymbol);
                    Require(!vm.IsModelPickerOpen && Buttons().Length == 0 && sideToolbar.IsFocused && stops == 0,
                        "configured model chord from the side toolbar cannot act as a side composer chord or enter the main picker");
                    Require(side.Focus() && side.IsFocused, "actual side editor takes focus after toolbar contrast");
                    Press(Key.M, PhysicalKey.M, "M");
                    Require(!vm.IsModelPickerOpen && Buttons().Length == 0 && side.IsFocused && stops == 0,
                        "retired default chord cannot open either picker from actual side editor");
                    Console.WriteLine("Native configured side model preflight: persisted custom chord, side toolbar and previous default cannot open either selector.");
                }
                Require(side.IsFocused || side.Focus(), "side editor holds focus");
                window.KeyTextInput(replyDraft);
                WaitFor(() => vm.SideReply == replyDraft, "the unsent side reply is distinct");
                Press(Key.X, PhysicalKey.X, "X");
                Require(stops == 0 && side.IsFocused && vm.SideReply == replyDraft, "the frozen stop chord is inert while the exact side input owns focus");
                Press(modelKey, modelPhysicalKey, modelSymbol);
                Require(!vm.IsModelPickerOpen && Buttons().Length == 4,
                    "the side model chord must open its own choices instead of the main model picker");
                Press(Key.X, PhysicalKey.X, "X");
                Require(stops == 0, "the side model route cannot stop the main run");
                if (configured)
                {
                    Require(peer.GetThread(child.ThreadId)?.Selection == original &&
                        peer.GetThread(parent.ThreadId)?.Selection == original && vm.ComposerText == mainDraft &&
                        vm.SideReply == replyDraft && peer.ListThreads().All(row => row.Turns.Count == 0),
                        "opening configured picker is display-only and invokes no send or model update");
                    var selected = Buttons().Single(button => button.Content is string text && text == "Test A · low");
                    var popupHost = TopLevel.GetTopLevel(selected) ?? throw new InvalidOperationException("Side picker popup host missing.");
                    Require(selected.IsFocused || selected.Focus(NavigationMethod.Tab),
                        "actual selected side model option accepts keyboard focus");
                    Require(selected.IsFocused, "actual selected side option owns the physical toggle-close chord");
                    PressOn(popupHost, modelKey, modelPhysicalKey, modelSymbol, window);
                    WaitFor(() => Buttons().Length == 0 && side.IsFocused && !vm.IsModelPickerOpen,
                        "the configured chord physically toggles the owned side popup closed and restores side editor focus");
                    Require(stops == 0 && vm.SideReply == replyDraft && peer.GetThread(child.ThreadId)?.Selection == original,
                        "the side toggle-close action does not change model or draft and never enters main stop");
                    Console.WriteLine("Native configured side model popup: custom chord opens and closes its own actual popup, restores side focus, no selection or send.");
                    Press(modelKey, modelPhysicalKey, modelSymbol);
                    Require(!vm.IsModelPickerOpen && Buttons().Length == 4,
                        "fresh configured chord from side input opens only its owned popup");
                }
                ClickChoice("Test B · high");
                WaitFor(() => peer.GetThread(child.ThreadId)?.Selection == changed && Buttons().Length == 0,
                    "choosing the displayed model and effort saves only the side row");
                Require(peer.GetThread(parent.ThreadId)?.Selection == original && vm.ActiveThread?.ThreadId == parent.ThreadId &&
                    vm.ComposerText == mainDraft && vm.SideReply == replyDraft && side.IsFocused &&
                    vm.SideThread?.Selection == changed && !vm.IsModelPickerOpen &&
                    inspector.FindControl<Button>("SideModelButton")!.GetVisualDescendants().OfType<TextBlock>()
                        .Any(label => label.Text == "Test B · high"), "side choice paints only its own label, keeping both unsent drafts");

                var presenter = side.GetVisualDescendants().OfType<TextPresenter>().Single();
                presenter.PreeditText = "尚未提交";
                try
                {
                    Press(modelKey, modelPhysicalKey, modelSymbol);
                    Require(!vm.IsModelPickerOpen && Buttons().Length == 0, "side IME keeps both pickers closed");
                }
                finally { presenter.PreeditText = ""; }

                Require(main.Focus(), "the main editor takes real focus");
                if (configured)
                {
                    Press(Key.M, PhysicalKey.M, "M");
                    Require(!vm.IsModelPickerOpen && Buttons().Length == 0 && main.IsFocused,
                        "retired default chord cannot open either picker from actual main editor");
                }
                Press(modelKey, modelPhysicalKey, modelSymbol);
                Require(vm.IsModelPickerOpen && Buttons().Length == 0,
                    "the same chord from the main editor never opens the side picker");
                vm.IsModelPickerOpen = false;
                Pump(160);

                Click(window, inspector.FindControl<Button>("SideModelButton")!);
                WaitFor(() => Buttons().Length == 4, "the side toolbar opens its own choices");
                var newer = changed with { Effort = "low" };
                peer.SwitchModel(child.ThreadId, newer);
                ClickChoice("Test A · high");
                Require(peer.GetThread(child.ThreadId)?.Selection == newer && Buttons().Length == 4 && stops == 0 &&
                    vm.ActiveThread?.ThreadId == parent.ThreadId && vm.SideReply == replyDraft &&
                    peer.ListThreads().All(row => row.Turns.Count == 0), "a stale owner cannot overwrite a peer model pick or send");
                Console.WriteLine("Native side model picker: owned chord, separate model and effort, stale save refused.");
                if (configured)
                {
                    Require(peer.ReadSetting(bindingKey) == customBinding &&
                        peer.ReadSetting("keybindings:modelPicker.toggle.alternate") == "off" &&
                        peer.GetThread(parent.ThreadId)?.Selection == original && peer.ReadComposerDraft(parent.ThreadId) == mainDraft &&
                        peer.ReadComposerQueue().Count == 0 && stops == 0,
                        "configured keyboard contrast preserves exact preferences, main route and unsent draft, and emits no stop or send");
                    Console.WriteLine("Native configured side model picker accepted: persisted custom chord only from its editor, retired default and toolbar refuse, main route stays separate, no stop or send.");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            Button[] Buttons() => window.OpenedPopups.Select(p => p.Child).OfType<Control>()
                .SelectMany(root => root.GetVisualDescendants().Prepend(root).OfType<ScrollViewer>())
                .Where(scroll => scroll.Name == "SideModelOptions")
                .SelectMany(scroll => scroll.GetVisualDescendants().OfType<Button>()).ToArray();

            void ClickChoice(string text)
            {
                var button = Buttons().Single(row => row.Content is string label && label == text);
                var top = TopLevel.GetTopLevel(button)!;
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), top)!.Value;
                var hit = top.InputHitTest(point) as Visual;
                Require(hit is not null && (hit == button || button.IsVisualAncestorOf(hit)), "actual side model option owns pointer hit");
                top.MouseMove(point);
                top.MouseDown(point, MouseButton.Left);
                top.MouseUp(point, MouseButton.Left);
                Pump(160);
            }

            void Press(Key key, PhysicalKey physical, string symbol) => PressOn(window, key, physical, symbol);

            static void PressOn(TopLevel host, Key key, PhysicalKey physical, string symbol, TopLevel? releaseHost = null)
            {
                var mod = (OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control) | RawInputModifiers.Shift;
                host.KeyPress(key, mod, physical, symbol);
                (releaseHost ?? host).KeyRelease(key, mod, physical, symbol);
                Pump(160);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            fixture.Delete(recursive: true);
        }
    }
}
