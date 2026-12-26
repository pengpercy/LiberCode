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
    // Frozen WorkspaceFolders.test.ts:91 root .gitmodules syntax subset.
    // All repositories and metadata are disposable local fixtures; no
    // git submodule/config/include/URL execution is performed.
    internal static void NativeRootGitmodulesDiscovery()
    {
        Require(OperatingSystem.IsLinux() && ProjectContentSearch.IsSupported,
            "the exact native fixture uses the installed Linux descriptor helper");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var root = fixture.Root.CreateSubdirectory("workspace").FullName;
        var manualRoot = fixture.Root.CreateSubdirectory("manual").FullName;
        var outside = InitRepository(fixture.Root.FullName, "outside");
        var hiddenNames = new[] { "sub", "libs/hash", "libs/semi", "libs/a#b", "libs/cont", "libs/inline" };
        var retainedNames = new[] { "api", "web", "unrelated", "extra/repo", "extra/joined", "src/svc" };
        foreach (var name in hiddenNames.Concat(retainedNames)) InitRepository(root, name);
        var manualSub = InitRepository(manualRoot, "sub");
        var manualKeep = InitRepository(manualRoot, "keep");
        var rootMetadata = Path.Combine(root, ".gitmodules");
        const string declaration = """
            [include]
                path = extra/repo
            [submodule "sub"]
                path = unrelated
                path = sub
                url = https://example.test/sub.git
            [submodule "hash"]
                path = libs/hash # pinned
            [submodule "semi"]
                path = libs/semi ; pinned
            [submodule "quoted"]
                path = "libs/a#b"
            [submodule "cont"]
                path = libs/\
            cont
            [submodule "inline"] path = libs/inline
            [submodule "joined"]
                url = https://example.test/joined.git\
                path = extra/joined
            [submodule "outside"]
                path = ../outside
            """;
        File.WriteAllText(rootMetadata, declaration);
        const string workspaceFile = """
            { "folders": [
                { "path": "sub", "name": "Listed submodule" },
                { "path": "../outside", "name": "Explicit workspace folder" }
            ] }
            """;
        File.WriteAllText(Path.Combine(root, "team.code-workspace"), workspaceFile);
        File.WriteAllText(Path.Combine(manualRoot, ".gitmodules"), "[submodule \"sub\"]\n\tPATH = sub\n");
        var excluded = hiddenNames.Select(name => Path.GetFullPath(name, root)).ToHashSet(StringComparer.Ordinal);
        var retained = retainedNames.Select(name => Path.GetFullPath(name, root)).Append(outside).ToHashSet(StringComparer.Ordinal);

        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        const string project = "root-gitmodules";
        const string manual = "manual-tracked-gitmodules";
        const string draft = "Preserve project folder draft exactly.";
        var trackedSettings = new ProjectConfiguration { Folders = [new TrackedProjectFolder(manualSub, "Explicit tracked submodule")] };
        store.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]"),
            ("project.location:" + project, root), ("project.location:" + manual, manualRoot),
            (ProjectConfiguration.SettingKey(manual), trackedSettings.Serialize())]);
        var thread = store.CreateThread(project, "Fixture", "Root discovery", Selection);
        var peer = store.CreateThread(manual, "Manual", "Manual tracked", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var settings = vm.Settings;
        var view = new ProjectSettingsView { DataContext = settings };
        var scroll = new ScrollViewer { Content = view };
        var window = new Window { Width = 980, Height = 1040, Content = scroll };
        try
        {
            window.Show();
            settings.SelectedProject = vm.Projects.Single(row => row.Id == project);
            WaitFor(() => retained.All(path => settings.ProjectFolders.Any(row => row.Folder.Path == path)) &&
                PathLabel(Path.Combine(root, "api")) is not null,
                "actual native Settings mounts the retained root repository candidates");
            Require(File.ReadAllText(rootMetadata) == declaration &&
                excluded.All(ProjectWorkspace.IsRepository) &&
                retained.All(ProjectWorkspace.IsRepository) &&
                settings.ProjectFolders.Single(row => row.Folder.Path == outside).Folder.Source == "workspace",
                "actual fixture owns all declared and independent local repos, and external workspace listing");
            Console.WriteLine("native root gitmodules preflight: real declared child repos, include/continued URL controls and mounted project folder list.");
            var paths = settings.ProjectFolders.Select(row => row.Folder.Path).ToHashSet(StringComparer.Ordinal);
            if (excluded.All(paths.Contains) && retained.All(paths.Contains) &&
                PathLabel(Path.Combine(root, "sub")) is { } oldSub)
            {
                oldSub.BringIntoView();
                Pump(40);
                Require(oldSub.IsEffectivelyVisible && oldSub.Bounds.Height > 0 &&
                    oldSub.DataContext is ProjectFolderRow { Folder.Path: var path } && path == Path.Combine(root, "sub"),
                    "old declared submodule is actually mounted in Settings, not a synthetic projection");
                Console.WriteLine("native root gitmodules red: declared submodule repositories are still shown as independent automatic folders.");
                throw new InvalidOperationException("root-declared submodules must not be automatic project folders");
            }

            Require(paths.SetEquals(retained) && excluded.All(path => PathLabel(path) is null),
                "exact frozen root path subset excludes comments, quoted, continued and inline declarations, preserving last-value/include/URL controls");
            PathLabel(Path.Combine(root, "extra", "joined"))!.BringIntoView();
            Pump(40);
            Require(PathLabel(Path.Combine(root, "extra", "joined")) is { IsEffectivelyVisible: true } &&
                PathLabel(Path.Combine(root, "unrelated")) is not null && PathLabel(Path.Combine(root, "extra", "repo")) is not null,
                "actual mounted independent controls survive a continued URL, last path and ignored include");

            settings.SelectedProject = vm.Projects.Single(row => row.Id == manual);
            WaitFor(() => settings.ProjectFolders.Select(row => row.Folder.Path).ToHashSet(StringComparer.Ordinal)
                .SetEquals([manualSub, manualKeep]) && PathLabel(manualSub) is not null,
                "real native Settings retains explicitly tracked submodule");
            Require(settings.ProjectFolders.Single(row => row.Folder.Path == manualSub).Folder.Source == "tracked" &&
                settings.ProjectFolders.Single(row => row.Folder.Path == manualSub).Folder.Name == "Explicit tracked submodule",
                "root declaration cannot silently remove the user's manually tracked folder");

            // A FIFO is still never opened as data. The caller sees ordinary
            // discovery again rather than stale remembered exclusions.
            File.Delete(rootMetadata);
            Require(ProjectGitmodulesFixtureMkfifo(rootMetadata, 384) == 0 &&
                FileKind(rootMetadata) == "fifo", "the replaced root metadata name is a real FIFO");
            var direct = Task.Run(() => ProjectWorkspace.ListFolders(root, new ProjectConfiguration(), null));
            var watcher = Stopwatch.StartNew();
            while (!direct.IsCompleted && watcher.Elapsed < TimeSpan.FromSeconds(7))
            {
                var writer = ProjectGitmodulesFixtureOpen(rootMetadata, 1 | 0x800 | 0x80000);
                if (writer >= 0)
                {
                    Require(ProjectGitmodulesFixtureClose(writer) == 0, "release the fixture's own unexpected FIFO reader");
                    Require(SpinWait.SpinUntil(() => direct.IsCompleted, TimeSpan.FromSeconds(3)), "released reader settles");
                    throw new InvalidOperationException("root .gitmodules must never be opened as a FIFO");
                }
                Thread.Sleep(10);
            }
            Require(direct.IsCompletedSuccessfully &&
                direct.GetAwaiter().GetResult().Select(row => row.Path).ToHashSet(StringComparer.Ordinal)
                    .SetEquals(retained.Concat(excluded)) && FileKind(rootMetadata) == "fifo",
                "actual folder discovery skips the FIFO without a data-open or stale exclusion");
            settings.SelectedProject = vm.Projects.Single(row => row.Id == project);
            WaitFor(() => settings.ProjectFolders.Select(row => row.Folder.Path).ToHashSet(StringComparer.Ordinal)
                    .SetEquals(retained.Concat(excluded)) && PathLabel(Path.Combine(root, "sub")) is not null,
                "actual Settings revisiting the FIFO workspace restores ordinary local candidates");
            Require(PathLabel(Path.Combine(root, "sub")) is { IsEffectivelyVisible: true } &&
                FileKind(rootMetadata) == "fifo", "the formerly excluded child is visible and FIFO remains intact");

            var linkedRoot = fixture.Root.CreateSubdirectory("linked-metadata").FullName;
            var linkedApi = InitRepository(linkedRoot, "api");
            var outsideMetadata = Path.Combine(outside, "outside-declaration");
            const string outsideText = "[submodule \"redirect\"]\n\tpath = api\n";
            File.WriteAllText(outsideMetadata, outsideText);
            var link = Path.Combine(linkedRoot, ".gitmodules");
            File.CreateSymbolicLink(link, outsideMetadata);
            Require(ProjectWorkspace.ListFolders(linkedRoot, new ProjectConfiguration(), null)
                .Select(row => row.Path).SequenceEqual([linkedApi]) &&
                File.ReadAllText(outsideMetadata) == outsideText &&
                new FileInfo(link).LinkTarget == outsideMetadata,
                "new fixed .gitmodules read refuses an outward metadata link and grants no new authority");
            File.Delete(link);
            Require(ProjectGitmodulesFixtureLink(outsideMetadata, link) == 0 &&
                FileKind(link) == "regular file" &&
                new FileInfo(link).LinkTarget is null && File.ReadAllText(link) == outsideText,
                "actual outward inode has a second hardlink under the literal root name");
            Require(ProjectWorkspace.ListFolders(linkedRoot, new ProjectConfiguration(), null)
                .Select(row => row.Path).SequenceEqual([linkedApi]) &&
                File.ReadAllText(outsideMetadata) == outsideText && File.ReadAllText(link) == outsideText,
                "new fixed .gitmodules mode refuses a multiply linked inode without excluding the repository or changing either link");
            Console.WriteLine("native root gitmodules hardlink boundary: actual outward inode refused, both literal names intact.");
            using var cold = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Require(cold.ReadSetting(ProjectConfiguration.SettingKey(manual)) == trackedSettings.Serialize() &&
                cold.ReadProjectLocations()[project] == root && cold.ReadProjectLocations()[manual] == manualRoot &&
                cold.ReadComposerDraft(thread.ThreadId) == draft && cold.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                cold.GetThread(peer.ThreadId)!.Turns.Count == 0 && vm.ActiveThread?.ThreadId == thread.ThreadId,
                "independent SQLite confirms no tracking changes, draft loss, or provider execution");
            Console.WriteLine("native root gitmodules accepted: exact declared automatic folders excluded, explicit tracked and independent retained; FIFO revisits and outward symbolic/hard links refused.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        TextBlock? PathLabel(string path) => view.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(text =>
            text.IsEffectivelyVisible && text.Bounds.Height > 0 && text.DataContext is ProjectFolderRow row &&
            row.Folder.Path == path && text.Text == path);

        string InitRepository(string parent, string name)
        {
            var child = Directory.CreateDirectory(Path.Combine(parent, name.Replace('/', Path.DirectorySeparatorChar))).FullName;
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
            Require(result.ExitCode == 0, "actual fixture file metadata is observable");
            return result.StdOut.TrimEnd('\r', '\n');
        }
    }

    [DllImport("libc", EntryPoint = "link")]
    private static extern int ProjectGitmodulesFixtureLink([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string target);

    [DllImport("libc", EntryPoint = "mkfifo")]
    private static extern int ProjectGitmodulesFixtureMkfifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int ProjectGitmodulesFixtureOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "close")]
    private static extern int ProjectGitmodulesFixtureClose(int fd);
}
