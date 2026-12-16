using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffJumpFolderCollapse()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-diff-jump-folder-mode-");
        string[] paths = ["src/alpha/one.txt", "src/alpha/two.txt", "src/beta/one.txt", "src/beta/two.txt"];
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(fixture.FullName, ".git", "no-hooks"));
            foreach (var path in paths)
            {
                var full = Path.Combine(fixture.FullName, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "base text\n");
            }
            Git("add", "--", ".");
            Git("commit", "-qm", "base");
            foreach (var path in paths) File.AppendAllText(Path.Combine(fixture.FullName, path), "local change\n");
            var head = Git("rev-parse", "HEAD");
            var before = Git("diff", "--no-ext-diff", "HEAD");
            var index = File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"));
            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(AddLocalProjectFixture(vm, fixture.FullName) is null, "the disposable actual local Git checkout is selected");
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 760, Height = 800, Content = panel };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Diff");
            WaitFor(() => !vm.IsDiffLoading &&
                vm.InspectorDiffFiles.Select(row => row.RelativePath).SequenceEqual(paths),
                "actual Changes has all four changed files before optional folder navigation");
            var identities = vm.InspectorDiffFiles.ToArray();
            var (flyout, content) = Open(panel);
            WaitFor(() => paths.All(HasRow), "default native jump navigation shows all four exact paths");
            var mode = Find<ToggleButton>("DiffFolderCollapseMode")
                ?? throw new InvalidOperationException("W1041 red: the actual Changes navigator must offer optional folder collapse.");
            Require(mode.IsChecked == false, "folder collapse is opt-in and off by default");
            HitClick(mode);
            WaitFor(() => mode.IsChecked == true && Folder() is not null && paths.All(HasRow),
                "enabling the actual optional mode exposes the beta folder without initially hiding descendants");
            HitClick(Folder()!);
            WaitFor(() => HasRow("src/beta") && paths.Take(2).All(HasRow) && !paths.Skip(2).Any(HasRow),
                "actual beta row hides only its own nested changed files");
            Require(vm.InspectorDiffFiles.SequenceEqual(identities) && vm.ActiveInspectorFile is null,
                "folder navigation changes neither main Changes contents nor selected file");

            flyout.Hide();
            window.Content = null;
            WaitFor(() => !panel.IsAttachedToVisualTree(), "first navigator view actually detaches");
            var remount = new RightPanelTabs { DataContext = vm };
            window.Content = remount;
            (flyout, content) = Open(remount);
            WaitFor(() => Find<ToggleButton>("DiffFolderCollapseMode")?.IsChecked == true &&
                Folder() is not null && paths.Take(2).All(HasRow) && !paths.Skip(2).Any(HasRow),
                "same owned comparison reopens with mode and exact folder fold retained");
            HitClick(Folder()!);
            WaitFor(() => paths.All(HasRow), "the same mounted folder can reopen both actual descendants");
            Require(vm.InspectorDiffFiles.SequenceEqual(identities) && vm.ActiveInspectorFile is null &&
                Git("rev-parse", "HEAD") == head && Git("diff", "--no-ext-diff", "HEAD") == before &&
                index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))),
                "navigator disclosure never changes the Git index, HEAD, working tree or Changes ownership");
            Console.WriteLine("Native Changes navigator: optional folder collapse preserves same-comparison remount and Git state.");

            (Flyout Menu, Control Content) Open(RightPanelTabs view)
            {
                var button = view.FindControl<Button>("DiffJumpToFile")!;
                var menu = (Flyout)button.Flyout!;
                WaitFor(() => button.IsEffectivelyVisible && button.IsArrangeValid, "actual Changes jump button is arranged");
                HitClick(button);
                WaitFor(() => menu.IsOpen && menu.Content is Control { IsEffectivelyVisible: true } shown &&
                    shown.IsAttachedToVisualTree(), "real optional folder actions are in an attached flyout");
                return (menu, (Control)menu.Content!);
            }
            T? Find<T>(string name) where T : Control => content.GetVisualDescendants().OfType<T>()
                .SingleOrDefault(item => item.Name == name && item.IsEffectivelyVisible);
            Button? Folder() => content.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(item => item.Name == "ToggleDiffJumpDirectory" && item.IsEffectivelyVisible &&
                    AutomationProperties.GetName(item) == "src/beta");
            bool HasRow(string path) => content.GetVisualDescendants().OfType<Grid>().Any(row =>
                row.Name == "DiffJumpRow" && row.IsEffectivelyVisible && AutomationProperties.GetName(row) == path);
            static void HitClick(Button button)
            {
                Point point = default;
                WaitFor(() => button.IsEffectivelyEnabled && button.IsEffectivelyVisible &&
                    TopLevel.GetTopLevel(button) is { } hitHost &&
                    button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), hitHost) is { } candidate &&
                    hitHost.InputHitTest(point = candidate) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                    "optional grouping action owns actual native pointer hit");
                var host = TopLevel.GetTopLevel(button)!;
                host.MouseMove(point);
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                Pump(80);
            }
            string Git(params string[] args)
            {
                var info = new ProcessStartInfo("git")
                { WorkingDirectory = fixture.FullName, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                info.Environment["GIT_ALLOW_PROTOCOL"] = "";
                info.Environment["GIT_NO_LAZY_FETCH"] = "1";
                info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
                foreach (var arg in args) info.ArgumentList.Add(arg);
                using var child = Process.Start(info)!;
                var output = child.StandardOutput.ReadToEnd();
                var error = child.StandardError.ReadToEnd();
                Require(child.WaitForExit(3000) && child.ExitCode == 0, "isolated Git command succeeds: " + error);
                return output.TrimEnd('\r', '\n');
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }
    }
}
