using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCloneProgress(bool missingParents)
    {
        var temp = Directory.CreateTempSubdirectory("libercode-native-clone-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var source = temp.CreateSubdirectory("local @ repository").FullName;
            Git(source, "init", "-qb", "main");
            Git(source, "config", "user.name", "Fixture");
            Git(source, "config", "user.email", "fixture@example.invalid");
            Git(source, "config", "commit.gpgsign", "false");
            Git(source, "config", "core.hooksPath", Path.Combine(source, ".git", "no-hooks"));
            File.WriteAllText(Path.Combine(source, "README.md"), "actual project bytes\n");
            var random = new Random(526);
            for (var i = 0; i < 32; i++)
            {
                var data = new byte[8_192];
                random.NextBytes(data);
                File.WriteAllBytes(Path.Combine(source, $"fixture-{i}.bin"), data);
            }
            Git(source, "add", "--", ".");
            Git(source, "commit", "-qm", "actual clone fixture");
            var tip = Git(source, "rev-parse", "HEAD");

            store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            var vm = workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(vm.Settings, null);
            var palette = new WorkspaceFlyout { DataContext = vm };
            window = new Window { Width = 720, Height = 640, Content = palette };
            window.Show();
            vm.OpenAddProjectCommand.Execute(null);
            var action = palette.FindControl<Button>("CloneRepositorySource")
                ?? throw new InvalidOperationException("Add Project offers a native Git clone action");
            Wait(() => action.IsEffectivelyVisible, "the clone source is available in Add Project");
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            var sourceBox = palette.FindControl<TextBox>("CloneRepositoryInput")!;
            var destination = palette.FindControl<TextBox>("CloneDestinationInput")!;
            var submit = palette.FindControl<Button>("SubmitCloneRepository")!;
            var progress = palette.FindControl<TextBlock>("CloneRepositoryProgress")!;
            var error = palette.FindControl<TextBlock>("CloneRepositoryError")!;
            var observed = new List<string>();
            progress.PropertyChanged += (_, change) =>
            {
                if (change.Property == TextBlock.TextProperty && progress.Text is { Length: > 0 } value)
                    observed.Add(value);
            };

            var missing = Path.Combine(temp.FullName, "missing source with private path");
            var failureRoot = Path.Combine(temp.FullName, "failed destination");
            var keepAbsent = missingParents ? Path.Combine(failureRoot, "nested", "checkout") : failureRoot;
            var first = Path.Combine(temp.FullName, "Projects");
            var target = Path.Combine(missingParents ? Path.Combine(first, "Group A") : temp.FullName, "new checkout");
            sourceBox.Text = missing;
            destination.Text = keepAbsent;
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => error.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(error.Text),
                "the UI reports an actual Git clone failure");
            Require(!error.Text!.Contains(missing, StringComparison.Ordinal) &&
                submit.IsEnabled && destination.IsEnabled && !Directory.Exists(failureRoot) &&
                !temp.EnumerateDirectories(".libercode-clone-*").Any() &&
                !store.ReadProjectLocations().Values.Contains(keepAbsent),
                "failure feedback does not leak the private path or register a nonexistent project");

            sourceBox.Text = source;
            destination.Text = target;
            Require(!Directory.Exists(first), "editing the explicit destination alone creates no folders");
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (missingParents)
            {
                Wait(() => error.IsEffectivelyVisible || store.ReadProjectLocations().Values.Contains(target),
                    "the submitted nested destination resolves visibly");
                Require(!error.IsEffectivelyVisible && store.ReadProjectLocations().Values.Contains(target),
                    "an explicit clone creates its missing local parent tree and registers the final checkout");
                Require(!vm.IsAddProjectOpen && submit.IsEnabled && !temp.EnumerateDirectories(".libercode-clone-*").Any() &&
                    Directory.EnumerateFileSystemEntries(first).Single() == Path.GetDirectoryName(target) &&
                    Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(target)!).Single() == target,
                    "confirmation closes the clone form and leaves just the requested hierarchy");
            }
            Wait(() => store.ReadProjectLocations().Values.Contains(target),
                "Add Project registers only the successfully cloned local destination");
            Require(observed.Any(value => value.StartsWith("Receiving objects:", StringComparison.Ordinal) ||
                    value.StartsWith("正在接收对象：", StringComparison.Ordinal) ||
                    value is "Counting Git objects…" or "正在统计 Git 对象…") &&
                Git(target, "rev-parse", "HEAD") == tip &&
                File.ReadAllText(Path.Combine(target, "README.md")) == "actual project bytes\n",
                "real Git progress was delivered and the registered checkout contains the original commit");
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            store?.Dispose();
            temp.Delete(recursive: true);
        }

        string Git(string at, params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(at, "git", args, deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" })).GetAwaiter().GetResult();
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
}
