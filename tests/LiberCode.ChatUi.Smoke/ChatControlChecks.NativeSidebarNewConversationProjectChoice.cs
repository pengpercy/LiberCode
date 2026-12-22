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
    internal static void NativeSidebarNewConversationProjectChoice(bool keyboard = false)
    {
        Visit(withChoice: true, keyboard, alternate: false);
        Visit(withChoice: false, keyboard, alternate: false);
        if (keyboard)
        {
            Visit(withChoice: true, keyboard, alternate: true);
            Visit(withChoice: false, keyboard, alternate: true);
        }

        static void Visit(bool withChoice, bool keyboard, bool alternate)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            const string alpha = "alpha", beta = "beta";
            const string currentDraft = "Existing conversation stays untouched.";
            const string projectDraft = "Separate saved beta draft.";
            var root = Directory.CreateTempSubdirectory("lc-sidebar-new-project-choice-");
            try
            {
                var db = Path.Combine(root.FullName, "fixture.sqlite");
                using var store = new SqliteOrchestrationEngine(db);
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                if (alternate) store.WriteSetting("keybindings:thread.new", "mod+shift+o");
                store.WriteSetting("project.location:" + alpha, root.CreateSubdirectory(alpha).FullName);
                store.WriteSetting(ProjectConfiguration.SettingKey(alpha), new ProjectConfiguration { Pinned = true }.Serialize());
                var active = store.CreateThread(alpha, alpha, "Currently open", Selection);
                store.WriteComposerDraft(active.ThreadId, currentDraft);
                if (withChoice)
                {
                    store.WriteSetting("project.location:" + beta, root.CreateSubdirectory(beta).FullName);
                    store.CreateThread(beta, beta, "Other project owner", Selection);
                    Require(store.WriteProjectComposerDraft(beta, projectDraft, previousRevision: null) is not null,
                        "the actual local second project already owns its distinct start draft");
                }

                var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(active.ThreadId) };
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var window = new MainWindow { Width = 1250, Height = 820, DataContext = vm };
                window.Show();
                window.Activate();
                try
                {
                    var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                    var start = sidebar.FindControl<Button>("NewConversationButton")!;
                    var composer = window.FindControl<Composer>("ChatComposer")!;
                    var main = composer.FindControl<TextBox>("MessageInput")!;
                    WaitFor(() => start.IsEffectivelyVisible && start.IsEffectivelyEnabled &&
                        start.Bounds.Width > 0 && start.Bounds.Height > 0 && main.Text == currentDraft &&
                        vm.ActiveThread?.ThreadId == active.ThreadId &&
                        vm.NewThreadProjectOptions.Count(project => !project.IsRemote && !project.IsArchived) == (withChoice ? 2 : 1),
                        "actual sidebar starts with the expected eligible projects and exact current conversation draft");
                    if (keyboard && alternate)
                    {
                        Require(start.Focus(), "the sidebar button can own a non-composer focus");
                        var outsideMod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                        window.KeyPress(Key.O, outsideMod | RawInputModifiers.Shift, PhysicalKey.O, "O");
                        window.KeyRelease(Key.O, outsideMod | RawInputModifiers.Shift, PhysicalKey.O, "O");
                        Pump(70);
                        Require(Picker() is null && vm.ActiveThread?.ThreadId == active.ThreadId && main.Text == currentDraft,
                            "the remapped chord cannot capture focus outside the main composer");
                    }
                    if (withChoice)
                    {
                        Console.WriteLine("W1104 native preflight: actual sidebar New Conversation, two eligible local projects and an owned unchanged conversation draft.");
                        OpenStart();
                        Window? dialog = null;
                        WaitFor(() => (dialog = Picker()) is not null,
                            "W1104 red: actual sidebar New Conversation with two eligible projects must open the direct project chooser.");
                        CheckDirect(dialog!);
                        RequireUnchanged();
                        dialog!.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                        if (dialog.IsVisible) dialog.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                        WaitFor(() => Picker() is null && window.IsActive, "real escape closes the direct picker and restores its owner window");
                        RequireUnchanged();
                        if (keyboard)
                        {
                            WaitFor(() => main.IsFocused, "cancelling the keyboard chooser restores the original editor focus");
                            vm.IsSidebarOpen = false;
                            WaitFor(() => !start.IsEffectivelyVisible && main.IsFocused,
                                "the keyboard route is independent of sidebar visibility");
                        }

                        OpenStart();
                        WaitFor(() => (dialog = Picker()) is not null, "actual sidebar button reopens its same direct local chooser");
                        var rows = CheckDirect(dialog!);
                        var selected = rows.GetVisualDescendants().OfType<ListBoxItem>().Single(row =>
                            row.IsEffectivelyVisible && Label(row.DataContext) == beta);
                        Point? hit = null;
                        WaitFor(() =>
                        {
                            if (selected.Bounds.Width <= 0 || selected.Bounds.Height <= 0) return false;
                            var point = Center(selected, dialog!);
                            if (dialog!.InputHitTest(point) is not Visual visual ||
                                (!ReferenceEquals(selected, visual) && !selected.IsVisualAncestorOf(visual))) return false;
                            hit = point;
                            return true;
                        }, "the exact second project row accepts a real physical pointer");
                        dialog!.MouseMove(hit!.Value);
                        dialog.MouseDown(hit.Value, MouseButton.Left);
                        dialog.MouseUp(hit.Value, MouseButton.Left);
                        WaitFor(() => Picker() is null && vm.ActiveThread is null && vm.IsProjectDraftOpen &&
                            vm.DraftProject?.Id == beta && main.Text == projectDraft,
                            "physical project selection opens exactly the beta start page and its own existing unsent draft");
                    }
                    else
                    {
                        OpenStart();
                        WaitFor(() => vm.ActiveThread is null && vm.IsProjectDraftOpen && vm.DraftProject?.Id == alpha,
                            "with one eligible project the same physical button immediately enters the existing start page");
                        Require(Picker() is null, "the single-project route did not open a redundant chooser");
                    }
                    Require(store.ListThreads().Count == (withChoice ? 2 : 1) && store.ListThreads().All(item => item.Turns.Count == 0) &&
                        store.ReadComposerQueue().Count == 0 && store.ReadComposerDraft(active.ThreadId) == currentDraft &&
                        (!withChoice || store.ReadProjectComposerDraft(beta)?.Body == projectDraft),
                        "selection did not submit or create any thread and did not move either existing draft");
                    if (!withChoice)
                        Console.WriteLine("W1104 native sidebar New Conversation: two-project chooser, cancel preservation, exact physical choice and single direct start.");

                    void OpenStart()
                    {
                        if (!keyboard)
                        {
                            Click(window, start);
                            return;
                        }
                        Require(main.IsFocused || main.Focus(), "the actual composer owns the physical new-conversation key");
                        var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                        if (alternate)
                        {
                            window.KeyPress(Key.N, mod, PhysicalKey.N, "n");
                            window.KeyRelease(Key.N, mod, PhysicalKey.N, "n");
                            Pump(70);
                            Require(Picker() is null && vm.ActiveThread?.ThreadId == active.ThreadId &&
                                main.Text == currentDraft, "the displaced default cannot open a chooser or change the draft");
                        }
                        var key = alternate ? Key.O : Key.N;
                        var physical = alternate ? PhysicalKey.O : PhysicalKey.N;
                        var modifiers = alternate ? mod | RawInputModifiers.Shift : mod;
                        var symbol = alternate ? "O" : "n";
                        if (withChoice)
                            Console.WriteLine("native keyboard chooser preflight: physical new-conversation key owns exact existing draft and two eligible local projects");
                        window.KeyPress(key, modifiers, physical, symbol);
                        if (withChoice)
                        {
                            Window? opened = null;
                            WaitFor(() => (opened = Picker()) is not null ||
                                vm.IsProjectDraftOpen && vm.DraftProject?.Id == alpha && vm.ActiveThread is null,
                                "native keyboard chooser observes a picker or the old implicit alpha start");
                            if (opened is null && vm.IsProjectDraftOpen && vm.DraftProject?.Id == alpha)
                                Console.WriteLine("native keyboard chooser old outcome: shortcut silently opened the implicit alpha draft");
                            Require(opened is not null && vm.ActiveThread?.ThreadId == active.ThreadId && !vm.IsProjectDraftOpen,
                                "native keyboard chooser red: a real new-conversation key with two projects opens the picker, not a draft");
                            var query = opened!.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
                            WaitFor(() => query.IsFocused, "the modal query owns the next input");
                            opened.KeyPress(key, modifiers, physical, symbol);
                            opened.KeyPress(key, RawInputModifiers.None, physical, symbol);
                            opened.KeyRelease(key, RawInputModifiers.None, physical, symbol);
                            Pump(70);
                            Require(Picker() == opened && string.IsNullOrEmpty(query.Text),
                                "held opening key, even after modifiers release, neither reopens the chooser nor types into search");
                        }
                        else window.KeyRelease(key, modifiers, physical, symbol);
                    }

                    Window? Picker() => window.OwnedWindows.SingleOrDefault(child => child.IsVisible &&
                        child.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "PaletteSearchBox"));

                    ListBox CheckDirect(Window popup)
                    {
                        var query = popup.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
                        var results = popup.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "PaletteResults");
                        WaitFor(() => query.IsFocused && string.IsNullOrEmpty(query.Text) &&
                            results.Items.Cast<object>().Select(Label).SequenceEqual([alpha, beta]),
                            "direct picker enters project choices, not generic commands, with focused empty search");
                        return results;
                    }

                    void RequireUnchanged()
                    {
                        Require(vm.ActiveThread?.ThreadId == active.ThreadId && !vm.IsProjectDraftOpen &&
                            main.Text == currentDraft && store.ReadComposerDraft(active.ThreadId) == currentDraft &&
                            store.ReadProjectComposerDraft(beta)?.Body == projectDraft && store.ReadComposerQueue().Count == 0,
                            "opening/cancelling the chooser changes neither current thread nor independent durable drafts");
                    }

                    static string? Label(object? item) => item?.GetType().GetProperty("Label")?.GetValue(item) as string;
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
    // Existing multi-project regression fixtures select the original intended owner
    // through the authentic chooser instead of assuming the old implicit route.
    internal static void ChooseNativeShortcutProject(MainWindow owner, string projectLabel)
    {
        Window? picker = null;
        WaitFor(() => (picker = owner.OwnedWindows.SingleOrDefault(child => child.IsVisible &&
            child.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "PaletteSearchBox"))) is not null,
            "the actual keyboard chooser is owned by this window");
        var query = picker!.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
        var rows = picker.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "PaletteResults");
        WaitFor(() => query.IsFocused, "the project chooser owns typing before selection");
        picker.KeyTextInput(projectLabel);
        WaitFor(() => rows.GetVisualDescendants().OfType<ListBoxItem>().Any(row => row.IsEffectivelyVisible &&
            row.DataContext?.GetType().GetProperty("Label")?.GetValue(row.DataContext) as string == projectLabel),
            "the exact intended project is visible in the real filtered picker");
        var chosen = rows.GetVisualDescendants().OfType<ListBoxItem>().Single(row => row.IsEffectivelyVisible &&
            row.DataContext?.GetType().GetProperty("Label")?.GetValue(row.DataContext) as string == projectLabel);
        WaitFor(() => chosen.Bounds.Width > 0 && chosen.Bounds.Height > 0 &&
            picker.InputHitTest(Center(chosen, picker)) is Visual hit &&
            (ReferenceEquals(hit, chosen) || chosen.IsVisualAncestorOf(hit)), "the intended project owns the physical hit");
        var point = Center(chosen, picker);
        picker.MouseMove(point);
        picker.MouseDown(point, MouseButton.Left);
        picker.MouseUp(point, MouseButton.Left);
        WaitFor(() => !picker.IsVisible && owner.IsActive && owner.DataContext is MainWindowViewModel workspace &&
            workspace.IsNamedProjectDraft && workspace.DraftProject?.Name == projectLabel &&
            owner.FindControl<Composer>("ChatComposer")?.FindControl<TextBox>("MessageInput")?.IsFocused == true,
            "choosing the exact project closes the owned picker and focuses its actual project draft");
    }
}
