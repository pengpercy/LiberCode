using Avalonia.Controls;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ConversationTerminalReuse()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-terminal-owner-");
        var seed = new InMemoryOrchestrationEngine();
        var first = seed.CreateThread("shared-fixture", "Same checkout", "Conversation A", Selection);
        var second = seed.CreateThread("shared-fixture", "Same checkout", "Conversation B", Selection);
        var engine = new InMemoryOrchestrationEngine([first, second]);
        var workspace = new MainWindowViewModel(engine, staticPreview: true);
        var project = new ProjectOption("shared-fixture", "Same checkout", "Local", directory.FullName);
        workspace.Projects.Add(project);
        var drawer = new TerminalDrawer { DataContext = workspace };
        var window = new Window { Width = 580, Height = 320, Content = drawer };
        window.Show();
        try
        {
            Pump(100);
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            workspace.ActiveThread = first;
            workspace.DockTerminalCommand.Execute(null);
            var a = workspace.ActiveTerminal;
            workspace.DockTerminalCommand.Execute(null);
            Pump(90);
            Require(a is not null && ReferenceEquals(a, canvas.Session) &&
                ReferenceEquals(a, workspace.ActiveTerminal) && workspace.Terminals.Count == 1,
                "Repeated opens share a single process-free default terminal for conversation A");

            workspace.ActiveThread = second;
            workspace.DockTerminalCommand.Execute(null);
            var b = workspace.ActiveTerminal;
            workspace.DockTerminalCommand.Execute(null);
            Pump(90);
            Require(b is not null && !ReferenceEquals(a, b) && ReferenceEquals(b, canvas.Session) &&
                ReferenceEquals(b, workspace.ActiveTerminal) && workspace.Terminals.Count == 2,
                "Another conversation gets its own default terminal even in the same checkout");

            workspace.ActiveThread = first;
            workspace.DockTerminalCommand.Execute(null);
            Pump(90);
            Require(ReferenceEquals(a, canvas.Session) && ReferenceEquals(a, workspace.ActiveTerminal) &&
                workspace.Terminals.Count == 2 && a!.WorkingDirectory is null && b!.WorkingDirectory is null,
                "Returning to the first conversation reuses its original session without launching a process");
        }
        finally
        {
            window.Close();
            foreach (var tab in workspace.Terminals) tab.Dispose();
            directory.Delete(recursive: true);
        }
    }
}
