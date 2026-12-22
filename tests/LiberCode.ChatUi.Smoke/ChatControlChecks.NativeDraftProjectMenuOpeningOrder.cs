using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen useOrderWhileOpen.test.ts:6–10, through its DraftHeroHeadline consumer.
    internal static void NativeDraftProjectMenuOpeningOrder()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string origin = "fixture-origin", a = "fixture-a", b = "fixture-b", c = "fixture-c", d = "fixture-d";
        const string draft = "Keep my unsent prompt";
        var folder = Directory.CreateTempSubdirectory("lc-draft-project-menu-order-");
        try
        {
            var database = Path.Combine(folder.FullName, "fixture.db");
            var model = new ModelSelection("offline-start", ProviderDriverKind.Claude, "fixture", "");
            using var store = new SqliteOrchestrationEngine(database);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting(ProjectPickerOrder.SettingKey, ProjectPickerOrder.Write([origin, d, a, b, c]));
            var ids = new[] { origin, a, b, c, d };
            foreach (var project in ids)
            {
                store.WriteSetting("project.location:" + project, folder.CreateSubdirectory(project).FullName);
                store.WriteSetting(ProjectConfiguration.SettingKey(project), new ProjectConfiguration { DefaultModel = model }.Serialize());
            }
            var seed = store.CreateThread(origin, origin, "Recorded fixture only", model);
            var vm = new MainWindowViewModel(store) { ActiveThread = seed };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm,
                new ProviderInstanceInfo[] { new(model.InstanceId, model.Driver, "Offline fixture", "", true, true,
                    [new(model.ModelId, "Fixture", model.Driver, [], "")]) });
            var pending = vm.Projects.Single(x => x.Id == d);
            var retired = vm.Projects.Single(x => x.Id == b);
            var pinned = vm.Projects.Single(x => x.Id == c);
            var registrations = ids.ToDictionary(id => id, id => reader.ReadSetting("project.location:" + id));
            Require(registrations.Count == 5 && registrations.Values.All(path => !string.IsNullOrEmpty(path)) &&
                reader.ListThreads() is [{ Turns.Count: 0 }], "five registered projects and only the one real origin thread");
            // Catalogue delivery only: all projects were already backed by the disposable fixture.
            // Do not run registration or removal commands or change any authorization.
            vm.Projects.Remove(pending);
            var window = new MainWindow { Width = 1440, Height = 820, DataContext = vm };
            try
            {
                window.Show();
                window.Activate();
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var trigger = composer.FindControl<Button>("DraftProjectTrigger")!;
                WaitFor(() => input.IsEffectivelyVisible && window.IsActive,
                    "the real MainWindow and its selected local conversation are mounted");
                Require(input.Focus(), "the original composer owns physical new-conversation keyboard input");
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.N, mod, PhysicalKey.N, "n");
                var picker = window.OwnedWindows.SingleOrDefault(child => child.IsVisible &&
                    child.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "PaletteSearchBox")) ?? window;
                picker.KeyRelease(Key.N, mod, PhysicalKey.N, "n");
                ChooseNativeShortcutProject(window, origin);
                WaitFor(() => vm.ActiveThread is null && vm.IsProjectDraftOpen && vm.DraftProject?.Id == origin &&
                    trigger.IsEffectivelyVisible && input.IsFocused, "the ordinary shortcut opens the exact named local draft");
                window.KeyTextInput(draft);
                RunTimerLoop(); // Run the actual composer save debounce rather than a render-only pump.
                WaitFor(() => input.Text == draft && reader.ReadProjectComposerDraft(origin)?.Body == draft,
                    "real text entry persists only to this original project draft");

                Console.WriteLine($"Native draft project menu setup: selected={vm.DraftProject?.Id}; " +
                    $"projects={string.Join("/", vm.NewThreadProjectOptions.Select(x => x.Id))}; " +
                    $"owner={input.IsFocused}; persisted={reader.ReadProjectComposerDraft(origin)?.Body == draft}.");
                var menu = Open();
                WaitFor(() => Ids(menu).SequenceEqual([origin, a, b, c]) && Rows(menu).All(VisibleRow),
                    "a real open project menu mounts its origin and three opening rows before any catalogue changes");
                var keepA = Rows(menu)[1];
                var oldB = Rows(menu)[2];
                var keepC = Rows(menu)[3];
                var actions = menu.Items.OfType<MenuItem>().Where(x => x.DataContext is not ProjectOption).ToArray();
                Require(Rows(menu)[0] is { IsEnabled: false } && actions.Length == 2,
                    "the current draft remains nonselectable and Add/More use the existing menu");

                // Use the same production property/notification path as the existing Settings pin control.
                vm.Settings.SelectedProject = pinned;
                vm.Settings.ProjectPinned = true;
                vm.Projects.Remove(retired);
                vm.Projects.Add(pending);
                WaitFor(() => vm.NewThreadProjectOptions.Where(x => x.Id != origin).Select(x => x.Id).SequenceEqual([c, d, a]) &&
                    ProjectConfiguration.Read(reader.ReadSetting(ProjectConfiguration.SettingKey(c))).Pinned,
                    "production model reorders C and includes D, B is no longer eligible, and pin persistence is real");
                var updateDrained = false;
                Dispatcher.UIThread.Post(() => updateDrained = true, DispatcherPriority.Background);
                WaitFor(() => updateDrained, "the real menu has had its dispatcher turn to reconcile the catalogue");
                Console.WriteLine($"Native draft project menu geometry: open={menu.IsOpen}; " +
                    $"owned={ReferenceEquals(trigger.ContextMenu, menu)}; selected={vm.DraftProject?.Id}.");
                Require(menu.IsOpen && ReferenceEquals(trigger.ContextMenu, menu) && vm.DraftProject?.Id == origin &&
                    input.Text == draft && reader.ReadProjectComposerDraft(origin)?.Body == draft,
                    "the real dropdown remains open and the active unsent owner was not affected by catalogue notifications");
                Console.WriteLine($"Native draft project menu actual rows: {string.Join("/", Ids(menu))}.");
                Console.WriteLine("Native draft project menu preflight: A/B/C opening rows; production changed to C/D/A while the same owned menu is open.");
                Require(Ids(menu).SequenceEqual([origin, a, c, d]) &&
                        Rows(menu).Any(x => ReferenceEquals(x, keepA)) && Rows(menu).Any(x => ReferenceEquals(x, keepC)),
                    "W-draft-project-menu red: the open native menu retains surviving rows and appends the live new project");

                WaitFor(() => !oldB.IsAttachedToVisualTree(), "the obsolete real menu row has detached");
                Require(!menu.Items.Contains(oldB) && menu.Items.Skip(5).OfType<MenuItem>().SequenceEqual(actions),
                    "normal Add/More controls do not move ahead of project choices");
                // A stale delayed activation must not select the removed checkout or close the current menu.
                oldB.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Require(menu.IsOpen && vm.DraftProject?.Id == origin && reader.ReadProjectComposerDraft(origin)?.Body == draft,
                    "a retired native menu item cannot modify the open draft");

                vm.Projects.Remove(vm.Projects.Single(x => x.Id == a));
                vm.Projects.Add(retired);
                WaitFor(() => menu.IsOpen && ReferenceEquals(trigger.ContextMenu, menu) &&
                    Ids(menu).SequenceEqual([origin, c, d, b]) && Rows(menu).All(VisibleRow) &&
                    ReferenceEquals(Rows(menu)[1], keepC),
                    "removing the first eligible row and appending another keeps the same mounted order and popup");
                var search = menu.GetVisualDescendants().OfType<TextBox>().Single(box =>
                    box.Name == "DraftProjectSearchInput" && box.IsEffectivelyVisible);
                search.Focus();
                WaitFor(() => search.IsFocused && string.IsNullOrEmpty(search.Text),
                    "the actual focused chooser search is empty before Down");
                Require(Rows(menu)[0].IsEffectivelyEnabled == false && Rows(menu).Skip(1).All(x => x.IsEffectivelyEnabled),
                    "the visible source is disabled and the following three real project rows are focusable candidates");
                var popup = TopLevel.GetTopLevel(search)!;
                popup.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                popup.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                Pump(100);
                Require(keepC.IsFocused,
                    "native project menu order focus old red: Down must focus the first eligible visible survivor, not the last appended row");
                Require(menu.IsOpen && vm.DraftProject?.Id == origin && input.Text == draft &&
                    reader.ReadProjectComposerDraft(origin)?.Body == draft && reader.ListThreads().Count == 1 &&
                    reader.ReadComposerQueue().Count == 0,
                    "keyboard focus alone preserves the exact project draft, session count and queue");

                // Change the normal catalogue again without changing the mounted
                // relative order, so a reopened popup must genuinely adopt it.
                vm.Settings.ProjectPinned = false;
                WaitFor(() => vm.NewThreadProjectOptions.Where(x => x.Id != origin).Select(x => x.Id).SequenceEqual([d, b, c]) &&
                    !ProjectConfiguration.Read(reader.ReadSetting(ProjectConfiguration.SettingKey(c))).Pinned,
                    "clearing the pin changes the live normal order while retaining the exact mounted menu");
                Pump(100);
                Require(Ids(menu).SequenceEqual([origin, c, d, b]),
                    "the open menu still follows its original surviving order");
                menu.Close();
                WaitFor(() => !menu.IsOpen, "the open order is scoped to the popup lifetime");
                var fresh = Open();
                WaitFor(() => Ids(fresh).SequenceEqual([origin, d, b, c]) && Rows(fresh).All(VisibleRow),
                    "reopening takes the current normal order instead of reusing the frozen session order");
                Require(!ReferenceEquals(fresh, menu), "the next opening owns its own physical popup");
                var newProject = Rows(fresh).Single(x => x.DataContext is ProjectOption { Id: d });
                Activate(newProject);
                WaitFor(() => !fresh.IsOpen && ReferenceEquals(vm.DraftProject, pending) && input.IsFocused &&
                    reader.ReadProjectComposerDraft(d)?.Body == draft,
                    "the genuinely clicked new project follows the original active-draft transfer route");
                Require(input.Text == draft && reader.ReadProjectComposerDraft(origin) is null &&
                    reader.ListThreads() is [{ Turns.Count: 0 } only] && only.ThreadId == seed.ThreadId &&
                    reader.ReadComposerQueue().Count == 0 && registrations.All(pair =>
                        reader.ReadSetting("project.location:" + pair.Key) == pair.Value),
                    "native reordering and selection preserve text without registration changes, sends or new sessions");
                Console.WriteLine("Native draft project menu accepted: surviving open order, new row, retired click, fresh order and real unsent draft transfer.");

                ContextMenu Open()
                {
                    Click(window, trigger);
                    WaitFor(() => trigger.ContextMenu is { IsOpen: true } opened &&
                        window.OpenedPopups.Any(x => ReferenceEquals(x.Child, opened)),
                        "the real title click opens the owned native project popup");
                    return trigger.ContextMenu!;
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { folder.Delete(recursive: true); }

        static MenuItem[] Rows(ContextMenu menu) => menu.Items.OfType<MenuItem>().Where(x => x.DataContext is ProjectOption).ToArray();
        static IEnumerable<string> Ids(ContextMenu menu) => Rows(menu).Select(x => ((ProjectOption)x.DataContext!).Id);
        static bool VisibleRow(MenuItem item) => item.IsEffectivelyVisible && item.Bounds is { Width: > 0, Height: > 0 };
        static void Activate(MenuItem item)
        {
            var target = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("No owned native menu popup.");
            var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), target)
                ?? throw new InvalidOperationException("The real project row lacks a physical hit point.");
            Require(target.InputHitTest(point) is Visual hit && (ReferenceEquals(item, hit) || item.IsVisualAncestorOf(hit)),
                "the visible new project owns the native input point");
            target.MouseMove(point);
            target.MouseDown(point, MouseButton.Left);
            target.MouseUp(point, MouseButton.Left);
        }
    }
}
