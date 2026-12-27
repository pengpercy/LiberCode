using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarArchivedOnlyPicker()
    {
        Visit(archived: true);
        Visit(archived: false);

        static void Visit(bool archived)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            const string first = "archived-alpha", second = "archived-beta";
            const string scratchLocation = "project.location:" + ScratchProjectIdentity.Id;
            const string scratchToken = "desktop.scratch-directory-id";
            const string firstDraft = "Archived alpha unsent draft";
            const string secondDraft = "Archived beta unsent draft";
            var root = Directory.CreateTempSubdirectory("lc-archived-only-start-");
            try
            {
                using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                string? firstThread = null, secondThread = null;
                if (archived)
                {
                    foreach (var id in new[] { first, second })
                    {
                        store.WriteSetting("project.location:" + id, root.CreateSubdirectory(id).FullName);
                        store.WriteSetting(ProjectConfiguration.SettingKey(id), new ProjectConfiguration { Archived = true }.Serialize());
                    }
                    firstThread = store.CreateThread(first, first, "Archived alpha conversation", Selection).ThreadId;
                    secondThread = store.CreateThread(second, second, "Archived beta conversation", Selection).ThreadId;
                    store.WriteComposerDraft(firstThread, firstDraft);
                    store.WriteComposerDraft(secondThread, secondDraft);
                }
                using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);
                var vm = new MainWindowViewModel(store);
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var window = new MainWindow { Width = 1250, Height = 820, DataContext = vm };
                try
                {
                    window.Show(); window.Activate();
                    var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                    var start = sidebar.FindControl<Button>("NewConversationButton")!;
                    WaitFor(() => window.IsActive && start is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } &&
                        start.Bounds is { Width: > 0, Height: > 0 } && vm.ActiveThread is null,
                        "real sidebar new conversation button mounted with no active thread");
                    if (archived)
                    {
                        Require(vm.Projects.Select(project => project.Id).Order(StringComparer.Ordinal).SequenceEqual([first, second]) &&
                            vm.Projects.All(project => project.IsArchived && !project.IsRemote) &&
                            vm.NewThreadProjectOptions.Count == 0 && !vm.IsProjectDraftOpen && NoScratch() && Durable(),
                            "two archived registered local projects with no open candidate or scratch and independent stored drafts");
                        Console.WriteLine("Native archived-only chooser preflight: actual sidebar, two archived-only local projects, no scratch, both persisted drafts untouched.");
                        OpenStart(RawInputModifiers.None);
                        WaitFor(() => Picker() is not null || vm.IsScratchDraft,
                            "actual click reaches chooser or old scratch start");
                        if (vm.IsScratchDraft)
                        {
                            Require(Picker() is null && OwnedScratch() && Durable(),
                                "old ordinary route creates only the disposable fixture scratch, keeps archived drafts untouched");
                            Console.WriteLine("Native archived-only chooser old outcome: ordinary physical click created fixture-local scratch rather than project chooser.");
                        }
                        Require(Picker() is { IsVisible: true } && !vm.IsProjectDraftOpen && NoScratch(),
                            "native archived-only chooser red: ordinary new conversation with only archived local projects must open the existing chooser without creating scratch");
                        var popup = Picker()!;
                        var query = popup.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
                        var results = popup.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "PaletteResults");
                        WaitFor(() => query.IsFocused && string.IsNullOrEmpty(query.Text) &&
                            results.ItemCount == 0,
                            "existing chooser focuses input and contains no archived options");
                        popup.KeyTextInput(first); Pump(120);
                        Require(query.Text == first, "actual chooser retains physical archived-name query");
                        Require(results.ItemCount == 0 && NoScratch() && Durable(),
                            "searching the exact archived name cannot authorize or create a project");
                        popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                        if (popup.IsVisible) popup.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                        WaitFor(() => Picker() is null && window.IsActive, "real Escape cancels chooser");
                        Require(vm.ActiveThread is null && !vm.IsProjectDraftOpen && NoScratch() && Durable() &&
                            sidebar.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                                ReferenceEquals(button.Command, vm.OpenAddProjectCommand)),
                            "cancel leaves no registration, scratch, history or draft change and preserves normal sidebar Add Project");
                        Console.WriteLine("Native archived-only chooser vector: actual empty project picker, archived name refusal, cancel with no scratch or draft change and existing sidebar Add Project.");
                        OpenStart(RawInputModifiers.Shift);
                        WaitFor(() => vm.IsScratchDraft && Picker() is null,
                            "explicit Shift new conversation retains previous direct context route");
                        Require(OwnedScratch() && Durable(), "explicit Shift only creates owned isolated scratch; archived records remain untouched");
                    }
                    else
                    {
                        // The existing fresh-start route creates its one reserved
                        // scratch before the user clicks, never a real project.
                        WaitFor(() => vm.IsScratchDraft && OwnedScratch(), "fresh persistent desktop owns its existing scratch start");
                        var token = observer.ReadSetting(scratchToken);
                        var location = observer.ReadSetting(scratchLocation);
                        Require(vm.Projects.Count == 1 && vm.Projects[0].Id == ScratchProjectIdentity.Id &&
                            vm.NewThreadProjectOptions.Count == 0 && Durable(), "true zero named projects before ordinary click");
                        OpenStart(RawInputModifiers.None);
                        Pump(280);
                        Require(Picker() is null && vm.IsScratchDraft && OwnedScratch() &&
                            token == observer.ReadSetting(scratchToken) && location == observer.ReadSetting(scratchLocation) && Durable(),
                            "true zero named projects keeps its original scratch context without a chooser or new registration");
                        Console.WriteLine("Native archived-only chooser accepted: ordinary archived-only uses chooser and cancel, explicit Shift and true zero-project context stay direct.");
                    }

                    Window? Picker() => window.OwnedWindows.SingleOrDefault(child => child.IsVisible &&
                        child.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "PaletteSearchBox"));
                    bool NoScratch() => observer.ReadSetting(scratchToken) is null &&
                        observer.ReadSetting(scratchLocation) is null &&
                        observer.ReadSetting(ProjectConfiguration.SettingKey(ScratchProjectIdentity.Id)) is null &&
                        vm.Projects.All(project => project.Id != ScratchProjectIdentity.Id) &&
                        !root.EnumerateDirectories("scratch-*").Any() &&
                        observer.ReadProjectLocations().Keys.Order(StringComparer.Ordinal).SequenceEqual([first, second]);
                    bool OwnedScratch() => Guid.TryParseExact(observer.ReadSetting(scratchToken), "N", out var token) &&
                        observer.ReadSetting(scratchLocation) == Path.Combine(root.FullName, $"scratch-{token:N}") &&
                        Directory.Exists(Path.Combine(root.FullName, $"scratch-{token:N}")) &&
                        root.EnumerateDirectories("scratch-*").Count() == 1 && vm.DraftProject?.Id == ScratchProjectIdentity.Id &&
                        observer.ReadProjectLocations().Keys.Order(StringComparer.Ordinal).SequenceEqual(archived
                            ? new[] { first, second, ScratchProjectIdentity.Id }.Order(StringComparer.Ordinal)
                            : new[] { ScratchProjectIdentity.Id });
                    bool Durable() => observer.ListThreads().Count == (archived ? 2 : 0) &&
                        observer.ListThreads().All(thread => thread.Turns.Count == 0) &&
                        observer.ReadComposerQueue().Count == 0 &&
                        (!archived || (observer.ReadComposerDraft(firstThread!) == firstDraft &&
                            observer.ReadComposerDraft(secondThread!) == secondDraft &&
                            observer.ReadSetting("project.location:" + first) == Path.Combine(root.FullName, first) &&
                            observer.ReadSetting("project.location:" + second) == Path.Combine(root.FullName, second) &&
                            ProjectConfiguration.Read(observer.ReadSetting(ProjectConfiguration.SettingKey(first))).Archived &&
                            ProjectConfiguration.Read(observer.ReadSetting(ProjectConfiguration.SettingKey(second))).Archived));
                    void OpenStart(RawInputModifiers modifiers)
                    {
                        var point = Center(start, window);
                        Require(window.InputHitTest(point) is Visual hit &&
                            (ReferenceEquals(hit, start) || start.IsVisualAncestorOf(hit)),
                            "real mounted sidebar owns the physical pointer");
                        window.MouseMove(point, modifiers);
                        window.MouseDown(point, MouseButton.Left, modifiers);
                        window.MouseUp(point, MouseButton.Left, modifiers);
                    }
                }
                finally
                {
                    foreach (var child in window.OwnedWindows.ToArray()) child.Close();
                    window.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
                }
            }
            finally { root.Delete(recursive: true); }
        }
    }
}
