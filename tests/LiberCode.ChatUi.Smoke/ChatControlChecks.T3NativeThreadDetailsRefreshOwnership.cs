using System.Diagnostics;
using System.Reflection;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeThreadDetailsRefreshOwnership()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var version = typeof(MainWindowViewModel).GetField("_detailsRefreshVersion", hidden)!;
        var publish = typeof(MainWindowViewModel).GetMethod("TryPublishThreadDetailsGitAvailability", hidden)!;
        int CurrentVersion() => (int)version.GetValue(workspace)!;
        bool Publish(int owner, bool available) => (bool)publish.Invoke(workspace, [owner, available])!;

        var earlier = CurrentVersion();
        Require(Publish(earlier, true) && workspace.IsDetailsGitAvailable,
            "the current owner can publish a synthetic successful Git availability result");

        // Refresh exits immediately for this static view: no Git, filesystem or network load.
        workspace.RefreshThreadDetails();
        var current = CurrentVersion();
        Require(current != earlier && !workspace.IsDetailsGitAvailable,
            "an unavailable view invalidates the old owner before returning");
        Require(!Publish(earlier, true) && !workspace.IsDetailsGitAvailable,
            "a delayed successful result from the earlier view cannot re-enable Git details");
        Require(Publish(current, false) && !workspace.IsDetailsGitAvailable,
            "an unavailable result for the current owner still applies");

        MissingCheckoutClearsPublishedGitDetails();
    }

    private static void MissingCheckoutClearsPublishedGitDetails()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-details-missing-checkout-");
        var previousGhRepo = Environment.GetEnvironmentVariable("GH_REPO");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        MainWindowViewModel? workspace = null;
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Git("init", "-qb", "fixture-visible");
            File.WriteAllText(Path.Combine(directory.FullName, "tracked.txt"), "stored line\n");
            Git("add", "--", "tracked.txt");
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
                "-c", $"core.hooksPath={Path.Combine(directory.FullName, ".no-hooks")}", "commit", "-qm", "fixture");
            Git("branch", "fixture-older");
            File.WriteAllText(Path.Combine(directory.FullName, "tracked.txt"), "working line\n");

            workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(workspace, directory.FullName) is null && workspace.DraftProject is not null,
                "the disposable Git project is selected");
            workspace.ActiveThread = null;
            var original = workspace.DraftProject!;
            workspace.IsThreadDetailsOpen = true;
            workspace.RefreshThreadDetails();
            Wait(() => workspace.IsDetailsGitAvailable && workspace.DetailsBranches.Contains("fixture-older") &&
                workspace.DetailsAddedLabel == "+1", "real Git publishes its branch and modified content");
            var earlier = (int)typeof(MainWindowViewModel)
                .GetField("_detailsRefreshVersion", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(workspace)!;
            var missing = new ProjectOption("fixture-missing-git", "Missing checkout", "Local",
                Path.Combine(directory.FullName, "missing checkout"));
            workspace.Projects.Add(missing);
            workspace.DraftProject = missing;
            Require(!workspace.IsDetailsGitAvailable && workspace.DetailsBranches.Count == 0 &&
                workspace.DetailsBranchName.Length == 0 && workspace.DetailsCompareRefLabel.Length == 0 &&
                workspace.DetailsAddedLabel == "+0" && workspace.DetailsRemovedLabel == "-0",
                "Changing to a missing checkout immediately clears the previous repository's Git details.");
            var publish = typeof(MainWindowViewModel).GetMethod("TryPublishThreadDetailsGitAvailability",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            Require(!(bool)publish.Invoke(workspace, [earlier, true])!, "the previous repository can no longer publish Git details");
            workspace.RefreshThreadDetails();
            Require(!workspace.IsDetailsGitAvailable && workspace.VisibleDetailsBranches.Count == 0,
                "an unavailable checkout presents no branch choices");
            workspace.DraftProject = original;
            Wait(() => workspace.IsDetailsGitAvailable && workspace.DetailsBranchName == "fixture-visible" &&
                workspace.DetailsBranches.Contains("fixture-older") && workspace.DetailsAddedLabel == "+1",
                "reopening the original checkout loads fresh, accurate Git details");
        }
        finally
        {
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("GH_REPO", previousGhRepo);
            directory.Delete(recursive: true);
        }

        void Git(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(directory.FullName, "git", args, deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file",
                    ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" }))
                .GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
        }

        static void Wait(Func<bool> condition, string description)
        {
            var timer = Stopwatch.StartNew();
            while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(7)) Pump(10);
            Require(condition(), description);
        }
    }
}
