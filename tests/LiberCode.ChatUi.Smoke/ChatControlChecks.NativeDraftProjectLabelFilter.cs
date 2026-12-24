using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen combobox.test.tsx:23 (f4a80a8f1bd5317a), through the native
    // Conversation Start registered-project picker, not generic browser collation.
    internal static void NativeDraftProjectLabelFilter()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string origin = "fixture-origin";
        const string draft = "Keep the unsent label search draft";
        var labels = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [origin] = "Origin",
            ["fixture-resume"] = "Re\u0301sume\u0301",
            ["fixture-cafe"] = "Café",
            ["fixture-other"] = "Other",
            ["fixture-duplicate-a"] = "Dúplica",
            ["fixture-duplicate-b"] = "Duplica"
        };
        var fixture = Directory.CreateTempSubdirectory("lc-draft-project-label-filter-");
        try
        {
            var database = Path.Combine(fixture.FullName, "fixture.db");
            var model = new ModelSelection("offline-label-fixture", ProviderDriverKind.Claude, "fixture", "");
            using var store = new SqliteOrchestrationEngine(database);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var seeds = labels.Select(pair => store.CreateThread(pair.Key, pair.Value, pair.Value + " fixture", model)).ToArray();
            foreach (var id in labels.Keys)
            {
                store.WriteSetting("project.location:" + id, fixture.CreateSubdirectory(id).FullName);
                store.WriteSetting(ProjectConfiguration.SettingKey(id), new ProjectConfiguration { DefaultModel = model }.Serialize());
            }
            var registrations = labels.Keys.ToDictionary(id => id, id => reader.ReadSetting("project.location:" + id));
            var configurations = labels.Keys.ToDictionary(id => id, id => reader.ReadSetting(ProjectConfiguration.SettingKey(id)));
            var vm = new MainWindowViewModel(store) { ActiveThread = seeds.Single(thread => thread.ProjectId == origin) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm,
                new ProviderInstanceInfo[] { new(model.InstanceId, model.Driver, "Offline fixture", "", true, true,
                    [new(model.ModelId, "Fixture", model.Driver, [], "")]) });
            var window = new MainWindow { Width = 1440, Height = 900, DataContext = vm };
            try
            {
                window.Show();
                window.Activate();
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var trigger = composer.FindControl<Button>("DraftProjectTrigger")!;
                WaitFor(() => input.IsEffectivelyVisible && window.IsActive, "actual origin conversation mounts");
                Require(input.Focus(), "actual origin composer owns new-conversation shortcut");
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.N, mod, PhysicalKey.N, "n");
                var picker = window.OwnedWindows.SingleOrDefault(child => child.IsVisible &&
                    child.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "PaletteSearchBox")) ?? window;
                picker.KeyRelease(Key.N, mod, PhysicalKey.N, "n");
                ChooseNativeShortcutProject(window, labels[origin]);
                WaitFor(() => vm.ActiveThread is null && vm.IsProjectDraftOpen && vm.DraftProject?.Id == origin &&
                    trigger.IsEffectivelyVisible && input.IsFocused, "registered local source draft mounts through normal shortcut");
                var source = vm.DraftProject!;
                var visitProperty = typeof(MainWindowViewModel).GetProperty("ComposerDraftVisit", hidden)!;
                long ReadVisit() => (long)visitProperty.GetValue(vm)!;
                var sourceVisit = ReadVisit();
                window.KeyTextInput(draft);
                RunTimerLoop();
                WaitFor(() => input.Text == draft && reader.ReadProjectComposerDraft(origin)?.Body == draft,
                    "actual unsent source text is stored in the temporary database");

                Click(window, trigger);
                WaitFor(() => trigger.ContextMenu is { IsOpen: true } owned &&
                    window.OpenedPopups.Any(x => ReferenceEquals(x.Child, owned)), "actual source project picker opens");
                var menu = trigger.ContextMenu!;
                WaitFor(() => Rows().Length == labels.Count && Rows().All(Visible),
                    "all six fixture-only registered project rows mount with real measurable geometry");
                var originalRows = Rows().ToDictionary(row => ((ProjectOption)row.DataContext!).Id);
                var catalog = vm.NewThreadProjectOptions.ToDictionary(project => project.Id, StringComparer.Ordinal);
                Require(labels.All(pair => originalRows.TryGetValue(pair.Key, out var row) &&
                    ReferenceEquals(row.DataContext, catalog[pair.Key]) && row.Header is string header && header == pair.Value &&
                    catalog[pair.Key].Name == pair.Value) && !originalRows[origin].IsEffectivelyEnabled &&
                    originalRows.Where(pair => pair.Key != origin).All(pair => pair.Value.IsEffectivelyEnabled),
                    "exact original registration owners and composed/decomposed visible labels, disabled current source");
                var search = menu.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "DraftProjectSearchInput");
                WaitFor(() => search.IsFocused && search.IsEffectivelyVisible && string.IsNullOrEmpty(search.Text),
                    "the actual empty dropdown text box owns the keyboard");
                var popup = TopLevel.GetTopLevel(search)!;
                Match("oth", ["fixture-other"], "ordinary substring case works before accent search");
                CheckUnchanged();
                Console.WriteLine("native draft project label filter preflight: six exact real registered rows and physical popup keyboard, unchanged literal labels, ordinary query and unsent owner verified");

                Match("résumé", ["fixture-resume"],
                    "native draft project label filter red: composed query must find the original decomposed display label");
                Match("resume", ["fixture-resume"], "unaccented query finds decomposed display label");
                Match("cafe\u0301", ["fixture-cafe"], "decomposed query finds composed display label");
                Match("oth", ["fixture-other"], "unrelated ordinary label remains exact");
                Match("duplica", ["fixture-duplicate-a", "fixture-duplicate-b"],
                    "two distinct registrations with the same accent-insensitive label stay distinct visible candidates");
                PopupKey(Key.Enter, PhysicalKey.Enter);
                Pump(100);
                Require(menu.IsOpen && ShownIds().Order(StringComparer.Ordinal).SequenceEqual(
                    new[] { "fixture-duplicate-a", "fixture-duplicate-b" }), "physical Enter cannot choose an ambiguous display-name match");
                CheckUnchanged();
                Match("\u0301", [], "an isolated ignorable combining mark is not an empty query and claims no project");
                Match("does-not-exist", [], "nonmatching project still shows actual empty state");
                PopupKey(Key.Enter, PhysicalKey.Enter);
                Require(menu.IsOpen, "zero matches cannot select a destination");
                CheckUnchanged();
                PopupKey(Key.Escape, PhysicalKey.Escape);
                WaitFor(() => !menu.IsOpen && trigger.IsFocused, "physical Escape closes picker and restores source trigger focus");
                CheckUnchanged();
                Console.WriteLine("native draft project label filter accepted: NFC/NFD and unaccented display queries, original labels/owners, two-way ambiguity and no route/write/send");

                MenuItem[] Rows() => menu.Items.OfType<MenuItem>().Where(row => row.DataContext is ProjectOption).ToArray();
                static bool Visible(MenuItem row) => row.IsEffectivelyVisible && row.IsAttachedToVisualTree() &&
                    row.Bounds.Width > 0 && row.Bounds.Height > 0;
                string[] ShownIds() => Rows().Where(Visible).Select(row => ((ProjectOption)row.DataContext!).Id).ToArray();
                void Match(string query, string[] expected, string witness)
                {
                    Require(menu.IsOpen && search.Focus() && search.IsFocused && ReferenceEquals(TopLevel.GetTopLevel(search), popup),
                        "same owned popup search keeps physical focus");
                    popup.KeyPress(Key.A, mod, PhysicalKey.A, "a");
                    popup.KeyRelease(Key.A, mod, PhysicalKey.A, "a");
                    popup.KeyTextInput(query);
                    WaitFor(() => search.Text == query, "native keyboard inputs the exact Unicode query bytes");
                    WaitFor(() => ShownIds().Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)) &&
                        menu.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "DraftProjectSearchEmpty").IsEffectivelyVisible ==
                            (expected.Length == 0), witness);
                    Require(Rows().All(row => row.DataContext is ProjectOption project &&
                        ReferenceEquals(originalRows[project.Id], row) && ReferenceEquals(catalog[project.Id], project) &&
                        row.Header is string original && original == labels[project.Id]), "search projects display only; no row identity or label replacement");
                }
                void PopupKey(Key key, PhysicalKey physical)
                {
                    popup.KeyPress(key, RawInputModifiers.None, physical, null);
                    (menu.IsOpen ? popup : window).KeyRelease(key, RawInputModifiers.None, physical, null);
                }
                void CheckUnchanged()
                {
                    Require(ReferenceEquals(vm.DraftProject, source) && ReadVisit() == sourceVisit &&
                        vm.IsProjectDraftOpen && vm.ActiveThread is null && input.Text == draft &&
                        reader.ReadProjectComposerDraft(origin)?.Body == draft &&
                        labels.Keys.Where(id => id != origin).All(id => reader.ReadProjectComposerDraft(id) is null) &&
                        reader.ListThreads().Count == seeds.Length && reader.ListThreads().All(thread => thread.Turns.Count == 0) &&
                        reader.ReadComposerQueue().Count == 0 &&
                        registrations.All(pair => reader.ReadSetting("project.location:" + pair.Key) == pair.Value) &&
                        configurations.All(pair => reader.ReadSetting(ProjectConfiguration.SettingKey(pair.Key)) == pair.Value),
                        "no label filtering/ambiguous Enter mutates the source draft owner, registrations, configuration, queue or actual sessions");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
