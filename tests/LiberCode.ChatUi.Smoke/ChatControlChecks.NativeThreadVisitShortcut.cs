using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen keybindings.ts defaults mod+[ / mod+] when !terminalFocus.
    // Real Linux local visited routes; not DOM history or OS hardware parity.
    internal static void NativeThreadVisitShortcut()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "fixture";
        var root = Directory.CreateTempSubdirectory("native-visit-shortcut-");
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        TerminalTab? tab = null;
        try
        {
            Environment.SetEnvironmentVariable("PATH", root.CreateSubdirectory("empty").FullName);
            var checkout = root.CreateSubdirectory("checkout").FullName;
            var db = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, checkout);
            var owners = new[] { "A", "B", "C" }.Select(title =>
                store.CreateThread(project, "Fixture", title, Selection)).ToArray();
            var drafts = owners.ToDictionary(thread => thread.ThreadId, thread => "Unsent " + thread.Title);
            foreach (var (id, body) in drafts) store.WriteComposerDraft(id, body);
            store.WriteThreadUiStates(owners.Select((thread, index) => new KeyValuePair<string, ThreadUiState>(
                thread.ThreadId, new(false, false, false, null, true, 10 + index * 10, null, null))));
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var vm = new MainWindowViewModel(store) { IsSidebarOpen = true, IsRightPanelOpen = false };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1440, Height = 950, DataContext = vm };
            window.Show();
            window.Activate();
            try
            {
                var input = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                WaitFor(() => window.IsActive && Current(0), "exact original local conversation and draft mounted");
                Select(2);
                Select(1);
                FocusInput();
                Require(vm.CanNavigateThreadVisitBack && !vm.CanNavigateThreadVisitForward &&
                    vm.Threads.IndexOf(vm.ActiveThread!) == 1 && Unchanged(),
                    "actual A-C-B visit differs from adjacent predecessor A, all durable drafts unchanged");
                Console.WriteLine("Native visit shortcut preflight: actual A-C-B visits and exact focused composer.");
                Press(false);
                if (Current(1) && Unchanged() && vm.CanNavigateThreadVisitBack && !vm.CanNavigateThreadVisitForward)
                    Console.WriteLine("Native visit shortcut red: physical Ctrl+[ leaves B active instead of visiting C.");
                WaitFor(() => Current(2), "physical Ctrl+[ reaches visited C instead of shelf predecessor A");
                Console.WriteLine("Native visit shortcut vector: physical Back reaches nonadjacent visit C.");
                FocusInput();
                Press(false);
                WaitFor(() => Current(0) && !vm.CanNavigateThreadVisitBack, "Back reaches exact A and earliest boundary");
                FocusInput();
                Press(false);
                Require(Current(0) && Unchanged(), "earliest boundary keeps draft and route");
                FocusInput();
                Press(true);
                WaitFor(() => Current(2), "forward returns exact C");
                FocusInput();
                Press(true);
                WaitFor(() => Current(1) && !vm.CanNavigateThreadVisitForward, "forward reaches exact B and newest boundary");
                FocusInput();
                Press(true);
                Require(Current(1) && Unchanged(), "newest boundary keeps draft and route");
                Console.WriteLine("Native visit shortcut vector: exact forward/back boundaries, all durable drafts retained.");

                // Editable selection and processed input are never history
                // authority. A duplicate legacy action chord has first refusal
                // and cannot dispatch an external command in this fixture.
                FocusInput();
                input.SelectionStart = 0;
                input.SelectionEnd = input.Text!.Length;
                Press(false);
                Require(Current(1), "selected main draft range must not navigate");
                FocusInput();
                Press(false, RawInputModifiers.Control | RawInputModifiers.Alt);
                Press(false, key: Key.ImeProcessed);
                Require(Current(1), "extra modifiers and IME-processed key must not navigate");
                var owned = vm.Projects.Single(item => item.Id == project);
                var prior = owned.Configuration;
                owned.Configuration = prior with
                {
                    Actions = [new ProjectAction("duplicate-a", "A", "", Shortcut: "Ctrl+OemOpenBrackets"),
                        new ProjectAction("duplicate-b", "B", "", Shortcut: "Ctrl+OemOpenBrackets")]
                };
                try
                {
                    var witness = false;
                    var claim = typeof(MainWindowViewModel).GetMethod("HasConfiguredProjectShortcut", hidden)!;
                    void Observe(object? sender, KeyEventArgs args)
                    {
                        if (ReferenceEquals(args.Source, input) && args.PhysicalKey == PhysicalKey.BracketLeft)
                            witness |= (bool)claim.Invoke(vm, [args])!;
                    }
                    window.AddHandler(InputElement.KeyDownEvent, Observe, RoutingStrategies.Tunnel, handledEventsToo: true);
                    try { Press(false); }
                    finally { window.RemoveHandler(InputElement.KeyDownEvent, Observe); }
                    Require(witness && Current(1) && Unchanged(),
                        "actual configured duplicate legacy chord is not reinterpreted as a history action");
                }
                finally { owned.Configuration = prior; }
                Console.WriteLine("Native visit shortcut vector: draft selection, IME and ambiguous configured chord retain their owners.");

                // A real noneditable titlebar control also owns the
                // default chord, rather than requiring composer focus.
                var arrows = window.FindControl<StackPanel>("LeadingToolbarControls")!.Children.OfType<Button>()
                    .Where(button => button.Name != "SidebarToggleButton").ToArray();
                Require(arrows.Length == 2 && arrows[0].IsEffectivelyEnabled && arrows[0].Focus() &&
                    ReferenceEquals(window.FocusManager?.GetFocusedElement(), arrows[0]),
                    "exact enabled titlebar Back button with native focus");
                Press(false);
                WaitFor(() => Current(2), "noneditable titlebar focus admits visited Back");
                FocusInput();
                Press(true);
                WaitFor(() => Current(1), "exact Forward returns from titlebar-originated Back");
                Console.WriteLine("Native visit shortcut vector: focused actual titlebar admits local history without composer focus.");

                // The default history shortcut is not tied to sidebar visibility.
                vm.IsSidebarOpen = false;
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                WaitFor(() => !sidebar.IsEffectivelyVisible, "sidebar really collapsed before keyboard route");
                FocusInput();
                Press(false);
                WaitFor(() => Current(2), "hidden sidebar still admits the exact current main composer");
                FocusInput();
                Press(true);
                WaitFor(() => Current(1), "hidden sidebar can navigate forward as well");
                Require(!vm.IsSidebarOpen && !sidebar.IsEffectivelyVisible, "history shortcut does not reopen collapsed sidebar");
                Console.WriteLine("Native visit shortcut vector: hidden sidebar preserves ordinary composer history navigation.");

                // A real held inspector write exercises the existing shared
                // async save transaction and the new keyboard-input lifetime.
                vm.IsSidebarOpen = true;
                var path = Path.Combine(checkout, "guarded.txt");
                const string originalText = "original private source";
                const string replacement = "edited private source";
                File.WriteAllText(path, originalText);
                var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("guarded.txt", path, null, "", ""));
                WaitFor(() => vm.InspectorFileText.Contains(originalText, StringComparison.Ordinal),
                    "native preview loaded the exact guarded file");
                var edit = inspector.FindControl<Button>("EditInspectorText")!;
                Click(window, edit);
                var editor = inspector.FindControl<TextBox>("InspectorTextEditor")!;
                WaitFor(() => editor.IsEffectivelyVisible && editor.Text == originalText, "real inspector editor mounted");
                Require(editor.Focus(), "native file editor owns physical input");
                window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                Require(editor.SelectedText == originalText, "actual file selection matches private snapshot");
                window.KeyTextInput(replacement);
                WaitFor(() => editor.Text == replacement, "actual text replacement is pending save");
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var handler = typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!;
                var beforeHandler = handler.GetValue(vm);
                var flush = typeof(MainWindowViewModel).GetField("_threadSelectionFlush", hidden)!;
                var writes = 0;
                Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> delayed =
                    async (snapshot, text, cancellation) =>
                    {
                        Interlocked.Increment(ref writes);
                        await release.Task.WaitAsync(cancellation);
                        return await WorkspaceTextEdit.SaveAsync(snapshot, text, cancellation);
                    };
                handler.SetValue(vm, delayed);
                try
                {
                    FocusInput();
                    Press(false);
                    WaitFor(() => Volatile.Read(ref writes) == 1 && flush.GetValue(vm) is not null,
                        "physical Back enters the exact real inspector save transaction");
                    Require(Current(1) && File.ReadAllText(path) == originalText,
                        "held local write does not prematurely advance the history route");
                    // A later key belongs to the still-active main input.
                    window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, "");
                    window.KeyRelease(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, "");
                    release.SetResult();
                    WaitFor(() => flush.GetValue(vm) is null && File.ReadAllText(path) == replacement,
                        "the exact real save and guarded selection flight settled");
                    Require(Current(1) && vm.CanNavigateThreadVisitBack && !vm.CanNavigateThreadVisitForward &&
                        Unchanged() && Volatile.Read(ref writes) == 1,
                        "later actual editor key retires only the stale history intent");
                }
                finally { release.TrySetResult(); handler.SetValue(vm, beforeHandler); }
                FocusInput();
                Press(false);
                WaitFor(() => Current(2), "new physical Back remains eligible after retired flight");
                FocusInput();
                Press(true);
                WaitFor(() => Current(1), "Forward preserves the original exact route");
                vm.IsRightPanelOpen = false;
                Console.WriteLine("Native visit shortcut vector: held real file write settles, newer editor input retires stale history without consuming its cursor.");

                // Mount the real drawer using only an inert local snapshot tab.
                // Witness the actual bracket event reaching terminal input; no
                // transport, shell or provider is started by this fixture.
                tab = new TerminalTab("inert-visit-shortcut", "Inert local terminal", "fixture output");
                typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!.SetValue(tab,
                    new ProjectActionRoute(project, owners[1].ThreadId, checkout, null));
                vm.Terminals.Add(tab);
                vm.ActiveTerminal = tab;
                vm.IsTerminalOpen = true;
                var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
                var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                WaitFor(() => canvas.IsEffectivelyVisible && canvas.Bounds.Width > 0 &&
                    ReferenceEquals(canvas.Session, tab), "exact inert terminal mounted");
                Require(canvas.Focus(), "real terminal focus");
                var reached = new HashSet<PhysicalKey>();
                void ObserveTerminal(object? sender, KeyEventArgs args)
                {
                    if (ReferenceEquals(args.Source, canvas) && !args.Handled)
                        reached.Add(args.PhysicalKey);
                }
                canvas.AddHandler(InputElement.KeyDownEvent, ObserveTerminal, RoutingStrategies.Tunnel, handledEventsToo: true);
                try { Press(false); Press(true); }
                finally { canvas.RemoveHandler(InputElement.KeyDownEvent, ObserveTerminal); }
                Require(reached.SetEquals([PhysicalKey.BracketLeft, PhysicalKey.BracketRight]) &&
                    Current(1) && canvas.IsFocused && Unchanged() && ReferenceEquals(vm.ActiveTerminal, tab),
                    "plain primary bracket events reach terminal unconsumed and keep local history/drafts intact");
                Console.WriteLine("Native visit shortcut vector: exact terminal focused input keeps plain bracket routing.");
                Console.WriteLine("Native visit shortcut accepted: native local visited route chords, preserved input ownership and durable drafts.");

                bool Current(int index) => vm.ActiveThread?.ThreadId == owners[index].ThreadId &&
                    vm.ComposerText == drafts[owners[index].ThreadId] && input.Text == drafts[owners[index].ThreadId];
                bool Unchanged() => drafts.All(pair => observer.ReadComposerDraft(pair.Key) == pair.Value) &&
                    observer.ReadComposerQueue().Count == 0 && observer.ListThreads().Count == owners.Length &&
                    observer.ListThreads().All(thread => thread.Turns.Count == 0);
                void Select(int index)
                {
                    Button? row = null;
                    WaitFor(() => (row = window.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                        button.DataContext is ThreadRow data && data.Thread.ThreadId == owners[index].ThreadId)) is not null,
                        "exact mounted sidebar row");
                    Require(window.InputHitTest(Center(row!, window)) is Visual hit &&
                        (ReferenceEquals(hit, row) || row!.IsVisualAncestorOf(hit)), "physical click belongs to sidebar row");
                    Click(window, row!);
                    WaitFor(() => Current(index), "actual sidebar visit adopted");
                }
                void FocusInput()
                {
                    Require(input.Focus(), "main composer has exact native focus");
                    input.SelectionStart = input.SelectionEnd = input.CaretIndex = input.Text!.Length;
                    Pump(40);
                    Require(input.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), input) &&
                        input.SelectionStart == input.SelectionEnd, "exact collapsed main input focus");
                }
                void Press(bool forward, RawInputModifiers modifiers = RawInputModifiers.Control, Key? key = null)
                {
                    var logical = key ?? Enum.Parse<Key>(forward ? "OemCloseBrackets" : "OemOpenBrackets");
                    var physical = forward ? PhysicalKey.BracketRight : PhysicalKey.BracketLeft;
                    var symbol = forward ? "]" : "[";
                    window.KeyPress(logical, modifiers, physical, symbol);
                    window.KeyRelease(logical, modifiers, physical, symbol);
                    Pump(150);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally
        {
            tab?.Dispose();
            Environment.SetEnvironmentVariable("PATH", oldPath);
            root.Delete(recursive: true);
        }
    }
}
