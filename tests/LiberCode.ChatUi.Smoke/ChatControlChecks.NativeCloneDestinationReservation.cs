using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ProjectCloneTracker.test.ts:256. A real local clone's progress
    // drain holds its completion while a second native Add Project submits.
    internal static void NativeCloneDestinationReservation()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string busy = "目标文件夹正在克隆，请等待当前克隆完成。";
        var temp = Directory.CreateTempSubdirectory("libercode-native-clone-reservation-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var observed = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Task<GitProjectCloneResult>? owner = null;
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        Button? submitControl = null;
        try
        {
            var source = temp.CreateSubdirectory("local source repository").FullName;
            Git(source, "init", "-qb", "main");
            Git(source, "config", "user.name", "Fixture");
            Git(source, "config", "user.email", "fixture@example.invalid");
            Git(source, "config", "commit.gpgsign", "false");
            Git(source, "config", "core.hooksPath", Path.Combine(source, ".git", "no-hooks"));
            File.WriteAllText(Path.Combine(source, "README.md"), "real local checkout\n");
            var random = new Random(527);
            for (var index = 0; index < 16; index++)
            {
                var bytes = new byte[8192];
                random.NextBytes(bytes);
                File.WriteAllBytes(Path.Combine(source, $"fixture-{index}.bin"), bytes);
            }
            Git(source, "add", "--", ".");
            Git(source, "commit", "-qm", "actual reservation fixture");
            var tip = Git(source, "rev-parse", "HEAD");

            var incumbent = temp.CreateSubdirectory("existing project").FullName;
            var database = Path.Combine(temp.FullName, "fixture.sqlite");
            var engine = new SqliteOrchestrationEngine(database);
            store = engine;
            engine.WriteSetting("providers.enableUpdateChecks", "false");
            engine.WriteSetting("providers.configured", "[]");
            engine.WriteSetting("project.location:clone-reservation-fixture", incumbent);
            var thread = engine.CreateThread("clone-reservation-fixture", "Fixture", "Keep this conversation", Selection);
            engine.WriteComposerDraft(thread.ThreadId, "Keep my unsent draft.");
            var vm = workspace = new MainWindowViewModel(engine) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var before = engine.ReadProjectLocations().OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();

            var publishRoot = Path.Combine(temp.FullName, "shared destination");
            var target = Path.Combine(publishRoot, "checkout");
            var firstSamples = 0;
            var first = Task.Run(() => GitProjectClone.RunAsync(source, target,
                new CloneReservationProgress(_ =>
                {
                    if (Interlocked.Increment(ref firstSamples) != 1) return;
                    // Synchronous IProgress deliberately delays the actual progress
                    // drain, so RunAsync cannot complete/publish before release.
                    observed.Set();
                    release.Wait(deadline.Token);
                }), deadline.Token));
            owner = first;
            Wait(() => observed.IsSet || first.IsCompleted, "first real local clone reports progress");
            Require(observed.IsSet && !first.IsCompleted && !Directory.Exists(publishRoot),
                "first clone owns only its private staging and cannot yet publish");
            var firstStage = Stages();
            Require(firstStage.Length == 1 && File.Exists(Path.Combine(firstStage[0], "owner")),
                "one real incumbent staging owner is mounted on the filesystem");

            var palette = new WorkspaceFlyout { DataContext = vm };
            window = new Window { Width = 720, Height = 640, Content = palette };
            window.Show();
            window.Activate();
            vm.OpenAddProjectCommand.Execute(null);
            var action = palette.FindControl<Button>("CloneRepositorySource")!;
            Wait(() => action.IsEffectivelyVisible && action.Bounds.Height > 0, "the real Add Project clone entry is visible");
            Click(window, action);
            var sourceBox = palette.FindControl<TextBox>("CloneRepositoryInput")!;
            var destination = palette.FindControl<TextBox>("CloneDestinationInput")!;
            var submit = submitControl = palette.FindControl<Button>("SubmitCloneRepository")!;
            var error = palette.FindControl<TextBlock>("CloneRepositoryError")!;
            var progress = palette.FindControl<TextBlock>("CloneRepositoryProgress")!;
            sourceBox.Text = source;
            // An equivalent normalized destination, not a raw-string match.
            destination.Text = target + Path.DirectorySeparatorChar;
            Wait(() => submit.IsEffectivelyVisible && submit.IsEnabled && submit.Bounds.Height > 0,
                "the second actual clone submission is available");
            Require(!first.IsCompleted && Stages().SequenceEqual(firstStage) && !Directory.Exists(publishRoot) &&
                vm.IsAddProjectOpen && sourceBox.IsEnabled && destination.IsEnabled &&
                engine.ReadProjectLocations().OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(before),
                "incumbent held and exact second destination not yet submitted");
            Console.WriteLine("native clone reservation preflight: held real local clone, one owned stage, physical Add Project");
            Click(window, submit);
            Wait(() => submit.IsEnabled && (error.IsEffectivelyVisible || !vm.IsAddProjectOpen ||
                    engine.ReadProjectLocations().Values.Contains(target)),
                "second submitted clone reaches an observable result");
            Require(error.IsEffectivelyVisible && (error.Text is busy or
                    "A clone into the destination folder is already in progress. Wait for it to finish.") &&
                vm.IsAddProjectOpen && submit.IsEnabled && sourceBox.IsEnabled && destination.IsEnabled &&
                string.IsNullOrEmpty(progress.Text) && !first.IsCompleted &&
                !Directory.Exists(publishRoot) && Stages().SequenceEqual(firstStage),
                "native clone reservation red: the second exact destination must be refused while its incumbent is still cloning");
            RequireUnchangedWorkspace();

            // Two destinations below the same first missing component cannot both
            // publish that root; a distinct prefix-adjacent root must still work.
            Refuse(Path.Combine(publishRoot, "other checkout"));
            Refuse(publishRoot);
            var separate = Path.Combine(temp.FullName, "shared destination beside", "checkout");
            var separateResult = Run(source, separate, new CloneReservationProgress(_ => { }), deadline.Token);
            VerifyCheckout(separateResult, separate);
            Require(!first.IsCompleted && Stages().SequenceEqual(firstStage) && !Directory.Exists(publishRoot),
                "a separate normalized publication root succeeds without retiring the first owner");
            RequireUnchangedWorkspace();

            release.Set();
            var firstResult = first.WaitAsync(deadline.Token).GetAwaiter().GetResult();
            VerifyCheckout(firstResult, target);
            Require(Stages().Length == 0, "both real owners retired all of their own private stages");

            // Failure and cancellation each retire their reservation so the same
            // still-absent destination remains retryable, rather than latched busy.
            var failed = Path.Combine(temp.FullName, "failed destination", "checkout");
            var failure = Run(Path.Combine(temp.FullName, "nonexistent source"), failed,
                new CloneReservationProgress(_ => { }), deadline.Token);
            Require(failure.Directory is null && !string.IsNullOrEmpty(failure.Error) &&
                !Directory.Exists(Path.GetDirectoryName(failed)) && Stages().Length == 0,
                "real local Git failure leaves no destination or stage");
            VerifyCheckout(Run(source, failed, new CloneReservationProgress(_ => { }), deadline.Token), failed);

            var cancelled = Path.Combine(temp.FullName, "cancelled destination", "checkout");
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            var cancellationSamples = 0;
            var cancellationObserved = false;
            try
            {
                _ = Run(source, cancelled, new CloneReservationProgress(_ =>
                {
                    Interlocked.Increment(ref cancellationSamples);
                    cancellation.Cancel();
                }), cancellation.Token);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                cancellationObserved = true;
            }
            Require(cancellationObserved && cancellationSamples > 0 &&
                !Directory.Exists(Path.GetDirectoryName(cancelled)) && Stages().Length == 0,
                "real progress cancellation leaves the requested destination absent");
            VerifyCheckout(Run(source, cancelled, new CloneReservationProgress(_ => { }), deadline.Token), cancelled);
            Require(Stages().Length == 0 &&
                File.ReadAllText(Path.Combine(target, "README.md")) == "real local checkout\n",
                "the original checkout survived other owners and retry paths");
            RequireUnchangedWorkspace();
            using var cold = new SqliteOrchestrationEngine(database);
            Require(cold.ReadProjectLocations().OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(before) &&
                cold.ReadComposerDraft(thread.ThreadId) == "Keep my unsent draft.",
                "independent SQLite reopen observes no second registration or draft change");
            Console.WriteLine("native clone reservation accepted: exact and shared-root duplicate refusal, independent clone, original checkout, cancellation and failure retry");

            string[] Stages() => Directory.GetDirectories(temp.FullName, ".libercode-clone-*")
                .OrderBy(path => path, StringComparer.Ordinal).ToArray();

            void Refuse(string conflictingDestination)
            {
                var samples = 0;
                var result = Run(source, conflictingDestination,
                    new CloneReservationProgress(_ => Interlocked.Increment(ref samples)), deadline.Token);
                Require(result.Directory is null && result.Error == busy && samples == 0 &&
                    !first.IsCompleted && Stages().SequenceEqual(firstStage) && !Directory.Exists(publishRoot),
                    "same or overlapping missing publication root is refused before a second clone or stage");
            }

            void VerifyCheckout(GitProjectCloneResult result, string requested)
            {
                Require(result.Directory == requested && result.Error is null && Git(requested, "rev-parse", "HEAD") == tip &&
                    File.ReadAllText(Path.Combine(requested, "README.md")) == "real local checkout\n",
                    "real clone publishes the requested working checkout with exact source commit and content");
            }

            void RequireUnchangedWorkspace()
            {
                Require(engine.ReadProjectLocations().OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(before) &&
                    engine.ReadComposerDraft(thread.ThreadId) == "Keep my unsent draft.",
                    "the duplicate form and direct clone owners cannot register a second project or edit the unrelated draft");
            }
        }
        finally
        {
            // On an old genuine red, release/cancel only the fixture's own task.
            release.Set();
            deadline.Cancel();
            try
            {
                if (owner is not null)
                {
                    try { _ = owner.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult(); }
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
                }
            }
            finally
            {
                window?.Close();
                if (workspace is not null)
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
                Pump(100);
                store?.Dispose();
                // Never remove a fixture with an incompletely retired operation.
                if (owner?.IsCompleted != false && (submitControl is null || submitControl.IsEnabled))
                    temp.Delete(recursive: true);
            }
        }

        static GitProjectCloneResult Run(string source, string destination, IProgress<GitCloneProgress> progress,
            CancellationToken token) => Task.Run(() => GitProjectClone.RunAsync(source, destination, progress, token))
                .GetAwaiter().GetResult();

        string Git(string at, params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(at, "git", args, deadline.Token,
                environment: new Dictionary<string, string>
                {
                    ["GIT_ALLOW_PROTOCOL"] = "file",
                    ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null"
                })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> predicate, string reason)
        {
            var timer = Stopwatch.StartNew();
            while (!predicate() && timer.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(predicate(), reason);
        }
    }

    private sealed class CloneReservationProgress(Action<GitCloneProgress> report) : IProgress<GitCloneProgress>
    {
        public void Report(GitCloneProgress value) => report(value);
    }
}
