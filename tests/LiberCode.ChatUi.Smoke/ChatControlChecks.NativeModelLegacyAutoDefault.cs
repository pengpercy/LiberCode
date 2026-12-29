using System.ComponentModel;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native analogue of frozen mobile modelOptions.test.ts:216, limited to
    // catalog-generated default/fallback. A deliberate current or saved model
    // remains legitimate even when its descriptor is marked legacy.
    internal static void NativeModelLegacyAutoDefault()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string instance = "codex", modernId = "gpt-5.6-sol", legacyId = "gpt-5.4";
        const ProviderDriverKind driver = ProviderDriverKind.Codex;
        var modernSelection = new ModelSelection(instance, driver, modernId, "medium");
        var legacySelection = new ModelSelection(instance, driver, legacyId, "");
        var modern = new ModelDescriptor(modernId, "GPT-5.6 Sol", driver, ["medium"], "medium");
        var legacy = new ModelDescriptor(legacyId, "GPT-5.4", driver, [], "", IsLegacy: true);
        var provider = new ProviderInstanceInfo(instance, driver, "Offline Codex", "", true, true, [legacy, modern]);
        var type = typeof(MainWindowViewModel);
        var inventory = type.GetProperty(nameof(MainWindowViewModel.Providers))!;
        var apply = type.GetMethod("ApplyConfiguredProviders", hidden)!;
        var selection = type.GetMethod("CurrentSelection", hidden)!;
        ModelSelection? Dispatch(MainWindowViewModel vm) => selection.Invoke(vm, null) as ModelSelection;
        void Catalog(MainWindowViewModel vm, params ProviderInstanceInfo[] available)
        {
            inventory.SetValue(vm, available);
            apply.Invoke(vm, null);
        }
        var fixture = Directory.CreateTempSubdirectory("lc-legacy-model-auto-default-");
        try
        {
            var db = Path.Combine(fixture.FullName, "fresh.db");
            using (var store = new SqliteOrchestrationEngine(db))
            {
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                store.WriteModelOrder(instance, [legacyId, modernId]);
                using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                var vm = new MainWindowViewModel(store);
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var window = new MainWindow { Width = 1250, Height = 830, DataContext = vm };
                try
                {
                    window.Show(); window.Activate();
                    var composer = window.FindControl<Composer>("ChatComposer")!;
                    var input = composer.FindControl<TextBox>("MessageInput")!;
                    var trigger = composer.FindControl<Button>("ModelPickerButton")!;
                    var popup = composer.FindControl<Popup>("ModelPopup")!;
                    var picker = composer.FindControl<ProviderModelPicker>("ModelPicker")!;
                    var search = picker.FindControl<TextBox>("ModelSearchField")!;
                    WaitFor(() => vm.ActiveThread is null && vm.IsScratchDraft && input.IsEffectivelyVisible &&
                        trigger.IsEffectivelyVisible && vm.SelectedModel is null && Dispatch(vm) is null,
                        "actual cold no-thread composer starts without a catalog choice");
                    Require(vm.Providers.Count == 0 && reader.ListThreads().Count == 0 &&
                        reader.ReadModelOrder(instance).SequenceEqual([legacyId, modernId]),
                        "untouched legacy-first persisted order and no thread or provider process");
                    Console.WriteLine("Native legacy auto-default preflight: actual cold no-thread composer, legacy-first local catalog/order, no selection or provider process.");
                    Catalog(vm, provider);
                    WaitFor(() => vm.SelectedModel is not null && trigger.GetVisualDescendants().OfType<TextBlock>()
                        .Any(label => label.IsEffectivelyVisible && label.Text == vm.ActiveModelTriggerLabel),
                        "actual newly delivered catalog reaches the mounted model trigger");
                    if (vm.SelectedModel?.Id == legacyId)
                        Console.WriteLine("Native legacy auto-default old outcome: catalog-order retired GPT-5.4 became the automatic composer model.");
                    Require(Dispatch(vm) == modernSelection && vm.SelectedModel?.Id == modernId,
                        "native legacy auto-default red: an implicit catalog fallback must skip known legacy models");

                    // A catalog refresh still uses the genuine default path:
                    // the former modern choice no longer exists. Do not turn
                    // a legacy-only roster into an automatic dispatch pick.
                    var resetSelections = new List<ModelSelection?>();
                    void ObserveEffortReset(object? sender, PropertyChangedEventArgs change)
                    {
                        if (change.PropertyName == nameof(MainWindowViewModel.SelectedEffort))
                            resetSelections.Add(Dispatch(vm));
                    }
                    vm.PropertyChanged += ObserveEffortReset;
                    try { Catalog(vm, provider with { Models = [legacy] }); }
                    finally { vm.PropertyChanged -= ObserveEffortReset; }
                    Require(resetSelections.Count == 1 && resetSelections[0] is null,
                        "synchronous effort reset observes no previously selected dispatch authority");
                    Console.WriteLine("Native legacy auto-default retirement: real synchronous effort reset observes no previous dispatch model.");
                    WaitFor(() => vm.SelectedModel is null && vm.SelectedProvider is null && Dispatch(vm) is null &&
                        trigger.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible &&
                            label.Text == vm.ActiveModelTriggerLabel),
                        "known legacy-only refreshed roster has no implicit model");
                    Require(reader.ReadModelOrder(instance).SequenceEqual([legacyId, modernId]) &&
                        reader.ListThreads().Count == 0 && reader.ReadComposerQueue().Count == 0,
                        "catalog fallback does not rewrite preference, create thread or queue");

                    // The existing choice of provider is a route boundary.
                    // A later remote descriptor is not a substitute for
                    // a local provider with only retired models.
                    var remotePeer = new ProviderInstanceInfo("remote-peer", driver, "Synthetic remote peer", "",
                        true, true, [modern], new ProviderConfiguration(RemoteHost: "fixture-peer.invalid"));
                    Catalog(vm, provider with { Models = [legacy] }, remotePeer);
                    Require(Dispatch(vm) is null && vm.SelectedModel is null && vm.SelectedProvider is null,
                        "ordinary legacy-only first provider cannot implicitly switch to a later remote descriptor");
                    Console.WriteLine("Native legacy auto-default route: later remote catalog descriptor does not replace local legacy-only first provider.");

                    // The upstream defaultable rule specifically exempts
                    // Antigravity; this local synthetic catalog must keep its
                    // pre-existing automatic choice (no live option probe).
                    var antigravityLegacy = new ModelDescriptor("legacy-antigravity", "Legacy Antigravity",
                        ProviderDriverKind.Antigravity, [], "", IsLegacy: true);
                    var antigravity = new ProviderInstanceInfo("antigravity", ProviderDriverKind.Antigravity,
                        "Offline Antigravity", "", true, true, [antigravityLegacy]);
                    Catalog(vm, antigravity);
                    Require(Dispatch(vm) == new ModelSelection("antigravity", ProviderDriverKind.Antigravity,
                        antigravityLegacy.Id, "") && vm.SelectedModel?.IsLegacy == true,
                        "local Antigravity legacy-only exception keeps its prior default without provider action");
                    Catalog(vm, provider with { Models = [legacy] });
                    Require(Dispatch(vm) is null && vm.SelectedModel is null,
                        "leaving exempt catalog does not authorize an ordinary legacy fallback");
                    Console.WriteLine("Native legacy auto-default exemption: local Antigravity legacy-only catalogue retains prior default; ordinary legacy-only still has no implicit pick.");

                    // Explicit choice is still supported through the production
                    // native model picker, never a direct SetModel fixture.
                    Click(window, trigger, 180);
                    WaitFor(() => vm.IsModelPickerOpen && popup.IsOpen && picker.IsEffectivelyVisible && search.IsFocused,
                        "physical model button opens real mounted search");
                    window.KeyTextInput(legacyId);
                    Button? row = null;
                    WaitFor(() => search.Text == legacyId && (row = picker.GetVisualDescendants().OfType<Button>()
                        .SingleOrDefault(button => button.Classes.Contains("pickerRow") && button.IsEffectivelyVisible &&
                            button.IsEffectivelyEnabled && button.DataContext is PickerModel model &&
                            model.Provider.InstanceId == instance && model.Model.Id == legacyId && model.IsSelectable)) is not null,
                        "known legacy model remains explicitly searchable and selectable");
                    var target = row!;
                    Require(ReferenceEquals(TopLevel.GetTopLevel(target), window), "actual embedded picker shares the owner window");
                    var point = target.TranslatePoint(new Point(target.Bounds.Width * .3, target.Bounds.Height * .5), window)!.Value;
                    Require(window.InputHitTest(point) is Avalonia.Visual hit &&
                        (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit)),
                        "actual legacy picker row owns exact physical target");
                    window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                    // A plain pointer pick commits but the established
                    // picker keeps its search open when the model has no
                    // effort levels. Only keyboard Enter/Escape closes it.
                    try
                    {
                        WaitFor(() => Dispatch(vm) == legacySelection &&
                            vm.SelectedProvider?.InstanceId == instance && vm.SelectedModel?.Id == legacyId &&
                            vm.IsModelPickerOpen && popup.IsOpen && search.IsFocused,
                            "explicit physical legacy row selects exact model in the existing open picker");
                    }
                    catch (InvalidOperationException)
                    {
                        Console.WriteLine($"Native legacy picker diagnostic: provider={vm.SelectedProvider?.InstanceId}; model={vm.SelectedModel?.Id}; effort={vm.SelectedEffort}; dispatch={Dispatch(vm)}; open={vm.IsModelPickerOpen}; popup={popup.IsOpen}; searchFocused={search.IsFocused}");
                        throw;
                    }
                    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    WaitFor(() => !vm.IsModelPickerOpen && !popup.IsOpen && Dispatch(vm) == legacySelection,
                        "physical Escape closes actual picker without changing the explicitly selected legacy model");
                    Console.WriteLine("Native legacy auto-default popup: actual physical legacy pick commits in-place, then Escape closes without changing selection.");
                    Catalog(vm, provider with { Models = [legacy] });
                    Require(Dispatch(vm) == legacySelection && vm.SelectedModel?.IsLegacy == true &&
                        reader.ReadModelOrder(instance).SequenceEqual([legacyId, modernId]) &&
                        reader.ListThreads().Count == 0 && reader.ReadComposerQueue().Count == 0 &&
                        input.Text is null or "",
                        "explicit legacy identity survives known same-catalog refresh, without a send or write");
                    Console.WriteLine("Native legacy auto-default vector: modern picked from legacy-first catalog, legacy-only refresh has no default, physical explicit legacy choice retained.");
                }
                finally { window.Close(); type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null); }
            }

            // A separate persisted conversation references the same legacy
            // model. A known catalog may not silently migrate that identity.
            var savedDb = Path.Combine(fixture.FullName, "saved.db");
            using (var store = new SqliteOrchestrationEngine(savedDb))
            {
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                var saved = store.CreateThread("fixture-project", "Fixture", "Saved legacy model", legacySelection);
                var root = fixture.CreateSubdirectory("checkout").FullName;
                store.WriteSetting("project.location:" + saved.ProjectId, root);
                using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(savedDb);
                var vm = new MainWindowViewModel(store) { ActiveThread = saved };
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var window = new MainWindow { Width = 1250, Height = 830, DataContext = vm };
                try
                {
                    window.Show(); window.Activate();
                    var trigger = window.FindControl<Composer>("ChatComposer")!.FindControl<Button>("ModelPickerButton")!;
                    Catalog(vm, provider);
                    WaitFor(() => vm.ActiveThread?.ThreadId == saved.ThreadId && Dispatch(vm) == legacySelection &&
                        trigger.IsEffectivelyVisible && trigger.GetVisualDescendants().OfType<TextBlock>()
                            .Any(label => label.IsEffectivelyVisible && label.Text == vm.ActiveModelTriggerLabel),
                        "actual existing saved legacy conversation retains exact dispatch selection");
                    Catalog(vm, provider with { Models = [modern] });
                    Require(Dispatch(vm) is null && vm.ActiveThread?.Selection == legacySelection &&
                        reader.GetThread(saved.ThreadId)?.Selection == legacySelection,
                        "temporarily missing saved legacy remains stored and cannot dispatch an implicit alternate");
                    Catalog(vm, provider);
                    Require(Dispatch(vm) == legacySelection && reader.GetThread(saved.ThreadId) is { Turns.Count: 0 } original &&
                        original.Selection == legacySelection && reader.ReadComposerQueue().Count == 0 &&
                        reader.ReadSetting("project.location:" + saved.ProjectId) == root,
                        "restored catalog reopens exact saved legacy identity without provider dispatch or storage rewrite");
                    Console.WriteLine("Native legacy auto-default controls: existing durable legacy thread survives missing/restored catalog without implicit substitute or preference rewrite.");
                }
                finally { window.Close(); type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null); }
            }
            Console.WriteLine("Native legacy auto-default accepted: known catalog fallback never chooses retired model; explicit current and saved legacy identities remain exact.");
        }
        finally { fixture.Delete(recursive: true); }
    }
}
