using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteProjectThreads()
    {
        // CommandPalette.logic.test.ts:355, using two real local pickers, not the remote directory seed.
        const string command = ">switch thread by project  ";
        const string projectQuery = "  NiGhT  ";
        var root = Directory.CreateTempSubdirectory("lc-palette-project-thread-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "desktop.db"));
            foreach (var name in new[] { "day", "night", "hidden" })
                store.WriteSetting("project.location:" + name, root.CreateSubdirectory(name).FullName);
            var home = store.CreateThread("day", "Day", "Release notes", Selection);
            var target = store.CreateThread("night", "Night", "Release notes", Selection);
            store.CreateThread("night", "Night", "Checkout", Selection);
            var archived = store.CreateThread("night", "Night", "Release archived", Selection);
            var tagged = store.CreateThread("night", "Night", "Release private", Selection);
            var hidden = store.CreateThread("hidden", "Hidden", "Release hidden", Selection);
            store.SetThreadTag(tagged.ThreadId, "hold", true);
            store.SetThreadTag(hidden.ThreadId, "hold", true);
            store.WriteSetting("workspace.sidebar.hidden-thread-tags", "hold");
            store.WriteThreadUiStates([
                new(home.ThreadId, new(false, false, false, null, true, 0, null, null)),
                new(archived.ThreadId, new(false, false, true, null, true, null, null, null))]);
            store.WriteComposerDraft(home.ThreadId, "Unsent day");
            store.WriteComposerDraft(target.ThreadId, "Unsent night");
            var history = store.ReadSetting("palette.thread-picks.v1");
            var workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(workspace.Settings, null);
            var main = new MainWindow { DataContext = workspace, Width = 1100, Height = 760 };
            main.Show();
            try
            {
                Pump(180);
                Require(workspace.ActiveThread?.ThreadId == home.ThreadId && workspace.ComposerText == "Unsent day",
                    "startup restored the first sorted local thread and its draft");
                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                var (palette, input, results) = Open();
                Type(command);
                Require(Labels() is ["按项目切换会话…" or "Switch conversation by project…"],
                    "the native palette needs a project-scoped conversation switcher");
                Press(Key.Enter);
                Require(input.Text == "" && input.IsFocused && Labels().Order().SequenceEqual(["Day", "Night"]),
                    "the focused first picker excludes a project whose only conversation is hidden");
                Type(projectQuery);
                Require(Labels() is ["Night"], "the first picker filters projects without normalizing away the original text");
                Press(Key.D1, primary);
                Require(input.Text == "" && input.IsFocused && Labels().Order().SequenceEqual(["Checkout", "Release notes"]),
                    "the numbered project enters its own local conversation picker, excluding hidden and archived rows");
                Type("release");
                Require(Labels() is ["Release notes"], "same title in another project cannot enter this picker");
                var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
                foreach (var key in new[] { Key.Escape, Key.Enter })
                {
                    presenter.PreeditText = "未确定";
                    Press(key);
                    Require(palette.IsVisible && input.Text == "release" && Labels() is ["Release notes"],
                        "IME preedit consumes neither a navigation level nor a result");
                }
                presenter.PreeditText = "";
                Press(Key.D1, primary);
                Require(palette.IsVisible && workspace.ActiveThread?.ThreadId == home.ThreadId,
                    "numbered project shortcuts cannot select a conversation");
                input.SelectAll();
                Press(Key.Back);
                Require(input.Text == "" && results.ItemCount == 2, "the innermost search can be cleared");
                Press(Key.Escape);
                Require(input.IsFocused && input.Text == projectQuery && input.CaretIndex == projectQuery.Length &&
                    Labels() is ["Night"], "Escape restores the exact untrimmed project query and its filtered results");
                Click(palette, Back());
                Require(input.IsFocused && input.Text == command && input.CaretIndex == command.Length &&
                    results.ItemCount == 1 && workspace.ActiveThread?.ThreadId == home.ThreadId && !workspace.IsOverlayOpen,
                    "the visible Back button restores the actions-only query, not a grandchild's text");
                Press(Key.Enter);
                Type(projectQuery);
                Press(Key.Enter);
                Type("checkout");
                Click(palette, Back());
                Require(input.Text == projectQuery && Labels() is ["Night"], "Back also returns exactly one level from a nonempty thread query");
                Press(Key.Escape);
                Require(input.Text == command && palette.IsVisible, "Escape from the project picker restores the root");
                Press(Key.Escape);
                Require(!palette.IsVisible && workspace.ComposerText == "Unsent day", "only Escape at root dismisses the palette");

                (palette, input, results) = Open();
                Require(string.IsNullOrEmpty(input.Text) && !palette.GetVisualDescendants().OfType<Button>().Any(IsBack),
                    "closing and reopening has no residual picker stack or query");
                Type(command);
                Press(Key.Enter);
                Type(projectQuery);
                Press(Key.Enter);
                Type("release");
                var owner = workspace.Projects.Single(p => p.Id == "night");
                var saved = owner.Configuration;
                // Simulate a project becoming unavailable while its old result is still displayed.
                owner.Configuration = saved with { Archived = true };
                Press(Key.Enter);
                Require(palette.IsVisible && workspace.ActiveThread?.ThreadId == home.ThreadId && workspace.ComposerText == "Unsent day",
                    "a stale row never falls through to the same title in a different project");
                owner.Configuration = saved;
                Type("release notes");
                Press(Key.Enter);
                WaitFor(() => !palette.IsVisible && workspace.ActiveThread?.ThreadId == target.ThreadId &&
                    workspace.ComposerText == "Unsent night", "the live picker opens the exact local target with its own draft");
                Require(store.ReadComposerDraft(home.ThreadId) == "Unsent day" &&
                    store.ReadSetting("palette.thread-picks.v1") == history && store.ReadComposerQueue().Count == 0 &&
                    store.ListThreads().Count == 6 && store.ListThreads().All(t => t.Turns.Count == 0),
                    "switching sends nothing, creates nothing and does not promote a scoped query into global search history");
                Console.WriteLine("Native project conversation picker: two search levels, Back/Escape, local scope and draft ownership.");

                (Window, TextBox, ListBox) Open()
                {
                    main.Activate();
                    main.KeyPress(Key.P, primary | RawInputModifiers.Shift, PhysicalKey.P, "p");
                    main.KeyRelease(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
                    Pump(180);
                    var window = main.OwnedWindows.Single(w => w.IsVisible &&
                        w.GetVisualDescendants().OfType<TextBox>().Any(t => t.Name == "PaletteSearchBox"));
                    return (window, window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PaletteSearchBox"),
                        window.GetVisualDescendants().OfType<ListBox>().Single(t => t.Name == "PaletteResults"));
                }

                static bool IsBack(Button button) => button.IsEffectivelyVisible && button.Content is "返回" or "Back";
                Button Back() => palette.GetVisualDescendants().OfType<Button>().Single(IsBack);
                string[] Labels() => results.Items.Cast<object>().Select(item =>
                    (string)item.GetType().GetProperty("Label")!.GetValue(item)!).ToArray();
                void Type(string text)
                {
                    Require(input.IsFocused, "the active picker owns search focus");
                    input.SelectAll();
                    palette.KeyTextInput(text);
                    Pump(110);
                    Require(input.Text == text, "native input reached the current picker");
                }
                void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    var physical = key == Key.Back ? PhysicalKey.Backspace : default;
                    palette.KeyPress(key, modifiers, physical, null);
                    if (palette.IsVisible) palette.KeyRelease(key, modifiers, physical, null);
                    Pump(100);
                }
            }
            finally
            {
                main.Close();
                Close(workspace);
            }
        }
        finally { root.Delete(recursive: true); }
        NativePaletteLiveThreadOrder();
    }

    private static void NativePaletteLiveThreadOrder()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "stable-live-order", query = "rankmutationq";
        const string fromDraft = "The original unsent parent draft.";
        const string chosenDraft = "The surviving destination's draft.";
        var root = Directory.CreateTempSubdirectory("lc-palette-live-threads-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "desktop.sqlite"));
            store.WriteSettings([("project.location:" + project, root.CreateSubdirectory("checkout").FullName),
                ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
            var home = store.CreateThread(project, "Fixture", "Existing home", Selection);
            var pin = store.CreateThread(project, "Fixture", query, Selection);
            Pump(25);
            var chosen = store.CreateThread(project, "Fixture", query, Selection);
            Pump(25);
            var remove = store.CreateThread(project, "Fixture", query, Selection);
            Require(pin.LastActivityAt < chosen.LastActivityAt && chosen.LastActivityAt < remove.LastActivityAt,
                "the same-title rows tie semantically but have deterministic independent original recency");
            store.WriteThreadUiStates([new(home.ThreadId, new(false, false, false, null, true, 0, null, null))]);
            store.WriteComposerDraft(home.ThreadId, fromDraft);
            store.WriteComposerDraft(chosen.ThreadId, chosenDraft);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = vm.Threads.Single(record => record.ThreadId == home.ThreadId);
            var window = new MainWindow { DataContext = vm, Width = 1100, Height = 780 };
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.Show();
            try
            {
                var (palette, input, results) = Open();
                string[] initial = [remove.ThreadId, chosen.ThreadId, pin.ThreadId];
                WaitFor(() => Ids(results).SequenceEqual(initial) && Id(results.SelectedItem) == remove.ThreadId,
                    "actual typed global search mounts three exact-title rows in their fresh native order");
                Press(palette, Key.Down, PhysicalKey.ArrowDown);
                WaitFor(() => input.IsFocused && Id(results.SelectedItem) == chosen.ThreadId && results.SelectedIndex == 1,
                    "real keyboard navigation highlights the second exact ID, despite identical visible titles");

                vm.SetPinned(pin, true);
                Require(store.ReadThreadUiStates()[pin.ThreadId].IsPinned,
                    "the real workspace mutation durably changed the other row's pin");
                Pump(120);
                Require(Ids(results).SequenceEqual(initial) && Id(results.SelectedItem) == chosen.ThreadId,
                    "changing only a tie-break does not reshuffle native rows or steal the keyboard target mid-query");

                vm.RemoveThreads([remove], archive: false);
                Require(store.GetThread(remove.ThreadId) is null, "the disposable fixture thread was durably removed by the real workspace action");
                WaitFor(() => Ids(results).SequenceEqual([chosen.ThreadId, pin.ThreadId]) &&
                    Id(results.SelectedItem) == chosen.ThreadId && results.SelectedIndex == 0,
                    "palette live mutation semantic red: remove the stale row and retain the surviving keyboard target by ID, not index");

                // Manufacture no palette signals: add the actual newly stored
                // thread to the same observable catalogue used by normal creation.
                var added = store.CreateThread(project, "Fixture", query, Selection);
                vm.Threads.Insert(0, added);
                WaitFor(() => Ids(results).SequenceEqual([chosen.ThreadId, pin.ThreadId, added.ThreadId]) &&
                    Id(results.SelectedItem) == chosen.ThreadId && input.IsFocused && input.Text == query,
                    "a new equal-score result appends without jumping ahead or resetting the query, focus, or selected identity");
                Require(vm.ActiveThread?.ThreadId == home.ThreadId && vm.ComposerText == fromDraft,
                    "catalogue notifications never activate a conversation or touch the open main draft");

                Press(palette, Key.Escape, PhysicalKey.Escape);
                WaitFor(() => !palette.IsVisible, "the actual Escape closes the unchanged command mode");
                (palette, input, results) = Open();
                WaitFor(() => Ids(results).SequenceEqual([pin.ThreadId, added.ThreadId, chosen.ThreadId]) &&
                    Id(results.SelectedItem) == pin.ThreadId,
                    "fresh open recomputes pin and recency from the live catalogue, never a stale row or prior index");
                Press(palette, Key.Down, PhysicalKey.ArrowDown);
                Press(palette, Key.Down, PhysicalKey.ArrowDown);
                WaitFor(() => Id(results.SelectedItem) == chosen.ThreadId && input.IsFocused,
                    "the surviving identity remains reachable through ordinary keyboard movement on reopen");
                Press(palette, Key.Enter, PhysicalKey.Enter);
                WaitFor(() => !palette.IsVisible && vm.ActiveThread?.ThreadId == chosen.ThreadId && vm.ComposerText == chosenDraft,
                    "native Enter opens exactly the surviving duplicate title and its own correct draft");
                Require(store.ReadComposerDraft(home.ThreadId) == fromDraft && store.GetThread(remove.ThreadId) is null &&
                    store.ReadComposerQueue().Count == 0 && store.ListThreads().All(thread => thread.Turns.Count == 0),
                    "the live catalogue and actual pick do not send, resurrect a removed row, or overwrite other drafts");
                (palette, input, results) = Open();
                WaitFor(() => Mounted(chosen.ThreadId) is not null && Mounted(pin.ThreadId) is not null,
                    "the real palette mounts both distinct rows for an actual pointer gesture");
                var from = Mounted(chosen.ThreadId)!;
                var to = Mounted(pin.ThreadId)!;
                var at = Center(from, palette);
                var releaseAt = Center(to, palette);
                Require(Hits(at, from) && Hits(releaseAt, to),
                    "both pointer locations belong to distinct exact visible palette row containers");
                var beforePointer = Ids(results);
                palette.MouseMove(at);
                palette.MouseDown(at, MouseButton.Left);
                var duringPress = store.CreateThread(project, "Fixture", query, Selection);
                vm.Threads.Insert(0, duringPress);
                Pump(150);
                Require(palette.IsVisible && Ids(results).SequenceEqual(beforePointer) && Hits(releaseAt, to),
                    "a real catalog update must wait for the current pointer gesture, preserving both physical hit targets");
                palette.MouseMove(releaseAt, RawInputModifiers.LeftMouseButton);
                palette.MouseUp(releaseAt, MouseButton.Left);
                WaitFor(() => palette.IsVisible && Ids(results).Contains(duringPress.ThreadId) &&
                    vm.ActiveThread?.ThreadId == chosen.ThreadId && vm.ComposerText == chosenDraft,
                    "releasing over a different row must not activate it, and the deferred catalog refresh still publishes");
                Press(palette, Key.Escape, PhysicalKey.Escape);
                WaitFor(() => !palette.IsVisible, "the pointer-canceled palette remains under ordinary keyboard ownership");
                Console.WriteLine("Native palette live catalogue: durable remove/pin/add, stable keyboard identity, and safe pointer release during mutation.");

                ListBoxItem? Mounted(string id) => results.GetVisualDescendants().OfType<ListBoxItem>()
                    .SingleOrDefault(item => item.IsEffectivelyVisible && item.IsArrangeValid &&
                        item.Bounds.Width > 0 && item.Bounds.Height > 0 && Id(item.DataContext) == id);
                bool Hits(Point point, ListBoxItem row) => palette.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(hit, row) || row.IsVisualAncestorOf(hit));

                (Window Palette, TextBox Input, ListBox Results) Open()
                {
                    window.Activate();
                    window.KeyPress(Key.P, primary | RawInputModifiers.Shift, PhysicalKey.P, "p");
                    window.KeyRelease(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
                    TextBox? typed = null;
                    Window? opened = null;
                    WaitFor(() => (opened = window.OwnedWindows.SingleOrDefault(candidate => candidate.IsVisible &&
                            candidate.GetVisualDescendants().OfType<TextBox>().Any(t => t.Name == "PaletteSearchBox"))) is not null &&
                        (typed = opened.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PaletteSearchBox")).IsFocused,
                        "the actual owned command palette has keyboard focus");
                    opened!.KeyTextInput(query);
                    WaitFor(() => typed!.Text == query && typed.IsFocused, "the real command input receives the exact current query");
                    return (opened, typed!, opened.GetVisualDescendants().OfType<ListBox>().Single(item => item.Name == "PaletteResults"));
                }
            }
            finally
            {
                window.Close();
                Close(vm);
            }
        }
        finally { root.Delete(recursive: true); }

        static string? Id(object? row) => row?.GetType().GetProperty("ThreadId",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(row) as string;
        static string[] Ids(ListBox list) => list.Items.Cast<object>().Select(Id).OfType<string>().ToArray();
        static void Press(Window owner, Key key, PhysicalKey physical)
        {
            owner.KeyPress(key, RawInputModifiers.None, physical, null);
            if (owner.IsVisible) owner.KeyRelease(key, RawInputModifiers.None, physical, null);
            Pump(90);
        }
    }
}
