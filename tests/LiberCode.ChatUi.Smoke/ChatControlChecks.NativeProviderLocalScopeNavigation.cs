using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen settingsScopeNavigation.test.ts:147, narrow native local route.
    // The stale remote device is metadata only, with no configured remote provider.
    internal static void NativeProviderLocalScopeNavigation()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-provider-scope", targetId = "scope-target", peerId = "scope-peer";
        const string remoteHost = "other-fixture.invalid", draft = "Keep the independent unsent draft.";
        const string configured = "providers.configured", devices = "providers.devices";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.FullName;
        using var store = new SqliteOrchestrationEngine(Path.Combine(root, "workspace.db"));
        ProviderInstanceInfo Provider(string id, string label) => new(id, ProviderDriverKind.Claude, label,
            "", false, false, [], new ProviderConfiguration(BinaryPath: Path.Combine(root, "absent-" + id),
                HomePath: Path.Combine(root, "synthetic-home-" + id)));
        var target = Provider(targetId, "Target local fixture");
        var peer = Provider(peerId, "Peer local fixture");
        var providerBytes = JsonSerializer.Serialize(new List<ProviderInstanceInfo> { target, peer },
            LiberCodeJsonContext.Default.ListProviderInstanceInfo);
        var deviceBytes = JsonSerializer.Serialize(new List<ProviderDevice> { new(remoteHost, "Other fixture") },
            LiberCodeJsonContext.Default.ListProviderDevice);
        Require(ProviderSetup.FindExecutable(target.Driver, target.Configuration!.BinaryPath) is null &&
            ProviderSetup.FindExecutable(peer.Driver, peer.Configuration!.BinaryPath) is null,
            "synthetic configured provider executable paths are both absent; no actual process can launch");
        store.WriteSettings([("providers.enableUpdateChecks", "false"), (configured, providerBytes), (devices, deviceBytes),
            ("project.location:" + project, root)]);
        var selection = new ModelSelection(targetId, target.Driver, "missing-fixture-model", "");
        var thread = store.CreateThread(project, "Fixture", "Local provider scope", selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        var settings = vm.Settings;
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
        var window = new MainWindow { Width = 1320, Height = 860, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(180);
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var picker = composer.FindControl<ProviderModelPicker>("ModelPicker")!;
            var trigger = composer.FindControl<Button>("ModelPickerButton")!;
            var popup = composer.FindControl<Popup>("ModelPopup")!;
            Require(settings.ProviderDevices.Count == 2 && settings.VisibleProviders.Count == 2 && Unchanged(),
                "actual settings catalog has only two local configured providers and one metadata-only other device");
            // Settings initializes the local device twice during actual
            // startup. The record-valued generated setter may retain the
            // equal previous object while the catalog owns the new record.
            // This ordinary first picker visit must not require identity of
            // the selected value with the unique current catalog object.
            var startupLocal = settings.ProviderDevices.Single(device => device.Host.Length == 0);
            Require(Equals(settings.ProviderDeviceFilter, startupLocal) &&
                !ReferenceEquals(settings.ProviderDeviceFilter, startupLocal) && Unchanged(),
                "actual startup retains an equal local filter record distinct from the unique current catalog owner");
            OpenTargetFromPicker();
            var startupWindow = SettingsWindowNow()!;
            var startupOverlay = startupWindow.FindControl<Grid>("ProviderInstanceOverlay")!;
            Require(settings.SelectedProvider?.Instance.InstanceId == targetId &&
                Equals(settings.SelectedProviderDevice, startupLocal) && Unchanged(),
                "fresh physical local picker opens the exact provider from the default value-equivalent local scope");
            ClickReady(startupWindow, Cancel(startupOverlay));
            WaitFor(() => !settings.IsProviderInstanceOpen && HasRow(startupWindow, targetId) &&
                HasRow(startupWindow, peerId) && DeviceFilter(startupWindow) is not null,
                "fresh physical Cancel reveals both exact local rows");
            Require(Equals(settings.ProviderDeviceFilter, startupLocal) &&
                Equals(DeviceFilter(startupWindow)?.SelectedItem, startupLocal) && Unchanged(),
                "the default local value remains selected and visible, with independent SQLite untouched");
            Console.WriteLine("native provider local scope startup: physical default local route accepts equal retired filter identity and reveals exact local rows.");
            startupWindow.Close();
            WaitFor(() => !vm.IsSettingsOpen && SettingsWindowNow() is null,
                "fresh local visit closes before independent stale-device scenario");

            settings.OpenPage("Providers");
            vm.IsSettingsOpen = true;
            WaitFor(() => SettingsWindowNow() is { IsVisible: true, IsActive: true } first &&
                DeviceFilter(first) is not null, "actual Providers page opens");
            var stale = SettingsWindowNow()!;
            var other = settings.ProviderDevices.Single(device => device.Host == remoteHost);
            DeviceFilter(stale)!.SelectedItem = other;
            WaitFor(() => ReferenceEquals(settings.ProviderDeviceFilter, other) &&
                ReferenceEquals(DeviceFilter(stale)?.SelectedItem, other) && settings.VisibleProviders.Count == 0,
                "actual device ComboBox mounts the unrelated stale filter and hides both local rows");
            stale.Close();
            WaitFor(() => !vm.IsSettingsOpen && SettingsWindowNow() is null, "actual Settings closes retaining its list filter");
            Require(ReferenceEquals(settings.ProviderDeviceFilter, other) && Unchanged(),
                "the stale metadata-only filter is retained before the actual picker action");
            OpenTargetFromPicker();
            var opened = SettingsWindowNow()!;
            Require(settings.SelectedProvider?.Instance.InstanceId == targetId &&
                settings.SelectedProviderDevice is { Host.Length: 0 } &&
                settings.ProviderPath == target.Configuration!.BinaryPath && Unchanged(),
                "actual picker opens the exact local provider editor without saving or dispatching");
            var overlay = opened.FindControl<Grid>("ProviderInstanceOverlay")!;
            ClickReady(opened, Cancel(overlay));
            WaitFor(() => !settings.IsProviderInstanceOpen && !overlay.IsEffectivelyVisible &&
                DeviceFilter(opened) is not null, "actual physical Cancel returns to the provider list");
            Console.WriteLine("native provider local scope preflight: real stale other-device filter, physical missing-model picker action opened exact local editor, physical Cancel and durable peer unchanged");
            if (settings.ProviderDeviceFilter?.Host != "" || !HasRow(opened, targetId))
                Console.WriteLine("native provider local scope red: Cancel leaves the local provider hidden under the stale unrelated filter");
            Require(settings.ProviderDeviceFilter is { Host.Length: 0 } &&
                ReferenceEquals(DeviceFilter(opened)?.SelectedItem, settings.ProviderDeviceFilter) &&
                HasRow(opened, targetId) && HasRow(opened, peerId) && Unchanged(),
                "actual Cancel reveals exact local owning list and both registered local rows, without a configuration write");
            var local = settings.ProviderDeviceFilter!;

            // A second delayed/native navigation request must not replace an
            // existing unsaved editor. The real modal prevents a physical
            // second picker click, so invoke the same route used by it.
            ClickReady(opened, ProviderRow(opened, targetId));
            WaitFor(() => settings.IsProviderInstanceOpen && settings.SelectedProvider?.Instance.InstanceId == targetId &&
                !settings.IsDetectingProvider, "actual provider row opens its own editor");
            var editor = settings.SelectedProvider;
            var name = overlay.FindControl<TextBox>("ProviderNameInput")!;
            name.Text = "Unsaved local editor name";
            WaitFor(() => settings.ProviderDisplayName == "Unsaved local editor name",
                "an actual bound editor contains unsaved local text");
            typeof(SettingsViewModel).GetMethod("OpenProviderSettings", hidden)!.Invoke(settings, [peerId]);
            Require(settings.IsProviderInstanceOpen && ReferenceEquals(settings.SelectedProvider, editor) &&
                settings.ProviderDisplayName == "Unsaved local editor name" && name.Text == "Unsaved local editor name" &&
                ReferenceEquals(settings.ProviderDeviceFilter, local) && Unchanged(),
                "a delayed local deep-link cannot replace the unsaved exact editor or persist its text");
            ClickReady(opened, Cancel(overlay));
            WaitFor(() => !settings.IsProviderInstanceOpen && HasRow(opened, targetId),
                "physical Cancel discards only the owned unsaved editor");
            // The picker publishes the local list synchronously. A newer filter
            // chosen by a collection-notification consumer must win without
            // recursively mutating ObservableCollection or leaving stale rows.
            DeviceFilter(opened)!.SelectedItem = other;
            WaitFor(() => ReferenceEquals(settings.ProviderDeviceFilter, other) && settings.VisibleProviders.Count == 0,
                "the actual list is again scoped to the metadata-only other device");
            opened.Close();
            WaitFor(() => !vm.IsSettingsOpen && SettingsWindowNow() is null, "actual Settings closes before reentry");
            var interrupted = false;
            NotifyCollectionChangedEventHandler chooseOther = (_, e) =>
            {
                if (interrupted || e.Action != NotifyCollectionChangedAction.Add ||
                    !ReferenceEquals(settings.ProviderDeviceFilter, local)) return;
                interrupted = true;
                settings.ProviderDeviceFilter = other;
            };
            NotifyCollectionChangedEventHandler secondObserver = (_, _) => { };
            settings.VisibleProviders.CollectionChanged += chooseOther;
            settings.VisibleProviders.CollectionChanged += secondObserver;
            try { OpenTargetFromPicker(expectEditor: false); }
            finally
            {
                settings.VisibleProviders.CollectionChanged -= secondObserver;
                settings.VisibleProviders.CollectionChanged -= chooseOther;
            }
            opened = SettingsWindowNow()!;
            Require(interrupted && ReferenceEquals(settings.ProviderDeviceFilter, other) &&
                ReferenceEquals(DeviceFilter(opened)?.SelectedItem, other) &&
                settings.VisibleProviders.Count == 0 && !settings.HasVisibleProviders &&
                !HasRow(opened, targetId) && !HasRow(opened, peerId) &&
                !settings.IsProviderInstanceOpen && Unchanged(),
                "newer synchronous filter wins; actual mounted list has no stale local rows or retired editor");
            opened.Close();
            WaitFor(() => !vm.IsSettingsOpen && SettingsWindowNow() is null,
                "the reentrant visit closes without writing configuration");
            // A page visit can also move away and back while OpenPage is
            // notifying navigation consumers, with the final page/filter equal.
            settings.OpenPage("General");
            var navigatedAwayAndBack = false;
            Action<SettingsPage> redirectPage = page =>
            {
                if (!page.IsProviderSection || navigatedAwayAndBack) return;
                navigatedAwayAndBack = true;
                settings.OpenPage("General");
                settings.OpenPage("Providers");
            };
            settings.NavigateRequested += redirectPage;
            try { OpenTargetFromPicker(expectEditor: false); }
            finally { settings.NavigateRequested -= redirectPage; }
            opened = SettingsWindowNow()!;
            Require(navigatedAwayAndBack && settings.SelectedPage?.IsProviderSection == true &&
                ReferenceEquals(settings.ProviderDeviceFilter, other) && !settings.IsProviderInstanceOpen &&
                settings.VisibleProviders.Count == 0 && !HasRow(opened, targetId) && Unchanged(),
                "an actual picker page ABA retires the old local deep-link despite the final page matching");
            opened.Close();
            WaitFor(() => !vm.IsSettingsOpen && SettingsWindowNow() is null, "the newer page visit closes");

            // Repeated synchronous resets must yield without recursive list
            // mutations. Record the count before the actual route publishes its
            // settings-window flag; dispatcher work has not been pumped yet.
            var resets = 0;
            var resetsAtRouteReturn = -1;
            NotifyCollectionChangedEventHandler churnScope = (_, e) =>
            {
                if (e.Action != NotifyCollectionChangedAction.Reset || resets >= 5) return;
                ++resets;
                settings.ProviderDeviceFilter = ReferenceEquals(settings.ProviderDeviceFilter, local) ? other : local;
            };
            PropertyChangingEventHandler routeReturned = (_, e) =>
            {
                if (e.PropertyName == nameof(MainWindowViewModel.IsSettingsOpen) && resetsAtRouteReturn < 0)
                    resetsAtRouteReturn = resets;
            };
            settings.VisibleProviders.CollectionChanged += churnScope;
            settings.VisibleProviders.CollectionChanged += secondObserver;
            vm.PropertyChanging += routeReturned;
            try
            {
                OpenTargetFromPicker(expectEditor: false);
                WaitFor(() => resets == 5 && ReferenceEquals(settings.ProviderDeviceFilter, other) &&
                    settings.VisibleProviders.Count == 0 && !settings.HasVisibleProviders,
                    "coalesced dispatcher replay settles the actual newest device list after finite observer churn");
            }
            finally
            {
                vm.PropertyChanging -= routeReturned;
                settings.VisibleProviders.CollectionChanged -= secondObserver;
                settings.VisibleProviders.CollectionChanged -= churnScope;
            }
            opened = SettingsWindowNow()!;
            Require(resetsAtRouteReturn is > 0 and < 5 && resets == 5 &&
                ReferenceEquals(DeviceFilter(opened)?.SelectedItem, other) && !HasRow(opened, targetId) &&
                !HasRow(opened, peerId) && !settings.IsProviderInstanceOpen && Unchanged(),
                "physical picker returns before all observer churn, then newest mounted list settles without stale editor");
            opened.Close();
            WaitFor(() => !vm.IsSettingsOpen && SettingsWindowNow() is null, "the churned visit closes");

            OpenTargetFromPicker();
            opened = SettingsWindowNow()!;
            overlay = opened.FindControl<Grid>("ProviderInstanceOverlay")!;
            ClickReady(opened, Cancel(overlay));
            WaitFor(() => !settings.IsProviderInstanceOpen && HasRow(opened, targetId) && HasRow(opened, peerId),
                "a fresh actual picker visit reveals the complete local owning list after the reentrant retirement");

            var general = opened.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("navRow") &&
                button.DataContext is SettingsPage { Name: "General" });
            ClickReady(opened, general);
            WaitFor(() => settings.SelectedPage?.Name == "General" && !settings.IsProviderInstanceOpen,
                "physical category navigation leaves no instance editor");
            Require(ReferenceEquals(settings.ProviderDeviceFilter, local) && Unchanged(),
                "category navigation preserves owning list filter and exact independent data");
            Console.WriteLine("native provider local scope accepted: default value-equivalent local route, exact stale-scope picker editor, physical Cancel reveals owning list, unsaved editor refusal, bounded synchronous scope reentry, page ABA and independent SQLite untouched");

            void OpenTargetFromPicker(bool expectEditor = true)
            {
                window.Activate();
                ClickReady(window, trigger);
                WaitFor(() => vm.IsModelPickerOpen && popup.IsOpen && picker.IsEffectivelyVisible &&
                    picker.IsAttachedToVisualTree() && ReferenceEquals(picker.DataContext, vm),
                    "physical composer trigger opens its actual native picker");
                var rail = picker.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.DataContext is PickerProvider row &&
                    row.Provider?.InstanceId == targetId && ReferenceEquals(button.CommandParameter, row));
                ClickReady(window, rail);
                WaitFor(() => vm.BrowsingProvider?.Provider?.InstanceId == targetId && vm.CanOpenPickerProviderSetup,
                    "actual provider rail selects the missing-model local instance");
                var route = picker.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Content is string text &&
                    text is "打开提供方设置" or "Open provider settings");
                ClickReady(window, route);
                WaitFor(() => !vm.IsModelPickerOpen && vm.IsSettingsOpen &&
                    SettingsWindowNow() is { IsVisible: true, IsActive: true } &&
                    (expectEditor
                        ? settings.IsProviderInstanceOpen && settings.SelectedProvider?.Instance.InstanceId == targetId &&
                          !settings.IsDetectingProvider
                        : !settings.IsProviderInstanceOpen && DeviceFilter(SettingsWindowNow()!) is not null),
                    "actual picker action opens native provider settings; only the owned visit may open the instance editor");
            }

            SettingsWindow? SettingsWindowNow() => window.OwnedWindows.OfType<SettingsWindow>().SingleOrDefault(item => item.IsVisible);
            ComboBox? DeviceFilter(SettingsWindow view) => view.GetVisualDescendants().OfType<ComboBox>().SingleOrDefault(combo =>
                combo.IsEffectivelyVisible && combo.Items.OfType<ProviderDevice>().Any(device => device.Host == remoteHost) &&
                ReferenceEquals(combo.DataContext, settings));
            bool HasRow(SettingsWindow view, string id) => view.GetVisualDescendants().OfType<Button>().Any(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("providerRow") &&
                button.CommandParameter is SettingsProvider row && row.Instance.InstanceId == id);
            Button ProviderRow(SettingsWindow view, string id) => view.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("providerRow") &&
                button.CommandParameter is SettingsProvider row && row.Instance.InstanceId == id);
            Button Cancel(Grid panel) => panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("dialogSecondary") &&
                ReferenceEquals(button.Command, settings.CloseOverlaysCommand));
            bool Unchanged() => observer.ReadSetting(configured) == providerBytes && observer.ReadSetting(devices) == deviceBytes &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.GetThread(thread.ThreadId) is { Turns.Count: 0 } current &&
                current.Selection == selection && observer.ReadComposerQueue().Count == 0 &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft;
        }
        finally
        {
            foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static void ClickReady(Window owner, Button button)
        {
            button.BringIntoView(); Pump(100);
            WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.IsArrangeValid &&
                button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                owner.InputHitTest(Center(button, owner)) is Visual hit &&
                (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                "actual mounted provider navigation button owns its pointer hit");
            Click(owner, button);
        }
    }
}
