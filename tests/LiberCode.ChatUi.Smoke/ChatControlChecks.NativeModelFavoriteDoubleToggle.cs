using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen useSettings.favorites.browser.test.tsx:203, native synchronous
    // local persistence subset only. No asynchronous server-patch echo claim.
    internal static void NativeModelFavoriteDoubleToggle()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-favorite-double-toggle";
        const string targetId = "favorite-target", peerId = "favorite-peer", modelId = "same-fixture-model";
        const string draft = "Keep the original unsent draft.", peerDraft = "Peer draft remains unchanged.";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout");
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSettings([("project.location:" + project, root.FullName),
            ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
        var targetSelection = new ModelSelection(targetId, ProviderDriverKind.Codex, modelId, "default");
        var peerSelection = targetSelection with { InstanceId = peerId };
        var target = new ModelFavorite(targetId, modelId);
        var peer = new ModelFavorite(peerId, modelId);
        // The exact target starts unfavorited (the frozen vector); a same-model
        // peer on another instance is already favorited and must stay so.
        store.WriteModelFavorites([peer]);
        var thread = store.CreateThread(project, "Fixture", "Favorite target", targetSelection);
        var other = store.CreateThread(project, "Fixture", "Favorite peer", peerSelection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        store.WriteComposerDraft(other.ThreadId, peerDraft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        ProviderInstanceInfo[] catalog =
        [
            new(targetId, ProviderDriverKind.Codex, "Target offline fixture", "", true, true,
                [new(modelId, "Fixture common model", ProviderDriverKind.Codex, ["default"], "default")]),
            new(peerId, ProviderDriverKind.Codex, "Peer offline fixture", "", true, true,
                [new(modelId, "Fixture common model", ProviderDriverKind.Codex, ["default"], "default")])
        ];
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0 && store.ReadSetting("providers.configured") == "[]",
            "no registered provider or configured process; inventory is synthetic only");
        var inventory = typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!;
        inventory.SetValue(vm, catalog);
        vm.ActiveThread = store.GetThread(thread.ThreadId);
        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 970, Height = 720, Content = composer };
        window.Show(); window.Activate();
        try
        {
            Pump(150);
            var trigger = composer.FindControl<Button>("ModelPickerButton")!;
            var popup = composer.FindControl<Popup>("ModelPopup")!;
            var picker = composer.FindControl<ProviderModelPicker>("ModelPicker")!;
            var search = picker.FindControl<TextBox>("ModelSearchField")!;
            var input = composer.FindControl<TextBox>("MessageInput")!;
            Require(window.IsActive && input.Text == draft && Unchanged() && Favorites(false),
                "initial exact target absent, same-ID peer present and original session preserved");
            RawClick(trigger);
            WaitFor(() => SamePicker() && search.IsFocused,
                "physical trigger opens the actual native picker and its mounted search");
            window.KeyTextInput(modelId);
            WaitFor(() => SamePicker() && search.Text == modelId && vm.ModelSearch == modelId &&
                Star(targetId, false) is not null && Star(peerId, true) is not null,
                "actual same-model rows in distinct instances are visible with their independent star states");
            Require(Favorites(false) && Unchanged(), "opening and searching the mounted picker do not write preferences");
            var first = Star(targetId, false)!;
            RawClick(first);
            // The native command is synchronous: read from a separate SQLite
            // connection at the actual first click return, before any UI pump.
            Require(Favorites(true) && Unchanged(), "first actual click adds only the exact target favorite durably");
            WaitFor(() => SamePicker() && search.Text == modelId && vm.ModelSearch == modelId &&
                Star(targetId, true) is not null && Star(peerId, true) is not null,
                "same mounted picker refreshes target star without closing or changing peer");
            var current = Star(targetId, true)!;
            RawClick(current);
            Require(Favorites(false) && Unchanged(), "second actual click on the same mounted picker durably removes only the exact target");
            WaitFor(() => SamePicker() && search.Text == modelId && vm.ModelSearch == modelId &&
                Star(targetId, false) is not null && Star(peerId, true) is not null,
                "same mounted picker returns to exact original star states");
            Require(ReferenceEquals(composer.FindControl<ProviderModelPicker>("ModelPicker"), picker) &&
                ReferenceEquals(popup.Child, picker) && Favorites(false) && Unchanged() &&
                observer.ReadSetting("providers.configured") == "[]" && !vm.IsLoadingPickerModelOptions &&
                typeof(SettingsViewModel).GetProperty("IsRefreshingProviderStatuses", hidden)!.GetValue(vm.Settings) is false,
                "same actual picker and durable original favorites, no provider request, turn or draft side effect");
            Console.WriteLine("native model favorite double toggle accepted: same actual mounted picker adds then removes exact original target in durable SQLite, same-ID peer and selected model/drafts unchanged");

            bool SamePicker() => vm.IsModelPickerOpen && popup.IsOpen && picker.IsAttachedToVisualTree() &&
                picker.IsEffectivelyVisible && ReferenceEquals(popup.Child, picker) &&
                ReferenceEquals(picker.DataContext, vm) && ReferenceEquals(TopLevel.GetTopLevel(picker), window);
            Button? Star(string instance, bool favorite) => picker.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.IsArrangeValid && b.Bounds.Width > 0 &&
                (AutomationProperties.GetName(b) is "切换收藏" or "Toggle favorite") &&
                b.DataContext is PickerModel { IsSelectable: true } row && row.Provider.InstanceId == instance &&
                row.Model.Id == modelId && row.IsFavorite == favorite && ReferenceEquals(b.CommandParameter, row) &&
                vm.PickerModels.Contains(row));
            bool Favorites(bool enabled) => observer.ReadModelFavorites() is { } entries &&
                entries.Count == (enabled ? 2 : 1) && entries.ToHashSet().SetEquals(enabled ? new[] { peer, target } : new[] { peer });
            bool Unchanged() => vm.ActiveThread?.ThreadId == thread.ThreadId && vm.SelectedProvider?.InstanceId == targetId &&
                vm.SelectedModel?.Id == modelId && vm.SelectedEffort == "default" && vm.ComposerText == draft &&
                observer.GetThread(thread.ThreadId) is { Turns.Count: 0 } saved && saved.Selection == targetSelection &&
                observer.GetThread(other.ThreadId) is { Turns.Count: 0 } savedPeer && savedPeer.Selection == peerSelection &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.ReadComposerDraft(other.ThreadId) == peerDraft &&
                observer.ReadComposerQueue().Count == 0 && observer.ListThreads().Count == 2;
            void RawClick(Control control)
            {
                var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)
                    ?? throw new InvalidOperationException("Missing actual native picker pointer point.");
                Require(window.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)),
                    "physical click is owned by the exact mounted target control");
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
