using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteProjectResult()
    {
        // Frozen CommandPalette.browser.test.tsx:77. Project result, not a
        // secondary command or the deliberately separate two-stage picker.
        var root = Directory.CreateTempSubdirectory("lc-palette-project-result-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "desktop.db"));
            foreach (var name in new[] { "home", "acme", "juniper" })
                store.WriteSetting("project.location:" + name, root.CreateSubdirectory(name).FullName);
            var home = store.CreateThread("home", "Home", "Home fixture", Selection);
            var parent = store.CreateThread("acme", "Acme", "Current discussion", Selection);
            var older = store.CreateThread("acme", "Acme", "Earlier discussion", Selection);
            var settled = store.CreateThread("acme", "Acme", "Closed discussion", Selection);
            var snoozed = store.CreateThread("acme", "Acme", "Snoozed discussion", Selection);
            var noTarget = store.CreateThread("juniper", "Juniper", "Done project item", Selection);
            var side = store.CreateLocalSideChat(parent.ThreadId, parent.ProjectId, "Side chat", Selection,
                parent.RuntimeMode, parent.InteractionMode)!;
            Require(side.LocalSideChatParentId == parent.ThreadId, "the real SQLite side chat has its own newer row");
            using (var tasks = new DelegationCoordinator(store, (_, _) =>
                       Task.FromResult(new DelegationResult(DelegatedTaskState.Completed, "done"))))
            {
                var child = Spawn("Newer assistant task");
                var delegated = Spawn("Newer delegated task");
                WaitFor(() => tasks.FindByChild(child)?.State == DelegatedTaskState.Completed &&
                    tasks.FindByChild(delegated)?.State == DelegatedTaskState.Completed,
                    "two owned delegation projections are durably settled");
                Add(child, 3);
                Add(delegated, 4);
                string Spawn(string title) => tasks.Start(new(parent, "fixture-run", root.FullName, Selection,
                    "fixture", title, DelegationIsolation.Shared, parent.RuntimeMode, parent.InteractionMode,
                    WakeParent: false)).ChildThreadId!;
            }
            Add(parent.ThreadId, 2);
            Add(older.ThreadId, 1);
            store.AppendTurn(older.ThreadId, "Background wake", "", Selection,
                execution: new(Selection, null, null, IsAgentWake: true, UserMessageAt: At(7)));
            Add(settled.ThreadId, 5);
            Add(snoozed.ThreadId, 6);
            Add(side.ThreadId, 8);
            store.WriteThreadUiStates([
                new(settled.ThreadId, new(false, true, false, null, true, null, null, null)),
                new(noTarget.ThreadId, new(false, true, false, null, true, null, null, null)),
                new(snoozed.ThreadId, new(false, false, false,
                    new DateTimeOffset(2999, 1, 1, 0, 0, 0, TimeSpan.Zero), true, null, null, null))]);
            store.WriteComposerDraft(home.ThreadId, "Keep home draft");
            store.WriteComposerDraft(parent.ThreadId, "Keep project draft text");
            var before = store.ListThreads().ToDictionary(thread => thread.ThreadId, thread => thread.Turns.Count);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(home.ThreadId) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm.Settings, null);
            var main = new MainWindow { DataContext = vm, Width = 1180, Height = 780 };
            try
            {
                main.Show();
                Pump(230);
                Invoke("Acme", "Acme", preflight: true);
                for (var i = 0; i < 80 && vm.ActiveThread?.ThreadId != parent.ThreadId && !vm.IsSettingsOpen; ++i) Pump(15);
                Require(vm.ActiveThread?.ThreadId == parent.ThreadId && !vm.IsSettingsOpen &&
                    vm.ComposerText == "Keep project draft text",
                    "W1074 red: choosing a project opens its newest eligible conversation, not project settings.");
                Require(store.ReadComposerDraft(home.ThreadId) == "Keep home draft" &&
                    store.ReadComposerDraft(parent.ThreadId) == "Keep project draft text",
                    "opening the exact project conversation preserves both SQLite drafts");

                Invoke("Juniper", "Juniper");
                WaitFor(() => vm.ActiveThread is null && vm.IsNamedProjectDraft && vm.DraftProject?.Id == "juniper",
                    "a project without an eligible conversation opens its guarded unsent project draft");
                Require(!vm.IsSettingsOpen, "the ordinary project result never opens Settings for an empty project");

                Invoke("Acme", "项目设置: Acme", allowLocalizedSettings: true);
                WaitFor(() => vm.IsSettingsOpen && vm.Settings.SelectedProject?.Id == "acme",
                    "the deliberately separate named result still discovers and opens Project Settings");
                Require(store.ListThreads().Count == before.Count && store.ListThreads().All(thread =>
                    before.GetValueOrDefault(thread.ThreadId, -1) == thread.Turns.Count) &&
                    store.ReadComposerQueue().Count == 0, "routing creates no thread, sends no turn, and queues nothing");
                Console.WriteLine("W1074 palette project result: eligible conversation, unsent fallback, and separate settings.");
            }
            finally { main.Close(); Close(vm); }

            void Invoke(string query, string label, bool preflight = false, bool allowLocalizedSettings = false)
            {
                main.Activate();
                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                main.KeyPress(Key.P, primary | RawInputModifiers.Shift, PhysicalKey.P, "p");
                main.KeyRelease(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
                Pump(180);
                var palette = main.OwnedWindows.Single(window => window.IsVisible &&
                    window.GetVisualDescendants().OfType<TextBox>().Any(text => text.Name == "PaletteSearchBox"));
                var input = palette.GetVisualDescendants().OfType<TextBox>().Single(text => text.Name == "PaletteSearchBox");
                var results = palette.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "PaletteResults");
                Require(input.IsFocused, "the mounted palette owns keyboard entry");
                palette.KeyTextInput(query);
                Pump(160);
                var selected = results.Items.Cast<object>().Single(item =>
                {
                    var name = (string)item.GetType().GetProperty("Label")!.GetValue(item)!;
                    return name == label || allowLocalizedSettings && name.Equals("Project settings: Acme", StringComparison.OrdinalIgnoreCase);
                });
                var row = results.GetVisualDescendants().OfType<ListBoxItem>().Single(item =>
                    item.IsEffectivelyVisible && ReferenceEquals(item.DataContext, selected));
                if (preflight)
                {
                    Require(vm.ActiveThread?.ThreadId == home.ThreadId && vm.ComposerText == "Keep home draft" &&
                        ReferenceEquals(results.SelectedItem, selected),
                        "exact bare project result is first for its query, not a related thread row");
                    Console.WriteLine("W1074 native preflight: real project result ranked over its thread matches.");
                }
                var point = Center(row, palette);
                Require(palette.InputHitTest(point) is Avalonia.Visual hit &&
                    (ReferenceEquals(hit, row) || row.IsVisualAncestorOf(hit)), "the visible project result owns its pointer target");
                palette.MouseMove(point);
                palette.MouseDown(point, MouseButton.Left);
                palette.MouseUp(point, MouseButton.Left);
                Pump(110);
                WaitFor(() => !palette.IsVisible, "activating the mounted project intent closes its palette");
            }

            void Add(string id, int day) => store.AppendTurn(id, "Human fixture", "", Selection,
                execution: new(Selection, null, null, UserMessageAt: At(day)));
        }
        finally { root.Delete(recursive: true); }

        static DateTimeOffset At(int day) => new(2026, 3, day, 0, 0, 0, TimeSpan.Zero);
    }
}
