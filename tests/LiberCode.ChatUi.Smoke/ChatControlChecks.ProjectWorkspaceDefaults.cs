using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Views;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ProjectWorkspaceDefaults()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-workspace-defaults-");
        try
        {
            const string projectId = "workspace-defaults-fixture";
            var project = fixture.CreateSubdirectory("project");
            File.WriteAllText(Path.Combine(project.FullName, "t3.json"), """{"defaultThreadEnvMode":"worktree"}""");
            var load = typeof(WorktreeDraftOptions).GetMethod("LoadAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

            foreach (var (device, projectMode, expected) in new (string?, string?, bool)[]
                { (null, null, true), ("local", null, false), ("local", "worktree", true) })
            {
                using var db = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, $"case-{Guid.NewGuid():N}.db"));
                db.WriteSettings([
                    ("project.location:" + projectId, project.FullName),
                    (ProjectConfiguration.DeviceThreadWorkspaceKey, device ?? ""),
                    (ProjectConfiguration.SettingKey(projectId), new ProjectConfiguration { Workspace = projectMode }.Serialize())
                ]);
                var vm = new MainWindowViewModel(db);
                vm.OpenNewThreadCommand.Execute(null);
                vm.NewThreadProject = vm.Projects.Single(p => p.Id == projectId);
                var options = vm.NewThreadWorktreeOptions!;
                var completion = (Task)load.Invoke(options, [CancellationToken.None])!;
                for (var attempt = 0; !completion.IsCompleted && attempt < 200; ++attempt) Pump(20);
                var previousThreads = db.ListThreads().Select(thread => thread.ThreadId).ToArray();
                var panel = new WorktreeDraftPanel { DataContext = options };
                var window = new Window { Content = panel, Width = 500, Height = 300 };
                window.Show();
                try
                {
                    Pump(100);
                    var worktree = panel.GetVisualDescendants().OfType<Expander>().Single();
                    Require(completion.IsCompletedSuccessfully && options.UsesWorktree == expected &&
                        worktree.IsEffectivelyVisible == expected,
                        $"new conversation workspace picker honors device ({device}) and project ({projectMode}) over repository defaults");
                    panel.GetVisualDescendants().OfType<ComboBox>().Single().SelectedItem =
                        options.WorkspaceModes.Single(mode => mode.Value == "local");
                    Pump(60);
                    Require(!worktree.IsEffectivelyVisible && !options.UsesWorktree,
                        $"explicit local draft choice updates both the real expander and picker (visible={worktree.IsEffectivelyVisible}, selected={options.WorkspaceMode?.Value})");
                    Require(db.ListThreads().Select(thread => thread.ThreadId).SequenceEqual(previousThreads),
                        "changing the workspace draft never creates or sends a thread");
                }
                finally { window.Close(); }
                vm.CloseOverlayCommand.Execute(null);
            }
        }
        finally { fixture.Delete(recursive: true); }
        Console.WriteLine("Project workspace defaults: app chooser uses persisted project/device over local repository recommendations.");
    }
}
