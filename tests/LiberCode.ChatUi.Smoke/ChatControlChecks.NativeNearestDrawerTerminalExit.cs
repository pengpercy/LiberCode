using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeNearestDrawerTerminalExit()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "offline-nearest-drawer";
        using var fixture = new TempInspectorFindDirectory();
        var engine = new InMemoryOrchestrationEngine();
        var owner = engine.CreateThread(project, "Same checkout", "Current owner", Selection);
        var peer = engine.CreateThread(project, "Same checkout", "Other owner", Selection);
        engine.AppendTurn(owner.ThreadId, "Own conversation", "Keep this history", Selection);
        engine.AppendTurn(peer.ThreadId, "Peer conversation", "Keep this history too", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true);
        foreach (var existing in workspace.Projects.Where(item => item.Id == project).ToArray())
            workspace.Projects.Remove(existing);
        workspace.Projects.Add(new ProjectOption(project, "Same checkout", "Local", fixture.Root.FullName));
        workspace.ActiveThread = engine.GetThread(owner.ThreadId);
        workspace.IsRightPanelOpen = false;
        var drawer = new TerminalDrawer { DataContext = workspace, DrawerHeight = 280 };
        var window = new Window { Width = 820, Height = 355, Content = drawer, DataContext = workspace };
        using var foreign = new TerminalTab("terminal-peer-only", "Peer-only terminal", "unchanged peer-only transcript");
        try
        {
            window.Show(); window.Activate();
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            var add = drawer.FindControl<Button>("TerminalAddButton")!;
            workspace.DockTerminalCommand.Execute(null);
            WaitFor(() => window.IsActive && canvas.IsEffectivelyVisible && add.IsEffectivelyEnabled && add.Bounds.Width > 0 &&
                workspace.Terminals.Count == 1 && ReferenceEquals(canvas.Session, workspace.Terminals[0]),
                "the actual drawer starts the inert display-only first terminal");
            for (var expected = 2; expected <= 4; expected++)
            {
                var at = Center(add, window);
                Require(window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, add) || add.IsVisualAncestorOf(hit)),
                    "The actual Add terminal button owns the physical press.");
                Click(window, add);
                WaitFor(() => workspace.Terminals.Count == expected &&
                    ReferenceEquals(canvas.Session, workspace.Terminals[^1]),
                    "a real drawer click creates and mounts exactly one more inert display tab");
            }
            var owned = workspace.Terminals.ToArray();
            var displayNumber = typeof(TerminalTab).GetProperty("DisplayNumber", hidden)!;
            var interactiveRoute = typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!;
            var route = (ProjectActionRoute)interactiveRoute.GetValue(owned[0])!;
            var directory = typeof(TerminalTab).GetField("<WorkingDirectory>k__BackingField", hidden)!;
            var interactiveStartup = typeof(TerminalTab).GetField("_ptySession", hidden)!;
            var otherStartup = typeof(TerminalTab).GetField("_session", hidden)!;
            bool NoBackend(TerminalTab tab) => interactiveStartup.GetValue(tab) is null && otherStartup.GetValue(tab) is null;
            Require(route.ThreadId == owner.ThreadId && route.Host is null,
                "the first inert tab has exactly the current local conversation as its native owner");
            Require(ProjectWorkspace.PathComparer.Equals(route.Checkout, fixture.Root.FullName),
                "native route uses the one registered owned fixture checkout");
            Require(owned.Select(tab => (int?)displayNumber.GetValue(tab)).SequenceEqual([1, 2, 3, 4]),
                "native drawer allocates the four ordered distinct display numbers");
            Require(owned.All(tab => tab.WorkingDirectory is null && NoBackend(tab) &&
                Equals(interactiveRoute.GetValue(tab), route)),
                "four exact drawer identities were constructed display-only at the owned synthetic route");

            // Constructors already returned without creating a startup task.
            // Set inert route metadata only, not a launcher or transport, so
            // the real eligibility rule gets the same directory identity as
            // owned local tabs without ever starting a real terminal backend.
            foreach (var tab in owned.Append(foreign))
            {
                Require(tab.WorkingDirectory is null && NoBackend(tab), "only a proven inert fixture tab receives checkout metadata");
                directory.SetValue(tab, route.Checkout);
                Require(ProjectWorkspace.PathComparer.Equals(tab.WorkingDirectory, route.Checkout) && NoBackend(tab),
                    "exact checkout metadata does not attach or start a backend");
            }
            interactiveRoute.SetValue(foreign, route with { ThreadId = peer.ThreadId });
            workspace.Terminals.Insert(2, foreign);
            workspace.SelectTerminalCommand.Execute(owned[2]);
            WaitFor(() => ReferenceEquals(workspace.ActiveTerminal, owned[2]) && ReferenceEquals(canvas.Session, owned[2]) &&
                canvas.IsEffectivelyVisible && owned[2].IsSelected,
                "the actual mounted third session is active with correct native ownership");
            Require(workspace.Terminals.SequenceEqual([owned[0], owned[1], foreign, owned[2], owned[3]]) &&
                workspace.IsTerminalOpen && workspace.SecondaryTerminal is null, "precise pre-exit order and drawer scope");
            var buffers = owned.Select(tab => tab.ScreenBuffer).ToArray();
            var outputs = owned.Select(tab => tab.Output).ToArray();
            var foreignBuffer = foreign.ScreenBuffer;
            var foreignOutput = foreign.Output;

            // Feed the existing lifecycle task at its ordinary notification
            // seam rather than starting a physical terminal or calling close.
            typeof(MainWindowViewModel).GetMethod("TrackOwnedDrawerTerminalExit", hidden)!.Invoke(workspace, [owned[2]]);
            var natural = (TaskCompletionSource<int?>)typeof(TerminalTab).GetField("_naturalExit", hidden)!
                .GetValue(owned[2])!;
            Require(!natural.Task.IsCompleted && natural.TrySetResult(17),
                "only the third synthetic backend reports a definitive natural exit");
            WaitFor(() => !workspace.Terminals.Contains(owned[2]) && workspace.ActiveTerminal is not null &&
                ReferenceEquals(canvas.Session, workspace.ActiveTerminal),
                "the production owned exit observer retires exactly the exited terminal and updates the real drawer");
            Require(Equals(natural.Task.Result, 17) && workspace.Terminals.SequenceEqual([owned[0], owned[1], foreign, owned[3]]) &&
                workspace.IsTerminalOpen && workspace.SecondaryTerminal is null &&
                workspace.ActiveThread?.ThreadId == owner.ThreadId &&
                new[] { 0, 1, 3 }.All(i => ReferenceEquals(owned[i].ScreenBuffer, buffers[i]) && owned[i].Output == outputs[i] &&
                    Equals(interactiveRoute.GetValue(owned[i]), route) && NoBackend(owned[i])) &&
                ReferenceEquals(foreign.ScreenBuffer, foreignBuffer) && foreign.Output == foreignOutput && !foreign.IsSelected &&
                NoBackend(foreign) && NoBackend(owned[2]) &&
                Equals(interactiveRoute.GetValue(foreign), route with { ThreadId = peer.ThreadId }) &&
                engine.GetThread(owner.ThreadId)!.Turns.Count == 1 && engine.GetThread(peer.ThreadId)!.Turns.Count == 1,
                "natural exit keeps exact survivor order, buffers, owner and peer untouched");

            Console.WriteLine("Native drawer exit preflight: four inert owned tabs and peer; real third-session exit retires only that tab.");
            Require(ReferenceEquals(workspace.ActiveTerminal, owned[1]) && ReferenceEquals(canvas.Session, owned[1]) &&
                owned[1].IsSelected && !owned[0].IsSelected && !owned[3].IsSelected,
                "W1201 red: active drawer must select the nearest eligible predecessor after third terminal naturally exits");
            Console.WriteLine("Native drawer exit accepted: exact second owned terminal selected; newer and peer tabs stay untouched.");
        }
        finally
        {
            window.Close();
            foreach (var tab in workspace.Terminals)
                if (!ReferenceEquals(tab, foreign)) tab.Dispose();
        }
    }
}
