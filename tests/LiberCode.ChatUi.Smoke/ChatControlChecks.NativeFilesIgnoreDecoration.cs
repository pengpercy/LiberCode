using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesIgnoreDecoration()
    {
        // Frozen T3 WorkspaceEntries.test.ts:98 (f2a4fe124ffa6325).
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout").FullName;
        Git("init", "-q");
        Write("tracked.txt");
        Git("add", "--", "tracked.txt");
        Write(".gitignore", "node_modules/\n.env\ntracked.txt\n");
        Write(".env", "fixture=not-a-secret");
        if (!OperatingSystem.IsWindows()) Write(":(draft).md");
        Write("node_modules/pkg/index.js");
        Write("src/index.ts");
        Directory.CreateDirectory(Path.Combine(root, "empty"));
        Git("init", "-q", "sub");
        Write("sub/.gitignore", "dist/\n");
        Write("sub/dist/out.js");
        var gitlink = Git("hash-object", "tracked.txt");
        Git("update-index", "--add", "--cacheinfo", $"160000,{gitlink},sub");
        Git("init", "-q", "node_modules/pkg");
        Git("init", "-q", "sub/dist");

        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:ignored-files", root);
        var thread = store.CreateThread("ignored-files", "Fixture", "Ignored Files", Selection);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1380, Height = 960, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            vm.SelectInspectorTabCommand.Execute("Files");
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            Button? FindRow(string path) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(row =>
                row.IsEffectivelyVisible && row.Bounds.Height > 0 && row.Classes.Contains("file-tree-row") &&
                row.CommandParameter is FileTreeNode node && node.RelativePath.Replace('\\', '/') == path);
            Button Row(string path)
            {
                WaitFor(() => FindRow(path) is not null, $"native Files mounts {path}");
                return FindRow(path)!;
            }
            double LabelOpacity(string path) =>
                Row(path).Content is Grid label ? label.Opacity : throw new InvalidOperationException("Files row lost label Grid");
            void AssertLabel(string path, bool ignored)
            {
                const double epsilon = 0.001;
                WaitFor(() => Math.Abs(LabelOpacity(path) - (ignored ? 0.48 : 1.0)) < epsilon,
                    $"native Files rendered {path} with the expected {(ignored ? "ignored" : "normal")} opacity");
            }
            string[] VisiblePaths() => vm.VisibleFileTreeNodes.Select(x => x.RelativePath.Replace('\\', '/')).ToArray();

            Row("tracked.txt");
            Require(VisiblePaths().All(path => path != ".git" && !path.Contains('/')),
                "unexpanded Files shows only immediate children and hides Git metadata");
            AssertLabel("tracked.txt", ignored: false);
            // Wait for the asynchronous sibling classification before asserting
            // that the rows which default to opaque stay opaque.
            AssertLabel(".env", ignored: true);
            AssertLabel("node_modules", ignored: true);
            AssertLabel("tracked.txt", ignored: false);
            AssertLabel("src", ignored: false);
            AssertLabel("empty", ignored: false);
            if (!OperatingSystem.IsWindows()) AssertLabel(":(draft).md", ignored: false);

            Click(window, Row("node_modules"));
            AssertLabel("node_modules/pkg", ignored: true);
            Click(window, Row("node_modules/pkg"));
            AssertLabel("node_modules/pkg/index.js", ignored: true);
            Require(VisiblePaths().Count(path => path.StartsWith("node_modules/pkg/", StringComparison.Ordinal)) == 1,
                "the ordinary nested clone still uses the outer ignore and hides its own Git metadata");
            Click(window, Row("node_modules"));

            Click(window, Row("sub"));
            AssertLabel("sub/dist", ignored: true);
            AssertLabel("sub/.gitignore", ignored: false);
            Click(window, Row("sub/dist"));
            AssertLabel("sub/dist/out.js", ignored: true);
            Require(VisiblePaths().Count(path => path.StartsWith("sub/dist/", StringComparison.Ordinal)) == 1,
                "the registered Git link uses its own ignore rules even below an ordinary nested clone");

            Click(window, Row("empty"));
            WaitFor(() => FindRow("empty")?.CommandParameter is FileTreeNode { IsExpanded: true },
                "the native empty-directory click actually expands its row");
            Require(VisiblePaths().All(path => !path.StartsWith("empty/", StringComparison.Ordinal)) &&
                !vm.IsFileViewerVisible && vm.OpenFiles.Count == 0 && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "expanding the visible empty directory never opens a file or changes the conversation");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        void Write(string name, string text = "fixture")
        {
            var path = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        string Git(params string[] args)
        {
            var start = new ProcessStartInfo("git")
            {
                WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var key in start.Environment.Keys.Where(x => x.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(fixture.Root.FullName, "nonexistent.gitconfig");
            start.Environment["GIT_TERMINAL_PROMPT"] = "0";
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start fixture git");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(10_000))
            {
                process.Kill(entireProcessTree: true);
                throw new InvalidOperationException("Fixture git timed out");
            }
            Require(process.ExitCode == 0, $"fixture git {args[0]}: {error.GetAwaiter().GetResult()}");
            return output.GetAwaiter().GetResult().Trim();
        }
    }
}
