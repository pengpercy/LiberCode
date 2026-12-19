using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorBulkCloseHistory()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "inspector-bulk-close-local-fixture";
        const string draft = "Retain the owner's exact unsent composer draft";
        const string otherDraft = "Neighbor draft outside this window";
        const string fileBody = "fixture-owned content\n";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("isolated-checkout").FullName;
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        var file = Path.Combine(root, "kept.txt");
        File.WriteAllText(file, fileBody);
        using var store = new SqliteOrchestrationEngine(db);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("project.location:" + project, root);
        var owner = store.CreateThread(project, "Fixture", "Exact close owner", Selection);
        var unrelated = store.CreateThread(project, "Fixture", "Independent neighbor owner", Selection);
        store.WriteComposerDraft(owner.ThreadId, draft);
        store.WriteComposerDraft(unrelated.ThreadId, otherDraft);
        store.UpdateClosedInspectorHistory(unrelated.ThreadId, "Files", null);
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        if (!vm.Projects.Any(p => p.Id == project))
            vm.Projects.Add(new ProjectOption(project, "Exact close fixture", "Local", root));
        vm.ActiveThread = owner;
        vm.IsTerminalOpen = false;
        var window = new MainWindow { Width = 1400, Height = 820, DataContext = vm };
        try
        {
            window.Show(); window.Activate();
            // Select only existing harmless panel kinds, not browser, terminal, PR, or provider tools.
            Open("Linked");
            Open("Files");
            var priorHistory = History();
            var filesHeader = Header("Files");
            var fileLabel = filesHeader.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("tabLabel"));
            window.MouseMove(Center(fileLabel, window));
            var single = filesHeader.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Classes.Contains("tabCloseBtn"));
            WaitFor(() => single.IsEffectivelyVisible && single.Bounds.Width > 0,
                "physical header hover exposes the actual ordinary close button");
            ClickInActualHost(single);
            WaitFor(() => VisibleTabs().SequenceEqual(["Linked"]) && vm.ActiveRightPanelTab == "Linked" &&
                History().SequenceEqual([Entry(owner.ThreadId, "Files"), Entry(unrelated.ThreadId, "Files")]),
                "the actual ordinary close button appends a single newest owned panel before any bulk action");
            Require(priorHistory.SequenceEqual([Entry(unrelated.ThreadId, "Files")]) && Unchanged(),
                "physical single close preserves the preexisting other owner's exact receipt and data");
            Reopen("Files", ["Linked", "Files"]);
            Open("Diff");
            WaitFor(() => VisibleTabs().SequenceEqual(["Linked", "Files", "Diff"]) && vm.ActiveRightPanelTab == "Diff",
                "real right-panel chips appear in stable display order with exact clean Files and Changes targets");
            var menu = OpenMenu("Linked");
            Console.WriteLine("Native inspector bulk history preflight: actual tab order, physical single-close/reopen, and right-click menu on clean local Linked anchor.");
            var toRight = Item(menu, "CloseInspectorTabsToRight");
            Require(toRight is not null,
                "W1213 red: the actual inspector tab menu must expose Close to Right for the whole clean owned target set");
            ClickInActualHost(toRight!);
            WaitFor(() => VisibleTabs().SequenceEqual(["Linked"]) && vm.ActiveRightPanelTab == "Linked" &&
                History().SequenceEqual([Entry(owner.ThreadId, "Diff"), Entry(owner.ThreadId, "Files"),
                    Entry(unrelated.ThreadId, "Files")]), "one physical Close to Right records both exact victims newest-first");
            Reopen("Diff", ["Linked", "Diff"]);
            Reopen("Files", ["Linked", "Diff", "Files"]);
            Require(History().SequenceEqual([Entry(unrelated.ThreadId, "Files")]) && Unchanged(),
                "the real reopen menu consumes both local records in latest-first order without touching the neighbor");

            menu = OpenMenu("Files");
            var mixed = Item(menu, "CloseOtherInspectorTabs");
            Require(mixed is not null, "the same real menu exposes protection for mixed target sets");
            var beforeMixed = History();
            if (mixed!.IsEffectivelyEnabled)
                ClickInActualHost(mixed);
            else
                menu.Close();
            Pump(140);
            Require(VisibleTabs().SequenceEqual(["Linked", "Diff", "Files"]) && vm.ActiveRightPanelTab == "Files" &&
                History().SequenceEqual(beforeMixed) && Unchanged(),
                "a nonrecordable Linked target refuses the entire batch; even the otherwise valid Changes tab stays");

            menu = OpenMenu("Linked");
            var other = Item(menu, "CloseOtherInspectorTabs");
            Require(other is { IsEffectivelyEnabled: true }, "the actual Close Others is available when both targets are clean");
            ClickInActualHost(other!);
            WaitFor(() => VisibleTabs().SequenceEqual(["Linked"]) && vm.ActiveRightPanelTab == "Linked" &&
                History().SequenceEqual([Entry(owner.ThreadId, "Files"), Entry(owner.ThreadId, "Diff"),
                    Entry(unrelated.ThreadId, "Files")]), "the second actual bulk close honors reversed display order and exact scope");
            Reopen("Files", ["Linked", "Files"]);
            Reopen("Diff", ["Linked", "Files", "Diff"]);
            Require(History().SequenceEqual([Entry(unrelated.ThreadId, "Files")]) && Unchanged(),
                "reopening after Close Others again consumes only the two exact receipts with no changes to user data");
            Console.WriteLine("Native inspector bulk history accepted: physical single, Close to Right, Close Others, mixed refusal and newest-first reopen.");

            bool Unchanged() => vm.ActiveThread?.ThreadId == owner.ThreadId && vm.ComposerText == draft &&
                peer.ReadComposerDraft(owner.ThreadId) == draft && peer.ReadComposerDraft(unrelated.ThreadId) == otherDraft &&
                peer.ReadComposerQueue().Count == 0 && peer.GetThread(owner.ThreadId)?.Turns.Count == 0 &&
                peer.GetThread(unrelated.ThreadId)?.Turns.Count == 0 && File.ReadAllText(file) == fileBody &&
                vm.Terminals.Count == 0 && vm.ActiveTerminal is null && vm.SecondaryTerminal is null;

            string[] History() => peer.ReadClosedInspectorHistory().Serialize().Split('\n',
                StringSplitOptions.RemoveEmptyEntries);
            static string Entry(string id, string tab) => id + "\t" + tab;
            string[] VisibleTabs() => vm.InspectorTabs.Select(tab => tab.Id).ToArray();

            void Open(string id)
            {
                vm.SelectInspectorTabCommand.Execute(id);
                WaitFor(() => vm.IsRightPanelOpen && vm.ActiveRightPanelTab == id &&
                    vm.InspectorTabs.Any(tab => tab.Id == id), "the existing native surface is visibly selected");
            }

            Border Header(string id)
            {
                Border? header = null;
                WaitFor(() => (header = window.GetVisualDescendants().OfType<Border>()
                    .SingleOrDefault(border => border.Classes.Contains("inspectorTabChip") &&
                        border.DataContext is InspectorTab tab && tab.Id == id && border.IsEffectivelyVisible)) is
                        { Bounds.Width: > 0, Bounds.Height: > 0 }, "the exact actual top-level inspector tab can receive pointer input");
                return header!;
            }

            ContextMenu OpenMenu(string id)
            {
                var header = Header(id);
                var label = header.GetVisualDescendants().OfType<TextBlock>().Single(control => control.Classes.Contains("tabLabel"));
                var point = Center(label, window);
                Require(window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, header) || header.IsVisualAncestorOf(hit)),
                    "physical pointer inside the actual named inspector chip will only open its menu");
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                WaitFor(() => header.ContextMenu is { IsOpen: true }, "a real right-click opens the exact tab's own context menu");
                return header.ContextMenu!;
            }

            static MenuItem? Item(ContextMenu context, string controlName) =>
                context.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == controlName);

            void Reopen(string tab, string[] expected)
            {
                var launcher = window.FindControl<Button>("AddPanelButton")!;
                ClickInActualHost(launcher);
                var flyout = (Flyout)launcher.Flyout!;
                var open = (Control)flyout.Content!;
                Button? action = null;
                WaitFor(() => flyout.IsOpen && (action = open.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => Equals(button.Tag, "ReopenClosed") && button.IsEffectivelyVisible)) is
                    { IsEffectivelyEnabled: true, Bounds.Width: > 0 }, "the real add-panel flyout exposes the current owned reopen action");
                ClickInActualHost(action!);
                WaitFor(() => !flyout.IsOpen && vm.ActiveRightPanelTab == tab && VisibleTabs().SequenceEqual(expected),
                    "one physical reopen restores exactly the latest closed owned panel");
            }

            static void ClickInActualHost(Control control)
            {
                control.BringIntoView();
                Pump(90);
                var host = TopLevel.GetTopLevel(control)!;
                var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), host)!.Value;
                Require(host.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)),
                    "the named context or tab control is arranged and owns actual physical hit testing");
                host.MouseMove(point);
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                Pump(120);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
    }
}
