using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeNewThreadExecutionEnvironmentDefault()
    {
        // Frozen useDraftEnvironmentRouting.browser.test.tsx:458, case ccbaeeed2e720bd6.
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This offline fixture requires a shell shim.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string source = "fixture-source";
        const string destination = "fixture-studio";
        const string host = "studio-fixture.invalid";
        const string remotePath = "/srv/studio-owned-checkout";
        const string sourceDraft = "Source-only unsent message";
        const string destinationDraft = "Studio's own unsent message";
        var root = Directory.CreateTempSubdirectory("new-thread-execution-environment-");
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var local = root.CreateSubdirectory("local-only-path").FullName;
            var bin = root.CreateSubdirectory("shim").FullName;
            var ssh = Path.Combine(bin, "ssh");
            var sshLog = Path.Combine(root.FullName, "ssh-attempts.log");
            var routePhase = Path.Combine(root.FullName, "route-phase");
            File.WriteAllText(routePhase, "calibration\n");
            File.WriteAllText(sshLog, "");
            File.WriteAllText(ssh, "#!/bin/sh\n" +
                "IFS= read -r phase < " + ShellQuote(routePhase) + "\n" +
                "printf '%s|%s\\n' \"$phase\" \"$*\" >> " + ShellQuote(sshLog) + "\n" +
                "exit 1\n");
            File.SetUnixFileMode(ssh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using (var calibration = Process.Start(new ProcessStartInfo(ssh) { UseShellExecute = false })!)
            {
                Require(calibration.WaitForExit(2000) && calibration.ExitCode == 1 &&
                        File.ReadAllLines(sshLog).SequenceEqual(["calibration|"]),
                    "the SSH shadow is executable and marks every attempted invocation without opening a connection");
            }
            File.WriteAllText(routePhase, "baseline\n");
            // Any automatic project metadata probe can only use this offline exit-only program.
            Environment.SetEnvironmentVariable("PATH", bin);
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("providers.devices", """[{"host":"studio-fixture.invalid","label":"Studio"}]""");
            var localProvider = MakeProvider("fixture-local", null);
            var studioProvider = MakeProvider("fixture-remote", host);
            var localSelection = Choose(localProvider);
            var studioSelection = Choose(studioProvider);
            var originSettings = new ProjectConfiguration { Workspace = "local", DefaultModel = localSelection };
            var destinationSettings = new ProjectConfiguration { RemoteHost = host, Workspace = "worktree", DefaultModel = studioSelection };
            store.WriteSetting("project.location:" + source, local);
            store.WriteSetting(ProjectConfiguration.SettingKey(source), originSettings.Serialize());
            store.WriteSetting("project.location:" + destination, remotePath);
            store.WriteSetting(ProjectConfiguration.SettingKey(destination), destinationSettings.Serialize());
            var localThread = store.CreateThread(source, "Local project", "Local fixture", localSelection);
            store.CreateThread(destination, "Studio project", "Studio fixture", studioSelection);
            var oldRevision = store.WriteNewThreadDraft(source, sourceDraft, null,
                new(local, null, localSelection, null, null, "source-only-base", false));
            var studioRevision = store.WriteNewThreadDraft(destination, destinationDraft, null);
            var vm = workspace = new MainWindowViewModel(store);
            vm.Settings.InitializeProviderDevices([new(host, "Studio")]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!
                .SetValue(vm, new[] { localProvider, studioProvider });
            vm.ActiveThread = store.GetThread(localThread.ThreadId);
            vm.OpenNewThreadCommand.Execute(null);
            var flyout = new WorkspaceFlyout { DataContext = vm };
            window = new Window { Width = 1020, Height = 850, Content = flyout };
            window.Show();
            Pump(180);
            Require(vm.IsNewThreadOpen && vm.NewThreadProject?.Id == source && vm.NewThreadProvider?.InstanceId == localProvider.InstanceId &&
                    vm.NewThreadPrompt == sourceDraft && vm.NewThreadWorktreeOptions is { UsesWorktree: false, WorkspaceMode.Value: null },
                "source new-thread overlay starts with its implicit local default, own draft and local model scope");
            var selector = flyout.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => button.Name == "NewThreadExecutionEnvironmentButton" && button.IsEffectivelyVisible);
            Require(selector is not null, "the real advanced New Thread overlay has a native execution-environment selector");
            Click(window, selector!);
            Pump(160);
            var choice = window.OpenedPopups.Select(popup => popup.Child).OfType<Control>()
                .SelectMany(root => root.GetVisualDescendants().Prepend(root).OfType<Button>())
                .Single(button => button.Name == "NewThreadExecutionEnvironmentChoice" &&
                    button.Content is string label && label.Contains("Studio project", StringComparison.Ordinal) && label.Contains("Studio", StringComparison.Ordinal));
            var top = TopLevel.GetTopLevel(choice)!;
            var point = choice.TranslatePoint(new Point(choice.Bounds.Width / 2, choice.Bounds.Height / 2), top)!.Value;
            var hit = top.InputHitTest(point) as Visual;
            Require(hit is not null && (hit == choice || choice.IsVisualAncestorOf(hit)), "the exact destination row owns the native pointer hit");
            // The popup can lay out and initial project metadata work can settle before
            // the measured window. Label attempts from the exact pointer action onward.
            var beforeRoute = File.ReadAllLines(sshLog);
            File.WriteAllText(routePhase + ".pending", "route-click\n");
            File.Move(routePhase + ".pending", routePhase, overwrite: true);
            top.MouseMove(point);
            top.MouseDown(point, MouseButton.Left);
            top.MouseUp(point, MouseButton.Left);
            Pump(180);
            Require(vm.NewThreadProject is { Id: destination, Location: remotePath, Configuration.RemoteHost: host } &&
                    vm.NewThreadProvider?.InstanceId == studioProvider.InstanceId &&
                    vm.NewThreadProviders.Select(p => p.Configuration?.RemoteHost).SequenceEqual([host]) &&
                    vm.NewThreadPrompt == destinationDraft &&
                    vm.NewThreadWorktreeOptions is { UsesWorktree: true, WorkspaceMode.Value: null, BaseBranch: "" } &&
                    flyout.GetVisualDescendants().OfType<WorktreeDraftPanel>().Single().GetVisualDescendants()
                        .OfType<Expander>().Any(expander => expander.IsEffectivelyVisible),
                "clicking Studio applies its implicit worktree default and visibly reveals the worktree options, without copying source path, branch, model or prompt");
            Require(store.ReadNewThreadDraft(source) is { Body: sourceDraft, Preferences.WorkspaceOverride: null } origin &&
                    origin.Revision == oldRevision && store.ReadNewThreadDraft(destination) is { Body: destinationDraft } saved &&
                    saved.Revision == studioRevision && store.ListThreads().Count == 2 &&
                    vm.ActiveThread?.ThreadId == localThread.ThreadId &&
                    store.ReadSetting(ProjectConfiguration.SettingKey(source)) == originSettings.Serialize() &&
                    store.ReadSetting(ProjectConfiguration.SettingKey(destination)) == destinationSettings.Serialize(),
                "the host selection leaves persisted source/destination drafts, configured checkouts, and existing conversations untouched");
            Pump(240);
            var routeAttempts = File.ReadAllLines(sshLog).Skip(beforeRoute.Length).ToArray();
            Require(routeAttempts.All(line => !line.StartsWith("route-click|", StringComparison.Ordinal)),
                "explicit machine selection must not launch an SSH probe: " + string.Join("; ", routeAttempts));
            Console.WriteLine("Native advanced new-thread machine change takes only the exact destination's implicit worktree default.");
        }
        finally
        {
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("PATH", oldPath);
            root.Delete(recursive: true);
        }

        static string ShellQuote(string path) => "'" + path.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";
        static ProviderInstanceInfo MakeProvider(string id, string? providerHost) =>
            new(id, ProviderDriverKind.Codex, id, "", true, true,
                [new("fixture-model", "Fixture model", ProviderDriverKind.Codex, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", RemoteHost: providerHost ?? string.Empty));
        static ModelSelection Choose(ProviderInstanceInfo provider) =>
            new(provider.InstanceId, provider.Driver, provider.Models[0].Id, "");
    }
}
