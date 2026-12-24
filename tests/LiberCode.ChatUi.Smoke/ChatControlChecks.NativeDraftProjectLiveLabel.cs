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
    // Native product quality: keep the live registered project's display label
    // and filter coherent during the existing open-order menu lifetime.
    internal static void NativeDraftProjectLiveLabel()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string origin = "fixture-origin", targetId = "fixture-target", peerId = "fixture-peer";
        const string original = "Roadmap", renamed = "Planning", renamedAgain = "Strategy";
        const string draft = "Keep this unsent draft";
        var fixture = Directory.CreateTempSubdirectory("lc-draft-project-live-label-");
        try
        {
            var db = Path.Combine(fixture.FullName, "fixture.db");
            var model = new ModelSelection("offline-label-live", ProviderDriverKind.Claude, "fixture", "");
            using var store = new SqliteOrchestrationEngine(db);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var seed = store.CreateThread(origin, "Origin", "Fixture origin", model);
            var targetThread = store.CreateThread(targetId, original, "Fixture target", model);
            var peerThread = store.CreateThread(peerId, "Notes", "Fixture peer", model);
            string[] ids = [origin, targetId, peerId];
            var baseline = new ProjectConfiguration { DefaultModel = model };
            foreach (var id in ids)
            {
                store.WriteSetting("project.location:" + id, fixture.CreateSubdirectory(id).FullName);
                store.WriteSetting(ProjectConfiguration.SettingKey(id), baseline.Serialize());
            }
            var locations = ids.ToDictionary(id => id, id => reader.ReadSetting("project.location:" + id));
            var configurations = ids.ToDictionary(id => id, id => reader.ReadSetting(ProjectConfiguration.SettingKey(id)));
            var vm = new MainWindowViewModel(store) { ActiveThread = seed };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm,
                new ProviderInstanceInfo[] { new(model.InstanceId, model.Driver, "Offline fixture", "", true, true,
                    [new(model.ModelId, "Fixture", model.Driver, [], "")]) });
            var target = vm.Projects.Single(project => project.Id == targetId);
            var window = new MainWindow { Width = 1440, Height = 900, DataContext = vm };
            try
            {
                window.Show(); window.Activate();
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var trigger = composer.FindControl<Button>("DraftProjectTrigger")!;
                WaitFor(() => input.IsEffectivelyVisible && window.IsActive, "actual origin conversation mounts");
                Require(input.Focus(), "actual origin composer owns physical shortcut");
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.N, mod, PhysicalKey.N, "n");
                var picker = window.OwnedWindows.SingleOrDefault(child => child.IsVisible &&
                    child.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "PaletteSearchBox")) ?? window;
                picker.KeyRelease(Key.N, mod, PhysicalKey.N, "n");
                ChooseNativeShortcutProject(window, "Origin");
                WaitFor(() => vm.ActiveThread is null && vm.IsProjectDraftOpen && vm.DraftProject?.Id == origin &&
                    trigger.IsEffectivelyVisible && input.IsFocused, "exact original named draft is mounted");
                var source = vm.DraftProject!;
                var visitProperty = typeof(MainWindowViewModel).GetProperty("ComposerDraftVisit", hidden)!;
                long Visit() => (long)visitProperty.GetValue(vm)!;
                var sourceVisit = Visit();
                window.KeyTextInput(draft);
                RunTimerLoop();
                WaitFor(() => input.Text == draft && reader.ReadProjectComposerDraft(origin)?.Body == draft,
                    "actual local source draft text persists before opening picker");

                var first = Open();
                var firstRow = Row(first, targetId);
                var peerRow = Row(first, peerId);
                var search = Search(first);
                Require(ReferenceEquals(firstRow.DataContext, target) && firstRow.Header is string label && label == original &&
                    firstRow.IsEffectivelyEnabled && peerRow.IsEffectivelyEnabled,
                    "real first popup target and peer retain exact registered owners and initial labels");
                Type(first, search, original);
                WaitFor(() => Shown(first).SequenceEqual([firstRow]) && !Empty(first), "original query shows exactly its actual named project");
                CheckUnchanged(null);

                // Existing native opening-order smoke likewise exercises the
                // production Settings command/property write while the owned
                // popup remains open. This is not a direct model replacement.
                Rename(renamed);
                Require(first.IsOpen && ReferenceEquals(trigger.ContextMenu, first) &&
                    ReferenceEquals(Row(first, targetId), firstRow) && ReferenceEquals(Row(first, peerId), peerRow) &&
                    ReferenceEquals(firstRow.DataContext, target) && search.Text == original,
                    "production rename delivered while same physical menu, exact rows and original query remain current");
                CheckUnchanged(renamed);
                Console.WriteLine("native draft project live label preflight: physical registered menu with existing filter, production local Settings rename persisted and raised Name on same exact registration while popup and source draft remained current");
                Console.WriteLine("native draft project live label observed old header: " + firstRow.Header +
                    "; visible=" + firstRow.IsEffectivelyVisible + "; empty=" + Empty(first));
                WaitFor(() => firstRow.Header is string current && current == renamed && Shown(first).Length == 0 && Empty(first),
                    "native draft project live label red: same mounted row must use renamed label and retire its old query match");
                Enter(first, search);
                Require(first.IsOpen, "old query no longer selects a renamed project");
                CheckUnchanged(renamed);
                Type(first, search, renamed);
                WaitFor(() => Shown(first).SequenceEqual([firstRow]) && !Empty(first) &&
                    firstRow.Header is string current && current == renamed,
                    "new physical query shows the same registered row with new visible name");
                Require(ReferenceEquals(Row(first, peerId), peerRow), "rename does not rebuild other rows or reorder project menu");
                Escape(first, search);
                WaitFor(() => !first.IsOpen && trigger.IsFocused &&
                    !window.OpenedPopups.Any(popup => ReferenceEquals(popup.Child, first)),
                    "actual Escape retires first popup and restores original trigger");

                var second = Open();
                var secondRow = Row(second, targetId);
                Require(!ReferenceEquals(second, first) && !ReferenceEquals(secondRow, firstRow) &&
                    secondRow.Header is string next && next == renamed && ReferenceEquals(secondRow.DataContext, target),
                    "fresh popup owns same registered project but distinct current visual row");
                var nextSearch = Search(second);
                Type(second, nextSearch, renamed);
                WaitFor(() => Shown(second).SequenceEqual([secondRow]) && !Empty(second),
                    "second physical menu starts with current name");
                Rename(renamedAgain);
                WaitFor(() => secondRow.Header is string latest && latest == renamedAgain &&
                    Shown(second).Length == 0 && Empty(second),
                    "fresh current popup responds to the next real rename and filter changes");
                Require(!first.IsOpen && firstRow.Header is string retired && retired == renamed &&
                    !window.OpenedPopups.Any(popup => ReferenceEquals(popup.Child, first)) &&
                    ReferenceEquals(trigger.ContextMenu, second),
                    "closed menu's detached exact row does not observe later project name changes");
                CheckUnchanged(renamedAgain);
                Type(second, nextSearch, renamedAgain);
                WaitFor(() => Shown(second).SequenceEqual([secondRow]) && !Empty(second),
                    "new renamed display label is found in the current popup only");
                Escape(second, nextSearch);
                WaitFor(() => !second.IsOpen && trigger.IsFocused, "current picker closes without selecting");
                CheckUnchanged(renamedAgain);
                Console.WriteLine("native draft project live label accepted: same retained row and filter follow real rename, closed popup ignores later rename, original draft and exact project registrations unchanged");

                ContextMenu Open()
                {
                    Click(window, trigger);
                    WaitFor(() => trigger.ContextMenu is { IsOpen: true } open &&
                        window.OpenedPopups.Any(p => ReferenceEquals(p.Child, open)) &&
                        Rows(open).Count == 3 && Rows(open).All(Visible),
                        "actual three registered local rows mount inside the owned popup");
                    return trigger.ContextMenu!;
                }
                static IReadOnlyList<MenuItem> Rows(ContextMenu menu) => menu.Items.OfType<MenuItem>()
                    .Where(item => item.DataContext is ProjectOption).ToArray();
                static MenuItem Row(ContextMenu menu, string id) => Rows(menu).Single(item => ((ProjectOption)item.DataContext!).Id == id);
                static bool Visible(MenuItem row) => row.IsAttachedToVisualTree() && row.IsEffectivelyVisible &&
                    row.Bounds.Width > 0 && row.Bounds.Height > 0;
                static MenuItem[] Shown(ContextMenu menu) => Rows(menu).Where(Visible).ToArray();
                static TextBlock EmptyLabel(ContextMenu menu) => menu.GetVisualDescendants().OfType<TextBlock>()
                    .Single(block => block.Name == "DraftProjectSearchEmpty");
                static bool Empty(ContextMenu menu) => EmptyLabel(menu).IsEffectivelyVisible;
                static TextBox Search(ContextMenu menu)
                {
                    var box = menu.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "DraftProjectSearchInput");
                    WaitFor(() => box.IsFocused && box.IsEffectivelyVisible && string.IsNullOrEmpty(box.Text), "fresh actual dropdown search owns focus");
                    return box;
                }
                void Type(ContextMenu menu, TextBox box, string query)
                {
                    Require(menu.IsOpen && box.Focus() && box.IsFocused, "same actual popup owns keyboard input");
                    var root = TopLevel.GetTopLevel(box)!;
                    root.KeyPress(Key.A, mod, PhysicalKey.A, "a");
                    root.KeyRelease(Key.A, mod, PhysicalKey.A, "a");
                    root.KeyTextInput(query);
                    WaitFor(() => box.Text == query, "actual search entered exact query");
                }
                void Enter(ContextMenu menu, TextBox box) => KeyIn(menu, box, Key.Enter, PhysicalKey.Enter);
                void Escape(ContextMenu menu, TextBox box) => KeyIn(menu, box, Key.Escape, PhysicalKey.Escape);
                void KeyIn(ContextMenu menu, TextBox box, Key key, PhysicalKey physical)
                {
                    Require(box.IsFocused, "physical key targets current dropdown text input");
                    var root = TopLevel.GetTopLevel(box)!;
                    root.KeyPress(key, RawInputModifiers.None, physical, null);
                    (menu.IsOpen ? root : window).KeyRelease(key, RawInputModifiers.None, physical, null);
                    Pump(100);
                }
                void Rename(string name)
                {
                    var notifications = 0;
                    void OnName(object? _, System.ComponentModel.PropertyChangedEventArgs args)
                    {
                        if (args.PropertyName == nameof(ProjectOption.Name)) notifications++;
                    }
                    target.PropertyChanged += OnName;
                    try
                    {
                        vm.Settings.SelectedProject = target;
                        vm.Settings.ProjectNameInput = name;
                        Require(vm.Settings.RenameProjectCommand.CanExecute(null), "production local project rename command is enabled");
                        vm.Settings.RenameProjectCommand.Execute(null);
                        WaitFor(() => vm.Settings.SelectedProject == target && target.Name == name && notifications > 0 &&
                            ProjectConfiguration.Read(reader.ReadSetting(ProjectConfiguration.SettingKey(targetId))).Title == name,
                            "actual local Settings rename persisted and notified exact registered project");
                    }
                    finally { target.PropertyChanged -= OnName; }
                    Pump(100);
                }
                void CheckUnchanged(string? expectedTitle)
                {
                    Require(ReferenceEquals(vm.DraftProject, source) && Visit() == sourceVisit &&
                        vm.IsProjectDraftOpen && vm.ActiveThread is null && input.Text == draft &&
                        reader.ReadProjectComposerDraft(origin)?.Body == draft &&
                        reader.ReadProjectComposerDraft(targetId) is null && reader.ReadProjectComposerDraft(peerId) is null &&
                        reader.ListThreads().Count == 3 && reader.ListThreads().All(thread => thread.Turns.Count == 0) &&
                        reader.ReadComposerQueue().Count == 0 &&
                        locations.All(pair => reader.ReadSetting("project.location:" + pair.Key) == pair.Value) &&
                        configurations.Where(pair => pair.Key != targetId).All(pair =>
                            reader.ReadSetting(ProjectConfiguration.SettingKey(pair.Key)) == pair.Value) &&
                        reader.ReadSetting(ProjectConfiguration.SettingKey(targetId)) == (baseline with { Title = expectedTitle }).Serialize(),
                        "only explicitly intended temporary local project label changes; source draft/visit, registration paths, other settings, queue and sessions unchanged");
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
