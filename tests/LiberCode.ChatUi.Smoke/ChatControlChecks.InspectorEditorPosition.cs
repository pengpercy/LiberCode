using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void InspectorEditorPosition()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/sh") || !File.Exists("/bin/mv")) return;
        var folder = Directory.CreateTempSubdirectory("libercode-editor-position-");
        var checkout = folder.CreateSubdirectory("checkout").FullName;
        var bin = folder.CreateSubdirectory("fixture-bin").FullName;
        var log = Path.Combine(folder.FullName, "editor-arguments.txt");
        var p = Path.Combine(checkout, "target file.txt");
        File.WriteAllLines(p, Enumerable.Range(1, 12).Select(number => $"line {number}"));
        var executable = Path.Combine(bin, "code");
        File.WriteAllText(executable, """
            #!/bin/sh
            printf '%s\n' "$@" > "$EDIT_FIXTURE_LOG.tmp"
            /bin/mv "$EDIT_FIXTURE_LOG.tmp" "$EDIT_FIXTURE_LOG"
            """ + "\n");
        File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var scoped = new Dictionary<string, string?> { ["PATH"] = bin, ["EDIT_FIXTURE_LOG"] = log, ["GH_REPO"] = null };
        var previous = scoped.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            store = new SqliteOrchestrationEngine(Path.Combine(folder.FullName, "editor-fixture.db"));
            const string project = "position-fixture";
            store.WriteSetting("project.location:" + project, checkout);
            var thread = store.CreateThread(project, "Position fixture", "Position fixture", Selection);
            var vm = workspace = new MainWindowViewModel(store) { DetailsEditor = "VS Code" };
            vm.ActiveThread = vm.Threads.Single(t => t.ThreadId == thread.ThreadId);
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 600, Height = 560, Content = panel };
            window.Show();
            var whenOpened = vm.OpenFileInRightPanelCommand.ExecuteAsync(
                new InlineFileReference("target file.txt", p, "L7–L9", "", "txt", Column: 3));
            var spin = Stopwatch.StartNew();
            while (!whenOpened.IsCompleted && spin.Elapsed < TimeSpan.FromSeconds(6)) Pump(10);
            Require(whenOpened.IsCompleted, "the inspector opened the owner-scoped fixture file");
            whenOpened.GetAwaiter().GetResult();
            Pump(150);
            Require(vm.ActiveInspectorFile?.FullPath == p && vm.IsFileViewerVisible,
                "the real file inspector displays the location-bearing citation");

            foreach (var (key, value) in scoped) Environment.SetEnvironmentVariable(key, value);
            var title = panel.FindControl<TextBlock>("InspectorFileTitle");
            if (title?.ContextMenu is { } menu)
            {
                menu.Open(title);
                Pump(75);
                var open = menu.Items.OfType<MenuItem>().First();
                open.Command?.Execute(open.CommandParameter);
                menu.Close();
            }
            var timeout = Stopwatch.StartNew();
            while (title?.ContextMenu is not null && !File.Exists(log) &&
                   timeout.Elapsed < TimeSpan.FromSeconds(4)) Pump(10);
            Require(File.Exists(log) && File.ReadAllLines(log).SequenceEqual(new[] { "--goto", p + ":7:3" }),
                "The inspector opens a cited file at its real line and column");
        }
        finally
        {
            foreach (var (key, value) in previous) Environment.SetEnvironmentVariable(key, value);
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            store?.Dispose();
            folder.Delete(recursive: true);
        }
    }
}
