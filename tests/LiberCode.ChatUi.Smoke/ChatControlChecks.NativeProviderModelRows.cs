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
    // Frozen ProviderSettingsForm.test.ts:81,91. Use absent fixture executables,
    // no account or model probe can start a real provider; persistence is local.
    internal static void NativeProviderModelRows()
    {
        var root = Directory.CreateTempSubdirectory("libercode-provider-rows-");
        try
        {
            const string key = "providers.configured";
            var path = Path.Combine(root.FullName, "settings.db");
            using var store = new SqliteOrchestrationEngine(path);
            var first = new ProviderInstanceInfo("models-first", ProviderDriverKind.Claude, "First fixture",
                "", false, false, [], new(BinaryPath: Path.Combine(root.FullName, "nonexistent-a"),
                    LaunchArguments: "--first", CustomModels: "alpha,beta"));
            var second = new ProviderInstanceInfo("models-second", ProviderDriverKind.Claude, "Second fixture",
                "", false, false, [], new(BinaryPath: Path.Combine(root.FullName, "nonexistent-b"),
                    LaunchArguments: "--second", CustomModels: "peer"));
            var blankPeer = new ProviderInstanceInfo("models-blank", ProviderDriverKind.Claude, "Blank fixture",
                "", false, false, [], new(BinaryPath: Path.Combine(root.FullName, "nonexistent-c"),
                    LaunchArguments: "--blank"));
            var schema = LiberCodeJsonContext.Default.ListProviderInstanceInfo;
            var original = JsonSerializer.Serialize([first, second, blankPeer], schema);
            store.WriteSetting(key, original);
            var settings = new SettingsViewModel([first, second, blankPeer], [], new ProviderSetup(root.FullName),
                new ProviderSecrets(Path.Combine(root.FullName, "credentials")), []);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(settings, null);
            typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(settings,
                new ScheduledTasksPageViewModel(() => throw new InvalidOperationException(), () => [], () => [], _ => [],
                    _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), _ => false));
            var writes = 0;
            settings.ProviderConfigurationChanged += providers =>
            {
                store.WriteSetting(key, JsonSerializer.Serialize(providers.ToList(), schema));
                writes++;
            };
            settings.OpenPage("Providers");
            var window = new SettingsWindow { DataContext = settings, Width = 1100, Height = 890 };
            try
            {
                window.Show();
                window.Activate();
                Pump(120);
                var overlay = window.FindControl<Grid>("ProviderInstanceOverlay")!;
                Open(first);
                Require(settings.ProviderCustomModels == "alpha,beta" && settings.ProviderArguments == "--first" &&
                    writes == 0 && store.ReadSetting(key) == original &&
                    (overlay.GetVisualDescendants().OfType<TextBox>().Any(box => box.IsEffectivelyVisible && box.Text == "alpha,beta") ||
                    Inputs().Select(box => box.Text).SequenceEqual(new[] { "alpha", "beta" })),
                    "the actual offline provider editor mounted the original configured model IDs without saving");
                Console.WriteLine("native provider model row preflight: actual offline editor, original model IDs and untouched SQLite");
                var add = FindAdd();
                Require(add is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && Inputs().Length == 2,
                    "native provider model rows red: configured model IDs must mount as individually editable rows with Add");
                var initial = Inputs();
                var initialOwners = initial.Select(box => box.DataContext).ToArray();
                ClickOwned(add!);
                WaitFor(() => Inputs().Length == 3, "the physical Add button appends one visible blank model row");
                var added = Inputs();
                Require(added[2].Text == "" && ReferenceEquals(added[0].DataContext, initialOwners[0]) &&
                    ReferenceEquals(added[1].DataContext, initialOwners[1]) && writes == 0 && store.ReadSetting(key) == original,
                    "adding a blank live draft keeps existing rows and has no persistence side effect");

                var focused = added[0];
                focused.BringIntoView();
                Pump(60);
                Require(focused.Focus(), "the original model ID has actual native input focus");
                focused.SelectionStart = 1;
                focused.SelectionEnd = 3;
                var sameBacking = settings.ProviderCustomModels;
                settings.ProviderCustomModels = sameBacking;
                // The same list can arrive through the already supported newline separator.
                // Exercise a real backing-property change, not only an equal-string no-op.
                settings.ProviderCustomModels = "alpha\nbeta\n";
                Pump(100);
                var echoed = Inputs();
                Require(echoed.SequenceEqual(added) && echoed[0].IsFocused && echoed[0].SelectionStart == 1 &&
                    echoed[0].SelectionEnd == 3 && echoed[2].Text == "" && writes == 0,
                    "same-element backing publication preserves the actual native rows, focus, selection and blank row");

                // A backing observer can synchronously publish a *different*
                // value while the row's own backing assignment is notifying.
                // This is a new authoritative observation, not a self echo.
                var nestedWrites = 0;
                System.ComponentModel.PropertyChangedEventHandler nestedBacking = (_, change) =>
                {
                    if (change.PropertyName != nameof(SettingsViewModel.ProviderCustomModels) ||
                        nestedWrites != 0 || settings.ProviderCustomModels != "alpha-live,beta,") return;
                    nestedWrites++;
                    settings.ProviderCustomModels = "nested,authoritative";
                };
                settings.PropertyChanged += nestedBacking;
                try
                {
                    echoed[0].BringIntoView();
                    Pump(80);
                    Require(echoed[0].Focus() && echoed[0].IsFocused,
                        "the actual retained row owns the input before nested backing publication");
                    echoed[0].SelectAll();
                    window.KeyTextInput("alpha-live");
                    Pump(100);
                }
                finally { settings.PropertyChanged -= nestedBacking; }
                var nested = Inputs();
                Require(nestedWrites == 1 && settings.ProviderCustomModels == "nested,authoritative" &&
                    nested.Select(box => box.Text).SequenceEqual(new[] { "nested", "authoritative" }) &&
                    nested.All(box => added.All(prior => !ReferenceEquals(prior.DataContext, box.DataContext))) &&
                    writes == 0 && store.ReadSetting(key) == original,
                    "a nested distinct backing observation reseeds the same exact editor instead of becoming a suppressed echo");

                // Invalidation of an old backing can itself synchronously
                // notify feedback. Open another actual provider in that callback
                // and give it one live blank row. Both backings are now empty:
                // value equality alone must not let the old callback drop it.
                settings.ProviderFeedback = "fixture prior editor feedback";
                var switchedDuringInvalidation = 0;
                System.ComponentModel.PropertyChangedEventHandler switchEditor = (_, change) =>
                {
                    if (change.PropertyName != nameof(SettingsViewModel.ProviderFeedback) ||
                        switchedDuringInvalidation != 0 || settings.ProviderFeedback.Length != 0 ||
                        settings.SelectedProvider?.Instance.InstanceId != first.InstanceId) return;
                    switchedDuringInvalidation++;
                    settings.OpenProviderInstanceCommand.Execute(new SettingsProvider(blankPeer));
                    // Invoke the same production Add command with the exact new
                    // collection, before any dispatcher pump returns to the old
                    // notification. Reflect just these additions so the fixture
                    // still compiles against the old product.
                    var rows = typeof(SettingsViewModel).GetProperty("ProviderCustomModelRows")!.GetValue(settings);
                    var addNew = (System.Windows.Input.ICommand)typeof(SettingsViewModel)
                        .GetProperty("AddProviderCustomModelCommand")!.GetValue(settings)!;
                    addNew.Execute(rows);
                };
                settings.PropertyChanged += switchEditor;
                try { settings.ProviderCustomModels = ""; }
                finally { settings.PropertyChanged -= switchEditor; }
                WaitFor(() => switchedDuringInvalidation == 1 &&
                    settings.SelectedProvider?.Instance.InstanceId == blankPeer.InstanceId &&
                    !settings.IsDetectingProvider, "feedback invalidation opens the independent blank provider");
                Pump(100);
                Require(settings.ProviderCustomModels.Length == 0 && settings.IsProviderInstanceOpen &&
                    Inputs() is [var liveBlank] && liveBlank.Text == "" &&
                    nested.All(prior => !ReferenceEquals(prior.DataContext, liveBlank.DataContext)) &&
                    writes == 0 && store.ReadSetting(key) == original,
                    "an old invalidation callback with the same backing cannot retire the newly opened owner's live blank row");

                Open(first);
                settings.ProviderCustomModels = "external,replacement";
                Pump(100);
                var replaced = Inputs();
                Require(replaced.Select(box => box.Text).SequenceEqual(new[] { "external", "replacement" }) &&
                    replaced.All(box => nested.All(prior => !ReferenceEquals(prior.DataContext, box.DataContext))) &&
                    replaced.All(box => added.All(prior => !ReferenceEquals(prior.DataContext, box.DataContext))) &&
                    writes == 0 && store.ReadSetting(key) == original,
                    "a genuinely different backing projection replaces old row owners without touching saved configuration");

                // Capture the real native command parameters before changing the provider.
                var retiredAdd = FindAdd()!;
                var oldAddCommand = retiredAdd.Command!;
                var oldAddParameter = retiredAdd.CommandParameter;
                var retiredRemove = FindRemove(replaced[0]);
                var oldRemoveCommand = retiredRemove.Command!;
                var oldRemoveParameter = retiredRemove.CommandParameter;
                Open(second);
                oldAddCommand.Execute(oldAddParameter);
                oldRemoveCommand.Execute(oldRemoveParameter);
                replaced[0].Text = "late stale edit";
                Pump(120);
                Require(Inputs().Select(box => box.Text).SequenceEqual(new[] { "peer" }) &&
                    settings.ProviderCustomModels == "peer" && writes == 0 && store.ReadSetting(key) == original,
                    "retired row edits and captured Add/Remove commands cannot change another provider editor");

                Open(first);
                Edit(Inputs()[0], "alpha,new");
                var save = overlay.GetVisualDescendants().OfType<Button>()
                    .Single(button => ReferenceEquals(button.Command, settings.SaveProviderInstanceCommand));
                ClickOwned(save);
                Require(settings.IsProviderInstanceOpen && settings.HasProviderFeedback &&
                    overlay.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                        block.Name == "ProviderCustomModelRowsError" && block.IsEffectivelyVisible && !string.IsNullOrEmpty(block.Text)) &&
                    writes == 0 && store.ReadSetting(key) == original,
                    "a comma inside one model row retains the draft and refuses Save without treating it as extra IDs");
                Edit(Inputs()[0], "alpha-new");
                ClickOwned(FindAdd()!);
                WaitFor(() => Inputs().Length == 3, "one blank model row is available after correcting the draft");
                ClickOwned(FindAdd()!);
                WaitFor(() => Inputs().Length == 4, "a second independent row is appended");
                Edit(Inputs()[3], "gamma");
                ClickOwned(FindRemove(Inputs()[1]));
                WaitFor(() => Inputs().Length == 3, "the precise Remove control removes only its own model row");
                Require(Inputs().Select(box => box.Text).SequenceEqual(new[] { "alpha-new", "", "gamma" }) &&
                    settings.ProviderCustomModels == "alpha-new,,gamma" && writes == 0 &&
                    store.ReadSetting(key) == original,
                    "Add/Edit/Remove manages separate model IDs and an empty live row without publishing prematurely");
                ClickOwned(save);
                Require(writes == 1 && !settings.IsProviderInstanceOpen, "the actual Save publishes the edited model list once");
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                var savedRaw = reopened.ReadSetting(key)!;
                var persisted = JsonSerializer.Deserialize(savedRaw, schema)!;
                var saved = persisted.Single(item => item.InstanceId == first.InstanceId);
                Require(saved.Configuration?.CustomModels == "alpha-new,,gamma" &&
                    saved.Configuration?.LaunchArguments == "--first" &&
                    persisted.Single(item => item.InstanceId == second.InstanceId).Configuration == second.Configuration &&
                    persisted.Single(item => item.InstanceId == blankPeer.InstanceId).Configuration == blankPeer.Configuration &&
                    ProviderSetup.ConfiguredModels(saved).Select(model => model.Id).SequenceEqual(new[] { "alpha-new", "gamma" }),
                    "cold SQLite read confirms backward-compatible model IDs, ignored blank and preserved unrelated instance/configuration");
                Open(saved);
                Require(Inputs().Select(box => box.Text).SequenceEqual(new[] { "alpha-new", "", "gamma" }),
                    "reopening the saved model list reconstructs its rows");

                // Existing oversized legacy lists must not be truncated or eagerly
                // migrated just to fit the bounded row editor.
                var legacy = string.Join(",", Enumerable.Range(0, 257).Select(index => $"old-{index}"));
                Open(saved with { Configuration = saved.Configuration! with { CustomModels = legacy } });
                var literal = overlay.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(box =>
                    box.Name == "ProviderCustomModelLiteralInput" && box.IsEffectivelyVisible);
                Require(literal is not null && literal.Text == legacy && settings.ProviderCustomModels == legacy &&
                    Inputs().Length == 0 && writes == 1 && reopened.ReadSetting(key) == savedRaw,
                    "oversized legacy lists keep the original literal editor and all existing IDs without a write");

                void Open(ProviderInstanceInfo provider)
                {
                    settings.OpenProviderInstanceCommand.Execute(new SettingsProvider(provider));
                    WaitFor(() => overlay.IsEffectivelyVisible && !settings.IsDetectingProvider, "offline instance editor opens");
                    overlay.GetVisualDescendants().OfType<Expander>().Single().IsExpanded = true;
                    Pump(140);
                }

                TextBox[] Inputs() => overlay.GetVisualDescendants().OfType<TextBox>()
                    .Where(box => box.Name == "ProviderCustomModelRowInput" && box.IsEffectivelyVisible).ToArray();
                Button? FindAdd() => overlay.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => button.Name == "AddProviderCustomModelRow" && button.IsEffectivelyVisible);
                Button FindRemove(TextBox row) => overlay.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Name == "RemoveProviderCustomModelRow" &&
                        button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, row.DataContext));
                void ClickOwned(Button button)
                {
                    button.BringIntoView();
                    Pump(80);
                    Require(button.IsEffectivelyEnabled && window.InputHitTest(Center(button, window)) is Visual hit &&
                        (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)), "the actual model-editor button owns its physical hit");
                    Click(window, button);
                    Pump(100);
                }
                void Edit(TextBox input, string value)
                {
                    input.BringIntoView();
                    Pump(80);
                    Require(input.Focus() && input.IsFocused, "the actual model ID row owns focus");
                    input.SelectAll();
                    window.KeyTextInput(value);
                    Pump(80);
                    Require(input.Text == value, "the exact model ID is present in the native row editor");
                }
            }
            finally { window.Close(); }
        }
        finally { root.Delete(recursive: true); }
    }
}
