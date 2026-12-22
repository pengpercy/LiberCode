using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen DraftHeroHeadline.browser.test.tsx:43, using the real main window and SQLite.
    internal static void NativeConversationStart(bool checkAutomaticProjectCard = false)
    {
        var folder = Directory.CreateTempSubdirectory("conversation-start-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(folder.FullName, "desktop.db"));
            var model = new ModelSelection("draft-offline", ProviderDriverKind.Claude, "fixture", "");
            var provider = new ProviderInstanceInfo(model.InstanceId, model.Driver, "Claude", "", true, true,
                [new(model.ModelId, "Sonnet", model.Driver, [], "")]);
            var origin = store.CreateThread("product", "LiberCode", "Desktop design", model);
            var other = store.CreateThread("notes", "Notes", "Release notes", model);
            foreach (var id in new[] { origin.ProjectId, other.ProjectId })
            {
                store.WriteSetting("project.location:" + id, folder.CreateSubdirectory(id).FullName);
                store.WriteSetting(ProjectConfiguration.SettingKey(id), new ProjectConfiguration { DefaultModel = model }.Serialize());
            }
            store.WriteComposerDraft(origin.ThreadId, "Thread-only text");
            if (!checkAutomaticProjectCard)
                store.WriteSetting("keybindings:thread.new", "mod+shift+o");
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            var vm = new MainWindowViewModel(store) { ActiveThread = origin };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            var window = new MainWindow { Width = 1920, Height = 1080, DataContext = vm };
            try
            {
                window.Show();
                Pump(240);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var card = composer.FindControl<Border>("InputCard")!;
                var lane = window.FindControl<Grid>("ConversationPane")!;
                var newButton = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && AutomationProperties.GetName(button) is "新建会话" or "New conversation");
                Require(timeline.IsEffectivelyVisible && input.Text == "Thread-only text" &&
                    Center(card, window).Y > window.Bounds.Height * .7, "the ordinary conversation starts with a docked composer");
                Click(window, newButton, 350);
                // Two eligible local projects now open the owned sidebar picker.
                // Exercise that genuine route before testing the centered draft.
                Window? chooser = null;
                WaitFor(() => (chooser = window.OwnedWindows.SingleOrDefault(child =>
                    child.IsVisible && child.GetVisualDescendants().OfType<TextBox>()
                        .Any(query => query.Name == "PaletteSearchBox"))) is not null,
                    "sidebar opens the project chooser for two eligible projects");
                var search = chooser!.GetVisualDescendants().OfType<TextBox>()
                    .Single(query => query.Name == "PaletteSearchBox");
                var projects = chooser.GetVisualDescendants().OfType<ListBox>()
                    .Single(list => list.Name == "PaletteResults");
                WaitFor(() => search.IsFocused, "the actual project chooser owns keyboard focus");
                chooser.KeyTextInput("LiberCode");
                WaitFor(() => search.Text == "LiberCode" && projects.ItemCount == 1 &&
                    projects.SelectedItem is { } row && Equals(row.GetType().GetProperty("Label")?.GetValue(row), "LiberCode"),
                    "typing the original project leaves exactly its selectable row");
                chooser.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                if (chooser.IsVisible)
                    chooser.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                WaitFor(() => !chooser.IsVisible && vm.IsProjectDraftOpen && vm.DraftProject?.Id == origin.ProjectId &&
                    input.IsFocused, "selecting the real project mounts its centered native draft");
                Require(vm.IsProjectDraftOpen && vm.DraftProject?.Id == origin.ProjectId && !vm.IsOverlayOpen &&
                    !timeline.IsEffectivelyVisible && input.IsFocused && input.Text is null or "",
                    "the sidebar opens a centered unsent project page instead of the legacy creation overlay");
                Require(Visible("DraftProjectTrigger").Content is string title &&
                    title is "要在 LiberCode 中构建什么？" or "What should we build in LiberCode?" &&
                    Visible("StartScratchButton").IsEnabled && Visible("DraftWorkspaceButton").IsEnabled &&
                    Visible("DraftPermissionButton").IsEnabled && composer.FindControl<Button>("ModelPickerButton")!.IsEffectivelyVisible,
                    "actual project title, scratch switch and native workspace, permission and model tools are present");
                CheckCenter(wide: true);
                Capture("project");
                var details = window.FindControl<Border>("DetailsPane")!;
                var detailsButton = window.FindControl<Button>("ClosedPanelDetailsButton")!;
                var detailsPopup = window.FindControl<Popup>("DetailsPopup")!;
                if (checkAutomaticProjectCard)
                {
                    Require(vm.ActiveThread is null && vm.DraftProject?.Id == origin.ProjectId && input.IsFocused,
                        "the named project start owns its real mounted composer");
                    Console.WriteLine("W1073 native preflight: named local draft and centered input are mounted.");
                    Require(details.IsEffectivelyVisible && details.Child is ThreadDetails { IsEffectivelyVisible: true } owner &&
                        ReferenceEquals(owner.DataContext, vm) && !detailsPopup.IsOpen && input.IsFocused,
                        "W1073 red: the wide named local draft shows its project card without a toolbar click.");
                }
                else if (!details.IsEffectivelyVisible) Click(window, detailsButton, 380);
                Require(details.IsEffectivelyVisible && Center(details, window).X - details.Bounds.Width / 2 >
                    Center(card, window).X + card.Bounds.Width / 2, "the native detail pane has its own clearance on wide windows");
                CheckCenter(wide: true);
                Capture("project-details");
                Click(window, detailsButton, 380);
                if (checkAutomaticProjectCard)
                {
                    Require(!details.IsEffectivelyVisible && !detailsPopup.IsOpen &&
                        store.ListThreads().Count == 2, "explicitly closing the draft card does not create a session");
                    window.Width = 960;
                    Pump(180);
                    window.Width = 1920;
                    Pump(250);
                    Require(!details.IsEffectivelyVisible && !detailsPopup.IsOpen,
                        "a width roundtrip respects the explicit close for the same owned draft");
                    Click(window, detailsButton, 380);
                    Require(details.IsEffectivelyVisible, "explicit toolbar re-open still uses the existing card");
                    Click(window, detailsButton, 380);
                }
                input.Focus();
                window.KeyTextInput("Keep the prompt");
                Pump(250);
                var scratch = Visible("StartScratchButton");
                Require(input.Text == "Keep the prompt" && scratch.Focus(), "the scratch action takes focus without sending");
                Press(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                var trigger = Visible("ScratchProjectTrigger");
                Require(trigger.IsFocused && trigger.Content is "无项目" or "No project" &&
                    composer.FindControl<TextBlock>("ScratchHeading") is { IsEffectivelyVisible: true } heading &&
                    heading.Text is "要做些什么？" or "What should we work on?",
                    "Enter moves focus to the new No project trigger below the generic heading");
                var scratchProject = vm.DraftProject!;
                Require(vm.ActiveThread is null && scratchProject.Id != origin.ProjectId && scratchProject.Id != other.ProjectId &&
                    !scratchProject.IsRemote && !vm.AvailableProjects.Contains(scratchProject) &&
                    Directory.Exists(scratchProject.Location) && Path.GetDirectoryName(scratchProject.Location) == folder.FullName &&
                    !Directory.EnumerateFileSystemEntries(scratchProject.Location).Any() &&
                    vm.ComposerWorktreeOptions is null && input.Text == "Keep the prompt" &&
                    store.ReadProjectComposerDraft(scratchProject.Id)?.Body == "Keep the prompt" &&
                    store.ReadProjectComposerDraft(origin.ProjectId) is null,
                    "scratch has its own empty local workspace and receives the real guarded project draft");
                CheckCenter(wide: true);
                if (checkAutomaticProjectCard)
                    Require(!details.IsEffectivelyVisible && !detailsPopup.IsOpen,
                        "the no-project draft never inherits the named project auto card");
                Capture("scratch");
                window.Width = 960;
                window.Height = 630;
                Pump(250);
                CheckCenter(wide: false);
                Capture("scratch-narrow");
                Click(window, trigger, 150);
                Require(trigger.ContextMenu is { IsOpen: true },
                    "the same physical start-page button opens its existing project menu");
                TextBox? draftSearch = StartSearch();
                Require(draftSearch is { IsEffectivelyVisible: true },
                    "native start page project filter red: the mounted project chooser has an actual search field");
                WaitFor(() => draftSearch!.IsFocused, "the actual project search accepts keyboard input on open");
                var searchRoot = TopLevel.GetTopLevel(draftSearch!)!;
                searchRoot.KeyTextInput("not-a-real-start-project");
                WaitFor(() => draftSearch!.Text == "not-a-real-start-project" && ShownChoices().Length == 0 &&
                    trigger.ContextMenu!.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                        label.Name == "DraftProjectSearchEmpty" && label.IsEffectivelyVisible),
                    "real text input filters every project choice and presents a mounted empty state");
                PopupKey(searchRoot, Key.Enter, PhysicalKey.Enter);
                Require(trigger.ContextMenu is { IsOpen: true } && vm.DraftProject == scratchProject &&
                    store.ReadProjectComposerDraft(scratchProject.Id)?.Body == "Keep the prompt" &&
                    store.ReadProjectComposerDraft(other.ProjectId) is null,
                    "Enter without a choice leaves the original draft and popup unchanged");
                PopupKey(searchRoot, Key.Escape, PhysicalKey.Escape);
                WaitFor(() => trigger.ContextMenu is not { IsOpen: true } && trigger.IsFocused,
                    "physical Escape dismisses the popup and returns to the exact source trigger");

                Click(window, trigger, 150);
                WaitFor(() => (draftSearch = StartSearch()) is { IsFocused: true } && string.IsNullOrEmpty(draftSearch.Text),
                    "the reopened start-page menu clears the previous visit's filter");
                searchRoot = TopLevel.GetTopLevel(draftSearch!)!;
                searchRoot.KeyTextInput("nOtEs");
                WaitFor(() => draftSearch!.Text == "nOtEs" && ShownChoices() is [var row] && row.IsEffectivelyEnabled &&
                    row.DataContext is ProjectOption project && project.Id == other.ProjectId,
                    "case-insensitive filter mounts only the exact Notes project destination");
                PopupKey(searchRoot, Key.Enter, PhysicalKey.Enter);
                Pump(230);

                TextBox? StartSearch() => trigger.ContextMenu?.GetVisualDescendants().OfType<TextBox>()
                    .SingleOrDefault(box => box.Name == "DraftProjectSearchInput");
                MenuItem[] ShownChoices() => trigger.ContextMenu?.Items.OfType<MenuItem>()
                    .Where(item => item.IsEffectivelyVisible && item.DataContext is ProjectOption).ToArray() ?? [];
                void PopupKey(TopLevel host, Key key, PhysicalKey physical)
                {
                    host.KeyPress(key, RawInputModifiers.None, physical, null);
                    (trigger.ContextMenu is { IsOpen: true } ? host : window).KeyRelease(key, RawInputModifiers.None, physical, null);
                }
                Require(vm.DraftProject?.Id == other.ProjectId && Visible("DraftProjectTrigger").Content is string changed &&
                    changed.Contains("Notes", StringComparison.Ordinal) && input.Text == "Keep the prompt" &&
                    store.ReadProjectComposerDraft(other.ProjectId)?.Body == "Keep the prompt" &&
                    store.ReadProjectComposerDraft(scratchProject.Id) is null && input.IsFocused,
                    "the real project picker returns the same draft to a chosen local project");
                CheckCenter(wide: false);
                Capture("project-narrow");
                if (checkAutomaticProjectCard)
                {
                    Require(!details.IsEffectivelyVisible && !detailsPopup.IsOpen,
                        "a different named local draft opened at narrow width does not auto-open a popup");
                    window.Width = 1920;
                    Pump(260);
                    Require(details.IsEffectivelyVisible && vm.DraftProject?.Id == other.ProjectId && input.IsFocused,
                        "a distinct project draft can show its own card at ample width without stealing focus");
                    CheckCenter(wide: true);
                }
                var original = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row &&
                    row.Thread.ThreadId == origin.ThreadId);
                Click(window, original, 220);
                Require(vm.ActiveThread?.ThreadId == origin.ThreadId && timeline.IsEffectivelyVisible &&
                    input.Text == "Thread-only text" && Center(card, window).Y > window.Bounds.Height * .7 &&
                    !VisibleInTree("DraftProjectTrigger"), "normal timeline and original unsent text return in the same composer");
                window.Activate();
                Require(input.IsFocused || input.Focus(), "the actual original composer receives the shortcut");
                WaitFor(() => window.IsActive && input.IsFocused && vm.ActiveThread?.ThreadId == origin.ThreadId,
                    "the exact owned composer has keyboard focus");
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                if (!checkAutomaticProjectCard)
                {
                    Press(Key.O, mod | RawInputModifiers.Shift, PhysicalKey.O, "O");
                    ChooseNativeShortcutProject(window, "LiberCode");
                    WaitFor(() => vm.IsProjectDraftOpen && vm.DraftProject?.Id == origin.ProjectId && input.IsFocused,
                        "native new conversation remap red: saved physical Mod+Shift+O opens the owned project draft");
                    Click(window, sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row &&
                        row.Thread.ThreadId == origin.ThreadId), 220);
                    WaitFor(() => vm.ActiveThread?.ThreadId == origin.ThreadId && timeline.IsEffectivelyVisible &&
                        input.Text == "Thread-only text", "the shortcut preserves the original unsent draft");
                    Require(input.IsFocused || input.Focus(), "the displaced default chord reaches the actual composer");
                    Press(Key.N, mod, PhysicalKey.N, "n");
                    Require(!vm.IsProjectDraftOpen && vm.ActiveThread?.ThreadId == origin.ThreadId &&
                        timeline.IsEffectivelyVisible && input.Text == "Thread-only text" &&
                        window.OwnedWindows.All(child => !child.IsVisible),
                        "the displaced default does not open a draft or project chooser");
                    var options = SettingsWithKeybindings();
                    try
                    {
                        Record(options, "RecordPaletteShortcut");
                        Require(store.ReadSetting("keybindings:commandPalette.toggle") == "mod+shift+o",
                            "the actual shortcut recorder can give the alternative chord to the existing palette action");
                    }
                    finally { options.Close(); }
                    window.Activate();
                    WaitFor(() => window.IsActive && input.Focus() && input.IsFocused,
                        "the original composer regains keyboard focus after changing a conflicting binding");
                    Press(Key.O, mod | RawInputModifiers.Shift, PhysicalKey.O, "O");
                    Require(!vm.IsProjectDraftOpen && vm.ActiveThread?.ThreadId == origin.ThreadId,
                        "the new action never steals an existing conflicting shortcut");
                    Press(Key.N, mod, PhysicalKey.N, "n");
                    ChooseNativeShortcutProject(window, "LiberCode");
                    WaitFor(() => vm.IsProjectDraftOpen && vm.DraftProject?.Id == origin.ProjectId && input.IsFocused,
                        "the default remains available when the stored alternative is claimed");
                    Click(window, sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row &&
                        row.Thread.ThreadId == origin.ThreadId), 220);
                    var optionsAgain = SettingsWithKeybindings();
                    try
                    {
                        ClickSetting(optionsAgain, "ResetPaletteShortcut");
                        ClickSetting(optionsAgain, "ResetNewConversationShortcut");
                        Require(store.ReadSetting("keybindings:thread.new") == "mod+n",
                            "the actual reset button saves the ordinary shortcut");
                        Record(optionsAgain, "RecordNewConversationShortcut");
                        Require(store.ReadSetting("keybindings:thread.new") == "mod+shift+o",
                            "the actual New Conversation recorder saves the replacement");
                    }
                    finally { optionsAgain.Close(); }
                    window.Activate();
                    WaitFor(() => window.IsActive && input.Focus() && input.IsFocused,
                        "the original composer regains focus after saving the new shortcut");
                    Press(Key.O, mod | RawInputModifiers.Shift, PhysicalKey.O, "O");
                    ChooseNativeShortcutProject(window, "LiberCode");

                    SettingsWindow SettingsWithKeybindings()
                    {
                        vm.Settings.OpenPage("Keybindings");
                        var options = new SettingsWindow { Width = 1050, Height = 900, DataContext = vm.Settings };
                        options.Show();
                        options.Activate();
                        WaitFor(() => options.IsActive, "the actual settings host becomes active");
                        return options;
                    }

                    void Record(SettingsWindow options, string name)
                    {
                        var button = ClickSetting(options, name);
                        Require(button.IsFocused, "the real recorder owns keyboard input");
                        options.KeyPress(Key.O, mod | RawInputModifiers.Shift, PhysicalKey.O, "O");
                        options.KeyRelease(Key.O, mod | RawInputModifiers.Shift, PhysicalKey.O, "O");
                        Pump(120);
                    }

                    Button ClickSetting(SettingsWindow options, string name)
                    {
                        var action = options.GetVisualDescendants().OfType<Button>()
                            .Single(button => button.IsEffectivelyVisible && button.Name == name);
                        action.BringIntoView();
                        Pump(100);
                        Click(options, action);
                        return action;
                    }
                }
                else
                {
                    Press(Key.N, mod, PhysicalKey.N, "n");
                    ChooseNativeShortcutProject(window, "LiberCode");
                }
                Require(vm.IsProjectDraftOpen && vm.DraftProject?.Id == origin.ProjectId && input.IsFocused &&
                    store.ListThreads().Count == 2 && store.ListThreads().All(thread => thread.Turns.Count == 0) &&
                    store.ReadComposerQueue().Count == 0 && store.ReadComposerDraft(origin.ThreadId) == "Thread-only text" &&
                    store.ReadProjectComposerDraft(other.ProjectId)?.Body == "Keep the prompt",
                    "the desktop shortcut reaches an independent project draft without any send, queue or new session");
                if (checkAutomaticProjectCard)
                {
                    Require(!details.IsEffectivelyVisible && !detailsPopup.IsOpen && !vm.IsThreadDetailsOpen,
                        "returning to the original draft respects its close and does not change the ordinary conversation preference");
                    Console.WriteLine("W1073 project card: wide draft defaults, explicit close, narrow and scratch isolation, and focus verified.");
                }

                Button Visible(string name) => composer.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name && b.IsEffectivelyVisible);
                bool VisibleInTree(string name) => composer.GetVisualDescendants().OfType<Button>().Any(b => b.Name == name && b.IsEffectivelyVisible);
                void CheckCenter(bool wide)
                {
                    var point = Center(card, window);
                    Require(Math.Abs(point.X - Center(lane, window).X) < 3 &&
                        Math.Abs(point.Y - Center(lane, window).Y) < 76 &&
                        (wide ? card.Bounds.Width is >= 775 and <= 795 : card.Bounds.Width <= lane.Bounds.Width - 24) &&
                        composer.GetVisualDescendants().OfType<TextBox>().Count(box => box.Name == "MessageInput") == 1,
                        "the same composer card stays centered, bounded and visible in the available conversation lane");
                }
                void Press(Key key, RawInputModifiers modifiers, PhysicalKey physical, string? symbol)
                {
                    window.KeyPress(key, modifiers, physical, symbol);
                    var receiver = window.OwnedWindows.SingleOrDefault(child => child.IsVisible &&
                        child.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "PaletteSearchBox")) ?? window;
                    receiver.KeyRelease(key, modifiers, physical, symbol);
                    Pump(300);
                }
                void Capture(string state)
                {
                    if (Environment.GetEnvironmentVariable("LIBERCODE_START_CAPTURE") is not { Length: > 0 } path) return;
                    Directory.CreateDirectory(path);
                    using var frame = window.CaptureRenderedFrame();
                    frame?.Save(Path.Combine(path, state + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    internal static void NativeConversationStartCold()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var folder = Directory.CreateTempSubdirectory("conversation-cold-");
        try
        {
            var database = Path.Combine(folder.FullName, "empty.db");
            using var store = new SqliteOrchestrationEngine(database);
            Require(store.ListThreads().Count == 0 && store.ReadProjectLocations().Count == 0,
                "the cold native profile has no thread, project or implicit checkout");
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1150, Height = 720, DataContext = vm };
            try
            {
                window.Show();
                Pump(220);
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                Require(vm.ActiveThread is null && vm.IsProjectDraftOpen && vm.AvailableProjects.Count == 0 &&
                    vm.DraftProject is { IsRemote: false } first && Path.GetDirectoryName(first.Location) == folder.FullName &&
                    first.Location != Environment.CurrentDirectory && Directory.Exists(first.Location) &&
                    store.ListThreads().Count == 0 && store.ReadSetting("project.location:default-workspace") is null &&
                    composer.FindControl<Button>("ScratchProjectTrigger") is { IsEffectivelyVisible: true },
                    "a genuinely empty profile opens a scratch draft without seeding the process checkout or a placeholder conversation");
                var scratch = vm.DraftProject!;
                var provider = new ProviderInstanceInfo("draft-offline", ProviderDriverKind.Claude, "Claude", "", true, true,
                    [new("fixture", "Sonnet", ProviderDriverKind.Claude, [], "")]);
                typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
                typeof(MainWindowViewModel).GetMethod("SetModel", hidden)!.Invoke(vm,
                    [provider, provider.Models[0], "", null, null, null, false, null]);
                Require(editor.Focus(), "the cold scratch editor is mounted and editable");
                window.KeyTextInput("Unsent on first launch");
                Pump(220);
                var trigger = composer.FindControl<Button>("ScratchProjectTrigger")!;
                Click(window, trigger, 110);
                var add = trigger.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Header is "添加项目" or "Add project" or "Add Project");
                add.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                trigger.ContextMenu.Close();
                Pump(180);
                var flyout = window.GetVisualDescendants().OfType<WorkspaceFlyout>().Single();
                Click(window, flyout.FindControl<Button>("LocalFolderSource")!);
                var path = folder.CreateSubdirectory("NewProject").FullName;
                var field = flyout.FindControl<TextBox>("ProjectPathField")!;
                field.Text = path;
                Pump(120);
                var submit = flyout.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("primary") &&
                    button.Content is "添加项目" or "Add Project" or "Add project");
                Click(window, submit);
                for (var i = 0; i < 90 && vm.IsOverlayOpen; i++) Pump(20);
                var target = vm.AvailableProjects.Single();
                Require(!vm.IsOverlayOpen && vm.DraftProject == target && target.Location == path &&
                    editor.Text == "Unsent on first launch" && store.ReadProjectComposerDraft(target.Id)?.Body == editor.Text &&
                    store.ReadProjectComposerDraft(scratch.Id) is null && store.ListThreads().Count == 0,
                    "choosing a new local folder transfers only the owned scratch prompt without starting a session");
                typeof(MainWindowViewModel).GetMethod("SaveProjectConfiguration", hidden)!
                    .Invoke(vm, [target, target.Configuration with { Archived = true }]);
                Pump(120);
                Require(vm.ActiveThread is null && vm.DraftProject is null && string.IsNullOrEmpty(editor.Text) &&
                    store.ReadProjectComposerDraft(target.Id)?.Body == "Unsent on first launch" && store.ListThreads().Count == 0 &&
                    store.ReadComposerQueue().Count == 0, "archiving detaches the editor but preserves its owned unsent draft");
                using var reopened = new SqliteOrchestrationEngine(database);
                var second = new MainWindowViewModel(reopened);
                try
                {
                    Require(second.DraftProject?.Location == scratch.Location && second.ComposerText.Length == 0 &&
                        reopened.ListThreads().Count == 0, "the reserved scratch directory survives restart without borrowing an archived draft");
                }
                finally { typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(second, null); }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
