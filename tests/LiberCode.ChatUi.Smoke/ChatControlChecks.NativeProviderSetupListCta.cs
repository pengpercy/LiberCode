using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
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
    internal static void NativeProviderSetupListCta()
    {
        // Frozen ProviderStatusBanner.test.ts:92, native list-only handoff.
        // No installation, login, secret lookup or provider detection is admitted.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "provider-setup-list-fixture", missingId = "fixture-missing", signedOutId = "fixture-signed-out";
        const string missingDraft = "Keep the missing provider draft.", signedOutDraft = "Keep the signed-out draft.";
        const string remoteHost = "metadata-only.invalid";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.FullName;
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", fixture.Root.CreateSubdirectory("empty-bin").FullName);
            using var store = new SqliteOrchestrationEngine(Path.Combine(root, "workspace.db"));
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);
            var deviceBytes = JsonSerializer.Serialize(new List<ProviderDevice> { new(remoteHost, "Other fixture") },
                LiberCodeJsonContext.Default.ListProviderDevice);
            store.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]"),
                ("providers.devices", deviceBytes), ("project.location:" + project, root)]);
            var selection = new ModelSelection(missingId, ProviderDriverKind.Claude, "missing-fixture-model", "");
            var peerSelection = selection with { InstanceId = signedOutId };
            var thread = store.CreateThread(project, "Fixture", "Missing local provider", selection);
            var peer = store.CreateThread(project, "Fixture", "Signed-out local provider", peerSelection);
            store.WriteComposerDraft(thread.ThreadId, missingDraft);
            store.WriteComposerDraft(peer.ThreadId, signedOutDraft);
            var vm = new MainWindowViewModel(store);
            var settings = vm.Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            var replace = typeof(SettingsViewModel).GetMethod("ReplaceProvider", hidden)!;
            var refreshNotice = typeof(MainWindowViewModel).GetMethod("RefreshComposerProviderStatus", hidden)!;
            var registered = (List<SettingsProvider>)typeof(SettingsViewModel).GetField("_allProviders", hidden)!.GetValue(settings)!;
            var missing = Provider(missingId, false);
            var signedOut = Provider(signedOutId, true);
            Require(ProviderSetup.FindExecutable(missing.Driver, missing.Configuration!.BinaryPath) is null &&
                ProviderSetup.FindExecutable(signedOut.Driver, signedOut.Configuration!.BinaryPath) is null,
                "fixture has no actual executable for either inert observed provider");
            Accept(new(missing, ProviderHealth.Missing));
            Accept(new(signedOut, ProviderHealth.SignedOut));
            vm.ActiveThread = vm.Threads.Single(item => item.ThreadId == thread.ThreadId);
            settings.ProviderDeviceFilter = settings.ProviderDevices.Single(device => device.Host == remoteHost);
            var initialSettingsProvider = settings.SelectedProvider;
            var initialDetection = typeof(SettingsViewModel).GetField("_draftDetection", hidden)!.GetValue(settings);
            var formOrDetection = 0;
            PropertyChangedEventHandler monitor = (_, args) =>
            {
                if (args.PropertyName is nameof(SettingsViewModel.IsDetectingProvider) or nameof(SettingsViewModel.IsProviderInstanceOpen))
                    if (settings.IsDetectingProvider || settings.IsProviderInstanceOpen) formOrDetection++;
            };
            settings.PropertyChanged += monitor;
            var window = new MainWindow { DataContext = vm, Width = 1320, Height = 860 };
            try
            {
                window.Show(); window.Activate(); Pump(140);
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var banner = composer.FindControl<Control>("MainProviderStatusBanner")!;
                WaitFor(() => window.IsActive && vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == missingDraft &&
                    vm.CanWriteMainConversation && registered.Count(item => item.Instance.InstanceId == missingId &&
                        item.Health == ProviderHealth.Missing && !item.Instance.IsAvailable && !item.Instance.IsAuthenticated) == 1 &&
                    SameDurable(), "exact already-observed Missing local provider, actual owned composer and independent durable drafts");
                Console.WriteLine("Native provider setup list preflight: exact local Missing status, existing actual composer and independent durable draft; no executable.");
                var action = composer.FindControl<Button>("MainProviderSetupAction");
                if (action is not { IsEffectivelyVisible: true } || !banner.IsEffectivelyVisible)
                    Console.WriteLine("Native provider setup list old outcome: observed Missing local CLI has no actual composer setup list affordance.");
                Require(action is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && banner.IsEffectivelyVisible,
                    "native provider setup list red: observed local Missing status must expose explicit list-only action");
                if (action is null) throw new InvalidOperationException("provider setup action was not mounted");
                // A synchronous Settings page observer can choose a newer
                // page during the actual CTA. Do not change its device or open.
                settings.OpenPage("General");
                var pageReentered = false;
                PropertyChangedEventHandler pageObserver = (_, args) =>
                {
                    if (pageReentered || args.PropertyName != nameof(SettingsViewModel.SelectedPage) ||
                        settings.SelectedPage?.IsProviderSection != true) return;
                    pageReentered = true;
                    settings.OpenPage("General");
                };
                settings.PropertyChanged += pageObserver;
                try { Press(window, action!); }
                finally { settings.PropertyChanged -= pageObserver; }
                Require(pageReentered && !vm.IsSettingsOpen && settings.SelectedPage?.Name == "General" &&
                    settings.ProviderDeviceFilter?.Host == remoteHost && NoFormOrDetection() && SameDurable(),
                    "synchronous newer page visit refuses old setup navigation and cannot change its device");
                Console.WriteLine("Native provider setup list page guard: synchronous newer page visit is retained and old setup action opens no window.");

                // Source changes after the settings window was requested but
                // before its posted list focus. This leaves page/list/row
                // identity intact; the source-only receipt must still retire.
                var sourceReentered = false;
                PropertyChangedEventHandler sourceObserver = (_, args) =>
                {
                    if (sourceReentered || args.PropertyName != nameof(MainWindowViewModel.IsSettingsOpen) || !vm.IsSettingsOpen) return;
                    sourceReentered = true;
                    vm.ActiveThread = vm.Threads.Single(item => item.ThreadId == peer.ThreadId);
                    Console.WriteLine($"Native provider setup source observer: reentered={sourceReentered}, settings={vm.IsSettingsOpen}, peer={vm.ActiveThread?.ThreadId == peer.ThreadId}, mainActive={window.IsActive}.");
                };
                vm.PropertyChanged += sourceObserver;
                try { Press(window, action!); }
                finally { vm.PropertyChanged -= sourceObserver; }
                SettingsWindow? supersededWindow = null;
                try
                {
                    WaitFor(() => sourceReentered && vm.ActiveThread?.ThreadId == peer.ThreadId && vm.IsSettingsOpen &&
                        (supersededWindow = window.OwnedWindows.OfType<SettingsWindow>().SingleOrDefault(item => item.IsVisible)) is { IsActive: true },
                        "actual Settings opening was superseded by a different source conversation");
                }
                catch
                {
                    Console.WriteLine($"Native provider setup source transition diagnostic: reentered={sourceReentered}, peer={vm.ActiveThread?.ThreadId == peer.ThreadId}, settings={vm.IsSettingsOpen}, mainActive={window.IsActive}, page={settings.SelectedPage?.Name}, filter={settings.ProviderDeviceFilter?.Host}, visibleOwned={window.OwnedWindows.OfType<SettingsWindow>().Count(item => item.IsVisible)}, activeOwned={window.OwnedWindows.OfType<SettingsWindow>().Count(item => item.IsActive)}, actionVisible={action!.IsEffectivelyVisible}, actionFocused={action.IsFocused}, notice={vm.MainProviderStatusNotice?.InstanceId}.");
                    throw;
                }
                Pump(140);
                var supersededRow = supersededWindow!.GetVisualDescendants().OfType<Button>().Single(row => row.Classes.Contains("providerRow") &&
                    row.DataContext is SettingsProvider provider && provider.Instance.InstanceId == missingId && row.IsEffectivelyVisible);
                Require(!supersededRow.IsFocused && NoFormOrDetection() && SameDurable(),
                    "stale source cannot focus the former exact provider row even with same list and page");
                CloseSettings(supersededWindow!);
                vm.ActiveThread = vm.Threads.Single(item => item.ThreadId == thread.ThreadId);
                WaitFor(() => vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == missingDraft && action!.IsEffectivelyVisible,
                    "fresh original visit recovers the current exact setup action");
                Console.WriteLine("Native provider setup list focus guard: actual settings-open source reentry cannot focus the retired provider row.");
                Press(window, action!);
                var settingsWindow = AwaitSettings(missingId);
                Require(settings.ProviderDeviceFilter?.Host == "" && !settings.VisibleProviders.Any(row => row.Instance.Configuration?.RemoteHost == remoteHost) &&
                    NoFormOrDetection() && SameDurable(), "actual button locates exact local Missing target row, no detection, form, or durable changes");
                Console.WriteLine("Native provider setup list Missing: actual physical action opens exact local provider list row and focus only, no form, probe or durable change.");
                CloseSettings(settingsWindow);

                // A held old-owner press must not become a new-owner action.
                WaitForIndependentPress();
                action!.BringIntoView(); Pump(60);
                var down = Center(action, window);
                Require(window.InputHitTest(down) is Visual hit && (ReferenceEquals(hit, action) || action.IsVisualAncestorOf(hit)),
                    "actual old-owner press hits the mounted setup action");
                ObservePhysicalPress(window, action, () =>
                {
                    window.MouseMove(down); window.MouseDown(down, MouseButton.Left); Pump(40);
                }, held: true);
                Require(!vm.IsSettingsOpen && SameDurable(), "held press alone performs no navigation");
                vm.SelectThreadCommand.Execute(observer.GetThread(peer.ThreadId));
                WaitFor(() => vm.ActiveThread?.ThreadId == peer.ThreadId && vm.ComposerText == signedOutDraft &&
                    action.IsEffectivelyVisible && vm.MainProviderStatusNotice?.InstanceId == signedOutId,
                    "new actual local thread owns a signed-out setup action before release");
                var up = Center(action, window);
                window.MouseMove(up); window.MouseUp(up, MouseButton.Left); Pump(100);
                Require(!vm.IsSettingsOpen && NoFormOrDetection() && SameDurable(), "old press to newer owner release refuses navigation");
                Console.WriteLine("Native provider setup list stale: held old-thread pointer then new-thread release refuses the newer provider.");
                Press(window, action);
                settingsWindow = AwaitSettings(signedOutId);
                Require(NoFormOrDetection() && SameDurable(), "fresh signed-out button navigates only exact owned row");
                Console.WriteLine("Native provider setup list SignedOut: fresh current physical action locates exact local signed-out row without detection or form.");
                CloseSettings(settingsWindow);

                // Unverified is not positive missing/auth evidence; existing
                // generic diagnostic remains independently tested by W1206.
                Accept(new(signedOut with { IsAvailable = true }, ProviderHealth.Unverified));
                Pump(100);
                Require(!action.IsEffectivelyVisible && !vm.IsSettingsOpen && NoFormOrDetection(), "unverified status cannot offer setup CTA");
                Accept(new(signedOut with { IsAuthenticated = true }, ProviderHealth.Ready));
                Pump(100);
                Require(!action.IsEffectivelyVisible && !vm.IsSettingsOpen, "healthy status cannot offer setup CTA");
                Accept(new(signedOut, ProviderHealth.SignedOut));
                WaitFor(() => action.IsEffectivelyVisible, "fresh exact setup observation restored");
                var exact = registered.Single(row => row.Instance.InstanceId == signedOutId);
                registered.Add(exact with { });
                try
                {
                    refreshNotice.Invoke(vm, null); Pump(80);
                    Require(!action.IsEffectivelyVisible && !vm.IsSettingsOpen, "duplicate registered instance refuses setup action");
                }
                finally { registered.RemoveAt(registered.Count - 1); }
                refreshNotice.Invoke(vm, null);
                WaitFor(() => action.IsEffectivelyVisible, "unique exact local setup observation restored");
                var current = registered.Single(row => row.Instance.InstanceId == signedOutId);
                var at = registered.IndexOf(current);
                registered[at] = current with { Instance = current.Instance with { Configuration = new ProviderConfiguration(RemoteHost: remoteHost) } };
                try
                {
                    refreshNotice.Invoke(vm, null); Pump(80);
                    Require(!action.IsEffectivelyVisible && !vm.IsSettingsOpen, "SSH-bound metadata cannot offer local setup CTA");
                }
                finally { registered[at] = current; }
                refreshNotice.Invoke(vm, null);
                WaitFor(() => action.IsEffectivelyVisible, "true local signed-out observation restored");
                Require(action.Focus(), "actual setup action takes keyboard focus");
                Require(vm.SendPromptCommand.ExecutionTask is null, "no prior actual composer send command was invoked");
                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.Enter, primary, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, primary, PhysicalKey.Enter, null);
                Pump(110);
                Require(action.IsFocused && !vm.IsSettingsOpen && vm.SendPromptCommand.ExecutionTask is null &&
                    vm.ComposerText == signedOutDraft && NoFormOrDetection() && SameDurable(),
                    "focused setup primary Enter is consumed before the global composer send command, no settings or draft mutation");
                Console.WriteLine("Native provider setup list keyboard guard: actual focused primary Enter invokes neither global send command nor setup navigation.");
                window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                Require(!vm.IsSettingsOpen, "held keyboard activation alone does not navigate");
                window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                settingsWindow = AwaitSettings(signedOutId);
                Require(NoFormOrDetection() && SameDurable(), "physical keyboard activation locates exact row without starting detection or editing");
                CloseSettings(settingsWindow);
                Console.WriteLine("Native provider setup list guards: unknown, healthy, ambiguous and SSH observations refuse; fresh physical Space navigates list only.");
                Console.WriteLine("Native provider setup list accepted: exact current local Missing/SignedOut status and actual list-row focus, stale input refused, no provider action or durable change.");
            }
            finally
            {
                settings.PropertyChanged -= monitor;
                foreach (var child in window.OwnedWindows.OfType<SettingsWindow>().ToArray()) child.Close();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            ProviderInstanceInfo Provider(string id, bool available) => new(id, ProviderDriverKind.Claude, id,
                "", available, false, [], new ProviderConfiguration(BinaryPath: Path.Combine(root, "absent-" + id)));
            void Accept(SettingsProvider row) => replace.Invoke(settings, [row, false]);
            bool SameDurable() => observer.ReadComposerDraft(thread.ThreadId) == missingDraft && observer.ReadComposerDraft(peer.ThreadId) == signedOutDraft &&
                observer.GetThread(thread.ThreadId)!.Turns.Count == 0 && observer.GetThread(peer.ThreadId)!.Turns.Count == 0 &&
                observer.ReadComposerQueue().Count == 0 && observer.ReadSetting("providers.configured") == "[]" && observer.ReadSetting("providers.devices") == deviceBytes;
            bool NoFormOrDetection() => formOrDetection == 0 && !settings.IsProviderInstanceOpen && !settings.IsDetectingProvider &&
                ReferenceEquals(settings.SelectedProvider, initialSettingsProvider) &&
                ReferenceEquals(typeof(SettingsViewModel).GetField("_draftDetection", hidden)!.GetValue(settings), initialDetection);
            SettingsWindow AwaitSettings(string id)
            {
                SettingsWindow? current = null;
                WaitFor(() => vm.IsSettingsOpen && (current = window.OwnedWindows.OfType<SettingsWindow>().SingleOrDefault(item => item.IsVisible)) is { IsActive: true } &&
                    settings.SelectedPage?.IsProviderSection == true && current.GetVisualDescendants().OfType<Button>().Any(row =>
                        row.Classes.Contains("providerRow") && row.DataContext is SettingsProvider provider &&
                        provider.Instance.InstanceId == id && row.IsEffectivelyVisible && row.IsFocused),
                    "actual owned provider settings window focuses exactly the requested current local row");
                return current!;
            }
            void CloseSettings(SettingsWindow view)
            {
                view.Close(); window.Activate(); Pump(80);
                WaitFor(() => !vm.IsSettingsOpen && window.IsActive, "actual settings list closes and conversation regains owner");
            }
            void WaitForIndependentPress()
            {
                var interval = Application.Current!.PlatformSettings!.GetDoubleTapTime(PointerType.Mouse);
                Require(interval.TotalMilliseconds is > 0 and <= 5000, "native provider setup double-click interval is bounded");
                Pump(checked((int)Math.Ceiling(interval.TotalMilliseconds) + 80));
            }
            void ObservePhysicalPress(Window owner, Button target, Action gesture, bool held = false)
            {
                PointerPressedEventArgs? press = null;
                var count = 0;
                void Observe(object? _, PointerPressedEventArgs input)
                {
                    count++;
                    press = input;
                }
                owner.AddHandler(InputElement.PointerPressedEvent, Observe, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
                try { gesture(); }
                finally { owner.RemoveHandler(InputElement.PointerPressedEvent, Observe); }
                var sourceOwned = press?.Source is Visual hit && (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit));
                var captured = ReferenceEquals(press?.Pointer.Captured, target);
                Console.WriteLine($"Native provider setup physical press: observed={count}, clickCount={press?.ClickCount}, exactSource={sourceOwned}, held={held}, captured={captured}.");
                Require(count == 1 && press is { ClickCount: 1 } && sourceOwned && (!held || captured),
                    "actual provider setup action receives exactly one ordinary owned native press (held press additionally owns capture)");
            }
            void Press(Window owner, Button target)
            {
                WaitForIndependentPress();
                target.BringIntoView(); Pump(70);
                var point = Center(target, owner);
                Require(owner.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit)),
                    "fresh physical provider setup press hits its owned target");
                ObservePhysicalPress(owner, target, () => { Click(owner, target); Pump(80); });
            }
        }
        finally { Environment.SetEnvironmentVariable("PATH", originalPath); }
    }
}
