using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Automation;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private const string ScheduledProbeSwitch = "--scheduled-background-lease-probe";
    private static readonly TimeSpan ScheduledProbeDeadline = TimeSpan.FromSeconds(10);

    internal static void ScheduledBackgroundLease()
    {
        using var fixture = new ScheduledBackgroundFixture();
        using var owner = SpawnScheduledProbe(fixture.Database, ScheduledWorkerRole.Worker, hold: true);
        try
        {
            Require(ReadScheduledProbe(owner) == "held", "independent worker child acquires its OS lease");
            Require(ScheduledWorkerLease.IsHeld(fixture.Database, ScheduledWorkerRole.Worker),
                "desktop sees a worker lease held in a different OS process");
            Require(ObserveScheduledProbe(fixture.Database, ScheduledWorkerRole.Worker) == "blocked",
                "another worker process cannot hold the same lease");
            Require(ObserveScheduledProbe(fixture.Database, ScheduledWorkerRole.Foreground) == "held",
                "the foreground and worker roles have separate identities");
            using var other = new ScheduledBackgroundFixture();
            Require(ObserveScheduledProbe(other.Database, ScheduledWorkerRole.Worker) == "held",
                "an isolated database does not inherit the lease");

            owner.Kill(); // Synthetic fixture only: exercise OS release without Dispose.
            Require(owner.WaitForExit((int)ScheduledProbeDeadline.TotalMilliseconds),
                "the test child exits after its own abrupt termination");
            Require(ObserveScheduledProbe(fixture.Database, ScheduledWorkerRole.Worker) == "held",
                "process exit releases the exact lease without deleting a lock file or waiting for TTL");
        }
        finally { CloseScheduledProbe(owner); }

        ScheduledBackgroundPolicyAndNoReplay();
        ScheduledBackgroundSettings(linux: false);
        if (OperatingSystem.IsLinux()) ScheduledBackgroundSettings(linux: true);
        ScheduledBootstrapAdmission();
        if (OperatingSystem.IsLinux())
        {
            using var desktop = SpawnScheduledProbe(fixture.Database, ScheduledWorkerRole.Worker, withoutDisplay: true);
            try
            {
                Require(ReadScheduledProbe(desktop) == "windowless" &&
                        desktop.WaitForExit((int)ScheduledProbeDeadline.TotalMilliseconds) && desktop.ExitCode == 0,
                    "real Linux worker host initializes without DISPLAY, a graphical window or a configured provider");
            }
            finally { CloseScheduledProbe(desktop); }
        }
        ScheduledBackgroundRejectsInteraction();
    }

    private static void ScheduledBackgroundRejectsInteraction()
    {
        const BindingFlags hidden = BindingFlags.NonPublic;
        var method = typeof(MainWindowViewModel).GetMethod("TryRejectUnattendedProviderInteraction",
            BindingFlags.Static | hidden) ?? throw new InvalidOperationException("Missing unattended interaction policy.");
        var reject = method.CreateDelegate<Func<ProviderStreamEvent, bool>>();
        var approval = (ProviderApproval)Activator.CreateInstance(typeof(ProviderApproval),
            BindingFlags.Instance | hidden, binder: null,
            ["FixtureTool", "Synthetic approval", CancellationToken.None, TimeSpan.FromSeconds(20)], culture: null)!;
        var question = (ProviderUserQuestion)Activator.CreateInstance(typeof(ProviderUserQuestion),
            BindingFlags.Instance | hidden, binder: null,
            ["fixture-question", new ProviderUserQuestionItem[] { new("input", "Synthetic", "Fixture question", false,
                [new("reply", "Synthetic option")]) }], culture: null)!;

        Require(!reject(new(ProviderStreamEventKind.TextDelta, "Ordinary output")) && question.IsPending,
            "unattended interaction policy does not consume ordinary output");
        Require(reject(new(ProviderStreamEventKind.ApprovalRequired, "", Approval: approval)) &&
                !approval.TryDecide(ProviderApprovalDecision.AllowOnce),
            "approval event stops the worker and never grants the request");
        var decision = (Task<ProviderApprovalDecision>)typeof(ProviderApproval).GetMethod("WaitAsync",
            BindingFlags.Instance | hidden)!.Invoke(approval, null)!;
        Require(decision.WaitAsync(ScheduledProbeDeadline).GetAwaiter().GetResult() == ProviderApprovalDecision.Deny,
            "synthetic provider waiting for an approval observes explicit deny");
        Require(reject(new(ProviderStreamEventKind.UserQuestionRequired, "", UserQuestion: question)) &&
                !question.IsPending && !question.TryAnswer(new Dictionary<string, string> { ["input"] = "reply" }) &&
                reject(new(ProviderStreamEventKind.UserQuestionUnavailable, "")),
            "interactive or unavailable user question stops the worker, without fabricating an answer");
        var answer = (Task<string?>)typeof(ProviderUserQuestion).GetMethod("TakeAnswerAsync",
            BindingFlags.Instance | hidden)!.Invoke(question, [CancellationToken.None])!;
        Require(answer.WaitAsync(ScheduledProbeDeadline).GetAwaiter().GetResult() is null,
            "synthetic provider observes cancellation without any answer payload");
    }

    private static void ScheduledBackgroundSettings(bool linux)
    {
        using var fixture = new ScheduledBackgroundFixture();
        var database = fixture.Database;
        var home = Path.GetDirectoryName(database)!;
        var launchOperations = new List<string>();
        var bootstrapSucceeds = false;
        var loadedUnitMismatch = false;
        Func<IReadOnlyList<string>, CancellationToken, Task<int>> fakeLaunch = (arguments, _) =>
        {
            launchOperations.Add(arguments[0]);
            var isActivation = arguments[0] is "bootstrap" or "is-active";
            if (arguments[0] is "disable" or "bootout")
                Require(!File.Exists(database + (linux ? ".scheduled-worker-linux-opt-in" : ".scheduled-worker-opt-in")),
                    "worker admission has already been revoked before reaching native deactivation");
            return Task.FromResult(isActivation && !bootstrapSucceeds ? 1 : 0);
        };
        var injectedConstructor = typeof(ScheduledWorkerRegistration).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic, binder: null,
            [typeof(string), typeof(string), typeof(string), typeof(uint), fakeLaunch.GetType()], modifiers: null)
            ?? throw new InvalidOperationException("Missing isolated scheduled registration constructor.");
        var registration = (ScheduledWorkerRegistration)injectedConstructor.Invoke(
            [database, Path.Combine(home, "synthetic-app"), home, 123u, fakeLaunch]);
        var legacyMac = registration;
        if (linux)
        {
            var platform = typeof(ScheduledWorkerRegistration).Assembly.GetType("LiberCode.Helpers.LinuxScheduledWorkerRegistration", throwOnError: true)!;
            Func<string, string, CancellationToken, Task<bool>> fakeLoadedUnit = (name, absolutePath, _) =>
            {
                launchOperations.Add("verify-" + Path.GetExtension(name)[1..]);
                return Task.FromResult(!loadedUnitMismatch && File.Exists(absolutePath));
            };
            var manager = Activator.CreateInstance(platform, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null, [home, fakeLaunch, fakeLoadedUnit], null)!;
            var constructor = typeof(ScheduledWorkerRegistration).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null,
                [typeof(string), typeof(string), typeof(string), typeof(uint), fakeLaunch.GetType(), platform], null)!;
            registration = (ScheduledWorkerRegistration)constructor.Invoke([database, "/opt/LiberCode/LiberCode", home, 123u, fakeLaunch, manager]);
        }
        var unitPath = Path.Combine(home, ".config", "systemd", "user", "dev.libercode.app.scheduled-worker.service");
        var timerPath = Path.ChangeExtension(unitPath, ".timer");
        var store = ScheduledTaskService.OpenLocal(database, TimeZoneInfo.Utc);
        var runRequests = 0;
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var page = new ScheduledTasksPageViewModel(
            () => Task.FromResult(store),
            () => [new("fixture-project", "Fixture")],
            () => [new("synthetic-provider", "Codex", "synthetic-model", "Fixture model")],
            _ => [],
            _ => { runRequests++; throw new InvalidOperationException("The fixture never dispatches."); },
            _ => { }, _ => false, registration);
        typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(workspace.Settings, page);
        workspace.Settings.OpenPage("Scheduled Tasks");
        var window = new SettingsWindow { DataContext = workspace.Settings, Width = 950, Height = 760 };
        window.Show();
        try
        {
            Pump(300);
            var view = window.GetVisualDescendants().OfType<ScheduledTasksSettingsView>()
                .Single(control => control.IsEffectivelyVisible);
            view.FindControl<Button>("ScheduledAdvancedButton")!.Command!.Execute(null);
            Pump(70);
            var enable = view.FindControl<Button>("ScheduledEnableBackgroundWorker")!;
            var disable = view.FindControl<Button>("ScheduledDisableBackgroundWorker")!;
            Require(enable.IsEffectivelyVisible && enable.IsEnabled &&
                    launchOperations.Count == 0 && !registration.IsEnabled,
                "opening settings never authorizes launch registration");
            Require(page.BackgroundWorkerTitle.Contains(linux ? "Linux" : "macOS", StringComparison.Ordinal),
                "actual settings identify the native backend");
            if (linux)
            {
                File.WriteAllText(database + ".scheduled-worker-opt-in", "libercode-scheduled-worker-v1\n");
                Require(legacyMac.IsEnabled && !registration.IsEnabled,
                    "Linux never migrates the existing macOS opt-in marker");
                Directory.CreateDirectory(Path.GetDirectoryName(unitPath)!);
                File.WriteAllText(unitPath, "# not owned by LiberCode");
                Execute(enable.Command);
                Require(File.ReadAllText(unitPath) == "# not owned by LiberCode" && !registration.IsEnabled && launchOperations.Count == 0,
                    "existing unrelated unit is never replaced or activated");
                File.Delete(unitPath);
                loadedUnitMismatch = true;
                Execute(enable.Command);
                Require(launchOperations.SequenceEqual(["show", "daemon-reload", "verify-service"]) && !registration.IsEnabled,
                    "a mismatched loaded unit never starts or obtains worker permission");
                loadedUnitMismatch = false;
                launchOperations.Clear();
            }

            Execute(enable.Command);
            Require(launchOperations.SequenceEqual(linux
                    ? ["show", "daemon-reload", "verify-service", "verify-timer", "enable", "is-active"] : ["bootstrap"]) && !registration.IsEnabled &&
                    !string.IsNullOrEmpty(page.BackgroundWorkerFeedback),
                "a failed explicit registration shows feedback and grants no global opt-in");
            launchOperations.Clear();
            bootstrapSucceeds = true;
            Execute(enable.Command);
            Require(launchOperations.LastOrDefault() == (linux ? "is-active" : "bootstrap") && registration.IsEnabled &&
                    !enable.IsEnabled && disable.IsEnabled && string.IsNullOrEmpty(page.BackgroundWorkerFeedback),
                "a successful injected registration alone marks the application opted in");
            if (linux)
            {
                var unit = File.ReadAllText(unitPath);
                var timer = File.ReadAllText(timerPath);
                Require(unit.Contains("ExecStart=/opt/LiberCode/LiberCode --scheduled-worker\n", StringComparison.Ordinal) &&
                    timer.Contains("OnActiveSec=60s", StringComparison.Ordinal) && timer.Contains("Persistent=false", StringComparison.Ordinal) &&
                    !unit.Contains(home, StringComparison.Ordinal) && !timer.Contains(home, StringComparison.Ordinal),
                    "worker starts its fixed executable only, without paths, commands or prompts from the database");
            }

            view.FindControl<Button>("NewScheduledTask")!.Command!.Execute(null);
            Pump(80);
            Select(window.FindControl<ComboBox>("ScheduledProjectPicker")!,
                item => item is ScheduledProjectChoice { Id: "fixture-project" });
            Select(window.FindControl<ComboBox>("ScheduledModelPicker")!,
                item => item is ScheduledModelChoice { ModelId: "synthetic-model" });
            var taskOptIn = window.FindControl<CheckBox>("ScheduledAllowBackground")!;
            Require(taskOptIn.IsEffectivelyVisible && taskOptIn.IsChecked == false && !page.AllowBackground,
                "a globally registered worker does not opt a new task in");
            taskOptIn.IsChecked = true;
            window.FindControl<TextBox>("ScheduledTaskName")!.Text = "Synthetic per-task opt-in";
            window.FindControl<TextBox>("ScheduledTaskPrompt")!.Text = "Test only";
            Execute(window.FindControl<Button>("SaveScheduledTask")!.Command);
            var saved = ScheduledTaskService.OpenLocal(database, TimeZoneInfo.Utc).List().Single();
            Require(saved is { Enabled: false } && saved.AllowBackground == !linux && saved.AllowLinuxBackground == linux && runRequests == 0,
                "the bound per-task opt-in saves independently and never enables or dispatches the schedule");

            launchOperations.Clear();
            Execute(disable.Command);
            Require(launchOperations.SequenceEqual(linux ? ["verify-service", "verify-timer", "disable", "stop", "daemon-reload"] : ["bootout"]) && !registration.IsEnabled &&
                    enable.IsEnabled && !disable.IsEnabled && runRequests == 0,
                "explicit disable revokes global admission without replaying any task");
            if (linux)
                Require(!File.Exists(unitPath) && !File.Exists(timerPath) && legacyMac.IsEnabled,
                    "Linux disable removes only its own native files and marker");
        }
        finally
        {
            window.Close();
            Pump(100);
        }
    }

    private static void ScheduledBootstrapAdmission()
    {
        using var fixture = new ScheduledBackgroundFixture();
        var type = typeof(ScheduledWorkerRegistration).Assembly.GetType("LiberCode.Helpers.ScheduledWorkerBootstrap", throwOnError: true)!;
        var admit = type.GetMethod("TryAdmit", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, Func<string, bool>, IDisposable?>>();
        Require(admit(fixture.Database, _ => true) is null, "the real worker gate does not create a new database");
        File.WriteAllBytes(fixture.Database, [1]);
        File.WriteAllBytes(fixture.Database + ".schedules.db", [1]);
        Require(admit(fixture.Database, _ => false) is null, "isolated worker startup without native opt-in is inert");
        using (var foreground = SpawnScheduledProbe(fixture.Database, ScheduledWorkerRole.Foreground, hold: true))
        {
            try
            {
                Require(ReadScheduledProbe(foreground) == "held" && admit(fixture.Database, _ => true) is null,
                    "reopened foreground suppresses new background admission");
            }
            finally { CloseScheduledProbe(foreground); }
        }
        var rechecks = 0;
        Require(admit(fixture.Database, _ => ++rechecks == 1) is null && rechecks == 2,
            "admission re-checks authorization after taking its worker lease and releases it on revocation");
        using (var lease = admit(fixture.Database, _ => true))
            Require(lease is not null && admit(fixture.Database, _ => true) is null,
                "a newly admitted worker owns the exclusive lease without migrating earlier runs");

        using var workspace = new ScheduledBackgroundFixture();
        using (var desktop = new SqliteOrchestrationEngine(workspace.Database))
            desktop.WriteSetting("fixture", "admitted");
        _ = ScheduledTaskService.OpenLocal(workspace.Database + ".schedules.db", TimeZoneInfo.Utc);
        var open = type.GetMethod("OpenAdmittedDatabase", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, Func<string, bool>, SqliteOrchestrationEngine?>>();
        using var workerLease = admit(workspace.Database, _ => true);
        Require(workerLease is not null, "a real versioned workspace is dispatch-eligible after taking its worker lease");
        Require(open(workspace.Database, _ => false) is null, "opt-in revoked after leasing never opens the workspace");
        using var opened = open(workspace.Database, _ => true);
        Require(opened?.ReadSetting("fixture") == "admitted", "actual worker startup opener reads a current registered workspace");
    }

    private static void ScheduledBackgroundPolicyAndNoReplay()
    {
        using var fixture = new ScheduledBackgroundFixture();
        var clock = new ScheduledBackgroundClock { Now = DateTimeOffset.UnixEpoch.AddHours(4) };
        ScheduledTaskService Open() => ScheduledTaskService.OpenLocal(fixture.Database, TimeZoneInfo.Utc, clock);
        var store = Open();
        var due = clock.Now.AddMinutes(1);
        var legacy = new ScheduledTaskRecord("legacy", "Legacy", "Synthetic fixture", ScheduleTriggerKind.Once,
            true, RunAt: due, ProjectId: "fixture-project", ProviderId: "synthetic",
            ProviderDriver: "Codex", ModelId: "fixture-model");
        var optedIn = legacy with { TaskId = "opted-in", AllowBackground = true };
        store.Upsert(legacy);
        store.Upsert(optedIn);
        store.Upsert(legacy with { TaskId = "linux-opted-in", AllowLinuxBackground = true });
        store.Upsert(optedIn with { TaskId = "paused", Enabled = false });
        store.Upsert(optedIn with { TaskId = "remote", EnvironmentHost = "synthetic-remote-host" });
        store.Upsert(optedIn with { TaskId = "existing", DestinationThreadId = "existing-fixture-thread" });
        store.Upsert(optedIn with { TaskId = "worktree", WorkspaceMode = "worktree", WorkspaceBaseBranch = "fixture" });
        store.Upsert(optedIn with { TaskId = "unsupported-driver", ProviderDriver = "UnsupportedFixture" });
        clock.Now = due;

        var policy = typeof(MainWindowViewModel).GetMethod("IsBackgroundScheduleEligibleOn",
            BindingFlags.Static | BindingFlags.NonPublic) ??
            throw new InvalidOperationException("Missing production background eligibility policy.");
        var canRun = policy.CreateDelegate<Func<ScheduledTaskRecord, bool, bool, bool>>();
        var records = Open().List();
        Require(records.Count == 8 &&
                records.Where(row => canRun(row, true, false)).Select(task => task.TaskId).SequenceEqual(["opted-in"]) &&
                records.Where(row => canRun(row, false, true)).Select(task => task.TaskId).SequenceEqual(["linux-opted-in"]) &&
                records.All(row => !canRun(row, false, false)),
            "platform-specific reopened records require explicit opt-in, enabled local project, new conversation and supported driver");

        var eligibleOccurrence = Open().PreviewDueForClaim().Single(item => item.TaskId == "opted-in");
        Require(store.TryClaimPreviewedDue(eligibleOccurrence) == new ScheduledOccurrence("opted-in", due),
            "eligible background policy still requires the exact SQLite occurrence claim");
        var baseline = store.CaptureLocalDefinitionEdit("opted-in")!;
        Require(store.TryStartLocalRun(baseline, "synthetic-thread", clock.Now) &&
                store.FinishLocalRun("opted-in", "synthetic-thread", clock.Now, "failed"),
            "synthetic failure is recorded against the exact claimed occurrence");
        var reopened = Open();
        Require(reopened.List().Single(task => task.TaskId == "opted-in").LastRunStatus == "failed" &&
                reopened.TryClaimPreviewedDue(eligibleOccurrence) is null &&
                reopened.PreviewDueForClaim().All(item => item.TaskId != "opted-in") &&
                reopened.PreviewDueForClaim().Any(item => item.TaskId == "legacy"),
            "failure survives reopening without implicit replay and leaves foreground-only tasks unclaimed");

        var pending = optedIn with { TaskId = "changed", RunAt = due.AddMinutes(1) };
        store.Upsert(pending);
        clock.Now = pending.RunAt!.Value;
        var stale = store.PreviewDueForClaim().Single(item => item.TaskId == "changed");
        reopened.Upsert(pending with { AllowBackground = false });
        Require(store.TryClaimPreviewedDue(stale) is null && store.GetNextDueAt("changed") == pending.RunAt,
            "revoking background opt-in invalidates an already previewed occurrence without consuming it");
    }

    private sealed class ScheduledBackgroundClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static async Task<int> ScheduledBackgroundLeaseProbe(string[] args)
    {
        if (args.Length != 4 || args[0] != ScheduledProbeSwitch || !Path.IsPathFullyQualified(args[1]) ||
            Path.GetFileName(args[1]) != "fixture.db" ||
            Path.GetFileName(Path.GetDirectoryName(args[1]))?.StartsWith("libercode-scheduled-background-",
                StringComparison.Ordinal) != true ||
            args[2] is not ("Foreground" or "Worker") || args[3] is not ("hold" or "exit" or "headless"))
            return 2;
        if (args[3] == "headless" && OperatingSystem.IsLinux())
        {
            var assembly = typeof(App).Assembly;
            var bootstrap = assembly.GetType("LiberCode.Helpers.ScheduledWorkerBootstrap", throwOnError: true)!;
            using var worker = (IDisposable)Activator.CreateInstance(bootstrap, BindingFlags.Instance | BindingFlags.NonPublic,
                null, [args[1]], null)!;
            var activation = assembly.GetType("LiberCode.Helpers.DesktopInstanceActivation", throwOnError: true)!;
            var build = assembly.GetType("LiberCode.Program", throwOnError: true)!
                .GetMethod("BuildAvaloniaApp", BindingFlags.Static | BindingFlags.NonPublic,
                    null, [typeof(bool), bootstrap, activation], null)
                ?? throw new InvalidOperationException("Missing scheduled-worker application builder.");
            var builder = (AppBuilder)build.Invoke(null, [false, worker, null])!;
            var status = builder.StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
            Console.WriteLine("windowless");
            return status;
        }
        using var lease = ScheduledWorkerLease.TryAcquire(args[1], Enum.Parse<ScheduledWorkerRole>(args[2]));
        Console.WriteLine(lease is null ? "blocked" : "held");
        Console.Out.Flush();
        if (lease is not null && args[3] == "hold")
            await Console.In.ReadLineAsync().WaitAsync(ScheduledProbeDeadline + ScheduledProbeDeadline);
        return 0;
    }

    private static Process SpawnScheduledProbe(string database, ScheduledWorkerRole role, bool hold = false, bool withoutDisplay = false)
    {
        var host = Environment.ProcessPath ?? throw new InvalidOperationException("Missing smoke process path.");
        var start = new ProcessStartInfo(host)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(ChatControlChecks).Assembly.Location);
        start.ArgumentList.Add(ScheduledProbeSwitch);
        start.ArgumentList.Add(database);
        start.ArgumentList.Add(role.ToString());
        start.ArgumentList.Add(withoutDisplay ? "headless" : hold ? "hold" : "exit");
        if (withoutDisplay)
        {
            start.Environment.Remove("DISPLAY");
            start.Environment.Remove("WAYLAND_DISPLAY");
        }
        return Process.Start(start) ?? throw new InvalidOperationException("Could not start scheduled lease test child.");
    }

    private static string ObserveScheduledProbe(string database, ScheduledWorkerRole role)
    {
        using var child = SpawnScheduledProbe(database, role);
        try
        {
            var outcome = ReadScheduledProbe(child);
            Require(child.WaitForExit((int)ScheduledProbeDeadline.TotalMilliseconds) && child.ExitCode == 0,
                "the scheduled lease child completed successfully");
            return outcome;
        }
        finally { CloseScheduledProbe(child); }
    }

    private static string ReadScheduledProbe(Process child) =>
        child.StandardOutput.ReadLineAsync().WaitAsync(ScheduledProbeDeadline).GetAwaiter().GetResult() ??
        throw new InvalidOperationException("The scheduled lease probe did not emit a result: " +
            child.StandardError.ReadToEndAsync().WaitAsync(ScheduledProbeDeadline).GetAwaiter().GetResult());

    private static void CloseScheduledProbe(Process child)
    {
        if (!child.HasExited)
        {
            child.Kill();
            child.WaitForExit((int)ScheduledProbeDeadline.TotalMilliseconds);
        }
    }

    private sealed class ScheduledBackgroundFixture : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("libercode-scheduled-background-").FullName;
        internal string Database => Path.Combine(_directory, "fixture.db");
        public void Dispose() => Directory.Delete(_directory, recursive: true);
    }
}
