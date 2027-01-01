using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProviderModelVisibilityPeer563()
    {
        const string instance = "codex_work";
        const string other = "claude_work";
        const string hiddenKey = "composer.hiddenModels:codex_work";
        const string peerOrderKey = "composer.modelOrder:claude_work";
        const string peerHiddenKey = "composer.hiddenModels:claude_work";
        const string ownOrderKey = "composer.modelOrder:codex_work";
        using var root = new TempInspectorFindDirectory();
        var database = Path.Combine(root.Root.FullName, "preferences.db");
        using var storeA = new SqliteOrchestrationEngine(database);
        storeA.WriteSetting("providers.configured", "[]");
        storeA.WriteSetting("providers.enableUpdateChecks", "false");
        storeA.WriteHiddenProviderModels(instance, ["astra"]);
        storeA.WriteModelOrder(instance, ["sol"]);
        storeA.WriteHiddenProviderModels(other, ["opus"]);
        storeA.WriteModelOrder(other, ["sonnet", "opus"]);
        // An otherwise-empty real desktop would allocate a scratch project
        // during startup. Model an ordinary previously archived local project
        // with a now-missing, fixture-only checkout instead. Both the archive
        // and missing-path guards are legitimate persisted startup states: no
        // active owner, scratch creation, worktree/detection or Git subprocess.
        var project = Guid.NewGuid().ToString("N");
        var formerCheckout = root.Root.CreateSubdirectory("old-checkout");
        var location = formerCheckout.FullName;
        Require(storeA.TryRegisterLocalProject(project, location, out _), "register isolated fixture checkout");
        var projectSettings = new ProjectConfiguration { Archived = true }.Serialize();
        storeA.WriteSetting(ProjectConfiguration.SettingKey(project), projectSettings);
        var selection = Selection with { InstanceId = instance, ModelId = "astra" };
        var thread = storeA.CreateThread(project, "Fixture", "Archived inert conversation", selection);
        storeA.WriteComposerDraft(thread.ThreadId, "Keep this draft.");
        storeA.WriteThreadUiStates([new(thread.ThreadId, new ThreadUiState(false, false, true, null, true, null, null, null))]);
        formerCheckout.Delete(); // only a new empty synthetic directory
        using var storeB = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var originalThread = JsonSerializer.Serialize(storeA.GetThread(thread.ThreadId), LiberCodeJsonContext.Default.ThreadRecord);
        var originalState = storeA.ReadThreadUiStates()[thread.ThreadId];
        var ownOrder = storeA.ReadSetting(ownOrderKey);
        var peerOrder = storeA.ReadSetting(peerOrderKey);
        var peerHidden = storeA.ReadSetting(peerHiddenKey);
        Require(ownOrder is not null && peerOrder is not null && peerHidden is not null,
            "fixture starts with independently saved order and sibling visibility");

        // Deliberately synthetic presentation inventory, NOT provider discovery,
        // detection, authentication or form bootstrapping. The real MainWindow
        // delegates retain their durable backing and per-VM cache. No fake
        // writer, actual provider configuration, executable or secret lookup.
        var descriptor = new ProviderInstanceInfo(instance, ProviderDriverKind.Codex, "Synthetic model inventory",
            "", false, false,
            [new("sol", "Sol", ProviderDriverKind.Codex, ["high"], "high"),
             new("astra", "Astra", ProviderDriverKind.Codex, ["high"], "high"),
             new("luna", "Luna", ProviderDriverKind.Codex, ["high"], "high")]);
        var a = new MainWindowViewModel(storeA);
        a.Settings.StopProviderBackgroundRefresh();
        var b = new MainWindowViewModel(storeB);
        b.Settings.StopProviderBackgroundRefresh();
        SettingsWindow? windowA = null, windowB = null;
        try
        {
            InitializeRows(a);
            InitializeRows(b);
            windowA = Mount(a.Settings);
            windowB = Mount(b.Settings);

            var staleAstra = Row(a.Settings, "astra");
            var staleLuna = Row(a.Settings, "luna");
            Require(staleAstra.IsHidden && !staleLuna.IsHidden && Row(b.Settings, "astra").IsHidden &&
                    !Row(b.Settings, "luna").IsHidden && Hidden(storeA, "astra") && Hidden(storeB, "astra") &&
                    a.Providers.Count == 0 && b.Providers.Count == 0 && UnrelatedUnchanged(),
                "both independent actual settings windows have the same synthetic initial visibility and durable controls");
            // Prove the retained stale Astra row was the real initial Show
            // action, not a constructed fake callback parameter after the peer edit.
            var initialAstra = ButtonFor(windowA, a.Settings, staleAstra);
            Require(initialAstra.Content is string label && label == staleAstra.VisibilityLabel,
                "the stale native Show button is bound to the exact initial Astra row");
            Console.WriteLine("Native model visibility 563: independent native preference windows, initial frozen rows and raw controls.");

            Press(windowB, b.Settings, Row(b.Settings, "luna"));
            Require(Hidden(storeA, "astra", "luna") && Hidden(storeB, "astra", "luna") &&
                    Row(b.Settings, "luna").IsHidden && Row(b.Settings, "astra").IsHidden &&
                    ReferenceEquals(Row(a.Settings, "astra"), staleAstra) &&
                    ReferenceEquals(Row(a.Settings, "luna"), staleLuna) && !staleLuna.IsHidden &&
                    UnrelatedUnchanged(), "peer's physical Hide Luna changes only Luna while A retains its stale initial UI");
            Console.WriteLine("Native model visibility 563: real peer Luna hide kept original Astra, independent order, sibling and inert archived owner.");

            // A now explicitly requests Show Astra based on the old physical
            // row. The previous whole-list writer silently erased Luna.
            Press(windowA, a.Settings, staleAstra);
            var afterAstra = storeB.ReadHiddenProviderModels(instance);
            Require(!afterAstra.Contains("astra", StringComparer.Ordinal) && UnrelatedUnchanged(),
                "stale physical Show Astra commits that model only and unrelated durable fields still match");
            Console.WriteLine($"Native model visibility 563: stale physical Show Astra observed hidden={string.Join(",", afterAstra)}.");
            Require(Hidden(storeA, "luna") && Hidden(storeB, "luna"),
                "stale physical Show Astra preserves the peer's hidden Luna");
            Require(!Row(a.Settings, "astra").IsHidden && Row(a.Settings, "luna").IsHidden,
                "successful local projection refreshes the peer visibility bit too");

            // The same-model ABA/idempotence direction: B still shows Sol's
            // initial Hide action. A hides Sol first; that stale identical user
            // intent must not toggle the live bit back to visible.
            var staleSol = Row(b.Settings, "sol");
            Require(!staleSol.IsHidden, "peer B retains initial Hide Sol action");
            Press(windowA, a.Settings, Row(a.Settings, "sol"));
            Require(Hidden(storeB, "luna", "sol") && ReferenceEquals(Row(b.Settings, "sol"), staleSol) &&
                    !staleSol.IsHidden && UnrelatedUnchanged(), "fresh Hide Sol has applied while peer B remains stale");
            var beforeDuplicate = storeB.ReadSetting(hiddenKey);
            Press(windowB, b.Settings, staleSol);
            Require(Hidden(storeA, "luna", "sol") && Hidden(storeB, "luna", "sol") &&
                    storeB.ReadSetting(hiddenKey) == beforeDuplicate && Row(b.Settings, "sol").IsHidden &&
                    Row(b.Settings, "luna").IsHidden && !Row(b.Settings, "astra").IsHidden && UnrelatedUnchanged(),
                "stale identical Hide Sol is idempotent and reads back the authoritative durable preference");
            Console.WriteLine("Native model visibility 563: physical stale Show, same-bit idempotent Hide, exact peer projection and preserved order/archived owner.");
        }
        finally
        {
            windowB?.Close();
            windowA?.Close();
            b.CloseOrchestration();
            a.CloseOrchestration();
            Pump(30);
        }

        void InitializeRows(MainWindowViewModel vm)
        {
            var settings = vm.Settings;
            Require(settings.HiddenProviderModelsReader is { } && settings.ProviderModelOrderReader is { } &&
                    settings.ProviderModelOrderWriter is { },
                "real workspace preference delegates are bound");
            // Read through the real preference delegate to populate the same
            // cache the former form projection used. Never replace delegates.
            var hidden = settings.HiddenProviderModelsReader!(instance);
            var order = settings.ProviderModelOrderReader!(instance);
            Require(hidden.SequenceEqual(["astra"]) && order.SequenceEqual(["sol"]),
                "real preference reader sees the exact frozen initial data");
            settings.OpenPage("Providers");
            settings.SelectedProvider = new SettingsProvider(descriptor);
            settings.IsNewProvider = false;
            // Current initial form projection is private. Use only the public
            // collection to seed its synthetic view rows. Every subsequent
            // refresh runs actual production callbacks without reinjection.
            foreach (var model in descriptor.Models)
                settings.ProviderModelOrderRows.Add(new(model.Id, model.Label, false,
                    model.Id != "sol", model.Id != "luna", hidden.Contains(model.Id, StringComparer.Ordinal)));
            Require(settings.CanEditProviderModelOrder && !settings.IsDetectingProvider &&
                    !settings.IsRefreshingProviderStatuses, "synthetic inventory is available without detection");
        }

        SettingsWindow Mount(SettingsViewModel settings)
        {
            var window = new SettingsWindow { DataContext = settings, Width = 1100, Height = 900 };
            window.Show();
            window.Activate();
            Pump(100);
            settings.IsProviderInstanceOpen = true;
            WaitFor(() => window.FindControl<Grid>("ProviderInstanceOverlay") is { IsEffectivelyVisible: true },
                "actual model settings overlay presentation");
            var overlay = window.FindControl<Grid>("ProviderInstanceOverlay")!;
            Expander? advanced = null;
            WaitFor(() => (advanced = overlay.GetVisualDescendants().OfType<Expander>().SingleOrDefault(control =>
                control.IsAttachedToVisualTree() && control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0)) is not null,
                "actual mounted provider settings advanced expander owns the synthetic overlay");
            advanced!.IsExpanded = true;
            Pump(100);
            return window;
        }

        bool UnrelatedUnchanged() =>
            storeA.ReadSetting(ownOrderKey) == ownOrder && storeB.ReadSetting(ownOrderKey) == ownOrder &&
            storeA.ReadSetting(peerHiddenKey) == peerHidden && storeB.ReadSetting(peerHiddenKey) == peerHidden &&
            storeA.ReadSetting(peerOrderKey) == peerOrder && storeB.ReadSetting(peerOrderKey) == peerOrder &&
            storeA.ReadSetting("providers.configured") == "[]" && storeB.ReadSetting("providers.configured") == "[]" &&
            storeA.ReadSetting("providers.enableUpdateChecks") == "false" &&
            storeB.ReadSetting("providers.enableUpdateChecks") == "false" &&
            storeA.ReadComposerDraft(thread.ThreadId) == "Keep this draft." &&
            storeB.ReadComposerDraft(thread.ThreadId) == "Keep this draft." &&
            JsonSerializer.Serialize(storeA.GetThread(thread.ThreadId), LiberCodeJsonContext.Default.ThreadRecord) == originalThread &&
            JsonSerializer.Serialize(storeB.GetThread(thread.ThreadId), LiberCodeJsonContext.Default.ThreadRecord) == originalThread &&
            storeA.ReadThreadUiStates()[thread.ThreadId] == originalState && storeB.ReadThreadUiStates()[thread.ThreadId] == originalState &&
            storeA.ListThreads().Count == 1 && storeB.ListThreads().Count == 1 &&
            storeA.ReadProjectLocations().Count == 1 && storeB.ReadProjectLocations().Count == 1 &&
            storeA.ReadProjectLocations().GetValueOrDefault(project) == location &&
            storeB.ReadProjectLocations().GetValueOrDefault(project) == location &&
            storeA.ReadSetting(ProjectConfiguration.SettingKey(project)) == projectSettings &&
            storeB.ReadSetting(ProjectConfiguration.SettingKey(project)) == projectSettings &&
            a.Projects.Count == 1 && b.Projects.Count == 1 && a.Threads.Count == 1 && b.Threads.Count == 1 &&
            a.AvailableProjects.Count == 0 && b.AvailableProjects.Count == 0 &&
            a.Settings.SelectedProject is null && b.Settings.SelectedProject is null &&
            a.ActiveThread is null && b.ActiveThread is null && a.DraftProject is null && b.DraftProject is null &&
            a.SelectedProvider is null && b.SelectedProvider is null && a.SelectedModel is null && b.SelectedModel is null &&
            ReferenceEquals(a.Settings.SelectedProvider?.Instance, descriptor) &&
            ReferenceEquals(b.Settings.SelectedProvider?.Instance, descriptor) &&
            !a.Settings.IsDetectingProvider && !b.Settings.IsDetectingProvider &&
            !a.Settings.IsRefreshingProviderStatuses && !b.Settings.IsRefreshingProviderStatuses &&
            a.Settings.ProviderSecret.Length == 0 && b.Settings.ProviderSecret.Length == 0 &&
            storeA.ReadSetting("desktop.scratch-directory-id") is null && storeB.ReadSetting("desktop.scratch-directory-id") is null &&
            !File.Exists(location) && !Directory.Exists(location);
    }

    private static ModelOrderSettingRow Row(SettingsViewModel settings, string model) =>
        settings.ProviderModelOrderRows.Single(row => row.ModelId == model);

    private static bool Hidden(SqliteOrchestrationEngine store, params string[] ids)
    {
        var actual = store.ReadHiddenProviderModels("codex_work");
        return actual.Count == ids.Length && actual.ToHashSet(StringComparer.Ordinal).SetEquals(ids);
    }

    private static Button ButtonFor(SettingsWindow window, SettingsViewModel settings, ModelOrderSettingRow row)
    {
        var overlay = window.FindControl<Grid>("ProviderInstanceOverlay")!;
        Button? button = null;
        WaitFor(() =>
        {
            button = overlay.GetVisualDescendants().OfType<Button>().SingleOrDefault(control =>
                ReferenceEquals(control.DataContext, row) && ReferenceEquals(control.CommandParameter, row) &&
                ReferenceEquals(control.Command, settings.ToggleProviderModelVisibilityCommand) &&
                control.IsEffectivelyVisible && control.IsEffectivelyEnabled);
            return button is { Bounds.Width: > 0, Bounds.Height: > 0 };
        }, "exact mounted visibility command and owner row");
        return button ?? throw new InvalidOperationException("missing actual model visibility button");
    }

    private static void Press(SettingsWindow window, SettingsViewModel settings, ModelOrderSettingRow row)
    {
        window.Activate();
        window.MouseMove(new Point(10, 10));
        Pump(120);
        var button = ButtonFor(window, settings, row);
        button.BringIntoView();
        Pump(160);
        Point? point = null;
        Point? Hit()
        {
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || !ReferenceEquals(button.DataContext, row) ||
                !ReferenceEquals(button.CommandParameter, row) ||
                !ReferenceEquals(button.Command, settings.ToggleProviderModelVisibilityCommand)) return null;
            foreach (var y in new[] { .5, .2, .8 })
                foreach (var x in new[] { .5, .2, .8 })
                    if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window) is { } p &&
                        window.InputHitTest(p) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit))) return p;
            return null;
        }
        try
        {
            WaitFor(() => (point = Hit()) is not null,
                "actual physical settings model visibility button owns the pointer hit");
        }
        finally
        {
            var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
            Console.WriteLine($"Native model visibility 563 pointer geometry: model={row.ModelId}, active={window.IsActive}, visible={window.IsVisible}, buttonBounds={button.Bounds}, center={center}, centerHit={(center is { } at ? window.InputHitTest(at)?.GetType().Name : null)}, measuredHit={point}, scrolls={string.Join(';', button.GetVisualAncestors().OfType<ScrollViewer>().Select(scroll => $"{scroll.Offset}/{scroll.Viewport}/{scroll.Extent}"))}, popups={window.OpenedPopups.Count()}.");
        }
        window.MouseMove(point!.Value);
        Require(window.InputHitTest(point.Value) is Visual currentHit &&
            (ReferenceEquals(currentHit, button) || button.IsVisualAncestorOf(currentHit)),
            "exact model row still owns the same actual physical hit after pointer movement");
        window.MouseDown(point.Value, MouseButton.Left);
        window.MouseUp(point.Value, MouseButton.Left);
        Pump(110);
    }
}
