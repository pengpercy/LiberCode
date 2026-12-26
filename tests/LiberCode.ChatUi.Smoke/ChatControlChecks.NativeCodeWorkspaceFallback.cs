using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen WorkspaceFolders.test.ts:91: earlier malformed, settings-only
    // and special editor metadata must not hide a later valid folder list.
    internal static void NativeCodeWorkspaceFallback()
    {
        Require(OperatingSystem.IsLinux() && ProjectContentSearch.IsSupported,
            "actual Linux root metadata helper is installed");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var root = fixture.Root.CreateSubdirectory("workspace").FullName;
        var emptyRoot = fixture.Root.CreateSubdirectory("empty").FullName;
        var outside = fixture.Root.CreateSubdirectory("outside").FullName;
        var manual = Directory.CreateDirectory(Path.Combine(root, "manual")).FullName;
        var notes = Directory.CreateDirectory(Path.Combine(root, "notes")).FullName;
        var never = Directory.CreateDirectory(Path.Combine(root, "must-not-list")).FullName;
        var detected = InitRepository(root, "api");
        var ignored = InitRepository(root, "ignored");
        var emptyDetected = InitRepository(emptyRoot, "api");
        var emptyNotes = Directory.CreateDirectory(Path.Combine(emptyRoot, "notes")).FullName;
        const string configText = """{"ignoreRepositories":["ignored"]}""";
        File.WriteAllText(Path.Combine(root, "t3.json"), configText);

        var malformed = Path.Combine(root, "old.code-workspace");
        const string malformedText = "{ this file is incomplete";
        File.WriteAllText(malformed, malformedText);
        var pipe = Path.Combine(root, "pipe.code-workspace");
        Require(CodeWorkspaceFixtureMkfifo(pipe, 384) == 0, "actual earlier workspace FIFO exists");
        var settingsOnly = Path.Combine(root, "settings.code-workspace");
        File.WriteAllText(settingsOnly, """{"settings":{}}""");
        // A malformed later entry makes the entire candidate invalid, including
        // its otherwise valid first path; this is the upstream schema rule.
        File.WriteAllText(Path.Combine(root, "schema.code-workspace"),
            """{"folders":[{"path":"must-not-list"},{"path":3}]}""");
        var externalFile = Path.Combine(outside, "external-declaration");
        const string outsideText = """{"folders":[{"path":"must-not-list"}]}""";
        // The existing native size boundary remains strict, and malformed
        // UTF-8 cannot become an accidental replacement-character filename.
        File.WriteAllText(Path.Combine(root, "q-limit.code-workspace"),
            outsideText.PadRight(131072));
        File.WriteAllBytes(Path.Combine(root, "q-utf8.code-workspace"),
            [0x7b, 0x22, 0xff, 0x22, 0x3a, 0x31, 0x7d]);
        File.WriteAllText(externalFile, outsideText);
        var symbolic = Path.Combine(root, "symbolic.code-workspace");
        var hard = Path.Combine(root, "s-hard.code-workspace");
        File.CreateSymbolicLink(symbolic, externalFile);
        Require(CodeWorkspaceFixtureLink(externalFile, hard) == 0 &&
            new FileInfo(hard).LinkTarget is null && FileKind(hard) == "regular file",
            "actual two root editor metadata aliases point outside the chosen root");
        var team = Path.Combine(root, "team.code-workspace");
        const string teamText = """
            {
              // JSONC comments and a trailing comma are valid.
              "folders": [
                {"path":"notes","name":"Team notes"},
                {"path":"manual","name":"Do not replace explicit tracking"},
                {"path":"../outside","name":"External passive reference"},
                {"path":"ignored","name":"Ignored still"},
              ],
            }
            """;
        File.WriteAllText(team, teamText, new System.Text.UTF8Encoding(true));
        File.WriteAllText(Path.Combine(root, "z-last.code-workspace"), outsideText);
        File.WriteAllText(Path.Combine(emptyRoot, "a-empty.code-workspace"), """{"folders":[]}""");
        File.WriteAllText(Path.Combine(emptyRoot, "b-later.code-workspace"), """{"folders":[{"path":"notes"}]}""");

        const string project = "workspace-fallback", emptyProject = "workspace-empty";
        const string draft = "Keep the unsent workspace discovery draft.";
        var configuration = new ProjectConfiguration { Folders = [new TrackedProjectFolder(manual, "User tracked")] };
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]"),
            ("project.location:" + project, root), ("project.location:" + emptyProject, emptyRoot),
            (ProjectConfiguration.SettingKey(project), configuration.Serialize())]);
        var thread = store.CreateThread(project, "Fixture", "Workspace discovery", Selection);
        var peer = store.CreateThread(emptyProject, "Empty", "Empty workspace folders", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var settings = vm.Settings;
        var view = new ProjectSettingsView { DataContext = settings };
        var window = new Window { Width = 980, Height = 1040, Content = new ScrollViewer { Content = view } };
        try
        {
            window.Show();
            settings.SelectedProject = vm.Projects.Single(row => row.Id == project);
            WaitFor(() => PathLabel(detected) is not null && PathLabel(manual) is not null,
                "actual native Settings mounts ordinary discovery and persisted tracked folder");
            Require(File.ReadAllText(malformed) == malformedText && File.ReadAllText(team) == teamText &&
                FileKind(pipe) == "fifo" && File.Exists(hard) && ProjectWorkspace.IsRepository(detected) &&
                Directory.Exists(notes) && !ProjectWorkspace.IsRepository(notes) &&
                Directory.Exists(outside) && !ProjectWorkspace.IsRepository(outside),
                "actual earlier invalid editor metadata and later valid JSONC folders exist");
            Console.WriteLine("native code workspace preflight: real root malformed/settings/FIFO before valid JSONC, mounted tracked and detected rows.");
            if (CurrentPaths().SetEquals([manual, detected]) && PathLabel(notes) is null)
            {
                Console.WriteLine("native code workspace red: earlier malformed workspace hides the later valid folder list.");
                throw new InvalidOperationException("first malformed .code-workspace must not hide later valid folders");
            }
            Require(CurrentPaths().SetEquals([manual, detected, notes, outside]) &&
                PathLabel(notes) is { IsEffectivelyVisible: true } && PathLabel(outside) is not null &&
                PathLabel(never) is null && PathLabel(ignored) is null,
                "later valid ordinary editor file alone contributes exact mounted paths; ignored, invalid and later files do not");
            var notesRow = settings.ProjectFolders.Single(row => row.Folder.Path == notes);
            var outsideRow = settings.ProjectFolders.Single(row => row.Folder.Path == outside);
            var manualRow = settings.ProjectFolders.Single(row => row.Folder.Path == manual);
            Require(notesRow.Folder is { Name: "Team notes", Source: "workspace", Exists: true, IsRepository: false } &&
                outsideRow.Folder is { Name: "External passive reference", Source: "workspace" } &&
                outsideRow.CanTrack && !outsideRow.CanConfigureWorktree &&
                manualRow.Folder is { Name: "User tracked", Source: "tracked" } && manualRow.CanUntrack &&
                File.ReadAllText(externalFile) == outsideText && File.ReadAllText(hard) == outsideText &&
                new FileInfo(symbolic).LinkTarget == externalFile,
                "JSONC labels and passive source preserved, explicit tracked identity and outward aliases untouched");

            settings.SelectedProject = vm.Projects.Single(row => row.Id == emptyProject);
            WaitFor(() => CurrentPaths().SetEquals([emptyDetected]) && PathLabel(emptyDetected) is not null,
                "valid empty folders array remains first schema-valid workspace");
            Require(PathLabel(emptyNotes) is null && Directory.Exists(emptyNotes),
                "valid empty array does not fall through to later listed folder");

            // Start with an actual FIFO now, independently of the previous
            // malformed file. An attempted blocking data open is detectable
            // from the fixture's nonblocking writer and can be released.
            var firstPipe = Path.Combine(root, "0-first.code-workspace");
            Require(CodeWorkspaceFixtureMkfifo(firstPipe, 384) == 0, "actual first-position FIFO exists");
            var direct = Task.Run(() => ProjectWorkspace.ListFolders(root, configuration, ProjectFileResult.Read(root).File));
            var watch = Stopwatch.StartNew();
            while (!direct.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(8))
            {
                foreach (var path in new[] { firstPipe, pipe })
                {
                    var writer = CodeWorkspaceFixtureOpen(path, 1 | 0x800 | 0x80000);
                    if (writer < 0) continue;
                    Require(CodeWorkspaceFixtureClose(writer) == 0, "release actual unexpected fixture FIFO reader");
                    Require(SpinWait.SpinUntil(() => direct.IsCompleted, TimeSpan.FromSeconds(3)), "released reader settles");
                    throw new InvalidOperationException("recognized workspace metadata FIFO must never become a data stream");
                }
                Thread.Sleep(10);
            }
            Require(direct.IsCompletedSuccessfully &&
                direct.GetAwaiter().GetResult().Select(row => row.Path).ToHashSet(StringComparer.Ordinal)
                    .SetEquals([manual, detected, notes, outside]) && FileKind(firstPipe) == "fifo" && FileKind(pipe) == "fifo",
                "actual first and middle FIFO ignored without data-open and valid folder list retained");
            settings.SelectedProject = vm.Projects.Single(row => row.Id == project);
            WaitFor(() => CurrentPaths().SetEquals([manual, detected, notes, outside]) && PathLabel(notes) is not null,
                "actual revisited Settings restores the valid later list after first-position FIFO");
            Require(File.ReadAllText(team) == teamText && File.ReadAllText(Path.Combine(root, "t3.json")) == configText,
                "editor metadata and existing root project config remain unchanged");
            // A truncated candidate set is never an arbitrary later choice.
            // With more than the explicit name budget no metadata list is
            // trusted; tracked and ordinary discovery still work.
            var crowded = fixture.Root.CreateSubdirectory("crowded").FullName;
            var crowdedApi = InitRepository(crowded, "api");
            var crowdedNotes = Directory.CreateDirectory(Path.Combine(crowded, "notes")).FullName;
            for (var i = 0; i < 33; i++)
                File.WriteAllText(Path.Combine(crowded, $"{i:D2}.code-workspace"), """{"folders":[{"path":"notes"}]}""");
            var crowdedRows = ProjectWorkspace.ListFolders(crowded, new ProjectConfiguration(), null);
            Require(crowdedRows.Select(row => row.Path).SequenceEqual([crowdedApi]) && Directory.Exists(crowdedNotes),
                "bounded complete candidate set refusal preserves ordinary discovery without a truncated selection");
            using var cold = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Require(cold.ReadSetting(ProjectConfiguration.SettingKey(project)) == configuration.Serialize() &&
                cold.ReadProjectLocations()[project] == root && cold.ReadProjectLocations()[emptyProject] == emptyRoot &&
                cold.ReadComposerDraft(thread.ThreadId) == draft && cold.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                cold.GetThread(peer.ThreadId)!.Turns.Count == 0 && vm.ActiveThread?.ThreadId == thread.ThreadId,
                "independent cold SQLite confirms no automatic tracking, draft loss or provider execution");
            Console.WriteLine("native code workspace accepted: actual later valid JSONC folders, empty stop, FIFO and outward aliases skipped; tracking unchanged.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        HashSet<string> CurrentPaths() => settings.ProjectFolders.Select(row => row.Folder.Path).ToHashSet(StringComparer.Ordinal);
        TextBlock? PathLabel(string path) => view.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(text =>
            text.IsEffectivelyVisible && text.Bounds.Height > 0 && text.DataContext is ProjectFolderRow row &&
            row.Folder.Path == path && text.Text == path);

        string InitRepository(string parent, string name)
        {
            var child = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(child, "git", ["init", "-qb", "main"], deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_TERMINAL_PROMPT"] = "0" }))
                .WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "actual local disposable repository initialized");
            return child;
        }

        string FileKind(string path)
        {
            var start = new ProcessStartInfo("/usr/bin/stat") { UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["LC_ALL"] = "C";
            foreach (var arg in new[] { "-c", "%F", "--", path }) start.ArgumentList.Add(arg);
            var result = Task.Run(() => ProjectMachine.RunProcessAsync(start, null, deadline.Token))
                .WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "actual root metadata kind observable");
            return result.StdOut.TrimEnd('\r', '\n');
        }
    }

    [DllImport("libc", EntryPoint = "mkfifo")]
    private static extern int CodeWorkspaceFixtureMkfifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    [DllImport("libc", EntryPoint = "link")]
    private static extern int CodeWorkspaceFixtureLink([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string target);

    [DllImport("libc", EntryPoint = "open")]
    private static extern int CodeWorkspaceFixtureOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "close")]
    private static extern int CodeWorkspaceFixtureClose(int fd);
}
