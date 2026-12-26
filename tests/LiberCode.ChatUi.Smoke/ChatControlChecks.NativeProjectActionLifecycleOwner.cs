using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProjectActionLifecycleOwner()
    {
        Require(OperatingSystem.IsLinux() && ProjectLifecycleProcess.IsSupported,
            "native project action ownership needs the actual Linux lifecycle launcher");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string projectId = "native-project-action-owner";
        const string outputMarker = "fixture-lifecycle-retained";
        var directory = Directory.CreateTempSubdirectory("libercode-action-owner-");
        var checkout = directory.CreateSubdirectory("checkout").FullName;
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread(projectId, "Fixture", "Action ownership", Selection);
        var model = new MainWindowViewModel(engine);
        var projectProperty = typeof(MainWindowViewModel).GetProperty("CurrentProject", hidden)!;
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(model.Settings, null);
        // Bind and mount only after the real seeded owner has been selected.
        var details = new ThreadDetails();
        var window = new Window { Width = 540, Height = 860 };
        try
        {
            // Exact local inert fixture only. The expected combined output is
            // not itself present in the command's interactive shell echo.
            var action = new ProjectAction("retained", "Owner fixture",
                "printf '%s%s\\n' 'fixture-' 'lifecycle-retained'", RunOnWorktreeCreate: true, Async: false);
            var config = new ProjectConfiguration
            {
                OverridesActions = true,
                Actions = [action],
                ActionApprovals = new Dictionary<string, string>
                {
                    [action.Id] = ProjectLifecycleConsent.Fingerprint(action, projectId, directory.FullName)
                }
            };
            var project = new ProjectOption(projectId, "Fixture", "Local", directory.FullName, configuration: config);
            var seeded = model.Projects.Single(entry => entry.Id == projectId);
            model.Projects[model.Projects.IndexOf(seeded)] = project;
            var states = (IDictionary<string, ThreadUiState>)typeof(MainWindowViewModel)
                .GetField("_threadUiStates", hidden)!.GetValue(model)!;
            states[thread.ThreadId] = new(false, false, false, null, true, null, "fixture", checkout);
            // The sole in-memory thread was selected during LoadWorkspace.
            // A same-record assignment would not notify CurrentProjectActions.
            // Make a real leave/reselect after installing the exact fixture.
            model.ActiveThread = null;
            model.ActiveThread = thread;
            model.IsThreadDetailsOpen = true;
            var route = new ProjectActionRoute(projectId, thread.ThreadId, checkout, null);
            Require(ReferenceEquals(projectProperty.GetValue(model), project) &&
                ProjectLifecycleConsent.IsApproved(project.Configuration, action, projectId, directory.FullName) &&
                (bool)typeof(MainWindowViewModel).GetMethod("LifecycleActionIsCurrent", hidden)!
                    .Invoke(model, [route, action])!, "exact local configured setup passes the existing guard");
            var actionRow = model.CurrentProjectActions.SingleOrDefault();
            Require(actionRow is { Project: { } actionProject, Route: { } actionRoute } &&
                ReferenceEquals(actionProject, project) && actionRow.Action == action &&
                actionRoute.Matches(route) && actionRoute.Host is null,
                "real reselected project action getter exposes the exact configured owner and checkout");
            Console.WriteLine("native project action ownership seeded: real reselected owner exposes the exact local action before mounting");
            details.DataContext = model;
            window.Content = details;
            window.Show();
            window.Activate();
            var setup = (Task)typeof(MainWindowViewModel).GetMethod("RunProjectSetupActionsAsync", hidden)!
                .Invoke(model, [project, thread.ThreadId, checkout])!;
            WaitFor(() => setup.IsCompleted, "actual approved inert setup completes");
            setup.GetAwaiter().GetResult();
            Require(model.Terminals.Count == 1, "setup owns one real terminal");
            var lifecycle = model.Terminals.Single();
            var routeProperty = typeof(TerminalTab).GetProperty("LifecycleRoute", hidden)!;
            Require(routeProperty.GetValue(lifecycle) is ProjectActionRoute owned && owned.Matches(route) &&
                lifecycle.WorkingDirectory == checkout && lifecycle.RemoteHost is null &&
                ScreenHasMarker(lifecycle), "completed read-only setup owns exact checkout and real output");
            var retained = lifecycle.Output;
            var button = ActionButton();
            Console.WriteLine("native project action ownership preflight: completed approved setup and physically hit exact mounted manual action");

            Click(window, button);
            Require(model.ActiveTerminal is { } first && !ReferenceEquals(first, lifecycle) &&
                first.WorkingDirectory == checkout && first.RemoteHost is null && routeProperty.GetValue(first) is null,
                "physical action opens an independent interactive local terminal for this checkout");
            var manual = model.ActiveTerminal!;
            Require(model.Terminals.Count == 2 && model.Terminals.Contains(lifecycle) && lifecycle.Output == retained &&
                ScreenHasMarker(lifecycle),
                "native project action ownership red: manual action must not retire the completed setup terminal");
            WaitFor(() => ScreenHasMarker(manual), "manual action produces actual inert output");

            Click(window, ActionButton());
            Require(model.ActiveTerminal is { } next && !ReferenceEquals(next, manual) &&
                !ReferenceEquals(next, lifecycle) && next.WorkingDirectory == checkout && next.RemoteHost is null &&
                routeProperty.GetValue(next) is null && !model.Terminals.Contains(manual) &&
                model.Terminals.Count == 2 && model.Terminals.Contains(lifecycle) &&
                lifecycle.Output == retained && ScreenHasMarker(lifecycle),
                "repeating manual action replaces only its own terminal while preserving the original read-only setup");
            var replacement = model.ActiveTerminal!;
            WaitFor(() => ScreenHasMarker(replacement), "replacement manual action produces actual inert output");

            var peer = new TerminalTab("owner-peer", "Independent fixture", "unrelated");
            model.Terminals.Add(peer);
            typeof(MainWindowViewModel).GetMethod("CancelOwnedProjectActionTerminals", hidden)!
                .Invoke(model, [project.Id, thread.ThreadId]);
            Require(model.Terminals.Count == 1 && ReferenceEquals(model.Terminals.Single(), peer) &&
                !model.Terminals.Contains(lifecycle) && !model.Terminals.Contains(replacement),
                "existing exact thread teardown removes both owned terminals, not the unrelated terminal");
            Console.WriteLine("native project action ownership accepted: actual local setup preserved, physical manual output repeated independently, exact teardown");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(model, null);
            directory.Delete(recursive: true);
        }

        bool ScreenHasMarker(TerminalTab tab) => tab.ScreenBuffer.GetSnapshot(0).Lines.Any(row =>
            new string(row.Where(cell => (cell.Flags & TerminalCellFlags.WideContinuation) == 0)
                .Select(cell => cell.Char).ToArray()).TrimEnd() == outputMarker);

        Button ActionButton()
        {
            Button? target = null;
            WaitFor(() =>
            {
                target = details.GetVisualDescendants().OfType<Button>().SingleOrDefault(candidate =>
                    candidate.IsEffectivelyVisible && ReferenceEquals(candidate.Command, model.RunCurrentProjectActionCommand) &&
                    candidate.CommandParameter is ScopedProjectAction request &&
                    ReferenceEquals(request.Project, projectProperty.GetValue(model)) && request.Action.Id == "retained" &&
                    request.Route is { } captured && captured.ThreadId == thread.ThreadId &&
                    captured.Checkout == checkout && captured.Host is null);
                return target is { IsEffectivelyEnabled: true } && target.Bounds.Width > 0 && target.Bounds.Height > 0;
            }, "native mounted action has the exact local captured owner");
            target!.BringIntoView();
            Pump(130);
            var hit = window.InputHitTest(Center(target, window)) as Visual;
            Require(hit is not null && (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit)),
                "physical pointer hits the exact mounted action button");
            return target;
        }
    }
}
