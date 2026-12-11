using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void DrawerTerminalExitOwner()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        var fixture = Directory.CreateTempSubdirectory("libercode-drawer-exit-");
        var seed = new InMemoryOrchestrationEngine();
        var first = seed.CreateThread("shared-fixture", "Same checkout", "Conversation A", Selection);
        var second = seed.CreateThread("shared-fixture", "Same checkout", "Conversation B", Selection);
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine([first, second]), staticPreview: true);
        var drawer = new TerminalDrawer { DataContext = workspace };
        var window = new Window { Width = 580, Height = 320, Content = drawer };
        try
        {
            workspace.Projects.Add(new ProjectOption("shared-fixture", "Same checkout", "Local", fixture.FullName));
            window.Show();
            Pump(80);
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;

            workspace.ActiveThread = first;
            workspace.DockTerminalCommand.Execute(null);
            Pump(80);
            var original = workspace.ActiveTerminal ?? throw new InvalidOperationException("Missing first fixture tab.");
            Require(ReferenceEquals(original, canvas.Session),
                "the first native drawer surface initially owns the reported terminal");
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(MainWindowViewModel).GetMethod("TrackOwnedDrawerTerminalExit", hidden)?.Invoke(workspace, [original]);

            // Only the deliberately inert temporary fixture enters a real
            // process: neither the desktop's default shell nor a remote host.
            var startup = Path.Combine(fixture.FullName, "fixture-exit.sh");
            File.WriteAllText(startup, "printf 'fixture-ready\\n'\nIFS= read -r line\nprintf 'fixture-last-output\\n'\nexit 17\n");
            var launch = new ProcessStartInfo("/bin/sh") { WorkingDirectory = fixture.FullName };
            launch.ArgumentList.Add(startup);
            launch.Environment["HOME"] = fixture.FullName;
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var session = new TerminalSession(original.Id, fixture.FullName, launch, line =>
            {
                if (line == "fixture-ready") ready.TrySetResult();
            });
            var report = (Task)typeof(TerminalTab).GetMethod("ReportLifecycleAsync", hidden)!
                .Invoke(original, [Task.FromResult(session)])!;
            Wait(() => ready.Task.IsCompleted, "the inert local terminal is waiting for its fixture input");

            // Normal native IDs are monotone; model a same-slot reused ID so
            // matching globally on a string cannot accidentally pass.
            typeof(MainWindowViewModel).GetField("_nextTerminal", hidden)!.SetValue(workspace, 1);
            workspace.ActiveThread = second;
            workspace.DockTerminalCommand.Execute(null);
            var peer = workspace.ActiveTerminal!;
            var peerOutput = peer.Output;
            var peerBuffer = peer.ScreenBuffer;
            Pump(60);
            Require(peer.Id == original.Id && !ReferenceEquals(peer, original) && ReferenceEquals(peer, canvas.Session),
                "the active peer conversation reuses the display ID but has a distinct native session");

            var finish = session.WriteCommandAsync("finish");
            Wait(() => finish.IsCompletedSuccessfully && report.IsCompletedSuccessfully && session.Completion.IsCompletedSuccessfully,
                "the actual old process reports a definitive natural exit after switching conversations");
            Require(session.Completion.Result == 17, "the fixture observed the real old session's definitive exit code");
            Pump(180);
            Require(!workspace.Terminals.Contains(original) && workspace.Terminals.Contains(peer) &&
                workspace.IsTerminalOpen && ReferenceEquals(workspace.ActiveTerminal, peer) &&
                ReferenceEquals(canvas.Session, peer) && ReferenceEquals(peer.ScreenBuffer, peerBuffer) && peer.Output == peerOutput,
                "natural terminal exit retires exactly the old owned tab without closing or rewriting the equal-ID active peer");

            workspace.ActiveThread = first;
            workspace.DockTerminalCommand.Execute(null);
            Pump(80);
            Require(workspace.ActiveTerminal is { } next && !ReferenceEquals(next, original) && !ReferenceEquals(next, peer) &&
                ReferenceEquals(canvas.Session, next),
                "returning to the original conversation can open a fresh drawer terminal, not resurrect the exited attachment");
            var promoted = workspace.ActiveTerminal!;
            typeof(MainWindowViewModel).GetMethod("TrackOwnedDrawerTerminalExit", hidden)?.Invoke(workspace, [promoted]);
            workspace.SelectInspectorTabCommand.Execute("Terminal");
            Require(workspace.IsInspectorTerminal && workspace.IsRightPanelOpen && !workspace.IsTerminalOpen &&
                ReferenceEquals(workspace.ActiveTerminal, promoted),
                "the real right inspector adopts that precise formerly transient drawer tab");
            workspace.ActiveThread = second;
            workspace.DockTerminalCommand.Execute(null);
            var latePromotionExit = (Task)typeof(TerminalTab).GetMethod("ReportLifecycleAsync", hidden)!
                .Invoke(promoted, [Task.FromResult(session)])!;
            Wait(() => latePromotionExit.IsCompletedSuccessfully,
                "the promoted original receives the same genuine finished-session notification after a subsequent switch");
            Pump(150);
            Require(workspace.Terminals.Contains(promoted) && ReferenceEquals(workspace.ActiveTerminal, peer),
                "an explicitly promoted terminal's output is retained even when it exits off-screen");

        }
        finally
        {
            window.Close();
            foreach (var terminal in workspace.Terminals) terminal.Dispose();
            fixture.Delete(recursive: true);
        }

        static void Wait(Func<bool> check, string reason)
        {
            for (var tick = 0; tick < 100 && !check(); tick++) Pump(25);
            Require(check(), reason);
        }
    }
}
