using System.Reflection;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3ThreadPullRequestIndicator()
    {
        const string demoTitle = "差异视图的键盘导航";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-repository", "Fixture", demoTitle, Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };

        var project = new ProjectOption(thread.ProjectId, thread.ProjectName, thread.DeviceLabel, "");
        var ordinary = new ThreadRow(thread, true, "", false) { Project = project };
        Require(ordinary.PullRequestLabel is null,
            "a coincidentally matching real thread title cannot fabricate a linked pull request");

        // Only the explicitly static preview still needs its specimen badge.
        var projectRow = typeof(MainWindowViewModel).GetMethod("ToThreadRow",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var previewRow = (ThreadRow)projectRow.Invoke(workspace, [thread, null])!;
        Require(previewRow.PullRequestLabel?.StartsWith("#42  ", StringComparison.Ordinal) == true &&
            previewRow.Branch == "feature/diff-keyboard" &&
            previewRow.Worktree?.EndsWith(Path.Combine(".worktrees", "diff-keyboard"), StringComparison.Ordinal) == true &&
            ordinary.PullRequestLabel is null && engine.GetThread(thread.ThreadId)?.Turns.Count == 0,
            "the preview specimen remains isolated without attaching or opening any PR");
        Console.WriteLine("Native thread PR indicator: explicit preview specimen and isolated ordinary metadata verified.");
    }
}
