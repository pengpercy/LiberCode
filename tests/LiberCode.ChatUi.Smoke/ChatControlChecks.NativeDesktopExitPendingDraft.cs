using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // A dedicated smoke process drives the real App lifetime, rather than
    // calling a private draft flush or closing a workspace VM in the test.
    // No mobile file hydration/restart semantics are asserted.
    internal static int NativeDesktopExitPendingDraft(bool dark)
    {
        Require(OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "dedicated Linux native desktop shutdown smoke with updates disabled");
        using var fixture = new TempInspectorFindDirectory();
        var variables = new Dictionary<string, string>
        {
            ["HOME"] = "home", ["XDG_CONFIG_HOME"] = "config", ["XDG_CACHE_HOME"] = "cache",
            ["XDG_DATA_HOME"] = "data", ["XDG_STATE_HOME"] = "state", ["XDG_RUNTIME_DIR"] = "runtime",
            ["TMPDIR"] = "tmp"
        };
        // All app-created files, including App's hard-coded ~/.libercode
        // database and desktop settings, must be inside this disposable root.
        // This selector has a separate process; never change a caller's home.
        var old = variables.Keys.ToDictionary(key => key, key => Environment.GetEnvironmentVariable(key));
        try
        {
            foreach (var (key, name) in variables)
            {
                var path = fixture.Root.CreateSubdirectory(name).FullName;
                if (key == "XDG_RUNTIME_DIR")
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                Environment.SetEnvironmentVariable(key, path);
            }
            var home = Path.Combine(fixture.Root.FullName, "home");
            Require(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) == home,
                "actual App user-profile resolution is the new isolated fixture, not the real home");
            var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
            var database = Path.Combine(Directory.CreateDirectory(Path.Combine(home, ".libercode")).FullName, "libercode.db");
            const string project = "native-desktop-exit-draft", oldDraft = "Existing draft", peerDraft = "Unchanged peer draft";
            const string suffix = " typed right before the restart";
            const string expected = oldDraft + suffix;
            string targetId, peerId;
            using (var seed = new SqliteOrchestrationEngine(database))
            {
                seed.WriteSetting("providers.enableUpdateChecks", "false");
                seed.WriteSetting("providers.configured", "[]");
                seed.WriteSetting("project.location:" + project, checkout);
                var target = seed.CreateThread(project, "Fixture", "Target draft", Selection);
                var peer = seed.CreateThread(project, "Fixture", "Peer draft", Selection);
                targetId = target.ThreadId;
                peerId = peer.ThreadId;
                seed.WriteComposerDraft(targetId, oldDraft);
                seed.WriteComposerDraft(peerId, peerDraft);
            }

            bool exitObserved = false, pendingAtClosing = false;
            ExceptionDispatchInfo? failure = null;
            SqliteOrchestrationEngine? observer = null;
            var exitCode = AppBuilder.Configure<App>().UseSkia().WithInterFont()
                .With(new FontManagerOptions { DefaultFamilyName = "DejaVu Sans" })
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .StartWithClassicDesktopLifetime([], desktop =>
                {
                    desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    desktop.Startup += (_, _) => Dispatcher.UIThread.Post(() =>
                    {
                        try
                        {
                            Require(ReferenceEquals(Application.Current?.ApplicationLifetime, desktop) &&
                                desktop.MainWindow is MainWindow { DataContext: MainWindowViewModel },
                                "actual App initialized its classic desktop main window and workspace");
                            var window = (MainWindow)desktop.MainWindow!;
                            var vm = (MainWindowViewModel)window.DataContext!;
                            Require(vm.Providers.Count == 0, "no configured provider can execute");
                            Application.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                            window.Activate();
                            WaitFor(() => window.IsActive && window.IsVisible, "actual App desktop window is shown");
                            var target = vm.Threads.Single(thread => thread.ThreadId == targetId);
                            vm.SelectThreadCommand.Execute(target);
                            var composer = window.FindControl<Composer>("ChatComposer")!;
                            var editor = composer.FindControl<TextBox>("MessageInput")!;
                            WaitFor(() => vm.ActiveThread?.ThreadId == targetId && vm.ComposerText == oldDraft &&
                                editor.Text == oldDraft && editor.IsEffectivelyVisible && editor.IsEffectivelyEnabled && !editor.IsReadOnly,
                                "actual mounted existing-session composer displays its stored draft");
                            observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                            Require(Unchanged(observer, oldDraft), "independent SQLite reader sees the original owning and peer drafts");
                            Require(editor.Focus(), "real native composer focus");
                            editor.CaretIndex = oldDraft.Length;
                            editor.SelectionStart = editor.SelectionEnd = oldDraft.Length;
                            window.KeyTextInput(suffix);
                            // No Pump, DispatchTimer advancement, selection switch or
                            // manual Flush between typing and requesting actual exit.
                            Require(editor.Text == expected && vm.ComposerText == expected &&
                                vm.ActiveThread?.ThreadId == targetId && Unchanged(observer, oldDraft),
                                "physical text is live but still genuinely pending in independent SQLite");
                            Console.WriteLine("native desktop exit draft preflight: mounted existing session receives typed text while independent SQLite remains at original draft");
                            window.Closing += (_, _) => pendingAtClosing = Unchanged(observer, oldDraft);
                            // Register this witness after App installed its actual
                            // Exit -> CloseOrchestration -> FlushComposerTextDraft consumer.
                            desktop.Exit += (_, _) =>
                            {
                                exitObserved = true;
                                if (!pendingAtClosing || !Unchanged(observer, expected))
                                    failure = ExceptionDispatchInfo.Capture(new InvalidOperationException(
                                        "actual desktop Exit did not land only the pending owned draft"));
                            };
                            Require(desktop.TryShutdown(0), "actual desktop shutdown request was accepted");
                        }
                        catch (Exception error)
                        {
                            failure = ExceptionDispatchInfo.Capture(error);
                            if (!exitObserved) desktop.Shutdown(1);
                        }
                    });
                });
            observer?.Dispose();
            failure?.Throw();
            Require(exitCode == 0 && exitObserved && pendingAtClosing,
                "actual classic desktop shutdown completed after the pending edit");
            // No warm VM, observer or lifetime drives this read. The app's
            // actual Exit disposed its engine; reopen an independent store.
            using var cold = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Require(Unchanged(cold, expected), "cold SQLite reopen sees the exact flushed owning draft with peer unchanged");
            Console.WriteLine("native desktop exit draft accepted: actual App classic desktop Exit lands still-debounced owned draft; cold SQLite reopen and untouched peer");
            return 0;

            bool Unchanged(SqliteOrchestrationEngine read, string targetText) =>
                read.ReadComposerDraft(targetId) == targetText && read.ReadComposerDraft(peerId) == peerDraft &&
                read.GetThread(targetId) is { Turns.Count: 0 } && read.GetThread(peerId) is { Turns.Count: 0 } &&
                read.ReadComposerQueue().Count == 0;
        }
        finally
        {
            foreach (var (key, value) in old) Environment.SetEnvironmentVariable(key, value);
        }
    }
}
