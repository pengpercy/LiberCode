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
    internal static void NativeForegroundCommand()
    {
        Require(OperatingSystem.IsLinux() && MacPtyTransport.CanStartFramedLinux &&
            File.Exists("/bin/bash") && File.Exists("/bin/sleep"),
            "native-foreground requires the Linux framed broker, bash and sleep");
        var temp = Directory.CreateTempSubdirectory("libercode-owned-job-");
        string[] keys = ["LIBERCODE_TERMINAL_SHELL", "HOME", "BASH_ENV", "ENV", "PROMPT_COMMAND", "HISTFILE", "PS1"];
        var prior = keys.ToDictionary(key => key, key => Environment.GetEnvironmentVariable(key));
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            foreach (var key in keys) Environment.SetEnvironmentVariable(key, null);
            Environment.SetEnvironmentVariable("LIBERCODE_TERMINAL_SHELL", "/bin/bash");
            Environment.SetEnvironmentVariable("HOME", temp.FullName);
            Environment.SetEnvironmentVariable("HISTFILE", "/dev/null");
            File.WriteAllText(Path.Combine(temp.FullName, ".bashrc"), "set -m\nprintf ready > ready\n");
            var engine = new InMemoryOrchestrationEngine();
            var a = engine.CreateThread("fixture", "Local", "First", Selection);
            var b = engine.CreateThread("fixture", "Local", "Other", Selection);
            vm = new MainWindowViewModel(engine);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var index = vm.Projects.IndexOf(vm.Projects.Single(p => p.Id == "fixture"));
            vm.Projects[index] = new("fixture", "Local", "local", temp.FullName);
            vm.ActiveThread = a;
            var drawer = new TerminalDrawer { DataContext = vm };
            window = new Window { Content = drawer, Width = 720, Height = 320 };
            window.Show();
            vm.AddTerminalCommand.Execute(null);
            var tab = vm.ActiveTerminal ?? throw new InvalidOperationException("Expected an owned terminal.");
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            var title = tab.Title;
            var ready = Path.Combine(temp.FullName, "ready");
            Wait(() => tab.WorkingDirectory == temp.FullName && File.Exists(ready) &&
                canvas.IsEffectivelyVisible && ReferenceEquals(canvas.Session, tab),
                "an isolated interactive shell started in the original conversation");
            var done = Path.Combine(temp.FullName, "finished");
            var sent = tab.RunCommandAsync("/bin/sleep 5; printf done > finished");
            Wait(() => sent.IsCompletedSuccessfully, "the real drawer delivered the fixture command");
            var found = drawer.FindControl<TextBlock>("ForegroundCommandHint");
            Require(found is not null, "the local drawer needs a foreground command hint for its own native PTY");
            var hint = found!;
            bool ShowsSleep() => hint is { IsEffectivelyVisible: true, Bounds.Width: > 0, Bounds.Height: > 0,
                Text: "sleep", IsHitTestVisible: false };
            Wait(ShowsSleep, "the visible label reports only sleep, never arguments or shell text");
            Require(!File.Exists(done) && tab.Title == title, "the job, not a renamed terminal, is still running");
            drawer.IsVisible = false;
            Pump(100);
            Require(!hint.IsVisible && string.IsNullOrEmpty(hint.Text), "hiding releases the displayed process");
            drawer.IsVisible = true;
            Wait(ShowsSleep, "the current foreground command is re-observed on a new visible visit");
            Wait(() => File.Exists(done), "the short foreground command naturally returns");
            Wait(() => !hint.IsVisible && string.IsNullOrEmpty(hint.Text),
                "the label clears while the same shell remains open", 5000);
            var second = tab.RunCommandAsync("/bin/sleep 3; printf alive > alive");
            Wait(() => second.IsCompletedSuccessfully && ShowsSleep(), "the same shell accepts another real command");
            vm.ActiveThread = b;
            Pump(120);
            Require(!hint.IsVisible && string.IsNullOrEmpty(hint.Text), "the peer never inherits the command label");
            Wait(() => File.Exists(Path.Combine(temp.FullName, "alive")), "the original command is not stopped by switching");
            Require(!hint.IsVisible && string.IsNullOrEmpty(hint.Text) && tab.Title == title &&
                engine.ListThreads().All(t => t.Turns.Count == 0), "the hidden owner cannot publish to the other conversation");
            var exit = tab.RunCommandAsync("exit");
            var ended = (Task<int?>)typeof(TerminalTab).GetProperty("NaturalExit", hidden)!.GetValue(tab)!;
            Wait(() => exit.IsCompletedSuccessfully && ended.IsCompletedSuccessfully && ended.Result == 0,
                "the fixture shell accepts a normal exit");
        }
        finally
        {
            window?.Close();
            if (vm is not null)
            {
                foreach (var terminal in vm.Terminals.ToArray()) terminal.Dispose();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
            foreach (var (key, value) in prior) Environment.SetEnvironmentVariable(key, value);
            temp.Delete(recursive: true);
        }

        static void Wait(Func<bool> predicate, string reason, int limit = 7500)
        {
            var elapsed = Stopwatch.StartNew();
            while (!predicate() && elapsed.ElapsedMilliseconds < limit) Pump(30);
            Require(predicate(), reason);
        }
    }
}
